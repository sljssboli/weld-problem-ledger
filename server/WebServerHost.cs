using ProblemLedger.Server.Domain;
using ProblemLedger.Server.Infrastructure;
using ProblemLedger.Server.Services;

namespace ProblemLedger.Server;

public class EmbeddedSpaMiddleware
{
    private readonly RequestDelegate _next;
    private readonly Dictionary<string, byte[]> _files = new(StringComparer.OrdinalIgnoreCase);

    public EmbeddedSpaMiddleware(RequestDelegate next)
    {
        _next = next;
        LoadEmbedded();
    }

    private void LoadEmbedded()
    {
        var asm = typeof(EmbeddedSpaMiddleware).Assembly;
        foreach (var name in asm.GetManifestResourceNames())
        {
            if (!name.StartsWith("wwwroot/", StringComparison.Ordinal)) continue;
            using var s = asm.GetManifestResourceStream(name);
            if (s == null) continue;
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            var rel = name["wwwroot/".Length..].Replace('\\', '/');
            _files[rel] = ms.ToArray();
        }
    }

    public async Task InvokeAsync(HttpContext ctx)
    {
        var path = ctx.Request.Path.Value ?? "/";
        if (path.StartsWith("/api", StringComparison.OrdinalIgnoreCase))
        {
            await _next(ctx);
            return;
        }
        if (_files.Count == 0)
        {
            await _next(ctx);
            return;
        }
        if (HttpMethods.IsGet(ctx.Request.Method) || HttpMethods.IsHead(ctx.Request.Method))
        {
            var rel = path.TrimStart('/');
            if (string.IsNullOrEmpty(rel)) rel = "index.html";
            if (!_files.TryGetValue(rel, out var content))
            {
                // SPA 回退：非静态资源路径返回 index.html
                if (!Path.HasExtension(rel) && _files.TryGetValue("index.html", out var index))
                    content = index;
                else
                {
                    await _next(ctx);
                    return;
                }
            }
            ctx.Response.ContentType = ContentTypeFor(rel);
            ctx.Response.Headers.CacheControl = rel == "index.html" ? "no-cache" : "public, max-age=31536000, immutable";
            if (HttpMethods.IsHead(ctx.Request.Method)) return;
            await ctx.Response.Body.WriteAsync(content);
            return;
        }
        await _next(ctx);
    }

    private static string ContentTypeFor(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".html" => "text/html; charset=utf-8",
        ".js" => "application/javascript; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".json" => "application/json; charset=utf-8",
        ".svg" => "image/svg+xml",
        ".png" => "image/png",
        ".ico" => "image/x-icon",
        ".woff2" => "font/woff2",
        ".map" => "application/json",
        _ => "application/octet-stream"
    };
}

public class WebServerHost
{
    private readonly AppPaths _paths;
    private readonly SettingsService _settings;
    private readonly CertificateStore _certs;
    private readonly ILogger<WebServerHost> _log;
    private readonly string _dataDirSource;
    public int ActualLanPort { get; private set; }
    public int ActualLocalPort { get; private set; }
    public WebApplication? App { get; private set; }
    public IServiceProvider? Services => App?.Services;

    public WebServerHost(AppPaths paths, SettingsService settings, CertificateStore certs, ILogger<WebServerHost> log, string dataDirSource = "default")
    {
        _paths = paths;
        _settings = settings;
        _certs = certs;
        _log = log;
        _dataDirSource = dataDirSource;
    }

    public async Task StartAsync(string[] args)
    {
        var lanPort = _settings.LanPort;
        var localPort = _settings.LocalPort;
        var cert = _certs.GetOrCreate();

        var builder = WebApplication.CreateBuilder(args);
        builder.Logging.ClearProviders();
        builder.Logging.AddConsole();
        builder.Services.AddSingleton(_paths);
        builder.Services.AddSingleton(_certs);
        builder.Services.AddSingleton(new DataDirInfo(_paths.DataDir, _dataDirSource));
        builder.Services.AddSingleton<DataDirService>();
        builder.Services.AddSingleton<Db>(_ => new Db(_paths.DataDir));
        builder.Services.AddSingleton(_settings);
        builder.Services.AddSingleton<SecretProtector>();
        builder.Services.AddSingleton<MasterDataService>();
        builder.Services.AddSingleton<AuditServiceQueries>();
        builder.Services.AddSingleton<SessionService>();
        builder.Services.AddSingleton<DeviceService>();
        builder.Services.AddSingleton<PhotoStore>(sp => new PhotoStore(_paths, _settings.MaxPhotoMb));
        builder.Services.AddSingleton<RecordsService>();
        builder.Services.AddSingleton<PhoneExportImportService>();
        builder.Services.AddSingleton<TextLedgerWorkflowService>();
        builder.Services.AddSingleton<ReportService>();
        builder.Services.AddSingleton<AiService>();
        builder.Services.AddSingleton<UpdateService>();
        builder.Services.AddHttpClient("ai");

        builder.WebHost.ConfigureKestrel(k =>
        {
            k.ListenAnyIP(lanPort, lo =>
            {
                lo.UseHttps(cert);
            });
            k.Listen(System.Net.IPAddress.Loopback, localPort, lo =>
            {
                // 本机回环工作台：HTTP，无需证书
            });
        });

        var app = builder.Build();
        // 管理接口仅允许本机回环访问：17860 端口对局域网只提供 /api/v1 手机端接口
        app.Use(async (ctx, next) =>
        {
            if (ctx.Request.Path.StartsWithSegments("/api/admin", StringComparison.OrdinalIgnoreCase)
                && !NetworkUtil.IsLoopback(ctx.Connection.RemoteIpAddress))
            {
                ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                ctx.Response.ContentType = "application/json; charset=utf-8";
                await ctx.Response.WriteAsJsonAsync(new
                {
                    error = new { code = ErrorCodes.Forbidden, message = "管理接口仅允许在本机（127.0.0.1）访问。" }
                });
                return;
            }
            await next();
        });
        app.UseMiddleware<EmbeddedSpaMiddleware>();
        app.Use(async (ctx, next) =>
        {
            try
            {
                await next();
            }
            catch (ApiException ex)
            {
                ctx.Response.StatusCode = ex.StatusCode;
                ctx.Response.ContentType = "application/json; charset=utf-8";
                await ctx.Response.WriteAsJsonAsync(new
                {
                    error = new { code = ex.Code, message = ex.Message, details = ex.Details }
                });
            }
            catch (BadHttpRequestException ex)
            {
                ctx.Response.StatusCode = 400;
                await ctx.Response.WriteAsJsonAsync(new { error = new { code = ErrorCodes.ValidationError, message = "请求格式不正确：" + ex.Message } });
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Unhandled error");
                if (!ctx.Response.HasStarted)
                {
                    ctx.Response.StatusCode = 500;
                    await ctx.Response.WriteAsJsonAsync(new { error = new { code = ErrorCodes.InternalError, message = "服务端内部错误，请查看日志。" } });
                }
            }
        });

        ApiEndpoints.Map(app);

        try
        {
            await app.StartAsync();
        }
        catch (IOException ex)
        {
            throw new InvalidOperationException($"端口 {lanPort} 或 {localPort} 被占用，无法启动。请修改配置端口后重试。{ex.Message}", ex);
        }
        ActualLanPort = lanPort;
        ActualLocalPort = localPort;
        App = app;
        _log.LogInformation("Server started: LAN https://0.0.0.0:{Lan}, Local http://127.0.0.1:{Local}", lanPort, localPort);
    }

    public async Task StopAsync()
    {
        if (App != null) await App.StopAsync();
    }
}

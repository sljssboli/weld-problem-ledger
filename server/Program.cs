using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using ProblemLedger.Server.Domain;
using ProblemLedger.Server.Infrastructure;
using ProblemLedger.Server.Services;

namespace ProblemLedger.Server;

public class Program
{
    public static async Task<int> Main(string[] args)
    {
        var dataDir = ResolveDataDir(args);
        Console.OutputEncoding = System.Text.Encoding.UTF8;

        AppPaths paths;
        try
        {
            paths = new AppPaths(dataDir);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"无法初始化数据目录 {dataDir}：{ex.Message}");
            return 2;
        }

        // 单实例互斥
        var mutexName = "Global\\ProblemLedger_" + Db.Sha256Hex(Path.GetFullPath(dataDir))[..16];
        using var mutex = new Mutex(true, mutexName, out var isFirstInstance);
        if (!isFirstInstance)
        {
            Console.WriteLine("服务已在运行，正在打开本机工作台页面...");
            try { OpenBrowser("http://127.0.0.1:17861"); } catch { /* ignore */ }
            return 0;
        }

        var db = new Db(dataDir);
        try
        {
            db.Migrate();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"数据库初始化失败（{db.DbPath}）：{ex.Message}");
            return 3;
        }

        var settings = new SettingsService(db);
        settings.EnsureInitialized(dataDir);
        var certs = new CertificateStore(paths, settings.ServerId);

        using var loggerFactory = LoggerFactory.Create(b =>
        {
            b.AddSimpleConsole(o => { o.SingleLine = true; o.TimestampFormat = "HH:mm:ss "; });
            b.SetMinimumLevel(LogLevel.Information);
        });
        var log = loggerFactory.CreateLogger<WebServerHost>();

        var host = new WebServerHost(paths, settings, certs, log);
        try
        {
            await host.StartAsync(args);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"服务启动失败：{ex.Message}");
            return 4;
        }

        var localUrl = $"http://127.0.0.1:{host.ActualLocalPort}";
        Console.WriteLine("========================================================");
        Console.WriteLine(" 焊装现场问题台账服务端  v1.0.0");
        Console.WriteLine($" 服务名称: {settings.ServerName}");
        Console.WriteLine($" 局域网地址: https://{string.Join(" / ", NetworkUtil.GetLanIPv4Addresses().Select(i => i.ToString()))}:{host.ActualLanPort}");
        Console.WriteLine($" 本机工作台: {localUrl}");
        Console.WriteLine($" 数据目录: {paths.DataDir}");
        Console.WriteLine($" 证书指纹: {CertificateStore.Fingerprint(certs.GetOrCreate())[..16].ToUpperInvariant()}");
        Console.WriteLine("========================================================");

        if (!settings.AdminPasswordSet)
            Console.WriteLine("首次运行：请在本机工作台页面设置管理员密码。");
        else
            Console.WriteLine("按 Ctrl+C 退出服务（会等待正在处理的请求完成）。");

        if (!args.Contains("--no-open"))
        {
            try { OpenBrowser(localUrl); } catch { /* ignore */ }
        }

        var cleanupCts = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            while (!cleanupCts.Token.IsCancellationRequested)
            {
                try
                {
                    using var conn = db.Open();
                    var cutoff = TimeUtil.ToUtcIso(DateTimeOffset.UtcNow.AddDays(-30));
                    Dapper.SqlMapper.Execute(conn, "DELETE FROM sync_request_log WHERE created_at < @cutoff", new { cutoff });
                    new DeviceService(db).CleanupExpired();
                }
                catch { /* ignore */ }
                try { await Task.Delay(TimeSpan.FromHours(24), cleanupCts.Token); } catch { break; }
            }
        });

        var exit = new TaskCompletionSource<int>();
        Console.CancelKeyPress += async (_, e) =>
        {
            e.Cancel = true;
            Console.WriteLine("正在停止服务...");
            cleanupCts.Cancel();
            await host.StopAsync();
            exit.TrySetResult(0);
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { cleanupCts.Cancel(); host.StopAsync().GetAwaiter().GetResult(); } catch { /* ignore */ }
        };

        await exit.Task;
        return 0;
    }

    private static string ResolveDataDir(string[] args)
    {
        string? argValue = null;
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "--data-dir", StringComparison.OrdinalIgnoreCase))
            {
                argValue = args[i + 1];
                break;
            }
        }
        if (!string.IsNullOrWhiteSpace(argValue)) return argValue;

        var envDir = Environment.GetEnvironmentVariable("PROBLEMLEDGER_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(envDir)) return envDir;

        var exeDir = AppContext.BaseDirectory;
        var defaultDir = Path.Combine(exeDir, "data");
        if (CanWrite(defaultDir)) return defaultDir;

        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProblemLedger", "data");
    }

    private static bool CanWrite(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            var probe = Path.Combine(dir, ".write-test-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void OpenBrowser(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch { /* ignore */ }
    }
}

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
        var dataDir = ResolveDataDir(args, out var dataDirSource);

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

        // WinExe 没有控制台窗口：把标准输出/错误重定向到数据目录 logs\server.log
        TryRedirectConsole(paths.DataDir);
        try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch { /* 无控制台时忽略 */ }

        // --reset-password [新密码]：本机离线重置管理员密码（需先退出托盘服务）
        var resetIndex = Array.FindIndex(args, a => string.Equals(a, "--reset-password", StringComparison.OrdinalIgnoreCase));

        // 单实例互斥
        var mutexName = "Global\\ProblemLedger_" + Db.Sha256Hex(Path.GetFullPath(dataDir))[..16];
        using var mutex = new Mutex(true, mutexName, out var isFirstInstance);
        if (!isFirstInstance)
        {
            if (resetIndex >= 0)
            {
                Console.WriteLine("服务正在运行，请先在系统托盘右键“退出服务（关闭进程）”，再执行 --reset-password。");
                return 5;
            }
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

        if (resetIndex >= 0)
        {
            var next = resetIndex + 1 < args.Length ? args[resetIndex + 1] : null;
            if (string.IsNullOrWhiteSpace(next) || next.StartsWith("--"))
            {
                settings.ClearAdminPassword();
                Console.WriteLine("已清除管理员密码。下次启动将进入首次启动向导，请在浏览器中重新设置管理员密码。");
                _logWriter?.Flush();
                return 0;
            }
            if (next.Length < 8)
            {
                Console.WriteLine("新密码至少 8 位。用法：ProblemLedger.exe --reset-password [新密码]");
                return 6;
            }
            settings.SetAdminPassword(next);
            Console.WriteLine("管理员密码已重置。请重新启动服务并用新密码登录。");
            _logWriter?.Flush();
            return 0;
        }
        var certs = new CertificateStore(paths, settings.ServerId);

        using var loggerFactory = LoggerFactory.Create(b =>
        {
            b.AddSimpleConsole(o => { o.SingleLine = true; o.TimestampFormat = "HH:mm:ss "; });
            b.SetMinimumLevel(LogLevel.Information);
        });
        var log = loggerFactory.CreateLogger<WebServerHost>();

        var host = new WebServerHost(paths, settings, certs, log, dataDirSource);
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
        Console.WriteLine($" 焊装现场问题台账服务端  v{AppInfo.Version}");
        Console.WriteLine($" 服务名称: {settings.ServerName}");
        Console.WriteLine($" 局域网地址: https://{string.Join(" / ", NetworkUtil.GetLanIPv4Addresses().Select(i => i.ToString()))}:{host.ActualLanPort}");
        Console.WriteLine($" 本机工作台: {localUrl}");
        Console.WriteLine($" 数据目录: {paths.DataDir}");
        Console.WriteLine($" 证书指纹: {CertificateStore.Fingerprint(certs.GetOrCreate())[..16].ToUpperInvariant()}");
        Console.WriteLine("========================================================");

        if (!settings.AdminPasswordSet)
            Console.WriteLine("首次运行：请在本机工作台页面设置管理员密码。");
        else
            Console.WriteLine("服务已在后台运行；可通过系统托盘图标打开工作台或退出服务。");

        var useTray = !args.Contains("--no-tray", StringComparer.OrdinalIgnoreCase);
        // 启动后收敛到托盘：仅首次运行（尚未设置管理员密码）自动打开浏览器完成初始化；
        // 已初始化后不再弹浏览器，双击托盘图标或右键菜单可打开工作台。可用 --open 强制打开、--no-open 禁止打开。
        var shouldOpenBrowser = !args.Contains("--no-open", StringComparer.OrdinalIgnoreCase)
            && (!settings.AdminPasswordSet || args.Contains("--open", StringComparer.OrdinalIgnoreCase));
        if (shouldOpenBrowser)
        {
            try { OpenBrowser(localUrl); } catch { /* ignore */ }
        }

        var cleanupCts = new CancellationTokenSource();
        // 更新检查：启动时检查一次，之后每 6 小时刷新（GitHub 不可达/离线时静默失败，不影响业务）
        _ = Task.Run(async () =>
        {
            var updates = host.Services?.GetService(typeof(UpdateService)) as UpdateService;
            if (updates == null) return;
            while (!cleanupCts.Token.IsCancellationRequested)
            {
                try { await updates.CheckAsync(force: false, CancellationToken.None); } catch { /* ignore */ }
                try { await Task.Delay(TimeSpan.FromHours(6), cleanupCts.Token); } catch { break; }
            }
        });
        // 防火墙：新主机/规则缺失时主动放行局域网端口（管理员直接执行 netsh；非管理员弹一次 UAC 授权，取消则跳过并在工作台提示）
        _ = Task.Run(() =>
        {
            try
            {
                var lanPort = host.ActualLanPort > 0 ? host.ActualLanPort : settings.LanPort;
                var status = FirewallService.Check(lanPort);
                if (status.Allows)
                {
                    Console.WriteLine($"[防火墙] {status.Detail}");
                    return;
                }
                Console.WriteLine($"[防火墙] 入站 TCP {lanPort} 未放行（{status.Detail}），尝试自动放行…");
                var fix = FirewallService.EnsureRule(lanPort, promptElevation: true);
                Console.WriteLine($"[防火墙] {fix.Message}");
            }
            catch (Exception ex)
            {
                Console.WriteLine("[防火墙] 自动放行检查失败：" + ex.Message);
            }
        });
        _ = Task.Run(async () =>
        {
            var lastCleanup = DateTime.MinValue;
            while (!cleanupCts.Token.IsCancellationRequested)
            {
                try
                {
                    if (DateTime.UtcNow - lastCleanup >= TimeSpan.FromHours(24))
                    {
                        using var conn = db.Open();
                        var cutoff = TimeUtil.ToUtcIso(DateTimeOffset.UtcNow.AddDays(-30));
                        Dapper.SqlMapper.Execute(conn, "DELETE FROM sync_request_log WHERE created_at < @cutoff", new { cutoff });
                        new DeviceService(db).CleanupExpired();
                        new SessionService(db, settings).CleanupExpired();
                        lastCleanup = DateTime.UtcNow;
                    }
                    // 每 5 分钟把 WAL 合并回主库文件 ledger.db，保证磁盘上的主库文件始终包含最新数据
                    db.Checkpoint();
                }
                catch { /* ignore */ }
                try { await Task.Delay(TimeSpan.FromMinutes(5), cleanupCts.Token); } catch { break; }
            }
        });

        var exit = new TaskCompletionSource<int>();
        try
        {
            Console.CancelKeyPress += async (_, e) =>
            {
                e.Cancel = true;
                Console.WriteLine("正在停止服务...");
                cleanupCts.Cancel();
                await host.StopAsync();
                db.Checkpoint();
                exit.TrySetResult(0);
            };
        }
        catch { /* 无控制台时忽略 */ }
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { cleanupCts.Cancel(); host.StopAsync().GetAwaiter().GetResult(); db.Checkpoint(); } catch { /* ignore */ }
        };

        TrayApp? tray = null;
        if (useTray)
        {
            async Task ShutdownAsync()
            {
                try
                {
                    Console.WriteLine("正在从托盘退出服务...");
                    cleanupCts.Cancel();
                    await host.StopAsync();
                    db.Checkpoint();
                }
                catch { /* ignore */ }
                exit.TrySetResult(0);
            }

            var tooltip = $"焊装台账 {localUrl.Replace("http://", "")}";
            tray = new TrayApp(tooltip, localUrl, paths.DataDir, OpenBrowser, ShutdownAsync);
            if (!tray.Start())
            {
                Console.WriteLine("系统托盘初始化失败，服务继续在后台运行（可用 --no-tray 以无托盘方式启动）。");
                tray.Dispose();
                tray = null;
            }
        }

        await exit.Task;
        tray?.Dispose();
        _logWriter?.Flush();
        return 0;
    }

    private static StreamWriter? _logWriter;

    private static void TryRedirectConsole(string dataDir)
    {
        try
        {
            var logDir = Path.Combine(dataDir, "logs");
            Directory.CreateDirectory(logDir);
            var logPath = Path.Combine(logDir, "server.log");
            try
            {
                var fi = new FileInfo(logPath);
                if (fi.Exists && fi.Length > 5 * 1024 * 1024)
                    File.Move(logPath, Path.Combine(logDir, "server.old.log"), overwrite: true);
            }
            catch { /* ignore */ }
            var fs = new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            _logWriter = new StreamWriter(fs, new System.Text.UTF8Encoding(false)) { AutoFlush = true };
            Console.SetOut(_logWriter);
            Console.SetError(_logWriter);
        }
        catch { /* ignore */ }
    }

    private static string ResolveDataDir(string[] args, out string source)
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
        if (!string.IsNullOrWhiteSpace(argValue)) { source = "arg"; return argValue; }

        var envDir = Environment.GetEnvironmentVariable("PROBLEMLEDGER_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(envDir)) { source = "env"; return envDir; }

        // 界面里“更改数据目录”保存的机器级配置（%LOCALAPPDATA%\ProblemLedger\data-dir.txt）
        var configured = DataDirConfig.Read();
        if (!string.IsNullOrWhiteSpace(configured)) { source = "config"; return configured; }

        source = "default";
        return DataDirConfig.ResolveDefaultDir();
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

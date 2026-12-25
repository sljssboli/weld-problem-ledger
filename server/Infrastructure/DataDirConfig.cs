using System.Text;

namespace ProblemLedger.Server.Infrastructure;

/// <summary>当前运行实例的数据目录及其来源：arg（--data-dir）/ env（PROBLEMLEDGER_DATA_DIR）/ config（界面保存）/ default。</summary>
public record DataDirInfo(string DataDir, string Source);

/// <summary>
/// 数据目录的机器级配置（默认 %LOCALAPPDATA%\ProblemLedger\data-dir.txt）：在 PC 工作台“数据目录”里修改后写入，
/// 下次启动时生效。优先级：--data-dir 参数 &gt; PROBLEMLEDGER_DATA_DIR 环境变量 &gt; 本配置文件 &gt; 默认（exe 同目录 data\）。
/// </summary>
public static class DataDirConfig
{
    public static string DefaultConfigDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProblemLedger");

    public static string ConfigFile(string? configDir = null) => Path.Combine(configDir ?? DefaultConfigDir, "data-dir.txt");

    public static string? Read(string? configDir = null)
    {
        try
        {
            var file = ConfigFile(configDir);
            if (!File.Exists(file)) return null;
            var text = File.ReadAllText(file, Encoding.UTF8).Trim();
            return text.Length == 0 ? null : text;
        }
        catch
        {
            return null;
        }
    }

    public static void Write(string dataDir, string? configDir = null)
    {
        var dir = configDir ?? DefaultConfigDir;
        Directory.CreateDirectory(dir);
        File.WriteAllText(ConfigFile(dir), Path.GetFullPath(dataDir), new UTF8Encoding(false));
    }

    public static void Clear(string? configDir = null)
    {
        try
        {
            var file = ConfigFile(configDir);
            if (File.Exists(file)) File.Delete(file);
        }
        catch
        {
            // ignore
        }
    }

    /// <summary>未指定任何配置时使用的默认数据目录：exe 同目录下的 data（可写时），否则 %LOCALAPPDATA%\ProblemLedger\data。</summary>
    public static string ResolveDefaultDir()
    {
        var defaultDir = Path.Combine(AppContext.BaseDirectory, "data");
        if (CanWrite(defaultDir)) return defaultDir;
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProblemLedger", "data");
    }

    public static bool CanWrite(string dir)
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
}

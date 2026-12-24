using System.Reflection;

namespace ProblemLedger.Server.Domain;

/// <summary>服务端版本号（取自 csproj 的 Version/InformationalVersion，避免多处硬编码）。</summary>
public static class AppInfo
{
    public static string Version { get; } = Resolve();

    private static string Resolve()
    {
        var asm = typeof(AppInfo).Assembly;
        var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
            return info.Split('+')[0];
        var ver = asm.GetName().Version;
        return ver == null ? "1.0.0" : $"{ver.Major}.{ver.Minor}.{ver.Build}";
    }
}

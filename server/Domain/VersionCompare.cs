using System.Text.RegularExpressions;

namespace ProblemLedger.Server.Domain;

/// <summary>版本号比较（X.Y.Z[-prerelease]，忽略前导 v 与 +build）。</summary>
public static class VersionCompare
{
    private static readonly Regex Pattern = new(@"^[vV]?(\d+)\.(\d+)\.(\d+)(?:-([0-9A-Za-z.\-]+))?(?:\+[0-9A-Za-z.\-]+)?$", RegexOptions.Compiled);

    public static bool TryParse(string? text, out int major, out int minor, out int patch, out bool isPrerelease)
    {
        major = minor = patch = 0;
        isPrerelease = false;
        var m = Pattern.Match((text ?? "").Trim());
        if (!m.Success) return false;
        if (!int.TryParse(m.Groups[1].Value, out major) || !int.TryParse(m.Groups[2].Value, out minor) || !int.TryParse(m.Groups[3].Value, out patch))
            return false;
        isPrerelease = m.Groups[4].Success;
        return true;
    }

    /// <summary>latest 是否为正式版且比 current 更新；无法解析或为预发布版本时返回 false。</summary>
    public static bool IsNewerRelease(string? latest, string? current)
    {
        if (!TryParse(latest, out var lm, out var ln, out var lp, out var latestPre) || latestPre) return false;
        if (!TryParse(current, out var cm, out var cn, out var cp, out var currentPre)) return false;
        if (lm != cm) return lm > cm;
        if (ln != cn) return ln > cn;
        if (lp != cp) return lp > cp;
        // 版本号相同：current 是预发布版、latest 是正式版时视为有更新
        return currentPre;
    }
}

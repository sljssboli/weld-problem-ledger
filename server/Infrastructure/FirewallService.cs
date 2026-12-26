using System.ComponentModel;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Security.Principal;
using System.Text;

namespace ProblemLedger.Server.Infrastructure;

public sealed class FirewallStatus
{
    public int Port { get; set; }
    public bool Listening { get; set; }
    public bool FirewallEnabled { get; set; }
    public bool Allows { get; set; }
    public string CurrentProfiles { get; set; } = "";
    public List<string> MatchedRules { get; set; } = new();
    public bool IsAdmin { get; set; }
    public string Detail { get; set; } = "";
}

public sealed class FirewallFixResult
{
    public bool Ok { get; set; }
    public bool Changed { get; set; }
    public bool Cancelled { get; set; }
    public string Message { get; set; } = "";
    public FirewallStatus Status { get; set; } = new();
}

/// <summary>
/// Windows 防火墙入站端口状态检测与自动放行：用 COM HNetCfg.FwPolicy2 读取当前网络配置下的入站允许规则，
/// 用 netsh advfirewall 添加放行规则；非管理员进程通过 UAC 提权执行一次 netsh（在服务端本机桌面弹出授权）。
/// </summary>
public static class FirewallService
{
    public const int ProfileDomain = 1;
    public const int ProfilePrivate = 2;
    public const int ProfilePublic = 4;

    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(20);
    private static readonly object CacheLock = new();
    private static (int Port, DateTimeOffset At, FirewallStatus Status)? _cache;

    public static string RuleName(int port) => $"ProblemLedger LAN {port}";

    public static bool IsAdmin()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    /// <summary>端口是否已在监听（读取系统 TCP 监听表，不发起连接，避免 HTTPS 监听端产生握手错误日志）。</summary>
    public static bool IsListening(int port)
    {
        try
        {
            return IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(ep => ep.Port == port);
        }
        catch { return false; }
    }

    /// <summary>防火墙规则的 LocalPorts 规格匹配：单端口 "17860"、列表 "17860,17861"、范围 "17800-17899"、任意 "*"/"Any"/空。</summary>
    public static bool PortSpecMatches(string? spec, int port)
    {
        if (string.IsNullOrWhiteSpace(spec)) return true;
        var s = spec.Trim();
        if (s == "*" || s.Equals("any", StringComparison.OrdinalIgnoreCase)) return true;
        foreach (var raw in s.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var part = raw.Trim();
            if (part.Length == 0) continue;
            var dash = part.IndexOf('-');
            if (dash < 0)
            {
                if (int.TryParse(part, out var single) && single == port) return true;
            }
            else if (int.TryParse(part[..dash], out var lo) && int.TryParse(part[(dash + 1)..], out var hi) && port >= lo && port <= hi)
            {
                return true;
            }
        }
        return false;
    }

    public static bool ProfilesOverlap(int ruleProfiles, int currentProfiles) => (ruleProfiles & currentProfiles) != 0;

    public static string ProfilesLabel(int mask)
    {
        var parts = new List<string>();
        if ((mask & ProfileDomain) != 0) parts.Add("域");
        if ((mask & ProfilePrivate) != 0) parts.Add("专用");
        if ((mask & ProfilePublic) != 0) parts.Add("公用");
        return parts.Count == 0 ? "未知" : string.Join("/", parts);
    }

    /// <summary>规则限定程序时，仅当限定的是当前 exe（或未限定 "*"）才算放行本服务。</summary>
    public static bool AppNameMatches(string? ruleApp, string? selfPath)
    {
        if (string.IsNullOrWhiteSpace(ruleApp) || ruleApp.Trim() == "*") return true;
        if (string.IsNullOrWhiteSpace(selfPath)) return false;
        return string.Equals(ruleApp.Trim().Trim('"'), selfPath.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>规则的远程地址限定：任意地址或本地子网（手机与服务器同网段）才视为放行。</summary>
    public static bool RemoteAllowsLan(string? remoteAddresses)
    {
        if (string.IsNullOrWhiteSpace(remoteAddresses)) return true;
        foreach (var raw in remoteAddresses.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var t = raw.Trim();
            if (t == "*" || t.Equals("any", StringComparison.OrdinalIgnoreCase) || t.Equals("localsubnet", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>检测入站端口：是否监听 + 当前网络配置下 Windows 防火墙是否放行（防火墙状态结果缓存 20 秒）。</summary>
    public static FirewallStatus Check(int port, bool useCache = true)
    {
        if (useCache)
        {
            lock (CacheLock)
            {
                if (_cache is { } c && c.Port == port && DateTimeOffset.UtcNow - c.At < CacheTtl)
                {
                    var cached = Clone(c.Status);
                    cached.Listening = IsListening(port);
                    cached.IsAdmin = IsAdmin();
                    return cached;
                }
            }
        }
        var status = ReadStatus(port, IsListening(port));
        lock (CacheLock) { _cache = (port, DateTimeOffset.UtcNow, Clone(status)); }
        return status;
    }

    /// <summary>
    /// 放行入站 TCP 端口：规则名 “ProblemLedger LAN {port}”，入站允许、TCP、本地端口 = port、所有网络配置（域/专用/公用）。
    /// 当前进程是管理员时直接执行 netsh；否则经 UAC（runas）提权执行一次，用户取消则返回 Cancelled。
    /// </summary>
    public static FirewallFixResult EnsureRule(int port, bool promptElevation = true, int timeoutMs = 120000)
    {
        var before = Check(port, useCache: false);
        var result = new FirewallFixResult { Status = before };
        if (before.Allows)
        {
            result.Ok = true;
            result.Message = "防火墙已放行该端口，无需修改。";
            return result;
        }

        var name = RuleName(port);
        var args = $"advfirewall firewall add rule name=\"{name}\" dir=in action=allow protocol=TCP localport={port} profile=any enable=yes";
        var netsh = Path.Combine(Environment.SystemDirectory, "netsh.exe");

        bool ok;
        string? error;
        if (IsAdmin())
        {
            (ok, error) = RunDirect(netsh, args, timeoutMs);
        }
        else if (promptElevation)
        {
            bool cancelled;
            (ok, error, cancelled) = RunElevated(netsh, args, timeoutMs);
            result.Cancelled = cancelled;
        }
        else
        {
            ok = false;
            error = "当前进程不是管理员，无法自动添加防火墙规则。";
        }

        if (!ok)
        {
            result.Status = Check(port, useCache: false);
            result.Message = result.Cancelled
                ? "已取消管理员授权（UAC），防火墙规则未添加；可稍后在“检测端口 / 防火墙”中重试。"
                : $"添加防火墙规则失败：{error ?? "未知错误"}";
            return result;
        }

        result.Changed = true;
        var after = Check(port, useCache: false);
        result.Status = after;
        result.Ok = after.Allows;
        result.Message = result.Ok
            ? $"已在 Windows 防火墙放行入站 TCP {port}（规则“{name}”，适用于域/专用/公用网络）。"
            : "已执行放行命令，但复查仍未检测到有效入站规则（可能被组策略或第三方防火墙接管），请检查系统防火墙策略。";
        return result;
    }

    private static FirewallStatus ReadStatus(int port, bool listening)
    {
        var status = new FirewallStatus { Port = port, Listening = listening, IsAdmin = IsAdmin() };
        try
        {
            RunSta(() => PopulateFromCom(status));
        }
        catch (Exception ex)
        {
            status.Allows = false;
            status.Detail = "读取 Windows 防火墙状态失败：" + ex.Message;
        }
        return status;
    }

    private static void PopulateFromCom(FirewallStatus status)
    {
        var port = status.Port;
        var type = Type.GetTypeFromProgID("HNetCfg.FwPolicy2")
            ?? throw new InvalidOperationException("系统未提供 Windows 防火墙 COM 接口（HNetCfg.FwPolicy2）。");
        dynamic policy = Activator.CreateInstance(type)!;
        int current = Convert.ToInt32(policy.CurrentProfileTypes);
        status.CurrentProfiles = ProfilesLabel(current);

        var enabled = false;
        var defaultAllow = false;
        foreach (var profile in new[] { ProfileDomain, ProfilePrivate, ProfilePublic })
        {
            if ((current & profile) == 0) continue;
            if (Convert.ToBoolean(policy.FirewallEnabled[profile])) enabled = true;
            try { if (Convert.ToInt32(policy.DefaultInboundAction[profile]) == 1) defaultAllow = true; } catch { /* 忽略 */ }
        }
        status.FirewallEnabled = enabled;
        if (!enabled)
        {
            status.Allows = true;
            status.Detail = $"Windows 防火墙未开启（当前网络：{status.CurrentProfiles}），无需放行规则。";
            return;
        }
        if (defaultAllow)
        {
            status.Allows = true;
            status.Detail = $"Windows 防火墙默认入站为允许（当前网络：{status.CurrentProfiles}）。";
            return;
        }

        var selfPath = Environment.ProcessPath;
        dynamic rules = policy.Rules;
        var matched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // HNetCfg 规则集合是 COM 集合：只能通过 IEnumVARIANT（IEnumerable）逐条遍历；Item(i) 晚绑定会失败
        foreach (var item in (System.Collections.IEnumerable)rules)
        {
            try
            {
                dynamic rule = item;
                if (!Convert.ToBoolean(rule.Enabled)) continue;
                if (Convert.ToInt32(rule.Direction) != 1) continue;  // NET_FW_RULE_DIR_IN
                if (Convert.ToInt32(rule.Action) != 1) continue;     // NET_FW_ACTION_ALLOW
                var proto = Convert.ToInt32(rule.Protocol);
                if (proto != 6 && proto != 256) continue;            // TCP 或 ANY
                if (!ProfilesOverlap(Convert.ToInt32(rule.Profiles), current)) continue;
                // 应用容器（UWP/商店应用）规则只对指定包生效；限定用户的规则只对指定用户生效——都不算放行本服务
                try { if (!string.IsNullOrWhiteSpace(Convert.ToString(rule.LocalAppPackageId))) continue; } catch { /* 忽略 */ }
                try { if (!string.IsNullOrWhiteSpace(Convert.ToString(rule.LocalUserAuthorizedList))) continue; } catch { /* 忽略 */ }
                string localPorts;
                try { localPorts = Convert.ToString(rule.LocalPorts) ?? ""; } catch { localPorts = ""; }
                if (proto == 6 && !PortSpecMatches(localPorts, port)) continue;
                string appName;
                try { appName = Convert.ToString(rule.ApplicationName) ?? ""; } catch { appName = ""; }
                if (!AppNameMatches(appName, selfPath)) continue;
                string remote;
                try { remote = Convert.ToString(rule.RemoteAddresses) ?? ""; } catch { remote = ""; }
                if (!RemoteAllowsLan(remote)) continue;
                matched.Add(Convert.ToString(rule.Name) ?? "");
            }
            catch { /* 个别规则的属性读取失败时忽略该条 */ }
        }
        var ownRule = RuleName(port);
        status.MatchedRules = matched.Where(n => n.Length > 0)
            .OrderBy(n => n.Equals(ownRule, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();
        status.Allows = status.MatchedRules.Count > 0;
        var ruleText = string.Join("、", status.MatchedRules.Take(5)) + (status.MatchedRules.Count > 5 ? $" 等 {status.MatchedRules.Count} 条" : "");
        status.Detail = status.Allows
            ? $"Windows 防火墙已放行入站 TCP {port}（当前网络：{status.CurrentProfiles}；规则：{ruleText}）。"
            : $"Windows 防火墙已开启但未放行入站 TCP {port}（当前网络：{status.CurrentProfiles}），手机将无法连接。";
    }

    private static void RunSta(Action action)
    {
        Exception? error = null;
        var t = new Thread(() =>
        {
            try { action(); } catch (Exception ex) { error = ex; }
        });
        t.IsBackground = true;
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (error != null) throw new InvalidOperationException(error.Message, error);
    }

    private static (bool Ok, string? Error) RunDirect(string exe, string args, int timeoutMs)
    {
        try
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            using var p = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 netsh。");
            var stdout = p.StandardOutput.ReadToEnd();
            var stderr = p.StandardError.ReadToEnd();
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(); } catch { /* 忽略 */ }
                return (false, "执行 netsh 超时。");
            }
            var text = (stdout + " " + stderr).Trim();
            return p.ExitCode == 0 ? (true, null) : (false, text.Length > 0 ? text : $"netsh 退出码 {p.ExitCode}");
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    private static (bool Ok, string? Error, bool Cancelled) RunElevated(string exe, string args, int timeoutMs)
    {
        try
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using var p = Process.Start(psi);
            if (p == null) return (false, "无法启动管理员授权进程。", false);
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(); } catch { /* 忽略 */ }
                return (false, "等待管理员授权操作超时。", false);
            }
            return p.ExitCode == 0 ? (true, null, false) : (false, $"管理员授权进程退出码 {p.ExitCode}", false);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return (false, null, true);
        }
        catch (Exception ex) { return (false, ex.Message, false); }
    }

    private static FirewallStatus Clone(FirewallStatus s) => new()
    {
        Port = s.Port,
        Listening = s.Listening,
        FirewallEnabled = s.FirewallEnabled,
        Allows = s.Allows,
        CurrentProfiles = s.CurrentProfiles,
        MatchedRules = new List<string>(s.MatchedRules),
        IsAdmin = s.IsAdmin,
        Detail = s.Detail
    };
}

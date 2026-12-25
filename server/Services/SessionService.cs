using System.Security.Cryptography;
using Dapper;
using ProblemLedger.Server.Domain;
using ProblemLedger.Server.Infrastructure;
using HttpContext = Microsoft.AspNetCore.Http.HttpContext;

namespace ProblemLedger.Server.Services;

public class SessionService
{
    private readonly Db _db;
    private readonly SettingsService _settings;
    public const string CookieName = "pl_session";
    public const int MaxLoginAttempts = 10;
    private static readonly object LoginLock = new();
    private static readonly Dictionary<string, (int Count, DateTimeOffset FirstAt)> FailedAttempts = new();

    public SessionService(Db db, SettingsService settings)
    {
        _db = db;
        _settings = settings;
    }

    public void AttachCookie(HttpContext ctx, string sessionId)
    {
        ctx.Response.Cookies.Append(CookieName, sessionId, new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Strict,
            Secure = ctx.Request.IsHttps,
            Path = "/",
            MaxAge = TimeSpan.FromHours(12)
        });
    }

    public string CreateSession()
    {
        var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        var csrf = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        var now = DateTimeOffset.UtcNow;
        using var conn = _db.Open();
        conn.Execute("INSERT INTO sessions(id,csrf_token,created_at,expires_at,last_seen_at) VALUES(@id,@csrf,@now,@exp,@now)",
            new { id, csrf, now = TimeUtil.ToUtcIso(now), exp = TimeUtil.ToUtcIso(now.AddHours(12)) });
        return id;
    }

    public string? GetCsrf(string sessionId)
    {
        using var conn = _db.Open();
        var now = TimeUtil.NowUtcIso();
        var csrf = conn.ExecuteScalar<string?>("SELECT csrf_token FROM sessions WHERE id=@id AND expires_at > @now", new { id = sessionId, now });
        if (csrf != null)
            conn.Execute("UPDATE sessions SET last_seen_at=@now WHERE id=@id", new { now, id = sessionId });
        return csrf;
    }

    public void DeleteSession(string sessionId)
    {
        using var conn = _db.Open();
        conn.Execute("DELETE FROM sessions WHERE id=@id", new { id = sessionId });
    }

    public void InvalidateAllSessions()
    {
        using var conn = _db.Open();
        conn.Execute("DELETE FROM sessions");
    }

    public void CleanupExpired()
    {
        using var conn = _db.Open();
        conn.Execute("DELETE FROM sessions WHERE expires_at <= @now", new { now = TimeUtil.NowUtcIso() });
    }

    public bool TryLogin(string password, out string? sessionId, out string? error)
    {
        sessionId = null;
        error = null;
        lock (LoginLock)
        {
            var now = DateTimeOffset.UtcNow;
            foreach (var key in FailedAttempts.Keys.ToList())
            {
                if (now - FailedAttempts[key].FirstAt > TimeSpan.FromMinutes(10)) FailedAttempts.Remove(key);
            }
            var entry = FailedAttempts.TryGetValue("admin", out var e) ? e : (Count: 0, FirstAt: now);
            if (entry.Count >= MaxLoginAttempts)
            {
                error = "登录失败次数过多，请 10 分钟后再试。";
                return false;
            }
            if (_settings.VerifyAdminPassword(password))
            {
                FailedAttempts.Remove("admin");
                sessionId = CreateSession();
                return true;
            }
            entry.Count++;
            FailedAttempts["admin"] = entry;
            error = "密码不正确。";
            return false;
        }
    }
}

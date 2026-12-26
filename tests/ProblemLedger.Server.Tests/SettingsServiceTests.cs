using Dapper;
using Microsoft.Data.Sqlite;
using ProblemLedger.Server.Infrastructure;
using ProblemLedger.Server.Services;

namespace ProblemLedger.Server.Tests;

public class SettingsServiceTests : IDisposable
{
    private readonly string _dir;
    private readonly Db _db;
    private readonly SettingsService _settings;

    public SettingsServiceTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "problemledger-tests-" + Guid.NewGuid().ToString("N"));
        _db = new Db(_dir);
        _db.Migrate();
        _settings = new SettingsService(_db);
        _settings.EnsureInitialized(_dir);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch { /* ignore */ }
    }

    [Fact]
    public void EnsureInitialized_SeedsDefaultsAndPorts()
    {
        Assert.False(string.IsNullOrWhiteSpace(_settings.ServerId));
        Assert.Equal(17860, _settings.LanPort);
        Assert.Equal(17861, _settings.LocalPort);
        Assert.Equal(20, _settings.MaxPhotoMb);

        using var conn = _db.Open();
        Assert.Equal(4, conn.ExecuteScalar<int>("SELECT COUNT(*) FROM lines"));
        Assert.Equal("下部线", conn.ExecuteScalar<string>("SELECT name FROM lines WHERE id='line-underbody'"));
        Assert.Equal(2, conn.ExecuteScalar<int>("SELECT COUNT(*) FROM shifts"));
        Assert.Equal(7, conn.ExecuteScalar<int>("SELECT COUNT(*) FROM ownership_options"));
        Assert.Equal(
            new[] { "MECHANICAL", "ELECTRICAL", "ROBOT", "PART", "HUMAN", "REST", "OTHER" },
            conn.Query<string>("SELECT code FROM ownership_options ORDER BY sort_order").ToArray());
        Assert.Equal(
            new[] { "机械故障", "电气故障", "机器人故障", "板件原因", "人为故障", "吃饭+休息", "其他" },
            conn.Query<string>("SELECT name FROM ownership_options ORDER BY sort_order").ToArray());
        Assert.Equal(1, conn.ExecuteScalar<int>("SELECT COUNT(*) FROM shift_rule_sets"));
    }

    [Fact]
    public void AdminPassword_SetVerifyAndClear()
    {
        Assert.False(_settings.AdminPasswordSet);

        _settings.SetAdminPassword("Admin@12345");
        Assert.True(_settings.AdminPasswordSet);
        Assert.True(_settings.VerifyAdminPassword("Admin@12345"));
        Assert.False(_settings.VerifyAdminPassword("admin@12345"));
        Assert.False(_settings.VerifyAdminPassword(""));

        var stored = new Db(_dir).GetSetting("admin_password_hash")!;
        Assert.StartsWith("pbkdf2-sha256$120000$", stored);
        Assert.DoesNotContain("Admin@12345", stored);

        _settings.ClearAdminPassword();
        Assert.False(_settings.AdminPasswordSet);
        Assert.False(_settings.VerifyAdminPassword("Admin@12345"));
    }

    [Fact]
    public void AdminPassword_SamePasswordGetsDifferentSalt()
    {
        _settings.SetAdminPassword("Admin@12345");
        var first = new Db(_dir).GetSetting("admin_password_hash");
        _settings.SetAdminPassword("Admin@12345");
        var second = new Db(_dir).GetSetting("admin_password_hash");
        Assert.NotEqual(first, second);
        Assert.True(_settings.VerifyAdminPassword("Admin@12345"));
    }
}

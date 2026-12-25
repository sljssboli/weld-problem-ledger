using System.Text.Json;
using Microsoft.Data.Sqlite;
using ProblemLedger.Server.Infrastructure;
using ProblemLedger.Server.Services;

namespace ProblemLedger.Server.Tests;

public class MasterDataServiceTests : IDisposable
{
    private readonly string _dir;
    private readonly Db _db;
    private readonly SettingsService _settings;
    private readonly MasterDataService _master;

    public MasterDataServiceTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "pl-masterdata-tests-" + Guid.NewGuid().ToString("N"));
        _db = new Db(_dir);
        _db.Migrate();
        _settings = new SettingsService(_db);
        _settings.EnsureInitialized(_dir);
        _master = new MasterDataService(_db);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch { /* 文件仍被占用时忽略 */ }
    }

    [Fact]
    public void SaveMasterData_ReturnsBumpedConfigVersion()
    {
        var before = _settings.ConfigVersion;
        var snapshot = _master.SaveMasterData(new MasterDataInput(), "admin");

        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(snapshot));
        Assert.Equal(before + 1, doc.RootElement.GetProperty("config_version").GetInt32());
        Assert.Equal(before + 1, _settings.ConfigVersion);
    }

    [Fact]
    public void SaveMasterData_PersistsLineRename()
    {
        var lines = _master.GetLines(includeInactive: true);
        var underbody = lines.First(l => l.Id == "line-underbody");
        underbody.Name = "下部线";
        _master.SaveMasterData(new MasterDataInput { Lines = lines }, "admin");

        Assert.Equal("下部线", _master.GetLines(includeInactive: true).First(l => l.Id == "line-underbody").Name);
    }
}

using Dapper;
using Microsoft.Data.Sqlite;
using ProblemLedger.Server.Domain;
using ProblemLedger.Server.Infrastructure;
using ProblemLedger.Server.Services;

namespace ProblemLedger.Server.Tests;

public class DataDirServiceTests : IDisposable
{
    private readonly string _root;
    private readonly string _currentDir;
    private readonly string _configDir;
    private readonly Db _db;
    private readonly AppPaths _paths;
    private readonly DataDirService _service;

    public DataDirServiceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "pl-datadir-tests-" + Guid.NewGuid().ToString("N"));
        _currentDir = Path.Combine(_root, "current");
        _configDir = Path.Combine(_root, "config");
        _db = new Db(_currentDir);
        _db.Migrate();
        new SettingsService(_db).EnsureInitialized(_currentDir);
        _paths = new AppPaths(_currentDir);
        _service = new DataDirService(_db, _paths, new DataDirInfo(_paths.DataDir, "default"), _configDir);

        // 放一张照片和一份“证书”用于验证迁移复制
        var photoFile = Path.Combine(_paths.PhotosDir, "ab", "abcdef.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(photoFile)!);
        File.WriteAllBytes(photoFile, new byte[] { 1, 2, 3, 4 });
        File.WriteAllBytes(Path.Combine(_paths.CertsDir, "server.pfx"), new byte[] { 9, 9, 9 });
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, recursive: true); } catch { /* 文件仍被占用时忽略 */ }
    }

    private string NewTarget(string name = "target") => Path.Combine(_root, name);

    [Fact]
    public void Change_WithMigrate_CopiesDbPhotosCertsAndWritesConfig()
    {
        using (var conn = _db.Open()) _db.SetSetting("migrate_probe", "已迁移", conn);
        var target = NewTarget();

        var result = _service.Change(new DataDirChangeInput { NewDir = target, Migrate = true }, "admin@test");

        Assert.NotNull(result);
        Assert.True(File.Exists(Path.Combine(target, "ledger.db")));
        Assert.True(File.Exists(Path.Combine(target, "photos", "ab", "abcdef.jpg")));
        Assert.True(File.Exists(Path.Combine(target, "certs", "server.pfx")));
        Assert.Equal(Path.GetFullPath(target), DataDirConfig.Read(_configDir));

        using var check = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(target, "ledger.db"), Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        check.Open();
        Assert.Equal("已迁移", check.ExecuteScalar<string>("SELECT value FROM settings WHERE key='migrate_probe'"));

        using var conn2 = _db.Open();
        Assert.Equal(1, conn2.ExecuteScalar<int>("SELECT COUNT(*) FROM audit_logs WHERE action='data_dir.change'"));
    }

    [Fact]
    public void Change_WithoutMigrate_DoesNotCopyData()
    {
        var target = NewTarget();
        _service.Change(new DataDirChangeInput { NewDir = target, Migrate = false }, "admin@test");

        Assert.False(File.Exists(Path.Combine(target, "ledger.db")));
        Assert.False(Directory.Exists(Path.Combine(target, "photos")));
        Assert.Equal(Path.GetFullPath(target), DataDirConfig.Read(_configDir));
    }

    [Fact]
    public void Change_RejectsSameNestedOrOccupiedTargets()
    {
        Assert.Equal(400, Assert.Throws<ApiException>(() => _service.Change(new DataDirChangeInput { NewDir = _currentDir }, "a")).StatusCode);
        Assert.Equal(400, Assert.Throws<ApiException>(() => _service.Change(new DataDirChangeInput { NewDir = Path.Combine(_currentDir, "sub") }, "a")).StatusCode);
        Assert.Equal(400, Assert.Throws<ApiException>(() => _service.Change(new DataDirChangeInput { NewDir = _root }, "a")).StatusCode);
        Assert.Equal(400, Assert.Throws<ApiException>(() => _service.Change(new DataDirChangeInput { NewDir = "relative\\dir" }, "a")).StatusCode);
        Assert.Equal(400, Assert.Throws<ApiException>(() => _service.Change(new DataDirChangeInput { NewDir = "  " }, "a")).StatusCode);

        var occupied = NewTarget("occupied");
        Directory.CreateDirectory(occupied);
        File.WriteAllText(Path.Combine(occupied, "ledger.db"), "x");
        var ex = Assert.Throws<ApiException>(() => _service.Change(new DataDirChangeInput { NewDir = occupied }, "a"));
        Assert.Equal(409, ex.StatusCode);
        Assert.Equal("DATA_DIR_NOT_EMPTY", ex.Code);
        Assert.Null(DataDirConfig.Read(_configDir));
    }

    [Theory]
    [InlineData("arg")]
    [InlineData("env")]
    public void Change_IsLockedWhenDataDirComesFromArgOrEnv(string source)
    {
        var svc = new DataDirService(_db, _paths, new DataDirInfo(_paths.DataDir, source), _configDir);
        var ex = Assert.Throws<ApiException>(() => svc.Change(new DataDirChangeInput { NewDir = NewTarget() }, "a"));
        Assert.Equal("DATA_DIR_LOCKED", ex.Code);
        Assert.Null(DataDirConfig.Read(_configDir));
    }

    [Fact]
    public void Reset_ClearsConfiguredDirAndAudits()
    {
        var target = NewTarget();
        _service.Change(new DataDirChangeInput { NewDir = target, Migrate = false }, "admin@test");
        Assert.NotNull(DataDirConfig.Read(_configDir));

        _service.Reset("admin@test");

        Assert.Null(DataDirConfig.Read(_configDir));
        using var conn = _db.Open();
        Assert.Equal(1, conn.ExecuteScalar<int>("SELECT COUNT(*) FROM audit_logs WHERE action='data_dir.reset'"));
    }

    [Fact]
    public void GetInfo_ReportsSourceChangeableAndConfiguredDir()
    {
        var target = NewTarget();
        _service.Change(new DataDirChangeInput { NewDir = target, Migrate = false }, "admin@test");

        using var info = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(_service.GetInfo()));
        Assert.Equal(_paths.DataDir, info.RootElement.GetProperty("data_dir").GetString());
        Assert.Equal("default", info.RootElement.GetProperty("source").GetString());
        Assert.True(info.RootElement.GetProperty("changeable").GetBoolean());
        Assert.Equal(Path.GetFullPath(target), info.RootElement.GetProperty("configured_dir").GetString());

        using var locked = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(
            new DataDirService(_db, _paths, new DataDirInfo(_paths.DataDir, "arg"), _configDir).GetInfo()));
        Assert.False(locked.RootElement.GetProperty("changeable").GetBoolean());
    }
}

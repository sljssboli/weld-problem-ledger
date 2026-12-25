using Dapper;
using Microsoft.Data.Sqlite;
using ProblemLedger.Server.Infrastructure;

namespace ProblemLedger.Server.Tests;

public class DbTests : IDisposable
{
    private readonly string _dir;
    private readonly Db _db;

    public DbTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "pl-dbtests-" + Guid.NewGuid().ToString("N"));
        _db = new Db(_dir);
        _db.Migrate();
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch { /* 文件仍被占用时忽略 */ }
    }

    [Fact]
    public void Open_EnablesFullSyncAndSmallAutocheckpoint()
    {
        using var conn = _db.Open();
        Assert.Equal("wal", conn.ExecuteScalar<string>("PRAGMA journal_mode")!.ToLowerInvariant());
        Assert.Equal(2, conn.ExecuteScalar<int>("PRAGMA synchronous")); // 2 = FULL：提交即落盘
        Assert.Equal(100, conn.ExecuteScalar<int>("PRAGMA wal_autocheckpoint"));
    }

    [Fact]
    public void Checkpoint_FlushesWalIntoMainDbFile()
    {
        using (var conn = _db.Open())
            _db.SetSetting("checkpoint_probe", "落盘验证", conn);

        _db.Checkpoint();

        // 只复制主库文件（不带 -wal/-shm）也能读到已提交数据
        var copy = Path.Combine(_dir, "standalone.db");
        File.Copy(_db.DbPath, copy, overwrite: true);
        using var standalone = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = copy,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString());
        standalone.Open();
        var value = standalone.ExecuteScalar<string>("SELECT value FROM settings WHERE key='checkpoint_probe'");
        Assert.Equal("落盘验证", value);
    }
}

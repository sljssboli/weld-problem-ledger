using System.Text.Json;
using Microsoft.Data.Sqlite;
using ProblemLedger.Server.Infrastructure;
using ProblemLedger.Server.Services;

namespace ProblemLedger.Server.Tests;

public class AuditServiceTests : IDisposable
{
    private readonly string _dataDir;
    private readonly Db _db;
    private readonly AuditServiceQueries _audit;

    public AuditServiceTests()
    {
        _dataDir = Path.Combine(Path.GetTempPath(), "pl-audit-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dataDir);
        _db = new Db(_dataDir);
        _db.Migrate();
        _audit = new AuditServiceQueries(_db);

        using var conn = _db.Open();
        AuditService.Write(conn, null, "admin", "admin@pc", "record.create", "record", "rec-1", null, null, "新建");
        AuditService.Write(conn, null, "admin", "admin@pc", "record.update", "record", "rec-2", null, null, "修改");
        AuditService.Write(conn, null, "admin", "admin@pc", "import.phone_export", "import", null, null, "{}", "导入手机导出台账");
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dataDir, recursive: true); } catch { /* 文件仍被占用时忽略 */ }
    }

    private (int Total, List<string> Actions) Query(AuditQuery q)
    {
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(_audit.Query(q)));
        var total = doc.RootElement.GetProperty("total").GetInt32();
        var actions = doc.RootElement.GetProperty("items").EnumerateArray()
            .Select(x => x.GetProperty("action").GetString() ?? "").ToList();
        return (total, actions);
    }

    [Fact]
    public void Query_WithoutFilters_ReturnsAllOrderedByIdDesc()
    {
        var (total, actions) = Query(new AuditQuery(null, null, null, null, null, 1, 50));

        Assert.Equal(3, total);
        Assert.Equal(new[] { "import.phone_export", "record.update", "record.create" }, actions);
    }

    [Fact]
    public void Query_FiltersByEntityTypeActionEntityIdAndTimeRange()
    {
        var (total, actions) = Query(new AuditQuery("import", null, null, null, null, 1, 50));
        Assert.Equal(1, total);
        Assert.Equal(new[] { "import.phone_export" }, actions);

        (total, actions) = Query(new AuditQuery("record", null, "record.update", null, null, 1, 50));
        Assert.Equal(1, total);
        Assert.Equal(new[] { "record.update" }, actions);

        (total, actions) = Query(new AuditQuery(null, "rec-1", null, null, null, 1, 50));
        Assert.Equal(1, total);
        Assert.Equal(new[] { "record.create" }, actions);

        // 时间范围过滤：过去的时间段无记录，未来起点能查到全部
        (total, _) = Query(new AuditQuery(null, null, null, "2000-01-01T00:00:00Z", "2000-01-02T00:00:00Z", 1, 50));
        Assert.Equal(0, total);
        (total, _) = Query(new AuditQuery(null, null, null, "2000-01-01T00:00:00Z", null, 1, 50));
        Assert.Equal(3, total);
    }
}

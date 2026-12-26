using System.Text.Json;
using Microsoft.Data.Sqlite;
using ProblemLedger.Server.Domain;
using ProblemLedger.Server.Infrastructure;
using ProblemLedger.Server.Services;

namespace ProblemLedger.Server.Tests;

public class RecordsServiceTests : IDisposable
{
    private readonly string _dataDir;
    private readonly Db _db;
    private readonly PhotoStore _photos;
    private readonly RecordsService _records;

    public RecordsServiceTests()
    {
        _dataDir = Path.Combine(Path.GetTempPath(), "pl-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dataDir);
        var paths = new AppPaths(_dataDir);
        _db = new Db(_dataDir);
        _db.Migrate();
        var settings = new SettingsService(_db);
        settings.EnsureInitialized(_dataDir);
        _photos = new PhotoStore(paths);
        _records = new RecordsService(_db, _photos, settings);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dataDir, recursive: true); } catch { /* 文件仍被占用时忽略 */ }
    }

    private static RecordInput NewInput(string id) => new()
    {
        Id = id,
        ExpectedVersion = 0,
        LineId = "line-main",
        StationId = "主线-03",
        OwnershipId = "own-mechanical",
        Problem = "夹具定位销异常",
        Analysis = "初析：定位销磨损",
        Resolution = "已更换定位销",
        OccurredStart = "2026-12-24T10:00:00+08:00",
        Status = "open"
    };

    private static DeviceRow NewDevice() => new()
    {
        Id = Guid.NewGuid().ToString(),
        Name = "测试手机",
        Platform = "android",
        TokenHash = "token-hash"
    };

    private int Scalar(string sql, params (string Name, object Value)[] args)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        foreach (var a in args) cmd.Parameters.AddWithValue(a.Name, a.Value);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private void Exec(string sql, params (string Name, object Value)[] args)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        foreach (var a in args) cmd.Parameters.AddWithValue(a.Name, a.Value);
        cmd.ExecuteNonQuery();
    }

    [Fact]
    public void Create_SnapshotsLineNameAndOwnership()
    {
        var id = Guid.NewGuid().ToString();
        var row = _records.SaveFromAdmin(NewInput(id), "admin");
        Assert.Equal("line-main", row.LineId);
        Assert.Equal("主线", row.LineNameSnapshot);
        Assert.Equal("own-mechanical", row.OwnershipId);
        Assert.Equal(1, row.Version);
    }

    [Fact]
    public void Query_ReturnsCurrentMasterLineAndStationName_WhileKeepingSnapshot()
    {
        var id = Guid.NewGuid().ToString();
        var input = NewInput(id);
        input.StationId = "station-main-03"; // 历史记录仍可能是工位主数据 ID
        _records.SaveFromAdmin(input, "admin");

        var master = new MasterDataService(_db);
        var lines = master.GetLines(includeInactive: true);
        lines.First(l => l.Id == "line-main").Name = "主线（改名）";
        var stations = master.GetStations(includeInactive: true);
        stations.First(s => s.Id == "station-main-03").Name = "主线-03（改名）";
        master.SaveMasterData(new MasterDataInput { Lines = lines, Stations = stations }, "admin");

        var row = _records.Query(new RecordFilter()).Items.Single(x => x.Id == id);
        Assert.Equal("主线", row.LineNameSnapshot);
        Assert.Equal("主线（改名）", row.LineName);
        Assert.Equal("主线-03", row.StationNameSnapshot);
        Assert.Equal("主线-03（改名）", row.StationName);
    }

    [Fact]
    public void Update_WithoutLineOwnershipAnalysis_KeepsExistingValues()
    {
        var id = Guid.NewGuid().ToString();
        _records.SaveFromAdmin(NewInput(id), "admin");

        var update = new RecordInput
        {
            Id = id,
            ExpectedVersion = 1,
            StationId = "主线-03",
            Problem = "更新后的描述",
            OccurredStart = "2026-12-24T10:00:00+08:00",
            Status = "open"
        };
        var row = _records.SaveFromAdmin(update, "admin");

        Assert.Equal(2, row.Version);
        Assert.Equal("更新后的描述", row.Problem);
        Assert.Equal("line-main", row.LineId);
        Assert.Equal("主线", row.LineNameSnapshot);
        Assert.Equal("own-mechanical", row.OwnershipId);
        Assert.Equal("初析：定位销磨损", row.Analysis);
        Assert.Equal("已更换定位销", row.Resolution);
    }

    [Fact]
    public void Update_WithExplicitEmptyLineAndOwnership_ClearsThem()
    {
        var id = Guid.NewGuid().ToString();
        _records.SaveFromAdmin(NewInput(id), "admin");

        var update = new RecordInput
        {
            Id = id,
            ExpectedVersion = 1,
            LineId = "",
            OwnershipId = "",
            StationId = "自由文本工位",
            Problem = "清空线体与归属",
            Analysis = "",
            Resolution = "",
            OccurredStart = "2026-12-24T10:00:00+08:00",
            Status = "open"
        };
        var row = _records.SaveFromAdmin(update, "admin");

        Assert.Equal("", row.LineId);
        Assert.Equal("", row.LineNameSnapshot ?? "");
        Assert.Equal("", row.OwnershipId);
        Assert.Equal("", row.Analysis);
        Assert.Equal("", row.Resolution);
    }

    [Fact]
    public void Update_WithUnchangedOwnershipWhoseOptionWasDeleted_AllowsStatusChange()
    {
        var id = Guid.NewGuid().ToString();
        _records.SaveFromAdmin(NewInput(id), "admin");
        Exec("DELETE FROM ownership_options WHERE id='own-mechanical'");

        var update = NewInput(id);
        update.ExpectedVersion = 1;
        update.Status = "closed";
        update.Problem = "状态改为关闭";
        var row = _records.SaveFromAdmin(update, "admin");

        Assert.Equal("closed", row.Status);
        Assert.Equal("own-mechanical", row.OwnershipId);
        Assert.Equal(2, row.Version);
    }

    [Fact]
    public void Update_WithUnchangedLineThatWasDeactivated_KeepsLineSnapshot()
    {
        var id = Guid.NewGuid().ToString();
        _records.SaveFromAdmin(NewInput(id), "admin");
        Exec("UPDATE lines SET active=0 WHERE id='line-main'");

        var update = NewInput(id);
        update.ExpectedVersion = 1;
        update.Status = "closed";
        var row = _records.SaveFromAdmin(update, "admin");

        Assert.Equal("closed", row.Status);
        Assert.Equal("line-main", row.LineId);
        Assert.Equal("主线", row.LineNameSnapshot);
    }

    [Fact]
    public void Update_WithChangedOwnershipToDeletedOption_IsRejected()
    {
        var id = Guid.NewGuid().ToString();
        var input = NewInput(id);
        input.OwnershipId = "own-part";
        _records.SaveFromAdmin(input, "admin");
        Exec("DELETE FROM ownership_options WHERE id='own-mechanical'");

        var update = NewInput(id);
        update.ExpectedVersion = 1;
        update.OwnershipId = "own-mechanical";
        var ex = Assert.Throws<ApiException>(() => _records.SaveFromAdmin(update, "admin"));
        Assert.Equal(400, ex.StatusCode);
        Assert.Equal(ErrorCodes.ValidationError, ex.Code);
        Assert.Equal("own-part", _records.GetById(id)!.OwnershipId);
    }

    [Fact]
    public void Update_LegacyRecordWithoutOwnership_StatusChangeSucceeds()
    {
        var id = Guid.NewGuid().ToString();
        var input = NewInput(id);
        input.OwnershipId = "";
        _records.SaveFromAdmin(input, "admin");

        var update = NewInput(id);
        update.ExpectedVersion = 1;
        update.OwnershipId = "";
        update.Status = "closed";
        var row = _records.SaveFromAdmin(update, "admin");

        Assert.Equal("closed", row.Status);
        Assert.Equal("", row.OwnershipId);
        Assert.Equal(2, row.Version);
    }

    [Fact]
    public void Device_Save_WithSameIdempotencyKey_ReplaysWithoutNewVersion()
    {
        var device = NewDevice();
        var input = NewInput(Guid.NewGuid().ToString());

        var first = _records.SaveFromDevice(device, input, "idem-1", "127.0.0.1", "hash-1");
        var second = _records.SaveFromDevice(device, input, "idem-1", "127.0.0.1", "hash-1");

        Assert.Equal(1, first.Version);
        Assert.Equal(1, second.Version);
        Assert.Equal(first.Id, second.Id);
        Assert.Equal(first.BusinessDate, second.BusinessDate);
        Assert.Equal(1, Scalar("SELECT COUNT(*) FROM record_versions WHERE record_id=@id", ("@id", input.Id)));
        Assert.Equal(1, Scalar("SELECT COUNT(*) FROM sync_request_log WHERE idempotency_key=@k", ("@k", "idem-1")));
    }

    [Fact]
    public void Device_Save_WithReusedIdempotencyKeyAndDifferentPayload_IsRejected()
    {
        var device = NewDevice();
        var input = NewInput(Guid.NewGuid().ToString());
        _records.SaveFromDevice(device, input, "idem-2", "127.0.0.1", "hash-a");

        var ex = Assert.Throws<ApiException>(() => _records.SaveFromDevice(device, input, "idem-2", "127.0.0.1", "hash-b"));
        Assert.Equal(409, ex.StatusCode);
        Assert.Equal(ErrorCodes.ValidationError, ex.Code);
    }

    [Fact]
    public void Device_Save_WithStaleVersion_ThrowsVersionConflictWithoutOverwriting()
    {
        var device = NewDevice();
        var input = NewInput(Guid.NewGuid().ToString());
        _records.SaveFromDevice(device, input, null, "127.0.0.1", null);

        var adminUpdate = NewInput(input.Id);
        adminUpdate.ExpectedVersion = 1;
        adminUpdate.Problem = "管理员修改";
        _records.SaveFromAdmin(adminUpdate, "admin");

        input.ExpectedVersion = 1;
        input.Problem = "手机端旧版本覆盖";
        input.ConflictResolved = null;
        var ex = Assert.Throws<ApiException>(() => _records.SaveFromDevice(device, input, null, "127.0.0.1", null));

        Assert.Equal(409, ex.StatusCode);
        Assert.Equal(ErrorCodes.VersionConflict, ex.Code);
        var row = _records.GetById(input.Id)!;
        Assert.Equal(2, row.Version);
        Assert.Equal("管理员修改", row.Problem);
    }

    [Fact]
    public void Device_Save_WithConflictResolved_OverwritesServerVersion()
    {
        var device = NewDevice();
        var input = NewInput(Guid.NewGuid().ToString());
        _records.SaveFromDevice(device, input, null, "127.0.0.1", null);

        var adminUpdate = NewInput(input.Id);
        adminUpdate.ExpectedVersion = 1;
        adminUpdate.Problem = "管理员修改";
        _records.SaveFromAdmin(adminUpdate, "admin");

        input.ExpectedVersion = 1;
        input.Problem = "手机端已确认覆盖";
        input.ConflictResolved = true;
        var saved = _records.SaveFromDevice(device, input, null, "127.0.0.1", null);

        Assert.Equal(3, saved.Version);
        Assert.Equal("手机端已确认覆盖", _records.GetById(input.Id)!.Problem);
    }

    [Fact]
    public void Query_ReturnsTypedResultWithPhotosLoaded()
    {
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
        var sha = Db.Sha256Hex(png);
        _photos.Save(png, sha);

        var input = NewInput(Guid.NewGuid().ToString());
        input.Photos = new List<PhotoRefInput> { new() { PhotoId = Guid.NewGuid().ToString(), Sha256 = sha } };
        _records.SaveFromAdmin(input, "admin");

        var result = _records.Query(new RecordFilter { Page = 1, PageSize = 100 });
        Assert.Equal(1, result.Total);
        var row = Assert.Single(result.Items);
        Assert.NotNull(row.Photos);
        var photo = Assert.Single(row.Photos!);
        Assert.Equal(sha, photo.Sha256);
        Assert.Equal(1, row.PhotoCount);
    }

    [Fact]
    public void RecordSaveResult_SerializesWithMobileContractFieldNames()
    {
        var result = new RecordSaveResult
        {
            Id = "x",
            Version = 3,
            BusinessDate = "2026-12-24",
            Shift = new ShiftRef { Id = "day", Name = "白班" },
            ShiftRuleSetId = "ruleset-v1",
            Status = "open",
            Photos = new List<string> { "p1" },
            ServerTime = "2026-12-24T10:00:00+08:00"
        };
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(result));
        var root = doc.RootElement;
        Assert.Equal("x", root.GetProperty("id").GetString());
        Assert.Equal(3, root.GetProperty("version").GetInt32());
        Assert.Equal("2026-12-24", root.GetProperty("business_date").GetString());
        Assert.Equal("白班", root.GetProperty("shift").GetProperty("name").GetString());
        Assert.True(root.TryGetProperty("shift_rule_set_id", out _));
        Assert.True(root.TryGetProperty("photos", out _));
        Assert.True(root.TryGetProperty("server_time", out _));
    }
}

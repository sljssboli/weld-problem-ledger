using System.IO.Compression;
using System.Text;
using System.Text.Json;
using ClosedXML.Excel;
using Dapper;
using Microsoft.Data.Sqlite;
using ProblemLedger.Server.Domain;
using ProblemLedger.Server.Infrastructure;
using ProblemLedger.Server.Services;

namespace ProblemLedger.Server.Tests;

public class PhoneExportImportTests : IDisposable
{
    private readonly string _dataDir;
    private readonly Db _db;
    private readonly RecordsService _records;
    private readonly PhoneExportImportService _importer;

    private static readonly string[] BaseColumns =
    {
        "业务日期", "班次", "线体", "工位", "发生开始", "发生结束", "状态", "问题", "简单分析", "处理与解决",
        "照片数", "照片路径", "记录人", "上传状态", "记录来源设备", "记录ID"
    };

    private static readonly byte[] PngBytes = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    public PhoneExportImportTests()
    {
        _dataDir = Path.Combine(Path.GetTempPath(), "pl-import-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dataDir);
        var paths = new AppPaths(_dataDir);
        _db = new Db(_dataDir);
        _db.Migrate();
        var settings = new SettingsService(_db);
        settings.EnsureInitialized(_dataDir);
        var photos = new PhotoStore(paths);
        var master = new MasterDataService(_db);
        _records = new RecordsService(_db, photos, settings);
        _importer = new PhoneExportImportService(_db, paths, photos, master, _records);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dataDir, recursive: true); } catch { /* 文件仍被占用时忽略 */ }
    }

    private sealed record PhotoSpec(string RecordId, string Path, byte[] Bytes, string CapturedAt, string Source);

    private static Dictionary<string, string> Row(string id, string occurredStart, string line = "机舱线", string station = "FE060",
        string problem = "夹紧故障", string status = "已完成", string? occurredEnd = null, string operatorLabel = "记录人员 - 刘坤",
        string uploadStatus = "未上传")
    {
        return new Dictionary<string, string>
        {
            ["业务日期"] = occurredStart.Length >= 10 ? occurredStart[..10] + "（待服务器确认）" : "（待服务器确认）",
            ["班次"] = "未确认（待服务器确认）",
            ["线体"] = line,
            ["工位"] = station,
            ["发生开始"] = occurredStart,
            ["发生结束"] = occurredEnd ?? "",
            ["状态"] = status,
            ["问题"] = problem,
            ["简单分析"] = "分析:" + problem,
            ["处理与解决"] = "处理:" + problem,
            ["照片数"] = "0",
            ["照片路径"] = "照片缺失",
            ["记录人"] = operatorLabel,
            ["上传状态"] = uploadStatus,
            ["记录来源设备"] = operatorLabel,
            ["记录ID"] = id
        };
    }

    private static byte[] BuildZip(IReadOnlyList<Dictionary<string, string>> rows, IReadOnlyList<PhotoSpec>? photos = null,
        string[]? extraColumns = null, string deviceName = "记录人员 - 刘坤")
    {
        photos ??= Array.Empty<PhotoSpec>();
        using var wb = new XLWorkbook();
        var overview = wb.AddWorksheet("概览");
        overview.Cell(1, 1).Value = "焊装问题台账（手机本地导出）";
        overview.Cell(2, 1).Value = "导出设备";
        overview.Cell(2, 2).Value = deviceName;
        overview.Cell(3, 1).Value = "导出时间";
        overview.Cell(3, 2).Value = "2026-12-30 07:55";
        overview.Cell(4, 1).Value = "筛选条件";
        overview.Cell(4, 2).Value = "全部记录";
        overview.Cell(5, 1).Value = "记录数";
        overview.Cell(5, 2).Value = rows.Count;

        var detail = wb.AddWorksheet("问题明细");
        var cols = BaseColumns.Concat(extraColumns ?? Array.Empty<string>()).ToList();
        for (var c = 0; c < cols.Count; c++) detail.Cell(1, c + 1).Value = cols[c];
        for (var r = 0; r < rows.Count; r++)
        {
            for (var c = 0; c < cols.Count; c++)
            {
                if (rows[r].TryGetValue(cols[c], out var v)) detail.Cell(r + 2, c + 1).Value = v;
            }
        }

        var photoIndex = wb.AddWorksheet("照片索引");
        var pcols = new[] { "记录ID", "线体", "工位", "照片ID", "拍摄时间", "来源", "照片路径" };
        for (var c = 0; c < pcols.Length; c++) photoIndex.Cell(1, c + 1).Value = pcols[c];
        for (var i = 0; i < photos.Count; i++)
        {
            photoIndex.Cell(i + 2, 1).Value = photos[i].RecordId;
            photoIndex.Cell(i + 2, 5).Value = photos[i].CapturedAt;
            photoIndex.Cell(i + 2, 6).Value = photos[i].Source;
            photoIndex.Cell(i + 2, 7).Value = photos[i].Path;
        }

        using var xlsx = new MemoryStream();
        wb.SaveAs(xlsx);
        using var zipMs = new MemoryStream();
        using (var zip = new ZipArchive(zipMs, ZipArchiveMode.Create, leaveOpen: true))
        {
            AddEntry(zip, "台账.xlsx", xlsx.ToArray());
            var note = "焊装现场问题台账 - 手机本地导出说明\n" +
                       $"导出设备：{deviceName}\n导出时间：2026-12-30 07:55\n筛选条件：全部记录\n记录数：{rows.Count}\n";
            AddEntry(zip, "导出说明.txt", Encoding.UTF8.GetBytes(note));
            foreach (var p in photos) AddEntry(zip, p.Path, p.Bytes);
        }
        return zipMs.ToArray();
    }

    private static void AddEntry(ZipArchive zip, string path, byte[] content)
    {
        var entry = zip.CreateEntry(path, CompressionLevel.Fastest);
        using var s = entry.Open();
        s.Write(content, 0, content.Length);
    }

    private PhoneExportImportService.ImportResult Import(byte[] zip, bool commit = false, string fileName = "焊装问题台账_手机导出_刘坤_2026-12-30.zip")
    {
        using var ms = new MemoryStream(zip);
        return _importer.Import(ms, fileName, "admin", commit);
    }

    private int CountRecords()
    {
        using var conn = _db.Open();
        return conn.ExecuteScalar<int>("SELECT COUNT(*) FROM records");
    }

    private int CountAudit(string action)
    {
        using var conn = _db.Open();
        return conn.ExecuteScalar<int>("SELECT COUNT(*) FROM audit_logs WHERE action=@a", new { a = action });
    }

    private JsonElement LatestImportAuditAfter()
    {
        using var conn = _db.Open();
        var json = conn.ExecuteScalar<string>("SELECT after_json FROM audit_logs WHERE action='import.phone_export' ORDER BY id DESC LIMIT 1");
        using var doc = JsonDocument.Parse(json ?? "{}");
        return doc.RootElement.Clone();
    }

    [Fact]
    public void Preview_ClassifiesRowsWithoutWritingAnything()
    {
        var existingId = Guid.NewGuid().ToString();
        _records.SaveFromAdmin(new RecordInput
        {
            Id = existingId, ExpectedVersion = 0, LineId = "line-cabin", StationId = "机舱-01", OwnershipId = "own-mechanical",
            Problem = "已上传的故障", OccurredStart = "2026-12-30T05:00:00+08:00", Status = "open"
        }, "admin");
        var newId = Guid.NewGuid().ToString();
        var draftId = Guid.NewGuid().ToString();
        var badId = Guid.NewGuid().ToString();

        var zip = BuildZip(new[]
        {
            Row(newId, "2026-12-30 05:02", occurredEnd: "2026-12-30 05:04"),
            Row(existingId, "2026-12-30 04:52", uploadStatus: "已同步"),
            Row(draftId, "2026-12-30 04:40", status: "草稿"),
            Row(badId, "2026-12-30 04:30", station: "")
        });

        var preview = Import(zip, commit: false);

        Assert.False(preview.Committed);
        Assert.Equal("记录人员 - 刘坤", preview.DeviceName);
        Assert.Equal("2026-12-30 07:55", preview.ExportedAt);
        Assert.Equal("全部记录", preview.Filter);
        Assert.Equal(4, preview.TotalRows);
        Assert.Equal(1, preview.Importable);
        Assert.Equal(2, preview.Skipped);
        Assert.Equal(1, preview.Invalid);
        Assert.Equal(0, preview.Imported);
        Assert.Equal(1, CountRecords());
        Assert.True(preview.Rows[0].Action == "import");
        Assert.Equal("2026-12-30T05:02:00+08:00", preview.Rows[0].OccurredStart);
        Assert.Equal(Guid.Parse(newId), Guid.Parse(preview.Rows[0].Id));
        Assert.Equal("skip", preview.Rows[1].Action);
        Assert.Contains("服务器已存在该记录", preview.Rows[1].Message);
        Assert.Equal("skip", preview.Rows[2].Action);
        Assert.Contains("草稿", preview.Rows[2].Message);
        Assert.Equal("invalid", preview.Rows[3].Action);
        Assert.Contains("工位", preview.Rows[3].Message);
    }

    [Fact]
    public void Import_CreatesRecordWithServerClassificationAndPhoto()
    {
        var id = Guid.NewGuid().ToString();
        var photoPath = $"照片/{id}/01.jpg";
        var zip = BuildZip(
            new[] { Row(id, "2026-12-30 05:02", occurredEnd: "2026-12-30 05:04", status: "已完成") },
            new[] { new PhotoSpec(id, photoPath, PngBytes, "2026-12-30 05:03", "相机") });

        var result = Import(zip, commit: true);

        Assert.True(result.Committed);
        Assert.Equal(1, result.TotalRows);
        Assert.Equal(1, result.Importable);
        Assert.Equal(1, result.Imported);
        Assert.Equal(0, result.Failed);
        Assert.Equal(1, result.PhotoCount);
        var row = Assert.Single(result.Rows);
        Assert.Equal("imported", row.Action);

        var saved = _records.GetById(id);
        Assert.NotNull(saved);
        // 2026-12-30 05:02（服务器本地 UTC+8）属于夜班（20:00–08:00），跨零点归前一天
        Assert.Equal("2026-12-29", saved!.BusinessDate);
        Assert.Equal("night", saved.ShiftId);
        Assert.Equal("line-cabin", saved.LineId);
        Assert.Equal("机舱线", saved.LineNameSnapshot);
        Assert.Equal("FE060", saved.StationId);
        Assert.Equal("closed", saved.Status);
        Assert.Equal("夹紧故障", saved.Problem);
        Assert.Equal("分析:夹紧故障", saved.Analysis);
        Assert.Equal("处理:夹紧故障", saved.Resolution);
        Assert.Equal("记录人员 - 刘坤", saved.OperatorLabel);
        Assert.Equal("phone_export_import", saved.Source);
        Assert.Equal("2026-12-29T21:02:00.000Z", saved.OccurredStart);
        Assert.Equal("2026-12-29T21:04:00.000Z", saved.OccurredEnd);
        // 手机导出包没有「问题归属」列时按未指定导入（不伪造归属）
        Assert.Equal("", saved.OwnershipId);

        var photos = Assert.Single(saved.Photos!);
        Assert.Equal(Db.Sha256Hex(PngBytes), photos.Sha256);
        Assert.Equal("2026-12-29T21:03:00.000Z", photos.CapturedAt);
        Assert.Equal("camera", photos.Source);
        Assert.NotEqual(Guid.Empty, Guid.Parse(photos.Id));

        Assert.Equal(1, CountAudit("record.create"));
        Assert.Equal(1, CountAudit("import.phone_export"));
        var auditAfter = LatestImportAuditAfter();
        Assert.Equal(1, auditAfter.GetProperty("imported").GetInt32());
        Assert.Equal(0, auditAfter.GetProperty("skipped").GetInt32());
        Assert.Equal(1, auditAfter.GetProperty("photo_count").GetInt32());
    }

    [Fact]
    public void Import_RepeatingSamePackage_IsIdempotent()
    {
        var id = Guid.NewGuid().ToString();
        var zip = BuildZip(new[] { Row(id, "2026-12-30 10:00", status: "进行中") });

        var first = Import(zip, commit: true);
        var second = Import(zip, commit: true);

        Assert.Equal(1, first.Imported);
        Assert.Equal(0, second.Imported);
        Assert.Equal(1, second.Skipped);
        Assert.Equal(0, second.Importable);
        Assert.Equal(1, second.TotalRows);
        Assert.Equal(1, CountRecords());
        // 汇总审计里的 imported/skipped 必须是最终统计值（不是写入前的 0）
        var auditAfter = LatestImportAuditAfter();
        Assert.Equal(0, auditAfter.GetProperty("imported").GetInt32());
        Assert.Equal(1, auditAfter.GetProperty("skipped").GetInt32());
        Assert.Equal(1, auditAfter.GetProperty("total_rows").GetInt32());
        var saved = _records.GetById(id)!;
        // 白天 10:00 属于白班，业务日期为当天
        Assert.Equal("2026-12-30", saved.BusinessDate);
        Assert.Equal("day", saved.ShiftId);
        Assert.Equal("open", saved.Status);
    }

    [Fact]
    public void Import_SkipsSoftDeletedDuplicates()
    {
        var id = Guid.NewGuid().ToString();
        _records.SaveFromAdmin(new RecordInput
        {
            Id = id, ExpectedVersion = 0, LineId = "line-cabin", StationId = "FE060", OwnershipId = "own-mechanical",
            Problem = "已删除的故障", OccurredStart = "2026-12-30T10:00:00+08:00", Status = "open"
        }, "admin");
        _records.SoftDeleteFromAdmin(id, "admin", "测试删除");

        var result = Import(BuildZip(new[] { Row(id, "2026-12-30 10:00") }), commit: true);

        Assert.Equal(0, result.Imported);
        Assert.Equal(1, result.Skipped);
        Assert.Contains("已删除", result.Rows[0].Message);
        Assert.Null(_records.GetById(id, includeDeleted: false));
    }

    [Fact]
    public void Import_UnmatchedLine_ImportsWithoutLineAndWarns()
    {
        var id = Guid.NewGuid().ToString();
        var result = Import(BuildZip(new[] { Row(id, "2026-12-30 10:00", line: "不存在的线体") }), commit: true);

        Assert.Equal(1, result.Imported);
        Assert.Contains("不存在的线体", result.Rows[0].Message);
        Assert.Contains("未在主数据中找到", result.Rows[0].Message);
        var saved = _records.GetById(id)!;
        Assert.Equal("", saved.LineId);
        Assert.Equal("不存在的线体", result.Rows[0].LineName);
    }

    [Fact]
    public void Import_ReadsOptionalLineIdAndOwnershipColumns()
    {
        var id = Guid.NewGuid().ToString();
        var row = Row(id, "2026-12-30 10:00", line: "已被手机缓存的旧线体名");
        row["线体ID"] = "line-underbody";
        row["问题归属ID"] = "own-electrical";

        var result = Import(BuildZip(new[] { row }, extraColumns: new[] { "线体ID", "问题归属ID" }), commit: true);

        Assert.Equal(1, result.Imported);
        var saved = _records.GetById(id)!;
        Assert.Equal("line-underbody", saved.LineId);
        Assert.Equal("下部线", saved.LineNameSnapshot);
        Assert.Equal("own-electrical", saved.OwnershipId);
        Assert.Equal("电气故障", saved.OwnershipName);
    }

    [Fact]
    public void Import_ResolvesOwnershipByNameAndWarnsWhenUnmatched()
    {
        var okId = Guid.NewGuid().ToString();
        var okRow = Row(okId, "2026-12-30 10:00");
        okRow["问题归属"] = "机械故障";
        var badId = Guid.NewGuid().ToString();
        var badRow = Row(badId, "2026-12-30 10:05");
        badRow["问题归属"] = "没有的归属";

        var result = Import(BuildZip(new[] { okRow, badRow }, extraColumns: new[] { "问题归属" }), commit: true);

        Assert.Equal(2, result.Imported);
        Assert.Equal("own-mechanical", _records.GetById(okId)!.OwnershipId);
        Assert.Equal("", _records.GetById(badId)!.OwnershipId);
        Assert.Contains("没有的归属", result.Rows[1].Message);
    }

    [Fact]
    public void Import_LegacyPackageWithoutOwnershipColumns_WarnsToFillOwnership()
    {
        var id = Guid.NewGuid().ToString();
        var result = Import(BuildZip(new[] { Row(id, "2026-12-30 10:00") }), commit: true);

        Assert.Equal(1, result.Imported);
        Assert.Equal("", _records.GetById(id)!.OwnershipId);
        Assert.Contains("缺少问题归属列", result.Rows[0].Message);
        Assert.Contains("补填", result.Rows[0].Message);
    }

    [Fact]
    public void Import_EmptyOwnershipCell_WarnsToFillOwnership()
    {
        var id = Guid.NewGuid().ToString();
        var result = Import(BuildZip(new[] { Row(id, "2026-12-30 10:00") }, extraColumns: new[] { "线体ID", "问题归属ID" }), commit: true);

        Assert.Equal(1, result.Imported);
        Assert.Equal("", _records.GetById(id)!.OwnershipId);
        Assert.Contains("未填写问题归属", result.Rows[0].Message);
    }

    [Fact]
    public void Import_OwnershipResolved_NoOwnershipWarning()
    {
        var id = Guid.NewGuid().ToString();
        var row = Row(id, "2026-12-30 10:00");
        row["问题归属ID"] = "own-part";

        var result = Import(BuildZip(new[] { row }, extraColumns: new[] { "线体ID", "问题归属ID" }), commit: true);

        Assert.Equal(1, result.Imported);
        Assert.Equal("own-part", _records.GetById(id)!.OwnershipId);
        Assert.DoesNotContain("问题归属", result.Rows[0].Message);
    }

    [Fact]
    public void Preview_InvalidRows_ReportSpecificMessages()
    {
        var noStation = Guid.NewGuid().ToString();
        var badStart = Guid.NewGuid().ToString();
        var endBeforeStart = Guid.NewGuid().ToString();
        var noRule = Guid.NewGuid().ToString();

        var zip = BuildZip(new[]
        {
            Row(noStation, "2026-12-30 10:00", station: "未选工位"),
            Row(badStart, "昨天下午"),
            Row(endBeforeStart, "2026-12-30 10:10", occurredEnd: "2026-12-30 10:00"),
            Row(noRule, "2019-12-31 10:00") // 早于默认班次规则生效日期 2020-01-01
        });

        var result = Import(zip, commit: false);

        Assert.Equal(0, result.Importable);
        Assert.Equal(4, result.Invalid);
        Assert.Equal("invalid", result.Rows[0].Action);
        Assert.Contains("工位", result.Rows[0].Message);
        Assert.Equal("invalid", result.Rows[1].Action);
        Assert.Contains("发生开始时间无法识别", result.Rows[1].Message);
        Assert.Equal("invalid", result.Rows[2].Action);
        Assert.Contains("不得早于开始时间", result.Rows[2].Message);
        Assert.Equal("invalid", result.Rows[3].Action);
        Assert.Contains("班次规则", result.Rows[3].Message);

        var commit = Import(zip, commit: true);
        Assert.Equal(0, commit.Imported);
        Assert.Equal(0, CountRecords());
    }

    [Fact]
    public void Import_CapsPhotosAtFourAndKeepsValidOnes()
    {
        var id = Guid.NewGuid().ToString();
        var photos = Enumerable.Range(1, 5)
            .Select(i => new PhotoSpec(id, $"照片/{id}/{i:00}.jpg", PngBytes, "2026-12-30 10:00", "相册"))
            .ToList();

        var result = Import(BuildZip(new[] { Row(id, "2026-12-30 10:00") }, photos), commit: true);

        Assert.Equal(1, result.Imported);
        Assert.Contains("仅导入前 4 张", result.Rows[0].Message);
        var saved = _records.GetById(id)!;
        Assert.Equal(4, saved.Photos!.Count);
        Assert.All(saved.Photos!, p => Assert.Equal("album", p.Source));
    }

    [Fact]
    public void Import_SkipsUnsupportedPhotoButStillImportsRecord()
    {
        var id = Guid.NewGuid().ToString();
        var photos = new[] { new PhotoSpec(id, $"照片/{id}/01.jpg", Encoding.UTF8.GetBytes("not an image"), "2026-12-30 10:00", "相机") };

        var result = Import(BuildZip(new[] { Row(id, "2026-12-30 10:00") }, photos), commit: true);

        Assert.Equal(1, result.Imported);
        Assert.Contains("已忽略", result.Rows[0].Message);
        Assert.Empty(_records.GetById(id)!.Photos!);
    }

    [Fact]
    public void Import_RejectsNonZipAndZipWithoutWorkbook()
    {
        var ex1 = Assert.Throws<ApiException>(() => Import(Encoding.UTF8.GetBytes("not a zip")));
        Assert.Equal(400, ex1.StatusCode);
        Assert.Contains("zip", ex1.Message);

        using var zipMs = new MemoryStream();
        using (var zip = new ZipArchive(zipMs, ZipArchiveMode.Create, leaveOpen: true))
            AddEntry(zip, "说明.txt", Encoding.UTF8.GetBytes("hello"));
        var ex2 = Assert.Throws<ApiException>(() => Import(zipMs.ToArray()));
        Assert.Equal(400, ex2.StatusCode);
        Assert.Contains("台账.xlsx", ex2.Message);
    }

    [Fact]
    public void Import_RejectsWorkbookWithoutDetailSheetColumns()
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Sheet1");
        ws.Cell(1, 1).Value = "随便什么";
        using var xlsx = new MemoryStream();
        wb.SaveAs(xlsx);
        using var zipMs = new MemoryStream();
        using (var zip = new ZipArchive(zipMs, ZipArchiveMode.Create, leaveOpen: true))
            AddEntry(zip, "台账.xlsx", xlsx.ToArray());

        var ex = Assert.Throws<ApiException>(() => Import(zipMs.ToArray()));
        Assert.Equal(400, ex.StatusCode);
        Assert.Contains("问题明细", ex.Message);
    }
}

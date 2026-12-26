using System.IO.Compression;
using ClosedXML.Excel;
using Microsoft.Data.Sqlite;
using ProblemLedger.Server.Domain;
using ProblemLedger.Server.Infrastructure;
using ProblemLedger.Server.Services;

namespace ProblemLedger.Server.Tests;

public class ReportServiceTests : IDisposable
{
    private readonly string _dataDir;
    private readonly Db _db;
    private readonly RecordsService _records;
    private readonly ReportService _reports;

    public ReportServiceTests()
    {
        _dataDir = Path.Combine(Path.GetTempPath(), "pl-report-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dataDir);
        var paths = new AppPaths(_dataDir);
        _db = new Db(_dataDir);
        _db.Migrate();
        var settings = new SettingsService(_db);
        settings.EnsureInitialized(_dataDir);
        var photos = new PhotoStore(paths);
        var master = new MasterDataService(_db);
        _records = new RecordsService(_db, photos, settings);
        _reports = new ReportService(_records, master, settings);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dataDir, recursive: true); } catch { /* 文件仍被占用时忽略 */ }
    }

    private RecordRow Add(string problem, string lineId, string stationId, string ownershipId, string start, string? end, string status = "closed")
    {
        var row = _records.SaveFromAdmin(new RecordInput
        {
            Id = Guid.NewGuid().ToString(),
            ExpectedVersion = 0,
            LineId = lineId,
            StationId = stationId,
            OwnershipId = ownershipId,
            Problem = problem,
            Analysis = "分析:" + problem,
            Resolution = "处理:" + problem,
            OccurredStart = start,
            OccurredEnd = end,
            Status = status
        }, "admin");
        return row;
    }

    private static XLWorkbook Load(byte[] content)
    {
        using var ms = new MemoryStream(content);
        return new XLWorkbook(ms);
    }

    [Fact]
    public void GenerateFaultExcel_SplitsSheetsByDayAndShift_AndMapsFields()
    {
        Add("白班气缸信号闪断", "line-cabin", "机舱-01", "own-mechanical", "2026-12-24T10:00:00+08:00", "2026-12-24T10:15:00+08:00");
        Add("夜班焊枪故障", "line-cabin", "机舱-02", "own-other", "2026-12-24T21:00:00+08:00", null, "open");
        Add("次日来料不良", "line-cabin", "机舱-01", "own-part", "2026-12-25T09:00:00+08:00", "2026-12-25T09:05:00+08:00");

        var (content, fileName, contentType) = _reports.GenerateFaultExcel(
            new RecordFilter { LineId = "line-cabin", PageSize = 100000 }, "admin", splitByLine: false);

        Assert.Equal(FaultReportExcel.XlsxContentType, contentType);
        Assert.StartsWith("故障记录汇报表_机舱线_", fileName);
        Assert.EndsWith(".xlsx", fileName);

        using var wb = Load(content);
        Assert.Equal(new[] { "2026.12.24白班", "2026.12.24夜班", "2026.12.25白班" }, wb.Worksheets.Select(x => x.Name).ToArray());

        var day = wb.Worksheet("2026.12.24白班");
        Assert.Equal("机舱线故障记录表2026.12.24", day.Cell(1, 1).GetString());
        Assert.Equal("机舱-01", day.Cell(3, 2).GetString());
        Assert.Equal("白班气缸信号闪断", day.Cell(3, 3).GetString());
        Assert.Equal("处理:白班气缸信号闪断", day.Cell(3, 4).GetString());
        Assert.Equal("分析:白班气缸信号闪断", day.Cell(3, 5).GetString());
        Assert.Equal(1, day.Cell(3, 6).GetValue<int>());
        Assert.Equal(15, day.Cell(3, 7).GetValue<int>());
        Assert.Equal("已完成", day.Cell(3, 8).GetString());
        Assert.Equal("机械故障", day.Cell(3, 9).GetString());

        // 分类统计：预设 7 项故障分类（模板同款），开动率排除“吃饭+休息”“其他”
        Assert.Equal(new[] { "机械故障", "电气故障", "机器人故障", "板件原因", "人为故障", "吃饭+休息", "其他" },
            Enumerable.Range(22, 7).Select(r => day.Cell(r, 2).GetString()).ToArray());
        Assert.Equal("SUMIF(I3:I18,B22,G3:G18)", day.Cell(22, 3).FormulaA1);
        Assert.Equal("IFERROR(C22/SUM($C$22:$C$28),\"\")", day.Cell(22, 4).FormulaA1);
        Assert.Contains("SUM(C22,C23,C24,C25,C26)", day.Cell(30, 3).FormulaA1);
        Assert.Contains("D19*60", day.Cell(30, 3).FormulaA1);
        Assert.Equal("说明：", day.Cell(35, 1).GetString().Split('\n')[0]);
        Assert.Contains(day.MergedRanges, x => x.RangeAddress.ToString() == "A35:J38");
        Assert.NotEmpty(day.DataValidations);
        Assert.Single(day.Pictures);

        var night = wb.Worksheet("2026.12.24夜班");
        Assert.Equal("夜班焊枪故障", night.Cell(3, 3).GetString());
        Assert.Equal("未完成", night.Cell(3, 8).GetString());
        Assert.True(night.Cell(3, 7).IsEmpty());
        Assert.Equal("其他", night.Cell(3, 9).GetString());
    }

    [Fact]
    public void GenerateFaultExcel_SplitByLine_ReturnsZipWithOneWorkbookPerLine()
    {
        Add("机舱线故障", "line-cabin", "机舱-01", "own-mechanical", "2026-12-24T10:00:00+08:00", "2026-12-24T10:10:00+08:00");
        Add("主线故障", "line-main", "主线-03", "own-part", "2026-12-24T11:00:00+08:00", "2026-12-24T11:20:00+08:00");

        var (content, fileName, contentType) = _reports.GenerateFaultExcel(new RecordFilter(), "admin", splitByLine: true);

        Assert.Equal(FaultReportExcel.ZipContentType, contentType);
        Assert.StartsWith("故障记录汇报表_按线体_", fileName);
        Assert.EndsWith(".zip", fileName);

        using var zip = new ZipArchive(new MemoryStream(content), ZipArchiveMode.Read);
        var names = zip.Entries.Select(e => e.FullName).OrderBy(x => x).ToArray();
        Assert.Equal(2, names.Length);
        Assert.Contains(names, n => n.Contains("机舱线") && n.EndsWith(".xlsx"));
        Assert.Contains(names, n => n.Contains("主线") && n.EndsWith(".xlsx"));

        foreach (var entry in zip.Entries)
        {
            using var es = entry.Open();
            using var ms = new MemoryStream();
            es.CopyTo(ms);
            using var wb = Load(ms.ToArray());
            Assert.Single(wb.Worksheets);
            var ws = wb.Worksheet(1);
            Assert.Equal("2026.12.24白班", ws.Name);
            var expectCabin = entry.FullName.Contains("机舱线");
            Assert.Equal(expectCabin, ws.Cell(3, 2).GetString() == "机舱-01");
            Assert.True(ws.Cell(4, 3).IsEmpty());
        }
    }

    [Fact]
    public void GenerateFaultExcel_SplitByLineWithSingleLine_ReturnsXlsxDirectly()
    {
        Add("机舱线故障", "line-cabin", "机舱-01", "own-mechanical", "2026-12-24T10:00:00+08:00", "2026-12-24T10:10:00+08:00");

        var (content, fileName, contentType) = _reports.GenerateFaultExcel(
            new RecordFilter { LineId = "line-cabin" }, "admin", splitByLine: true);

        Assert.Equal(FaultReportExcel.XlsxContentType, contentType);
        Assert.Contains("机舱线", fileName);
        Assert.EndsWith(".xlsx", fileName);
        using var wb = Load(content);
        Assert.Single(wb.Worksheets);
    }

    [Fact]
    public void GenerateFaultExcel_WithoutSplitByLine_CombinesAllLinesInDaySheet()
    {
        Add("机舱线故障", "line-cabin", "机舱-01", "own-mechanical", "2026-12-24T10:00:00+08:00", "2026-12-24T10:10:00+08:00");
        Add("主线故障", "line-main", "主线-03", "own-part", "2026-12-24T11:00:00+08:00", "2026-12-24T11:20:00+08:00");

        var (content, fileName, contentType) = _reports.GenerateFaultExcel(new RecordFilter(), "admin", splitByLine: false);

        Assert.Equal(FaultReportExcel.XlsxContentType, contentType);
        Assert.Contains("全部线体", fileName);
        using var wb = Load(content);
        var ws = wb.Worksheet("2026.12.24白班");
        Assert.Equal("焊装现场问题故障记录表2026.12.24", ws.Cell(1, 1).GetString());
        Assert.Equal("机舱-01", ws.Cell(3, 2).GetString());
        Assert.Equal("主线-03", ws.Cell(4, 2).GetString());
    }

    [Fact]
    public void GenerateFaultExcel_MoreThan16Records_ExtendsRowsAndKeepsFormulasAligned()
    {
        for (var i = 0; i < 20; i++)
        {
            Add($"故障{i}", "line-cabin", "机舱-01", "own-mechanical",
                $"2026-12-24T10:{i:00}:00+08:00", $"2026-12-24T10:{i:00}:00+08:00");
        }

        var (content, _, _) = _reports.GenerateFaultExcel(new RecordFilter { LineId = "line-cabin" }, "admin", splitByLine: false);

        using var wb = Load(content);
        var ws = wb.Worksheet("2026.12.24白班");
        // 数据行 3..22（20 行），合计行 23，分类统计 26..32，开动率 34
        Assert.Equal("故障19", ws.Cell(22, 3).GetString());
        Assert.Equal("当日总生产时间（小时）", ws.Cell(23, 2).GetString());
        Assert.Equal("故障分类", ws.Cell(25, 2).GetString());
        Assert.Equal("机械故障", ws.Cell(26, 2).GetString());
        Assert.Equal("SUMIF(I3:I22,B26,G3:G22)", ws.Cell(26, 3).FormulaA1);
        Assert.Contains("D23*60", ws.Cell(34, 3).FormulaA1);
    }

    [Fact]
    public void GenerateFaultExcel_NoRecords_ProducesPlaceholderSheet()
    {
        var (content, _, contentType) = _reports.GenerateFaultExcel(
            new RecordFilter { DateFrom = "2030-01-01", DateTo = "2030-01-02" }, "admin", splitByLine: false);

        Assert.Equal(FaultReportExcel.XlsxContentType, contentType);
        using var wb = Load(content);
        var ws = wb.Worksheet("无记录");
        Assert.Equal("焊装现场问题故障记录表", ws.Cell(1, 1).GetString());
        Assert.Equal("当日总生产时间（小时）", ws.Cell(19, 2).GetString());
    }
}

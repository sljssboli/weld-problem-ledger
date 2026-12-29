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
    private readonly MasterDataService _master;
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
        _master = new MasterDataService(_db);
        _records = new RecordsService(_db, photos, settings);
        _reports = new ReportService(_records, _master, settings);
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
    public void GenerateExcel_ExportsAllMatchingRecords_NotTruncatedByFilterPaging()
    {
        Add("故障一", "line-cabin", "机舱-01", "own-mechanical", "2026-12-24T10:00:00+08:00", "2026-12-24T10:10:00+08:00");
        Add("故障二", "line-cabin", "机舱-01", "own-electrical", "2026-12-24T11:00:00+08:00", null, "open");
        Add("故障三", "line-cabin", "机舱-02", "own-part", "2026-12-24T12:00:00+08:00", "2026-12-24T12:05:00+08:00");

        // 调用方传入的分页参数（如 page_size=1 或 100000 被服务端上限截断）不得影响报表导出条数
        var (content, fileName) = _reports.GenerateExcel(new RecordFilter { PageSize = 1, Page = 1 }, "admin", "日报");

        Assert.StartsWith("焊装问题台账_", fileName);
        using var wb = Load(content);
        var overview = wb.Worksheet("概览");
        Assert.Equal("记录总数", overview.Cell(11, 1).GetString());
        Assert.Equal(3, overview.Cell(11, 2).GetValue<int>());
        Assert.Equal(2, overview.Cell(12, 2).GetValue<int>());
        Assert.Equal(1, overview.Cell(13, 2).GetValue<int>());
        var detail = wb.Worksheet("问题明细");
        Assert.Equal("故障一", detail.Cell(2, 8).GetString());
        Assert.Equal("故障二", detail.Cell(3, 8).GetString());
        Assert.Equal("故障三", detail.Cell(4, 8).GetString());
        Assert.True(detail.Cell(5, 8).IsEmpty());
        var open = wb.Worksheet("交接-未关闭");
        Assert.Equal("故障二", open.Cell(2, 5).GetString());
        Assert.True(open.Cell(3, 5).IsEmpty());
    }

    [Fact]
    public void GenerateExcel_GroupsByCurrentLineName_AndCountsDistinctStationsInPeriod()
    {
        // 改名前的记录（快照保存当时的线体名）
        Add("改名前问题", "line-underbody", "工位甲", "own-mechanical", "2026-12-24T10:00:00+08:00", "2026-12-24T10:10:00+08:00");
        var lines = _master.GetLines(includeInactive: true);
        lines.First(l => l.Id == "line-underbody").Name = "下部线（新）";
        _master.SaveMasterData(new MasterDataInput { Lines = lines }, "admin");
        // 改名后的记录
        Add("改名后问题", "line-underbody", "工位乙", "own-electrical", "2026-12-24T11:00:00+08:00", null, "open");
        // 主线：主数据工位只有 2 个（主线-01/主线-03），但本期记录涉及 3 个不同自由文本工位
        Add("主线问题", "line-main", "工位A", "own-human", "2026-12-24T12:00:00+08:00", null, "open");
        Add("主线问题", "line-main", "工位B", "own-human", "2026-12-24T12:10:00+08:00", null, "open");
        Add("主线问题", "line-main", "工位C", "own-human", "2026-12-24T12:20:00+08:00", null, "open");

        var (content, _) = _reports.GenerateExcel(new RecordFilter(), "admin", "线体报表");

        using var wb = Load(content);

        // 概览按线体统计：同一条线（含改名前后的记录）只占一行，name 用当前主数据名
        var overview = wb.Worksheet("概览");
        var overviewLines = Enumerable.Range(1, 60).Where(r => overview.Cell(r, 1).GetString() == "下部线（新）").ToList();
        Assert.Single(overviewLines);
        Assert.Equal(2, overview.Cell(overviewLines[0], 2).GetValue<int>());
        // 旧快照名（下部线）不再作为独立分组出现
        Assert.DoesNotContain("下部线", Enumerable.Range(1, 60).Select(r => overview.Cell(r, 1).GetString()));

        // 线体汇总：按当前线体归并；“工位数”= 本期记录涉及的不同工位名称数
        var lineSheet = wb.Worksheet("线体汇总");
        var underbodyRow = Enumerable.Range(2, 20).First(r => lineSheet.Cell(r, 1).GetString() == "下部线（新）");
        Assert.Equal(2, lineSheet.Cell(underbodyRow, 2).GetValue<int>());
        Assert.Equal(2, lineSheet.Cell(underbodyRow, 3).GetValue<int>());
        var mainRow = Enumerable.Range(2, 20).First(r => lineSheet.Cell(r, 1).GetString() == "主线");
        Assert.Equal(3, lineSheet.Cell(mainRow, 2).GetValue<int>());
        Assert.Equal(3, lineSheet.Cell(mainRow, 3).GetValue<int>());

        // 问题明细：历史快照旧名（下部线）不再出现，统一显示当前主数据名
        var detail = wb.Worksheet("问题明细");
        Assert.Equal("下部线（新）", detail.Cell(2, 3).GetString());
        Assert.Equal("下部线（新）", detail.Cell(3, 3).GetString());
        Assert.Equal("工位甲", detail.Cell(2, 4).GetString());
    }

    [Fact]
    public void GenerateFaultExcel_SplitsSheetsByDayShiftAndLine_AndMapsFields()
    {
        Add("白班气缸信号闪断", "line-cabin", "机舱-01", "own-mechanical", "2026-12-24T10:00:00+08:00", "2026-12-24T10:15:00+08:00");
        Add("夜班焊枪故障", "line-cabin", "机舱-02", "own-other", "2026-12-24T21:00:00+08:00", null, "open");
        Add("次日来料不良", "line-cabin", "机舱-01", "own-part", "2026-12-25T09:00:00+08:00", "2026-12-25T09:05:00+08:00");

        var (content, fileName, contentType) = _reports.GenerateFaultExcel(
            new RecordFilter { LineId = "line-cabin", PageSize = 100000 }, "admin");

        Assert.Equal(FaultReportExcel.XlsxContentType, contentType);
        Assert.StartsWith("故障记录汇报表_机舱线_", fileName);
        Assert.EndsWith(".xlsx", fileName);

        using var wb = Load(content);
        Assert.Equal(new[] { "2026.12.24白班-机舱线", "2026.12.24夜班-机舱线", "2026.12.25白班-机舱线" },
            wb.Worksheets.Select(x => x.Name).ToArray());

        var day = wb.Worksheet("2026.12.24白班-机舱线");
        Assert.Equal("机舱线故障记录表2026.12.24白班", day.Cell(1, 1).GetString());
        Assert.Equal("机舱-01", day.Cell(3, 2).GetString());
        Assert.Equal("白班气缸信号闪断", day.Cell(3, 3).GetString());
        Assert.Equal("处理:白班气缸信号闪断", day.Cell(3, 4).GetString());
        Assert.Equal("分析:白班气缸信号闪断", day.Cell(3, 5).GetString());
        Assert.Equal(1, day.Cell(3, 6).GetValue<int>());
        Assert.Equal(15, day.Cell(3, 7).GetValue<int>());
        Assert.Equal("已完成", day.Cell(3, 8).GetString());
        Assert.Equal("机械故障", day.Cell(3, 9).GetString());
        Assert.Equal("10:00–10:15", day.Cell(3, 10).GetString());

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

        var night = wb.Worksheet("2026.12.24夜班-机舱线");
        Assert.Equal("机舱线故障记录表2026.12.24夜班", night.Cell(1, 1).GetString());
        Assert.Equal("夜班焊枪故障", night.Cell(3, 3).GetString());
        Assert.Equal("未完成", night.Cell(3, 8).GetString());
        Assert.True(night.Cell(3, 7).IsEmpty());
        Assert.Equal("其他", night.Cell(3, 9).GetString());
        Assert.Equal("21:00", night.Cell(3, 10).GetString());
    }

    [Fact]
    public void GenerateFaultExcel_DecouplesLinesIntoOwnSheets_InMasterLineOrder()
    {
        Add("机舱线故障", "line-cabin", "机舱-01", "own-mechanical", "2026-12-24T10:00:00+08:00", "2026-12-24T10:10:00+08:00");
        Add("主线故障", "line-main", "主线-03", "own-part", "2026-12-24T11:00:00+08:00", "2026-12-24T11:20:00+08:00");
        Add("下部线故障", "line-underbody", "下部-01", "own-electrical", "2026-12-24T09:00:00+08:00", "2026-12-24T09:05:00+08:00");

        var (content, fileName, contentType) = _reports.GenerateFaultExcel(new RecordFilter(), "admin");

        Assert.Equal(FaultReportExcel.XlsxContentType, contentType);
        Assert.Contains("全部线体", fileName);
        using var wb = Load(content);

        // 同一业务日期/班次下按主数据线体顺序拆成独立页，每页只含该线体当班故障
        Assert.Equal(new[] { "2026.12.24白班-机舱线", "2026.12.24白班-下部线", "2026.12.24白班-主线" },
            wb.Worksheets.Select(x => x.Name).ToArray());

        var cabin = wb.Worksheet("2026.12.24白班-机舱线");
        Assert.Equal("机舱线故障记录表2026.12.24白班", cabin.Cell(1, 1).GetString());
        Assert.Equal("机舱-01", cabin.Cell(3, 2).GetString());
        Assert.Equal("机舱线故障", cabin.Cell(3, 3).GetString());
        Assert.True(cabin.Cell(4, 3).IsEmpty());

        var underbody = wb.Worksheet("2026.12.24白班-下部线");
        Assert.Equal("下部线故障记录表2026.12.24白班", underbody.Cell(1, 1).GetString());
        Assert.Equal("下部-01", underbody.Cell(3, 2).GetString());
        Assert.True(underbody.Cell(4, 3).IsEmpty());

        var main = wb.Worksheet("2026.12.24白班-主线");
        Assert.Equal("主线故障记录表2026.12.24白班", main.Cell(1, 1).GetString());
        Assert.Equal("主线-03", main.Cell(3, 2).GetString());
        Assert.True(main.Cell(4, 3).IsEmpty());

        // 每页底部保留该线体当班的产量/开动率统计（页内独立公式，手工填写生产时间后自动算开动率）
        foreach (var ws in new[] { cabin, underbody, main })
        {
            Assert.Equal("当日总生产时间（小时）", ws.Cell(19, 2).GetString());
            Assert.Equal("单班总产量（台）", ws.Cell(19, 6).GetString());
            Assert.Equal("开动率", ws.Cell(30, 2).GetString());
            Assert.Contains("SUM(C22,C23,C24,C25,C26)", ws.Cell(30, 3).FormulaA1);
            Assert.Contains("D19*60", ws.Cell(30, 3).FormulaA1);
        }
        Assert.Equal("SUMIF(I3:I18,B25,G3:G18)", main.Cell(25, 3).FormulaA1);
    }

    [Fact]
    public void GenerateFaultExcel_UsesCurrentLineName_AndSeparatesUnassignedLine()
    {
        Add("改名前故障", "line-underbody", "下部-01", "own-mechanical", "2026-12-24T10:00:00+08:00", "2026-12-24T10:10:00+08:00");
        var lines = _master.GetLines(includeInactive: true);
        lines.First(l => l.Id == "line-underbody").Name = "下部线（新）";
        _master.SaveMasterData(new MasterDataInput { Lines = lines }, "admin");
        Add("改名后故障", "line-underbody", "下部-02", "own-electrical", "2026-12-24T11:00:00+08:00", "2026-12-24T11:10:00+08:00");
        Add("无线体故障", "", "散工位", "own-human", "2026-12-24T12:00:00+08:00", "2026-12-24T12:05:00+08:00");

        var (content, _, _) = _reports.GenerateFaultExcel(new RecordFilter(), "admin");

        using var wb = Load(content);
        // 线体按 ID 归并：改名前后的记录落在同一页并使用当前主数据名称；未填线体的记录单独成页
        Assert.Equal(new[] { "2026.12.24白班-下部线（新）", "2026.12.24白班-未指定线体" },
            wb.Worksheets.Select(x => x.Name).ToArray());

        var renamed = wb.Worksheet("2026.12.24白班-下部线（新）");
        Assert.Equal("下部线（新）故障记录表2026.12.24白班", renamed.Cell(1, 1).GetString());
        Assert.Equal("改名前故障", renamed.Cell(3, 3).GetString());
        Assert.Equal("改名后故障", renamed.Cell(4, 3).GetString());

        var unassigned = wb.Worksheet("2026.12.24白班-未指定线体");
        Assert.Equal("焊装现场问题故障记录表2026.12.24白班", unassigned.Cell(1, 1).GetString());
        Assert.Equal("散工位", unassigned.Cell(3, 2).GetString());
    }

    [Fact]
    public void GenerateFaultExcel_MoreThan16Records_ExtendsRowsAndKeepsFormulasAligned()
    {
        for (var i = 0; i < 20; i++)
        {
            Add($"故障{i}", "line-cabin", "机舱-01", "own-mechanical",
                $"2026-12-24T10:{i:00}:00+08:00", $"2026-12-24T10:{i:00}:00+08:00");
        }

        var (content, _, _) = _reports.GenerateFaultExcel(new RecordFilter { LineId = "line-cabin" }, "admin");

        using var wb = Load(content);
        var ws = wb.Worksheet("2026.12.24白班-机舱线");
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
            new RecordFilter { DateFrom = "2030-01-01", DateTo = "2030-01-02" }, "admin");

        Assert.Equal(FaultReportExcel.XlsxContentType, contentType);
        using var wb = Load(content);
        var ws = wb.Worksheet("无记录");
        Assert.Equal("焊装现场问题故障记录表", ws.Cell(1, 1).GetString());
        Assert.Equal("当日总生产时间（小时）", ws.Cell(19, 2).GetString());
    }
}

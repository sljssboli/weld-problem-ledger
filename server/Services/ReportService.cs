using System.IO.Compression;
using ClosedXML.Excel;
using ProblemLedger.Server.Domain;

namespace ProblemLedger.Server.Services;

public class ReportService
{
    private readonly RecordsService _records;
    private readonly MasterDataService _master;
    private readonly SettingsService _settings;

    public ReportService(RecordsService records, MasterDataService master, SettingsService settings)
    {
        _records = records;
        _master = master;
        _settings = settings;
    }

    public (byte[] Content, string FileName) GenerateExcel(RecordFilter filter, string generatedBy, string reportType, string? aiSummary = null)
    {
        // 导出必须覆盖筛选条件下全部记录：RecordsService.Query 的分页上限 1000 不适用于报表
        var items = QueryAll(filter);
        var lineGroups = items
            .GroupBy(x => x.LineId)
            .OrderBy(g => LineSortOrder(g.Key))
            .ThenBy(g => LineDisplayName(g.First()), StringComparer.Ordinal)
            .ToList();

        using var wb = new XLWorkbook();
        var wsOverview = wb.Worksheets.Add("概览");
        var wsLine = wb.Worksheets.Add("线体汇总");
        var wsDetail = wb.Worksheets.Add("问题明细");
        var wsOpen = wb.Worksheets.Add("交接-未关闭");
        var wsPhoto = wb.Worksheets.Add("照片索引");

        var now = TimeUtil.ServerLocalIso(DateTimeOffset.UtcNow);
        var total = items.Count;
        var closed = items.Count(x => x.Status == "closed");
        var open = items.Count(x => x.Status == "open");

        // 概览
        wsOverview.Cell(1, 1).Value = "焊装现场问题台账报表";
        wsOverview.Cell(1, 1).Style.Font.Bold = true;
        wsOverview.Cell(1, 1).Style.Font.FontSize = 16;
        wsOverview.Cell(2, 1).Value = "报表类型"; wsOverview.Cell(2, 2).Value = reportType;
        wsOverview.Cell(3, 1).Value = "业务日期范围"; wsOverview.Cell(3, 2).Value = $"{filter.DateFrom ?? "不限"} ~ {filter.DateTo ?? "不限"}";
        wsOverview.Cell(4, 1).Value = "班次"; wsOverview.Cell(4, 2).Value = ShiftLabel(filter.ShiftId);
        wsOverview.Cell(5, 1).Value = "线体"; wsOverview.Cell(5, 2).Value = LineLabel(filter.LineId);
        wsOverview.Cell(6, 1).Value = "状态"; wsOverview.Cell(6, 2).Value = filter.Status ?? "全部";
        wsOverview.Cell(7, 1).Value = "生成时间"; wsOverview.Cell(7, 2).Value = now;
        wsOverview.Cell(8, 1).Value = "生成人"; wsOverview.Cell(8, 2).Value = generatedBy;
        wsOverview.Cell(9, 1).Value = "说明"; wsOverview.Cell(9, 2).Value = "统计截至生成时间；软删除记录默认不计入；线体按当前主数据归并（主数据已删除时回退记录快照名）；线体汇总的“工位数”为本期记录涉及的不同工位名称数。";
        wsOverview.Cell(11, 1).Value = "记录总数"; wsOverview.Cell(11, 2).Value = total;
        wsOverview.Cell(12, 1).Value = "已完成"; wsOverview.Cell(12, 2).Value = closed;
        wsOverview.Cell(13, 1).Value = "进行中"; wsOverview.Cell(13, 2).Value = open;
        wsOverview.Cell(15, 1).Value = "按班次统计"; wsOverview.Cell(15, 1).Style.Font.Bold = true;
        wsOverview.Cell(16, 1).Value = "班次"; wsOverview.Cell(16, 2).Value = "记录数"; wsOverview.Cell(16, 3).Value = "已完成"; wsOverview.Cell(16, 4).Value = "进行中";
        var row = 17;
        foreach (var g in items.GroupBy(x => x.ShiftName ?? x.ShiftId ?? "未归类").OrderBy(x => x.Key))
        {
            wsOverview.Cell(row, 1).Value = g.Key;
            wsOverview.Cell(row, 2).Value = g.Count();
            wsOverview.Cell(row, 3).Value = g.Count(x => x.Status == "closed");
            wsOverview.Cell(row, 4).Value = g.Count(x => x.Status == "open");
            row++;
        }
        row++;
        wsOverview.Cell(row, 1).Value = "按线体统计"; wsOverview.Cell(row, 1).Style.Font.Bold = true; row++;
        wsOverview.Cell(row, 1).Value = "线体"; wsOverview.Cell(row, 2).Value = "记录数"; wsOverview.Cell(row, 3).Value = "已完成"; wsOverview.Cell(row, 4).Value = "进行中"; row++;
        foreach (var g in lineGroups)
        {
            wsOverview.Cell(row, 1).Value = LineDisplayName(g.First());
            wsOverview.Cell(row, 2).Value = g.Count();
            wsOverview.Cell(row, 3).Value = g.Count(x => x.Status == "closed");
            wsOverview.Cell(row, 4).Value = g.Count(x => x.Status == "open");
            row++;
        }
        wsOverview.Columns().AdjustToContents();

        // 线体汇总
        var hdr = new[] { "线体", "工位数", "本期记录数", "已完成数", "进行中数", "照片数" };
        for (var i = 0; i < hdr.Length; i++) wsLine.Cell(1, i + 1).Value = hdr[i];
        StyleHeader(wsLine, hdr.Length);
        var lineRow = 2;
        foreach (var g in lineGroups)
        {
            wsLine.Cell(lineRow, 1).Value = LineDisplayName(g.First());
            wsLine.Cell(lineRow, 2).Value = g.Select(StationDisplayName).Where(n => n.Length > 0).Distinct(StringComparer.Ordinal).Count();
            wsLine.Cell(lineRow, 3).Value = g.Count();
            wsLine.Cell(lineRow, 4).Value = g.Count(x => x.Status == "closed");
            wsLine.Cell(lineRow, 5).Value = g.Count(x => x.Status == "open");
            wsLine.Cell(lineRow, 6).Value = g.Sum(x => x.PhotoCount);
            lineRow++;
        }
        wsLine.Columns().AdjustToContents();

        // 问题明细
        var detailHdr = new[] { "业务日期", "班次", "线体", "工位", "发生开始", "发生结束", "状态", "问题", "简单分析", "处理与解决", "照片数", "记录人", "来源", "记录ID", "版本", "是否重新归类" };
        for (var i = 0; i < detailHdr.Length; i++) wsDetail.Cell(1, i + 1).Value = detailHdr[i];
        StyleHeader(wsDetail, detailHdr.Length);
        var d = 2;
        foreach (var r in items.OrderBy(x => x.OccurredStart))
        {
            wsDetail.Cell(d, 1).Value = r.BusinessDate ?? "";
            wsDetail.Cell(d, 2).Value = r.ShiftName ?? "";
            wsDetail.Cell(d, 3).Value = LineDisplayName(r);
            wsDetail.Cell(d, 4).Value = StationDisplayName(r);
            wsDetail.Cell(d, 5).Value = ToLocalText(r.OccurredStart);
            wsDetail.Cell(d, 6).Value = ToLocalText(r.OccurredEnd);
            wsDetail.Cell(d, 7).Value = r.Status == "closed" ? "已完成" : "进行中";
            wsDetail.Cell(d, 8).Value = r.Problem;
            wsDetail.Cell(d, 9).Value = r.Analysis;
            wsDetail.Cell(d, 10).Value = r.Resolution;
            wsDetail.Cell(d, 11).Value = r.PhotoCount;
            wsDetail.Cell(d, 12).Value = r.OperatorLabel ?? "";
            wsDetail.Cell(d, 13).Value = SourceLabel(r.Source);
            wsDetail.Cell(d, 14).Value = r.Id;
            wsDetail.Cell(d, 15).Value = r.Version;
            wsDetail.Cell(d, 16).Value = r.ClassificationOverridden ? "是" : "";
            wsDetail.Cell(d, 8).Style.Alignment.WrapText = true;
            wsDetail.Cell(d, 9).Style.Alignment.WrapText = true;
            wsDetail.Cell(d, 10).Style.Alignment.WrapText = true;
            d++;
        }
        wsDetail.SheetView.FreezeRows(1);
        if (d > 2) wsDetail.Range(1, 1, d - 1, detailHdr.Length).SetAutoFilter();
        wsDetail.Column(8).Width = 40; wsDetail.Column(9).Width = 32; wsDetail.Column(10).Width = 32;
        wsDetail.Column(1).Width = 12; wsDetail.Column(2).Width = 8; wsDetail.Column(3).Width = 12; wsDetail.Column(4).Width = 14;
        wsDetail.Column(5).Width = 18; wsDetail.Column(6).Width = 18; wsDetail.Column(14).Width = 38;

        // 交接/未关闭
        var openHdr = new[] { "线体", "工位", "发生开始", "当前状态", "问题", "最后处理进展", "记录人" };
        for (var i = 0; i < openHdr.Length; i++) wsOpen.Cell(1, i + 1).Value = openHdr[i];
        StyleHeader(wsOpen, openHdr.Length);
        var o = 2;
        foreach (var r in items.Where(x => x.Status == "open").OrderBy(x => x.OccurredStart))
        {
            wsOpen.Cell(o, 1).Value = LineDisplayName(r);
            wsOpen.Cell(o, 2).Value = StationDisplayName(r);
            wsOpen.Cell(o, 3).Value = ToLocalText(r.OccurredStart);
            wsOpen.Cell(o, 4).Value = "进行中";
            wsOpen.Cell(o, 5).Value = r.Problem;
            wsOpen.Cell(o, 6).Value = string.IsNullOrWhiteSpace(r.Resolution) ? r.Analysis : r.Resolution;
            wsOpen.Cell(o, 7).Value = r.OperatorLabel ?? "";
            o++;
        }
        wsOpen.Columns().AdjustToContents();

        // 照片索引
        var photoHdr = new[] { "记录ID", "线体", "工位", "照片ID", "拍摄时间", "来源", "照片链接" };
        for (var i = 0; i < photoHdr.Length; i++) wsPhoto.Cell(1, i + 1).Value = photoHdr[i];
        StyleHeader(wsPhoto, photoHdr.Length);
        var p = 2;
        foreach (var r in items)
        {
            foreach (var ph in r.Photos ?? new())
            {
                wsPhoto.Cell(p, 1).Value = r.Id;
                wsPhoto.Cell(p, 2).Value = LineDisplayName(r);
                wsPhoto.Cell(p, 3).Value = StationDisplayName(r);
                wsPhoto.Cell(p, 4).Value = ph.Id;
                wsPhoto.Cell(p, 5).Value = ToLocalText(ph.CapturedAt);
                wsPhoto.Cell(p, 6).Value = SourceLabel(ph.Source);
                wsPhoto.Cell(p, 7).SetValue($"photos/{ph.Sha256}");
                p++;
            }
        }
        wsPhoto.Columns().AdjustToContents();

        if (!string.IsNullOrWhiteSpace(aiSummary))
        {
            var wsAi = wb.Worksheets.Add("AI 辅助摘要");
            wsAi.Cell(1, 1).Value = "AI 生成，需人工复核";
            wsAi.Cell(1, 1).Style.Font.Bold = true;
            wsAi.Cell(3, 1).Value = aiSummary;
            wsAi.Cell(3, 1).Style.Alignment.WrapText = true;
            wsAi.Column(1).Width = 110;
        }

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        var fileName = $"焊装问题台账_{filter.DateFrom ?? "不限"}_{filter.DateTo ?? "不限"}_{ShiftLabel(filter.ShiftId)}_{LineLabel(filter.LineId)}.xlsx";
        return (ms.ToArray(), fileName);
    }

    /// <summary>
    /// 按「故障记录汇报表」模板导出：固定按业务日期/班次分页；<paramref name="splitByLine"/> 开启时每条线体单独一个 Excel
    /// （多条线体时打包为 zip），关闭时所有线体合并为一本总表（仍按天分页）。
    /// </summary>
    public (byte[] Content, string FileName, string ContentType) GenerateFaultExcel(RecordFilter filter, string generatedBy, bool splitByLine)
    {
        var items = QueryAll(filter);
        var dateTag = $"{filter.DateFrom ?? "不限"}_{filter.DateTo ?? "不限"}";
        var categories = _master.GetOwnershipOptions().Select(x => x.Name).ToList();
        var note = BuildFaultNote(filter, generatedBy);

        FaultReportExcel.Options MakeOptions(string titlePrefix) => new()
        {
            TitlePrefix = titlePrefix,
            Note = note,
            Categories = categories
        };

        if (!splitByLine)
        {
            var lineName = string.IsNullOrWhiteSpace(filter.LineId) ? null : FindLineName(filter.LineId);
            var content = FaultReportExcel.Build(items, MakeOptions(lineName ?? "焊装现场问题"));
            var tag = lineName != null ? SafeFileName(lineName) : "全部线体";
            return (content, $"故障记录汇报表_{tag}_{dateTag}.xlsx", FaultReportExcel.XlsxContentType);
        }

        var lineGroups = items
            .GroupBy(x => x.LineId ?? "")
            .OrderBy(g => LineSortOrder(g.Key))
            .Select(g => new
            {
                LineId = g.Key,
                LineName = ResolveLineName(g.Key, g.First().LineNameSnapshot),
                Records = g.ToList()
            })
            .ToList();

        if (lineGroups.Count == 0)
        {
            var lineName = string.IsNullOrWhiteSpace(filter.LineId) ? null : FindLineName(filter.LineId);
            var content = FaultReportExcel.Build(items, MakeOptions(lineName ?? "焊装现场问题"));
            var tag = lineName != null ? SafeFileName(lineName) : "全部线体";
            return (content, $"故障记录汇报表_{tag}_{dateTag}.xlsx", FaultReportExcel.XlsxContentType);
        }

        if (lineGroups.Count == 1)
        {
            var only = lineGroups[0];
            var content = FaultReportExcel.Build(only.Records, MakeOptions(only.LineName));
            return (content, $"故障记录汇报表_{SafeFileName(only.LineName)}_{dateTag}.xlsx", FaultReportExcel.XlsxContentType);
        }

        using var zipMs = new MemoryStream();
        using (var zip = new ZipArchive(zipMs, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var g in lineGroups)
            {
                var content = FaultReportExcel.Build(g.Records, MakeOptions(g.LineName));
                var entry = zip.CreateEntry($"故障记录汇报表_{SafeFileName(g.LineName)}_{dateTag}.xlsx", CompressionLevel.Optimal);
                using var es = entry.Open();
                es.Write(content, 0, content.Length);
            }
        }
        return (zipMs.ToArray(), $"故障记录汇报表_按线体_{dateTag}.zip", FaultReportExcel.ZipContentType);
    }

    private List<RecordRow> QueryAll(RecordFilter filter)
    {
        const int pageSize = 1000;
        var f = new RecordFilter
        {
            DateFrom = filter.DateFrom,
            DateTo = filter.DateTo,
            ShiftId = filter.ShiftId,
            LineId = filter.LineId,
            StationId = filter.StationId,
            Station = filter.Station,
            Status = filter.Status,
            Keyword = filter.Keyword,
            IncludeDeleted = filter.IncludeDeleted,
            Page = 1,
            PageSize = pageSize,
            SortBy = "occurred_start",
            SortDir = "asc"
        };
        var all = new List<RecordRow>();
        while (true)
        {
            var res = _records.Query(f);
            all.AddRange(res.Items);
            if (res.Items.Count < pageSize || all.Count >= res.Total) break;
            f.Page++;
        }
        return all;
    }

    private string? FindLineName(string? lineId)
    {
        if (string.IsNullOrWhiteSpace(lineId)) return null;
        return _master.GetLines(includeInactive: true).FirstOrDefault(x => x.Id == lineId)?.Name;
    }

    private string ResolveLineName(string lineId, string? snapshot)
    {
        var master = FindLineName(lineId);
        if (!string.IsNullOrWhiteSpace(master)) return master;
        if (!string.IsNullOrWhiteSpace(snapshot)) return snapshot;
        return string.IsNullOrWhiteSpace(lineId) ? "未指定线体" : lineId;
    }

    // 报表内显示统一使用当前主数据名称（QueryAll 返回的 LineName / StationName），主数据缺失时才回退历史快照。
    private string LineDisplayName(RecordRow r)
        => !string.IsNullOrWhiteSpace(r.LineName) ? r.LineName!.Trim() : ResolveLineName(r.LineId, r.LineNameSnapshot);

    private static string StationDisplayName(RecordRow r)
        => !string.IsNullOrWhiteSpace(r.StationName) ? r.StationName!.Trim()
            : (!string.IsNullOrWhiteSpace(r.StationNameSnapshot) ? r.StationNameSnapshot!.Trim() : (r.StationId ?? "").Trim());

    private int LineSortOrder(string lineId)
    {
        var lines = _master.GetLines(includeInactive: true);
        var idx = lines.FindIndex(x => x.Id == lineId);
        return idx >= 0 ? idx : int.MaxValue;
    }

    private string BuildFaultNote(RecordFilter filter, string generatedBy)
    {
        var now = TimeUtil.ToServerLocal(DateTimeOffset.UtcNow).ToString("yyyy-MM-dd HH:mm");
        var status = string.IsNullOrWhiteSpace(filter.Status) ? "全部" : filter.Status == "closed" ? "已完成" : "进行中";
        var conditions = new List<string>
        {
            $"业务日期 {filter.DateFrom ?? "不限"} ~ {filter.DateTo ?? "不限"}",
            $"班次 {ShiftLabel(filter.ShiftId)}",
            $"线体 {LineLabel(filter.LineId)}",
            $"状态 {status}"
        };
        if (!string.IsNullOrWhiteSpace(filter.Station)) conditions.Add($"工位 {filter.Station}");
        if (!string.IsNullOrWhiteSpace(filter.Keyword)) conditions.Add($"关键字 {filter.Keyword}");
        return string.Join("\n", new[]
        {
            "说明：",
            $"1. 本表由焊装现场问题台账系统自动生成；生成时间：{now}；生成人：{generatedBy}。",
            $"2. 筛选条件：{string.Join("；", conditions)}；软删除记录不计入。",
            "3. 每行对应一条台账记录（频次为 1）；“影响时间”单位为分钟，按记录的发生开始/结束时间计算；未填写结束时间的记录留空。",
            "4. “状态”“类别”支持下拉选择，“类别”取自问题归属主数据；“当日总生产时间（小时）”“单班总产量（台）”请按现场实际填写，开动率自动计算。"
        });
    }

    private static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = name.Trim().Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray();
        var result = new string(chars).Trim();
        return result.Length == 0 ? "未命名" : result;
    }

    private void StyleHeader(IXLWorksheet ws, int columns)
    {
        var range = ws.Range(1, 1, 1, columns);
        range.Style.Font.Bold = true;
        range.Style.Fill.BackgroundColor = XLColor.FromHtml("#217346");
        range.Style.Font.FontColor = XLColor.White;
    }

    private string ShiftLabel(string? shiftId)
    {
        if (string.IsNullOrWhiteSpace(shiftId)) return "全部班次";
        var s = _master.GetShifts().FirstOrDefault(x => x.Id == shiftId);
        return s?.Name ?? shiftId;
    }

    private string LineLabel(string? lineId)
    {
        if (string.IsNullOrWhiteSpace(lineId)) return "全部线体";
        var l = _master.GetLines(includeInactive: true).FirstOrDefault(x => x.Id == lineId);
        return l?.Name ?? lineId;
    }

    public static string SourceLabel(string? source) => source switch
    {
        "mobile" => "手机",
        "pc_manual" => "PC 手工",
        "pc_import_photo" => "PC 补录照片",
        "camera" => "相机",
        "album" => "相册",
        _ => source ?? ""
    };

    private static string ToLocalText(string? utcIso)
    {
        if (string.IsNullOrWhiteSpace(utcIso)) return "";
        if (!TimeUtil.TryParseIso(utcIso, out var dto)) return utcIso;
        return TimeUtil.ToServerLocal(dto).ToString("yyyy-MM-dd HH:mm");
    }
}

using ClosedXML.Excel;
using ClosedXML.Excel.Drawings;
using ProblemLedger.Server.Domain;

namespace ProblemLedger.Server.Services;

/// <summary>
/// 「故障记录汇报表」Excel 生成器：每个业务日期/班次/线体单独一页（不同线体的故障信息解耦成独立页），版式与现场提供的模板一致。
/// </summary>
public static class FaultReportExcel
{
    public const string XlsxContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    private const int MinDataRows = 16;
    private const int ColumnCount = 10;
    private const string LogoResourceName = "Templates/logo.jpg";
    private const string UnknownDate = "未分类";
    private const string UnassignedLine = "未指定线体";

    private static readonly XLColor HighlightFill = XLColor.FromHtml("#C6D9F1");
    private static readonly XLColor LabelRed = XLColor.FromHtml("#C00000");
    private static readonly string[] DefaultCategories = { "机械故障", "电气故障", "机器人故障", "板件原因", "人为故障", "吃饭+休息", "其他" };
    private static readonly string[] StatusOptions = { "已完成", "已完成待验证", "未完成" };
    private static readonly string[] Headers = { "序号", "区域", "故障现象", "处理方法", "原因描述", "频次", "影响时间", "状态", "类别", "备注" };
    private static readonly double[] ColumnWidths = { 4.8, 10.6, 41.9, 23.1, 33.3, 6.5, 9.0, 12.8, 12.1, 12.0 };
    private static readonly byte[] LogoBytes = LoadLogo();

    public sealed class Options
    {
        public string TitlePrefix { get; init; } = "焊装现场问题";
        public string Note { get; init; } = "";
        public IReadOnlyList<string> Categories { get; init; } = DefaultCategories;
        /// <summary>主数据线体 ID 顺序（同一日期/班次内按该顺序排页；未列出的线体排在最后按名称排序）。</summary>
        public IReadOnlyList<string> LineOrder { get; init; } = Array.Empty<string>();
    }

    public static byte[] Build(IReadOnlyList<RecordRow> records, Options options)
    {
        using var wb = new XLWorkbook();
        var categories = NormalizeCategories(options.Categories, records);
        var groups = GroupSheets(records, options);

        if (groups.Count == 0)
        {
            var ws = wb.Worksheets.Add("无记录");
            FillSheet(ws, TitlePrefixOf(options) + "故障记录表", Array.Empty<RecordRow>(), categories, options.Note);
        }
        else
        {
            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var g in groups)
            {
                var ws = wb.Worksheets.Add(UniqueSheetName(g.Key, g.LineName, usedNames));
                FillSheet(ws, TitleFor(g.Key, g.LineName, options), g.Records, categories, options.Note);
            }
        }

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private static List<SheetGroup> GroupSheets(IReadOnlyList<RecordRow> records, Options options)
    {
        var groups = records
            .GroupBy(r => new SheetKey(DateKey(r), (r.ShiftName ?? "").Trim(), LineKeyOf(r)))
            .Select(g =>
            {
                var ordered = g.OrderBy(SortKey, StringComparer.Ordinal).ToList();
                return new SheetGroup(g.Key, LineNameOf(ordered), ordered);
            })
            .ToList();
        if (groups.Count == 0) return groups;

        // 页序：先按业务日期/班次（同一日期班次取最早记录时间），再按主数据线体顺序，最后按线体名称
        var shiftRank = groups
            .GroupBy(g => g.Key.ShiftOrderKey, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Min(x => SortKey(x.Records[0])), StringComparer.Ordinal);
        var lineRank = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < options.LineOrder.Count; i++)
        {
            var id = (options.LineOrder[i] ?? "").Trim();
            if (id.Length > 0 && !lineRank.ContainsKey(id)) lineRank[id] = i;
        }
        return groups
            .OrderBy(g => shiftRank[g.Key.ShiftOrderKey], StringComparer.Ordinal)
            .ThenBy(g => lineRank.TryGetValue(g.Key.LineKey, out var idx) ? idx : int.MaxValue)
            .ThenBy(g => g.LineName, StringComparer.Ordinal)
            .ToList();
    }

    private static string TitleFor(SheetKey key, string lineName, Options options)
    {
        var prefix = lineName == UnassignedLine ? TitlePrefixOf(options) : lineName;
        var title = prefix + "故障记录表" + DateForTitle(key.DateKey);
        return key.ShiftName.Length > 0 ? title + key.ShiftName : title;
    }

    private static byte[] LoadLogo()
    {
        using var stream = typeof(FaultReportExcel).Assembly.GetManifestResourceStream(LogoResourceName);
        if (stream == null) return Array.Empty<byte>();
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    private static string TitlePrefixOf(Options options) => string.IsNullOrWhiteSpace(options.TitlePrefix) ? "焊装现场问题" : options.TitlePrefix.Trim();

    private static void FillSheet(IXLWorksheet ws, string title, IReadOnlyList<RecordRow> records, IReadOnlyList<string> categories, string note)
    {
        var dataRows = Math.Max(MinDataRows, records.Count);
        const int dataStart = 3;
        var dataEnd = dataStart + dataRows - 1;
        var totalsRow = dataEnd + 1;
        var summaryHeaderRow = totalsRow + 2;
        var summaryStart = summaryHeaderRow + 1;
        var summaryEnd = summaryStart + categories.Count - 1;
        var oeeRow = summaryEnd + 2;
        var oeeNoteRow = oeeRow + 1;
        var confirmRow = oeeNoteRow + 3;
        var noteStart = confirmRow + 1;
        var noteEnd = noteStart + 3;

        for (var c = 0; c < ColumnWidths.Length; c++) ws.Column(c + 1).Width = ColumnWidths[c];

        // 标题
        ws.Range(1, 1, 1, ColumnCount).Merge();
        ws.Cell(1, 1).Value = title;
        StyleGrid(ws.Range(1, 1, 1, ColumnCount));
        ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Cell(1, 1).Style.Font.FontSize = 14;
        ws.Row(1).Height = 35.25;

        // 表头
        for (var c = 0; c < Headers.Length; c++) ws.Cell(2, c + 1).Value = Headers[c];
        StyleGrid(ws.Range(2, 1, 2, ColumnCount));

        // 明细行（至少保留模板的 16 行）
        for (var i = 0; i < dataRows; i++)
        {
            var row = dataStart + i;
            ws.Cell(row, 1).FormulaA1 = "ROW()-2";
            if (i >= records.Count) continue;
            var r = records[i];
            SetText(ws.Cell(row, 2), string.IsNullOrWhiteSpace(r.StationName) ? (r.StationNameSnapshot ?? r.StationId) : r.StationName);
            SetText(ws.Cell(row, 3), r.Problem);
            SetText(ws.Cell(row, 4), r.Resolution);
            SetText(ws.Cell(row, 5), r.Analysis);
            ws.Cell(row, 6).Value = 1;
            var minutes = ImpactMinutes(r);
            if (minutes.HasValue) ws.Cell(row, 7).Value = minutes.Value;
            SetText(ws.Cell(row, 8), r.Status == "closed" ? "已完成" : "未完成");
            SetText(ws.Cell(row, 9), r.OwnershipName);
            SetText(ws.Cell(row, 10), TimeRangeText(r));
        }
        StyleGrid(ws.Range(dataStart, 1, dataEnd, ColumnCount));
        ws.Range(dataStart, 3, dataEnd, 5).Style.Alignment.WrapText = true;

        // 当日总生产时间 / 单班总产量（留空由现场填写）
        StyleGrid(ws.Range(totalsRow, 1, totalsRow, ColumnCount));
        ws.Range(totalsRow, 2, totalsRow, 3).Merge();
        ws.Range(totalsRow, 4, totalsRow, 5).Merge();
        ws.Range(totalsRow, 6, totalsRow, 7).Merge();
        ws.Range(totalsRow, 8, totalsRow, 10).Merge();
        ws.Cell(totalsRow, 2).Value = "当日总生产时间（小时）";
        ws.Cell(totalsRow, 6).Value = "单班总产量（台）";
        foreach (var (from, to) in new[] { (2, 3), (4, 5), (6, 7), (8, 10) })
            ws.Range(totalsRow, from, totalsRow, to).Style.Fill.BackgroundColor = HighlightFill;
        MakeHighlightLabel(ws.Cell(totalsRow, 2));
        MakeHighlightLabel(ws.Cell(totalsRow, 6));
        ws.Row(totalsRow).Height = 25.5;

        // 故障分类统计
        ws.Cell(summaryHeaderRow, 1).Value = "序号";
        ws.Cell(summaryHeaderRow, 2).Value = "故障分类";
        ws.Cell(summaryHeaderRow, 3).Value = "累计时间";
        ws.Cell(summaryHeaderRow, 4).Value = "比例";
        StyleGrid(ws.Range(summaryHeaderRow, 1, summaryHeaderRow, 4));
        StyleGrid(ws.Range(summaryStart, 1, summaryEnd, 4));
        ws.Range(summaryStart, 4, summaryEnd, 4).Style.NumberFormat.Format = "0.00%";
        for (var i = 0; i < categories.Count; i++)
        {
            var row = summaryStart + i;
            ws.Cell(row, 1).Value = i + 1;
            SetText(ws.Cell(row, 2), categories[i]);
            ws.Cell(row, 3).FormulaA1 = $"SUMIF(I{dataStart}:I{dataEnd},B{row},G{dataStart}:G{dataEnd})";
            ws.Cell(row, 4).FormulaA1 = $"IFERROR(C{row}/SUM($C${summaryStart}:$C${summaryEnd}),\"\")";
        }

        // 开动率（“吃饭+休息”“其他”不计入故障累计时间，与模板一致）
        var downtimeCells = new List<string>();
        for (var i = 0; i < categories.Count; i++)
        {
            if (!IsNonDowntimeCategory(categories[i])) downtimeCells.Add($"C{summaryStart + i}");
        }
        var downtimeExpr = downtimeCells.Count == 0 ? "0" : "SUM(" + string.Join(",", downtimeCells) + ")";
        StyleGrid(ws.Range(oeeRow, 2, oeeRow, 3));
        ws.Cell(oeeRow, 2).Value = "开动率";
        MakeHighlightLabel(ws.Cell(oeeRow, 2));
        ws.Cell(oeeRow, 3).FormulaA1 = $"IFERROR(((D{totalsRow}*60)-{downtimeExpr})/(D{totalsRow}*60),\"\")";
        ws.Cell(oeeRow, 3).Style.NumberFormat.Format = "0.00%";
        ws.Cell(oeeNoteRow, 2).Value = "开动率计算公式=（当日生产时间-故障累计时间）/当日生产时间";
        SetBaseFont(ws.Cell(oeeNoteRow, 2));

        // 生产班组确认
        ws.Cell(confirmRow, 5).Value = "生产班组确认";
        ws.Cell(confirmRow, 5).Style.Font.FontName = "宋体";
        ws.Cell(confirmRow, 5).Style.Font.FontSize = 11;
        ws.Cell(confirmRow, 5).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        ws.Cell(confirmRow, 5).Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;

        // 说明
        var noteRange = ws.Range(noteStart, 1, noteEnd, ColumnCount);
        noteRange.Merge();
        ws.Cell(noteStart, 1).Value = note;
        noteRange.Style.Font.FontName = "宋体";
        noteRange.Style.Font.FontSize = 11;
        noteRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Left;
        noteRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Top;
        noteRange.Style.Alignment.WrapText = true;
        noteRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        for (var r = noteStart; r <= noteEnd; r++) ws.Row(r).Height = 20;

        // 隐藏辅助列 + 下拉校验
        for (var i = 0; i < StatusOptions.Length; i++) ws.Cell(dataStart + i, 12).Value = StatusOptions[i];
        for (var i = 0; i < categories.Count; i++) ws.Cell(dataStart + i, 13).Value = categories[i];
        ws.Column(12).Hide();
        ws.Column(13).Hide();
        ws.Range(dataStart, 8, dataEnd, 8).CreateDataValidation()
            .List(ws.Range(dataStart, 12, dataStart + StatusOptions.Length - 1, 12), true);
        ws.Range(dataStart, 9, dataEnd, 9).CreateDataValidation()
            .List(ws.Range(dataStart, 13, dataStart + categories.Count - 1, 13), true);

        if (LogoBytes.Length > 0)
        {
            using var logo = new MemoryStream(LogoBytes);
            ws.AddPicture(logo, XLPictureFormat.Jpeg, "logo").MoveTo(ws.Cell(1, 1), 5, 6).WithSize(222, 61);
        }

        ws.PageSetup.PageOrientation = XLPageOrientation.Landscape;
        ws.PageSetup.PaperSize = XLPaperSize.A4Paper;
        ws.PageSetup.FitToPages(1, 0);
        ws.PageSetup.PrintAreas.Add(1, 1, noteEnd, ColumnCount);
    }

    private static void StyleGrid(IXLRange range)
    {
        range.Style.Font.FontName = "宋体";
        range.Style.Font.FontSize = 11;
        range.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        range.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        range.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        range.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
    }

    private static void SetBaseFont(IXLCell cell)
    {
        cell.Style.Font.FontName = "宋体";
        cell.Style.Font.FontSize = 11;
    }

    private static void MakeHighlightLabel(IXLCell cell)
    {
        cell.Style.Font.Bold = true;
        cell.Style.Font.FontColor = LabelRed;
        cell.Style.Fill.BackgroundColor = HighlightFill;
    }

    private static void SetText(IXLCell cell, string? text)
    {
        if (!string.IsNullOrEmpty(text)) cell.Value = text;
    }

    private static bool IsNonDowntimeCategory(string name)
    {
        var n = name.Trim();
        return n == "其他" || n.Contains("吃饭") || n.Contains("休息");
    }

    private static int? ImpactMinutes(RecordRow r)
    {
        if (!TimeUtil.TryParseIso(r.OccurredStart, out var start) || !TimeUtil.TryParseIso(r.OccurredEnd, out var end)) return null;
        var minutes = (end - start).TotalMinutes;
        if (minutes < 0) return null;
        return (int)Math.Round(minutes, MidpointRounding.AwayFromZero);
    }

    // 备注列写发生时间段 “HH:mm–HH:mm”（服务端本地时间）；未填结束时间只写开始时间
    private static string TimeRangeText(RecordRow r)
    {
        if (!TimeUtil.TryParseIso(r.OccurredStart, out var start)) return "";
        var startText = TimeUtil.ToServerLocal(start).ToString("HH:mm");
        if (!TimeUtil.TryParseIso(r.OccurredEnd, out var end)) return startText;
        return startText + "–" + TimeUtil.ToServerLocal(end).ToString("HH:mm");
    }

    private static List<string> NormalizeCategories(IReadOnlyList<string> master, IReadOnlyList<RecordRow> records)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in master)
        {
            var name = (c ?? "").Trim();
            if (name.Length > 0 && seen.Add(name)) list.Add(name);
        }
        foreach (var r in records)
        {
            var name = (r.OwnershipName ?? "").Trim();
            if (name.Length > 0 && seen.Add(name)) list.Add(name);
        }
        if (list.Count == 0)
        {
            foreach (var c in DefaultCategories) list.Add(c);
        }
        return list;
    }

    private static string DateKey(RecordRow r)
    {
        if (!string.IsNullOrWhiteSpace(r.BusinessDate)) return r.BusinessDate.Trim();
        if (TimeUtil.TryParseIso(r.OccurredStart, out var start)) return TimeUtil.ServerLocalDate(start).ToString("yyyy-MM-dd");
        return UnknownDate;
    }

    private static string DateForTitle(string dateKey) => dateKey == UnknownDate ? "" : dateKey.Replace('-', '.');

    private static string LineKeyOf(RecordRow r) => (r.LineId ?? "").Trim();

    // 线体按当前主数据名显示（记录里的 LineName 由查询按当前主线体名填充），主数据缺失才回退历史快照/ID。
    private static string LineNameOf(IReadOnlyList<RecordRow> records)
    {
        foreach (var r in records)
        {
            if (!string.IsNullOrWhiteSpace(r.LineName)) return r.LineName!.Trim();
        }
        foreach (var r in records)
        {
            if (!string.IsNullOrWhiteSpace(r.LineNameSnapshot)) return r.LineNameSnapshot!.Trim();
        }
        var lineId = LineKeyOf(records[0]);
        return lineId.Length > 0 ? lineId : UnassignedLine;
    }

    private static string SortKey(RecordRow r)
    {
        if (!string.IsNullOrWhiteSpace(r.OccurredStart) && TimeUtil.TryParseIso(r.OccurredStart, out var start))
            return TimeUtil.ToServerLocal(start).ToString("yyyy-MM-dd HH:mm:ss");
        return (r.BusinessDate ?? "") + " 00:00:00";
    }

    private static string UniqueSheetName(SheetKey key, string lineName, HashSet<string> used)
    {
        var raw = key.DateKey == UnknownDate ? "未分类" : key.DateKey.Replace('-', '.');
        if (key.ShiftName.Length > 0) raw += key.ShiftName;
        var rawLength = raw.Length;
        if (lineName.Length > 0)
        {
            // 页名上限 31 字：优先保留线体名，必要时截断线体名而不是丢掉线体标识
            var maxLineLength = Math.Max(1, 31 - rawLength - 1);
            raw += "-" + (lineName.Length > maxLineLength ? lineName[..maxLineLength] : lineName);
        }
        var name = SanitizeSheetName(raw);
        if (name.Length == 0) name = "Sheet";
        if (used.Add(name)) return name;
        for (var i = 2; ; i++)
        {
            var suffix = $"({i})";
            var candidate = (name.Length + suffix.Length > 31 ? name[..(31 - suffix.Length)] : name) + suffix;
            if (used.Add(candidate)) return candidate;
        }
    }

    private static string SanitizeSheetName(string raw)
    {
        var chars = raw.Trim().Select(ch => "[]:*?/\\".Contains(ch) ? '_' : ch).ToArray();
        var name = new string(chars).Trim().Trim('\'');
        return name.Length > 31 ? name[..31] : name;
    }

    private sealed record SheetGroup(SheetKey Key, string LineName, List<RecordRow> Records);

    private struct SheetKey : IEquatable<SheetKey>
    {
        public SheetKey(string dateKey, string shiftName, string lineKey)
        {
            DateKey = dateKey;
            ShiftName = shiftName;
            LineKey = lineKey;
        }

        public string DateKey { get; }
        public string ShiftName { get; }
        public string LineKey { get; }
        public string ShiftOrderKey => DateKey + "\u001F" + ShiftName;

        public bool Equals(SheetKey other) =>
            string.Equals(DateKey, other.DateKey, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(ShiftName, other.ShiftName, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(LineKey, other.LineKey, StringComparison.OrdinalIgnoreCase);

        public override bool Equals(object? obj) => obj is SheetKey other && Equals(other);
        public override int GetHashCode() =>
            HashCode.Combine(DateKey.ToUpperInvariant(), ShiftName.ToUpperInvariant(), LineKey.ToUpperInvariant());
    }
}

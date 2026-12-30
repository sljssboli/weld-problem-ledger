using System.Globalization;
using System.Text.RegularExpressions;

namespace ProblemLedger.Server.Domain;

/// <summary>
/// 文本台账（现场故障简报）内置解析规则。支持：
/// 分组标题“后地板白班 / 主线夜班”（可带日期），明细行“工位 问题 12:42-12:43（备注）”，
/// 以及“1:10开始，记录5分钟”时间写法和“记录人：xxx / 日期：yyyy-MM-dd”元信息行。
/// </summary>
public static class TextLedgerParser
{
    private static readonly Regex HeadingRegex = new(
        @"^(?<line>[^:：]+?)\s*(?<shift>白班|夜班)(?:\s*[（(]\s*(?<date>\d{4}[-/.]\d{1,2}[-/.]\d{1,2})\s*[)）])?\s*$",
        RegexOptions.Compiled);

    private static readonly Regex MetaDateRegex = new(
        @"^(?:业务)?日期\s*[:：]\s*(?<date>\d{4}[-/.]\d{1,2}[-/.]\d{1,2})\s*$",
        RegexOptions.Compiled);

    private static readonly Regex MetaOperatorRegex = new(
        @"^(?:记录人|记录人员)\s*[:：]\s*(?<name>.+)$",
        RegexOptions.Compiled);

    private static readonly Regex RangeTimeRegex = new(
        @"(?:(?<date>\d{4}[-/.]\d{1,2}[-/.]\d{1,2})\s*)?(?<!\d)(?<sh>\d{1,2})\s*[:：]\s*(?<sm>\d{2})\s*[-–—~～至到]\s*(?<eh>\d{1,2})\s*[:：]\s*(?<em>\d{2})(?!\d)",
        RegexOptions.Compiled);

    private static readonly Regex StartDurationRegex = new(
        @"(?:(?<date>\d{4}[-/.]\d{1,2}[-/.]\d{1,2})\s*)?(?<!\d)(?<sh>\d{1,2})\s*[:：]\s*(?<sm>\d{2})\s*开始(?:\s*[，,]?\s*(?:记录|持续|用时)?\s*(?<dur>\d+)\s*分钟)?",
        RegexOptions.Compiled);

    private static readonly Regex SingleTimeRegex = new(
        @"(?:(?<date>\d{4}[-/.]\d{1,2}[-/.]\d{1,2})\s*)?(?<!\d)(?<h>\d{1,2})\s*[:：]\s*(?<m>\d{2})(?!\d)",
        RegexOptions.Compiled);

    private static readonly Regex ParenRegex = new(@"[（(]([^（）()]*)[)）]", RegexOptions.Compiled);
    private static readonly Regex StationTokenRegex = new(@"^(?:[A-Za-z]+-?\d+|\d+[A-Za-z]+)[A-Za-z0-9]*$", RegexOptions.Compiled);
    private static readonly Regex LeadingStationRegex = new(@"^(?:[A-Za-z]+-?\d+|\d+[A-Za-z]+)[A-Za-z0-9]*", RegexOptions.Compiled);
    private static readonly Regex BulletRegex = new(@"^(?:[\-\*•·]|\d+[.、)])\s*", RegexOptions.Compiled);
    private static readonly Regex AnalysisKeywordRegex = new(@"分析|原因|变形|来料|毛刺|划伤|裂纹|缺件|漏件|尺寸|偏差|松动|偏移|不到位|导致", RegexOptions.Compiled);
    private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.Compiled);

    public static List<ParsedTextRecord> Parse(string text)
    {
        var records = new List<ParsedTextRecord>();
        var currentLine = "";
        var currentShift = "";
        var currentDate = "";
        var currentOperator = "";
        var rowNumber = 0;

        var normalized = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = normalized.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var rawLine = lines[i].Trim();
            if (rawLine.Length == 0) continue;
            var line = BulletRegex.Replace(rawLine, "").Trim();
            if (line.Length == 0) continue;

            var metaDate = MetaDateRegex.Match(line);
            if (metaDate.Success)
            {
                currentDate = NormalizeDate(metaDate.Groups["date"].Value);
                continue;
            }
            var metaOperator = MetaOperatorRegex.Match(line);
            if (metaOperator.Success)
            {
                currentOperator = metaOperator.Groups["name"].Value.Trim();
                continue;
            }

            if (!ContainsTime(line))
            {
                var heading = HeadingRegex.Match(line);
                if (heading.Success)
                {
                    var lineToken = heading.Groups["line"].Value.Trim();
                    if (lineToken.Length is > 0 and <= 20 && !Regex.IsMatch(lineToken, @"\d"))
                    {
                        currentLine = lineToken;
                        currentShift = heading.Groups["shift"].Value.Trim();
                        if (heading.Groups["date"].Success)
                            currentDate = NormalizeDate(heading.Groups["date"].Value);
                        continue;
                    }
                }
            }

            rowNumber++;
            records.Add(ParseItem(line, i + 1, rowNumber, currentLine, currentShift, currentDate, currentOperator));
        }
        return records;
    }

    private static ParsedTextRecord ParseItem(string rawLine, int sourceLine, int rowNumber,
        string lineToken, string shiftToken, string dateText, string operatorLabel)
    {
        var record = new ParsedTextRecord
        {
            RowNumber = rowNumber,
            SourceLine = sourceLine,
            RawText = rawLine,
            LineToken = lineToken,
            ShiftToken = shiftToken,
            BusinessDateText = dateText,
            OperatorLabel = operatorLabel
        };

        var notes = new List<string>();
        var work = ParenRegex.Replace(rawLine, m =>
        {
            var content = m.Groups[1].Value.Trim();
            if (content.Length > 0) notes.Add(content);
            return " ";
        });
        work = WhitespaceRegex.Replace(work, " ").Trim();

        var error = "";
        var range = RangeTimeRegex.Match(work);
        if (range.Success)
        {
            var sh = int.Parse(range.Groups["sh"].Value, CultureInfo.InvariantCulture);
            var sm = int.Parse(range.Groups["sm"].Value, CultureInfo.InvariantCulture);
            var eh = int.Parse(range.Groups["eh"].Value, CultureInfo.InvariantCulture);
            var em = int.Parse(range.Groups["em"].Value, CultureInfo.InvariantCulture);
            if (!ValidTime(sh, sm) || !ValidTime(eh, em))
            {
                error = "发生时间不合法（小时 0-23、分钟 0-59）";
            }
            else
            {
                record.StartTimeText = $"{sh:00}:{sm:00}";
                record.EndTimeText = $"{eh:00}:{em:00}";
                if (range.Groups["date"].Success)
                    record.DateText = NormalizeDate(range.Groups["date"].Value);
            }
            work = RemoveMatch(work, range);
        }
        else
        {
            var startDur = StartDurationRegex.Match(work);
            if (startDur.Success)
            {
                var sh = int.Parse(startDur.Groups["sh"].Value, CultureInfo.InvariantCulture);
                var sm = int.Parse(startDur.Groups["sm"].Value, CultureInfo.InvariantCulture);
                if (!ValidTime(sh, sm))
                {
                    error = "发生时间不合法（小时 0-23、分钟 0-59）";
                }
                else
                {
                    record.StartTimeText = $"{sh:00}:{sm:00}";
                    if (startDur.Groups["dur"].Success && int.TryParse(startDur.Groups["dur"].Value, out var dur) && dur > 0)
                    {
                        var endTotal = sh * 60 + sm + dur;
                        var eh = (endTotal / 60) % 24;
                        var em = endTotal % 60;
                        record.EndTimeText = $"{eh:00}:{em:00}";
                    }
                    if (startDur.Groups["date"].Success)
                        record.DateText = NormalizeDate(startDur.Groups["date"].Value);
                }
                work = RemoveMatch(work, startDur);
            }
            else
            {
                var single = SingleTimeRegex.Match(work);
                if (single.Success)
                {
                    var h = int.Parse(single.Groups["h"].Value, CultureInfo.InvariantCulture);
                    var m = int.Parse(single.Groups["m"].Value, CultureInfo.InvariantCulture);
                    if (!ValidTime(h, m))
                        error = "发生时间不合法（小时 0-23、分钟 0-59）";
                    else
                    {
                        record.StartTimeText = $"{h:00}:{m:00}";
                        if (single.Groups["date"].Success)
                            record.DateText = NormalizeDate(single.Groups["date"].Value);
                    }
                    work = RemoveMatch(work, single);
                }
                else
                {
                    error = "缺少发生时间（请补充，如 12:42-12:43 或 1:10开始，记录5分钟）";
                }
            }
        }

        foreach (var note in notes)
            ApplyNote(note, record);

        work = WhitespaceRegex.Replace(work, " ").Trim().Trim('-', '–', '—', ':', '：', ',', '，', ';', '；', '|', ' ');

        if (work.Length > 0)
        {
            var parts = work.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && StationTokenRegex.IsMatch(parts[0]))
            {
                record.Station = parts[0];
                record.Problem = string.Join(" ", parts.Skip(1)).Trim();
            }
            else
            {
                var lead = LeadingStationRegex.Match(work);
                if (lead.Success)
                {
                    record.Station = lead.Value;
                    var rest = work[lead.Length..];
                    if (rest.Length == 0)
                        record.Problem = "";
                    else if (rest[0] is '_' or '-')
                        record.Problem = work;
                    else
                        record.Problem = rest.Trim();
                }
                else
                {
                    record.Problem = work;
                }
            }
        }

        if (record.Station.Length == 0)
            error = AppendError(error, "无法识别工位（请以工位编号开头，如 RF170APC PX03检测故障）");
        if (record.Problem.Length == 0)
            error = AppendError(error, "缺少问题描述");

        record.Error = error;
        return record;
    }

    private static void ApplyNote(string note, ParsedTextRecord record)
    {
        var n = note.Trim();
        if (n.Length == 0) return;

        if (n is "已完成" or "已关闭" or "closed")
        {
            record.Status = "closed";
            return;
        }
        if (n is "进行中" or "未完成" or "处理中" or "open")
        {
            record.Status = "open";
            return;
        }

        var kv = Regex.Match(n, @"^(?<k>问题归属|归属|简单分析|分析|处理与解决|处理过程|处理方法|处理|解决|记录人|记录人员)\s*[:：]\s*(?<v>.+)$");
        if (kv.Success)
        {
            var key = kv.Groups["k"].Value;
            var value = kv.Groups["v"].Value.Trim();
            if (key is "问题归属" or "归属")
                record.OwnershipToken = value;
            else if (key is "记录人" or "记录人员")
                record.OperatorLabel = value;
            else if (key is "简单分析" or "分析")
                record.Analysis = JoinNote(record.Analysis, value);
            else
                record.Resolution = JoinNote(record.Resolution, value);
            return;
        }

        if (AnalysisKeywordRegex.IsMatch(n))
            record.Analysis = JoinNote(record.Analysis, n);
        else
            record.Resolution = JoinNote(record.Resolution, n);
    }

    private static string JoinNote(string existing, string value)
        => existing.Length == 0 ? value : existing + "；" + value;

    private static string AppendError(string existing, string error)
        => existing.Length == 0 ? error : existing + "；" + error;

    private static bool ContainsTime(string line)
        => RangeTimeRegex.IsMatch(line) || StartDurationRegex.IsMatch(line) || SingleTimeRegex.IsMatch(line);

    private static bool ValidTime(int h, int m) => h is >= 0 and <= 23 && m is >= 0 and <= 59;

    private static string RemoveMatch(string text, Match match)
        => text[..match.Index] + " " + text[(match.Index + match.Length)..];

    public static string NormalizeDate(string text)
    {
        var t = (text ?? "").Trim();
        var formats = new[] { "yyyy-M-d", "yyyy/M/d", "yyyy.M.d", "yyyy-MM-dd", "yyyy/MM/dd", "yyyy.MM.dd" };
        if (DateTime.TryParseExact(t, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            return dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return t;
    }
}

public sealed class ParsedTextRecord
{
    public int RowNumber { get; set; }
    public int SourceLine { get; set; }
    public string RawText { get; set; } = "";
    public string LineToken { get; set; } = "";
    public string ShiftToken { get; set; } = "";
    public string Station { get; set; } = "";
    public string Problem { get; set; } = "";
    public string Analysis { get; set; } = "";
    public string Resolution { get; set; } = "";
    public string OwnershipToken { get; set; } = "";
    public string OperatorLabel { get; set; } = "";
    public string Status { get; set; } = "open";
    public string StartTimeText { get; set; } = "";
    public string EndTimeText { get; set; } = "";
    /// <summary>分组标题/“日期：”元信息给出的业务日期（yyyy-MM-dd）。</summary>
    public string BusinessDateText { get; set; } = "";
    /// <summary>明细行内显式写的本地日期（如 2026-12-29 12:42），用于跨零点判断。</summary>
    public string DateText { get; set; } = "";
    public string Error { get; set; } = "";
}

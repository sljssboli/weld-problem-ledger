using System.Globalization;
using System.Text.Json;
using Dapper;
using ProblemLedger.Server.Domain;
using ProblemLedger.Server.Infrastructure;

namespace ProblemLedger.Server.Services;

/// <summary>服务端预设工作流：把现场文本式故障简报解析为结构化台账记录（先预览，commit=true 才写库）。</summary>
public class TextLedgerWorkflowService
{
    public const int MaxTextLength = 20000;
    public const string RecordSource = "text_intake";

    private readonly Db _db;
    private readonly MasterDataService _master;
    private readonly RecordsService _records;
    private readonly AiService _ai;

    public TextLedgerWorkflowService(Db db, MasterDataService master, RecordsService records, AiService ai)
    {
        _db = db;
        _master = master;
        _records = records;
        _ai = ai;
    }

    public async Task<TextLedgerResult> RunAsync(TextLedgerInput input, string actorId, CancellationToken cancellationToken = default)
    {
        var text = (input.Text ?? "").Trim();
        if (text.Length == 0) throw ApiException.BadRequest("请输入要解析的故障文本。");
        if (text.Length > MaxTextLength) throw ApiException.BadRequest($"文本过长（最多 {MaxTextLength} 字），请分批补录。");

        var defaultBusinessDate = ResolveBusinessDate(input.BusinessDate);
        var defaultOperator = string.IsNullOrWhiteSpace(input.OperatorLabel) ? "文本补录" : input.OperatorLabel.Trim();
        var lines = _master.GetLines();
        var shifts = _master.GetShifts();
        var ownerships = _master.GetOwnershipOptions();
        var ruleSets = _master.GetShiftRuleSets();

        var result = new TextLedgerResult
        {
            Committed = input.Commit,
            BusinessDate = defaultBusinessDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            OperatorLabel = defaultOperator
        };

        List<ParsedTextRecord> parsed;
        var useAi = input.UseAi ?? !string.IsNullOrWhiteSpace(input.ProviderId);
        if (useAi)
        {
            var aiResult = await _ai.ExtractTextLedgerAsync(text, input.ProviderId, result.BusinessDate, defaultOperator, actorId, cancellationToken).ConfigureAwait(false);
            result.Provider = aiResult.Provider;
            result.Model = aiResult.Model;
            result.RunId = aiResult.RunId;
            if (aiResult.Status == "succeeded" && aiResult.Records.Count > 0)
            {
                result.ParseMode = "ai";
                parsed = MapAiRecords(aiResult.Records);
            }
            else if (input.AllowAiFallback)
            {
                result.ParseMode = "rules";
                var reason = aiResult.Status == "succeeded"
                    ? "AI 未解析出记录"
                    : (aiResult.Error ?? "AI 调用失败");
                result.Warnings.Add($"AI 解析失败（{reason}），已回退内置文本规则解析。");
                parsed = TextLedgerParser.Parse(text);
            }
            else
            {
                throw new ApiException(502, ErrorCodes.InternalError, aiResult.Error ?? "AI 解析失败。");
            }
        }
        else
        {
            result.ParseMode = "rules";
            parsed = TextLedgerParser.Parse(text);
        }

        if (parsed.Count == 0)
            throw ApiException.BadRequest("文本中没有可识别的故障行（示例：RF170APC PX03检测故障 12:42-12:43）。");

        var plans = new List<PlannedRow>();
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        var rowNumber = 0;

        foreach (var parsedRow in parsed)
        {
            rowNumber++;
            var row = new TextLedgerRow
            {
                Row = parsedRow.RowNumber > 0 ? parsedRow.RowNumber : rowNumber,
                SourceLine = parsedRow.SourceLine > 0 ? parsedRow.SourceLine : rowNumber,
                RawText = parsedRow.RawText ?? "",
                BusinessDate = string.IsNullOrWhiteSpace(parsedRow.BusinessDateText)
                    ? result.BusinessDate
                    : TextLedgerParser.NormalizeDate(parsedRow.BusinessDateText),
                Station = (parsedRow.Station ?? "").Trim(),
                Problem = (parsedRow.Problem ?? "").Trim(),
                Analysis = (parsedRow.Analysis ?? "").Trim(),
                Resolution = (parsedRow.Resolution ?? "").Trim(),
                Status = parsedRow.Status == "closed" ? "closed" : "open",
                OperatorLabel = string.IsNullOrWhiteSpace(parsedRow.OperatorLabel) ? defaultOperator : parsedRow.OperatorLabel.Trim()
            };

            var lineResolved = ResolveLine(parsedRow.LineToken, lines);
            row.LineId = lineResolved.LineId;
            row.LineName = lineResolved.LineName;
            var warnings = new List<string>();
            if (lineResolved.Warning != null) warnings.Add(lineResolved.Warning);

            var plan = new PlannedRow { Row = row };

            if (!DateOnly.TryParseExact(row.BusinessDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var rowBusinessDate))
            {
                MarkInvalid(row, $"日期无法识别：{row.BusinessDate}");
                plans.Add(plan);
                continue;
            }

            if (!string.IsNullOrWhiteSpace(parsedRow.Error))
            {
                MarkInvalid(row, parsedRow.Error);
                plans.Add(plan);
                continue;
            }
            if (string.IsNullOrWhiteSpace(parsedRow.StartTimeText))
            {
                MarkInvalid(row, "缺少发生时间（请补充，如 12:42-12:43 或 1:10开始，记录5分钟）");
                plans.Add(plan);
                continue;
            }

            var declaredShift = ResolveShiftToken(parsedRow.ShiftToken, shifts);
            if (!TryResolveTimes(rowBusinessDate, parsedRow.StartTimeText, parsedRow.EndTimeText, parsedRow.DateText,
                    declaredShift, shifts, ruleSets,
                    out var startUtc, out var endUtc, out var classification, out var timeWarning, out var timeError))
            {
                MarkInvalid(row, timeError ?? "发生时间无法识别");
                plans.Add(plan);
                continue;
            }

            row.BusinessDate = classification!.BusinessDate;
            row.ShiftId = classification.ShiftId;
            row.ShiftName = shifts.FirstOrDefault(s => string.Equals(s.Id, classification.ShiftId, StringComparison.OrdinalIgnoreCase))?.Name ?? classification.ShiftId;
            row.OccurredStart = TimeUtil.ServerLocalIso(startUtc);
            row.OccurredEnd = endUtc.HasValue ? TimeUtil.ServerLocalIso(endUtc.Value) : null;
            if (timeWarning != null) warnings.Add(timeWarning);

            var ownership = ResolveOwnership(parsedRow.OwnershipToken, $"{row.Problem} {row.Analysis} {row.Resolution} {row.RawText}", ownerships);
            row.OwnershipId = ownership.Id;
            row.OwnershipName = ownership.Name;
            if (ownership.Warning != null) warnings.Add(ownership.Warning);

            var inputForRecord = new RecordInput
            {
                Id = Guid.NewGuid().ToString(),
                ExpectedVersion = 0,
                LineId = row.LineId,
                StationId = row.Station,
                OwnershipId = row.OwnershipId,
                Problem = row.Problem,
                Analysis = row.Analysis,
                Resolution = row.Resolution,
                OccurredStart = TimeUtil.ToUtcIso(startUtc),
                OccurredEnd = endUtc.HasValue ? TimeUtil.ToUtcIso(endUtc.Value) : "",
                Status = row.Status,
                OperatorLabel = row.OperatorLabel,
                Source = RecordSource,
                AdminReason = string.IsNullOrWhiteSpace(input.Reason)
                    ? $"补录 {row.BusinessDate} 现场故障信息（{row.OperatorLabel}）"
                    : input.Reason.Trim()
            };

            var validation = RecordValidator.Validate(inputForRecord, 0);
            if (!validation.IsValid)
            {
                MarkInvalid(row, validation.FirstErrorMessage ?? "字段校验失败");
                plans.Add(plan);
                continue;
            }

            var startKey = TimeUtil.ToUtcIso(startUtc);
            var dupKey = $"{row.LineId}|{startKey}";
            if (!seenKeys.Add(dupKey))
            {
                row.Action = "skip";
                row.Message = "文本中重复的记录（同一线体、同一发生时间），已跳过";
                plans.Add(plan);
                continue;
            }

            var existing = FindDuplicate(row.LineId, startKey);
            if (existing != null)
            {
                row.Action = "skip";
                row.Message = $"台账中已存在同一线体、同一发生时间的记录（记录人：{existing.OperatorLabel ?? "—"}，编号：{ShortId(existing.Id)}），已跳过";
                plans.Add(plan);
                continue;
            }

            plan.Input = inputForRecord;
            row.Action = "import";
            row.Message = warnings.Count == 0 ? "" : "待导入（注意：" + string.Join("；", warnings) + "）";
            plans.Add(plan);
        }

        result.TotalRows = plans.Count;

        if (input.Commit)
        {
            foreach (var p in plans)
            {
                if (p.Row.Action != "import" || p.Input == null) continue;
                try
                {
                    _records.SaveFromAdmin(p.Input, actorId);
                    p.Row.Action = "imported";
                    p.Row.Message = "";
                }
                catch (ApiException ex)
                {
                    p.Row.Action = "failed";
                    p.Row.Message = "导入失败：" + ex.Message;
                }
                catch (Exception ex)
                {
                    p.Row.Action = "failed";
                    p.Row.Message = "导入失败：" + ex.Message;
                }
            }

            result.Rows = plans.Select(p => p.Row).ToList();
            result.Imported = result.Rows.Count(r => r.Action == "imported");
            result.Failed = result.Rows.Count(r => r.Action == "failed");
            result.Importable = result.Imported + result.Failed;
        }
        else
        {
            result.Rows = plans.Select(p => p.Row).ToList();
            result.Importable = result.Rows.Count(r => r.Action == "import");
        }

        result.Skipped = result.Rows.Count(r => r.Action == "skip");
        result.Invalid = result.Rows.Count(r => r.Action == "invalid");

        if (input.Commit)
        {
            using var conn = _db.Open();
            AuditService.Write(conn, null, "admin", actorId, "import.text_ledger", "import", null, null,
                JsonSerializer.Serialize(new
                {
                    parse_mode = result.ParseMode,
                    business_date = result.BusinessDate,
                    operator_label = result.OperatorLabel,
                    total_rows = result.TotalRows,
                    importable = result.Importable,
                    imported = result.Imported,
                    skipped = result.Skipped,
                    invalid = result.Invalid,
                    failed = result.Failed,
                    provider = result.Provider,
                    model = result.Model,
                    ai_run_id = result.RunId,
                    warnings = result.Warnings
                }),
                $"文本补录台账：共 {result.TotalRows} 条，导入 {result.Imported} 条（记录人：{result.OperatorLabel}）");
        }

        return result;
    }

    private static void MarkInvalid(TextLedgerRow row, string message)
    {
        row.Action = "invalid";
        row.Message = message;
    }

    private static string ShortId(string id) => id.Length > 8 ? id[..8] : id;

    private static DateOnly ResolveBusinessDate(string? input)
    {
        if (!string.IsNullOrWhiteSpace(input))
        {
            if (DateOnly.TryParseExact(input.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                return parsed;
            throw ApiException.BadRequest("business_date 格式应为 yyyy-MM-dd。");
        }
        var today = DateOnly.FromDateTime(TimeUtil.ToServerLocal(DateTimeOffset.UtcNow).DateTime);
        return today.AddDays(-1);
    }

    private static bool Eq(string? a, string? b) => string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);

    private sealed record LineResolution(string LineId, string LineName, string? Warning);

    private static LineResolution ResolveLine(string? token, List<Line> lines)
    {
        var t = (token ?? "").Trim();
        if (t.Length == 0) return new LineResolution("", "", null);
        var match = lines.FirstOrDefault(l => Eq(l.Name, t) || Eq(l.Code, t) || Eq(l.Id, t));
        if (match == null)
        {
            var tCore = t.TrimEnd('线');
            match = lines.FirstOrDefault(l =>
                l.Name.Contains(t, StringComparison.OrdinalIgnoreCase)
                || t.Contains(l.Name, StringComparison.OrdinalIgnoreCase)
                || string.Equals(l.Name.TrimEnd('线'), tCore, StringComparison.OrdinalIgnoreCase));
        }
        if (match != null) return new LineResolution(match.Id, match.Name, null);
        return new LineResolution("", t, $"线体「{t}」未在主数据中找到，按未指定线体导入");
    }

    private static Shift? ResolveShiftToken(string? token, List<Shift> shifts)
    {
        var t = (token ?? "").Trim();
        if (t.Length == 0) return null;
        var match = shifts.FirstOrDefault(s => Eq(s.Name, t) || Eq(s.Code, t) || Eq(s.Id, t));
        if (match != null) return match;
        if (t.Contains('白')) return shifts.FirstOrDefault(s => s.Name.Contains('白') || Eq(s.Code, "DAY"));
        if (t.Contains('夜')) return shifts.FirstOrDefault(s => s.Name.Contains('夜') || Eq(s.Code, "NIGHT"));
        return null;
    }

    private static bool TryParseHHmm(string text, out int hour, out int minute)
    {
        hour = 0;
        minute = 0;
        var parts = (text ?? "").Trim().Split(':', '：');
        if (parts.Length != 2) return false;
        if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out hour)) return false;
        if (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out minute)) return false;
        return hour is >= 0 and <= 23 && minute is >= 0 and <= 59;
    }

    private static DateTimeOffset ToUtc(DateOnly date, int minuteOfDay)
    {
        var local = DateTime.SpecifyKind(date.ToDateTime(TimeOnly.MinValue).AddMinutes(minuteOfDay), DateTimeKind.Unspecified);
        return new DateTimeOffset(local, TimeUtil.ServerTimeZone.GetUtcOffset(local)).ToUniversalTime();
    }

    private static bool TryResolveTimes(DateOnly rowBusinessDate, string startText, string endText, string dateText,
        Shift? declaredShift, List<Shift> shifts, List<ShiftRuleSet> ruleSets,
        out DateTimeOffset startUtc, out DateTimeOffset? endUtc, out ClassificationResult? classification,
        out string? warning, out string? error)
    {
        startUtc = default;
        endUtc = null;
        classification = null;
        warning = null;
        error = null;

        if (!TryParseHHmm(startText, out var startHour, out var startMinute))
        {
            error = $"发生开始时间无法识别：{startText}";
            return false;
        }
        var startMinutes = startHour * 60 + startMinute;

        DateOnly? explicitDate = null;
        if (!string.IsNullOrWhiteSpace(dateText))
        {
            if (DateOnly.TryParseExact(TextLedgerParser.NormalizeDate(dateText), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDate))
                explicitDate = parsedDate;
            else
            {
                error = $"日期无法识别：{dateText}";
                return false;
            }
        }

        var candidates = new List<DateOnly>();
        if (explicitDate.HasValue)
        {
            candidates.Add(explicitDate.Value);
        }
        else if (declaredShift != null)
        {
            var segment = FindSegment(declaredShift.Id, rowBusinessDate, ruleSets);
            if (segment != null && segment.StartMinute > segment.EndMinute && startMinutes < segment.EndMinute)
                candidates.Add(rowBusinessDate.AddDays(1));
            else
                candidates.Add(rowBusinessDate);
            candidates.Add(rowBusinessDate);
            candidates.Add(rowBusinessDate.AddDays(1));
        }
        else
        {
            candidates.Add(rowBusinessDate);
            candidates.Add(rowBusinessDate.AddDays(1));
        }

        ClassificationResult? accepted = null;
        DateTimeOffset acceptedStart = default;
        foreach (var date in candidates.Distinct())
        {
            var utc = ToUtc(date, startMinutes);
            var cls = ShiftRules.Classify(utc, ruleSets);
            if (cls == null) continue;
            var businessDateMatch = string.Equals(cls.BusinessDate, rowBusinessDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), StringComparison.Ordinal);
            var shiftMatch = declaredShift == null || string.Equals(cls.ShiftId, declaredShift.Id, StringComparison.OrdinalIgnoreCase);
            if (explicitDate.HasValue)
            {
                accepted = cls;
                acceptedStart = utc;
                if (declaredShift != null && !shiftMatch)
                {
                    var actualShiftName = shifts.FirstOrDefault(s => s.Id == cls.ShiftId)?.Name ?? cls.ShiftId;
                    warning = $"文本标注班次为「{declaredShift.Name}」，按发生时间实际归入「{actualShiftName}」";
                }
                break;
            }
            if (businessDateMatch && shiftMatch)
            {
                accepted = cls;
                acceptedStart = utc;
                break;
            }
            if (businessDateMatch && accepted == null && declaredShift == null)
            {
                accepted = cls;
                acceptedStart = utc;
            }
        }

        if (accepted == null)
        {
            var shiftLabel = declaredShift != null ? $"「{declaredShift.Name}」" : "";
            error = $"发生时间 {startText} 无法归入业务日期 {rowBusinessDate:yyyy-MM-dd} 的{shiftLabel}班次（请检查时间或班次规则）";
            return false;
        }
        if (declaredShift != null && !string.Equals(accepted.ShiftId, declaredShift.Id, StringComparison.OrdinalIgnoreCase) && warning == null && !explicitDate.HasValue)
        {
            var actualShiftName = shifts.FirstOrDefault(s => s.Id == accepted.ShiftId)?.Name ?? accepted.ShiftId;
            warning = $"文本标注班次为「{declaredShift.Name}」，按发生时间实际归入「{actualShiftName}」";
        }

        startUtc = acceptedStart;
        classification = accepted;

        if (!string.IsNullOrWhiteSpace(endText))
        {
            if (!TryParseHHmm(endText, out var endHour, out var endMinute))
            {
                error = $"发生结束时间无法识别：{endText}";
                return false;
            }
            var endMinutes = endHour * 60 + endMinute;
            var startLocalDate = DateOnly.FromDateTime(TimeUtil.ToServerLocal(startUtc).DateTime);
            DateOnly endLocalDate;
            if (endMinutes < startMinutes)
            {
                var segment = FindSegment(accepted.ShiftId, startLocalDate, ruleSets);
                var wraps = segment != null && segment.StartMinute > segment.EndMinute;
                var duration = 1440 - startMinutes + endMinutes;
                if (!wraps || duration > 16 * 60)
                {
                    error = "发生结束时间不得早于开始时间";
                    return false;
                }
                endLocalDate = startLocalDate.AddDays(1);
            }
            else
            {
                endLocalDate = startLocalDate;
            }
            var endUtcValue = ToUtc(endLocalDate, endMinutes);
            if (endUtcValue < startUtc)
            {
                error = "发生结束时间不得早于开始时间";
                return false;
            }
            endUtc = endUtcValue;
        }
        return true;
    }

    private static ShiftSegment? FindSegment(string shiftId, DateOnly date, List<ShiftRuleSet> ruleSets)
    {
        ShiftRuleSet? matched = null;
        foreach (var rs in ruleSets)
        {
            if (!DateOnly.TryParse(rs.EffectiveFrom, out var from)) continue;
            DateOnly? to = DateOnly.TryParse(rs.EffectiveTo, out var parsedTo) ? parsedTo : null;
            if (date < from) continue;
            if (to.HasValue && date > to.Value) continue;
            if (matched == null || string.CompareOrdinal(rs.EffectiveFrom, matched.EffectiveFrom) > 0) matched = rs;
        }
        return matched?.Segments.FirstOrDefault(s => string.Equals(s.ShiftId, shiftId, StringComparison.OrdinalIgnoreCase));
    }

    private sealed record OwnershipResolution(string Id, string Name, string? Warning);

    private static OwnershipResolution ResolveOwnership(string? token, string combinedText, List<OwnershipOption> options)
    {
        var explicitToken = (token ?? "").Trim();
        if (explicitToken.Length > 0)
        {
            var exact = options.FirstOrDefault(o => Eq(o.Name, explicitToken) || Eq(o.Code, explicitToken) || Eq(o.Id, explicitToken));
            if (exact != null) return new OwnershipResolution(exact.Id, exact.Name, null);
            var fuzzy = options.FirstOrDefault(o => o.Name.Contains(explicitToken, StringComparison.OrdinalIgnoreCase) || explicitToken.Contains(o.Name, StringComparison.OrdinalIgnoreCase));
            if (fuzzy != null) return new OwnershipResolution(fuzzy.Id, fuzzy.Name, null);
            return new OwnershipResolution("", "", $"问题归属「{explicitToken}」未匹配主数据，导入后需人工选择");
        }

        foreach (var option in options)
        {
            if (option.Name.Length >= 2 && combinedText.Contains(option.Name, StringComparison.OrdinalIgnoreCase))
                return new OwnershipResolution(option.Id, option.Name, null);
        }

        var inferred = InferOwnership(options, combinedText);
        if (inferred != null) return new OwnershipResolution(inferred.Id, inferred.Name, null);
        return new OwnershipResolution("", "", options.Count > 0 ? "问题归属未识别，导入后请人工选择" : null);
    }

    private static OwnershipOption? InferOwnership(List<OwnershipOption> options, string text)
    {
        OwnershipOption? ByNameFragment(string fragment)
            => options.FirstOrDefault(o => o.Name.Contains(fragment, StringComparison.OrdinalIgnoreCase));

        if (ContainsAny(text, "板件", "变形", "来料", "毛刺", "裂纹", "缺件", "漏件")) return ByNameFragment("板件");
        if (ContainsAny(text, "人为", "无人上件", "漏装", "操作")) return ByNameFragment("人为");
        if (ContainsAny(text, "机器人", "焊枪", "抓手")) return ByNameFragment("机器人");
        if (ContainsAny(text, "夹紧", "加紧", "风车", "超程", "气缸", "托盘", "定位", "机械")) return ByNameFragment("机械");
        if (ContainsAny(text, "传感器", "感应器", "信号", "开关", "线路", "电气", "电机", "检测")) return ByNameFragment("电气");
        return null;
    }

    private static bool ContainsAny(string text, params string[] keywords)
        => keywords.Any(k => text.Contains(k, StringComparison.OrdinalIgnoreCase));

    private sealed class ExistingRecord
    {
        public string Id { get; set; } = "";
        public string? OperatorLabel { get; set; }
    }

    private ExistingRecord? FindDuplicate(string lineId, string occurredStartUtc)
    {
        using var conn = _db.Open();
        return conn.QueryFirstOrDefault<ExistingRecord>(
            "SELECT id AS Id, operator_label AS OperatorLabel FROM records WHERE deleted_at IS NULL AND line_id=@lineId AND occurred_start=@start LIMIT 1",
            new { lineId, start = occurredStartUtc });
    }

    private static List<ParsedTextRecord> MapAiRecords(List<AiTextLedgerItem> items)
    {
        var list = new List<ParsedTextRecord>();
        var rowNo = 0;
        foreach (var item in items)
        {
            rowNo++;
            var rec = new ParsedTextRecord
            {
                RowNumber = rowNo,
                SourceLine = rowNo,
                RawText = (item.RawText ?? "").Trim(),
                LineToken = (item.Line ?? "").Trim(),
                ShiftToken = (item.Shift ?? "").Trim(),
                Station = (item.Station ?? "").Trim(),
                Problem = (item.Problem ?? "").Trim(),
                Analysis = (item.Analysis ?? "").Trim(),
                Resolution = (item.Resolution ?? "").Trim(),
                OwnershipToken = (item.Ownership ?? "").Trim(),
                OperatorLabel = (item.OperatorLabel ?? "").Trim(),
                Status = NormalizeAiStatus(item.Status)
            };

            ExtractAiTime(item.OccurredStart, out var startHhmm, out var startDate);
            ExtractAiTime(item.OccurredEnd, out var endHhmm, out _);
            rec.StartTimeText = startHhmm;
            rec.EndTimeText = endHhmm;
            rec.DateText = !string.IsNullOrWhiteSpace(item.Date) ? TextLedgerParser.NormalizeDate(item.Date) : startDate;
            if (rec.StartTimeText.Length == 0)
                rec.Error = "缺少发生时间（请补充，如 12:42-12:43 或 1:10开始，记录5分钟）";
            else if (rec.Station.Length == 0)
                rec.Error = "无法识别工位（请以工位编号开头）";
            else if (rec.Problem.Length == 0)
                rec.Error = "缺少问题描述";
            list.Add(rec);
        }
        return list;
    }

    private static string NormalizeAiStatus(string? status)
    {
        var s = (status ?? "").Trim();
        return s switch
        {
            "closed" or "已完成" or "已关闭" => "closed",
            _ => "open"
        };
    }

    private static void ExtractAiTime(string? text, out string hhmm, out string date)
    {
        hhmm = "";
        date = "";
        var t = (text ?? "").Trim();
        if (t.Length == 0) return;
        var m = System.Text.RegularExpressions.Regex.Match(t,
            @"^(?:(?<date>\d{4}[-/.]\d{1,2}[-/.]\d{1,2})[T\s]+)?(?<h>\d{1,2})\s*[:：]\s*(?<m>\d{2})");
        if (!m.Success) return;
        var h = int.Parse(m.Groups["h"].Value, CultureInfo.InvariantCulture);
        var mm = int.Parse(m.Groups["m"].Value, CultureInfo.InvariantCulture);
        if (h is < 0 or > 23 || mm is < 0 or > 59) return;
        hhmm = $"{h:00}:{mm:00}";
        if (m.Groups["date"].Success) date = TextLedgerParser.NormalizeDate(m.Groups["date"].Value);
    }
}

public sealed class TextLedgerInput
{
    public string Text { get; set; } = "";
    public string? BusinessDate { get; set; }
    public string? OperatorLabel { get; set; }
    public bool? UseAi { get; set; }
    public string? ProviderId { get; set; }
    public bool Commit { get; set; }
    public string? Reason { get; set; }
    public bool AllowAiFallback { get; set; } = true;
}

public sealed class TextLedgerRow
{
    public int Row { get; set; }
    public int SourceLine { get; set; }
    public string RawText { get; set; } = "";
    public string? BusinessDate { get; set; }
    public string? ShiftId { get; set; }
    public string? ShiftName { get; set; }
    public string LineId { get; set; } = "";
    public string LineName { get; set; } = "";
    public string Station { get; set; } = "";
    public string Problem { get; set; } = "";
    public string Analysis { get; set; } = "";
    public string Resolution { get; set; } = "";
    public string OwnershipId { get; set; } = "";
    public string? OwnershipName { get; set; }
    public string? OccurredStart { get; set; }
    public string? OccurredEnd { get; set; }
    public string Status { get; set; } = "open";
    public string OperatorLabel { get; set; } = "";
    public string Action { get; set; } = "import";
    public string Message { get; set; } = "";
}

public sealed class TextLedgerResult
{
    public bool Committed { get; set; }
    public string ParseMode { get; set; } = "rules";
    public string? Provider { get; set; }
    public string? Model { get; set; }
    public string? RunId { get; set; }
    public string BusinessDate { get; set; } = "";
    public string OperatorLabel { get; set; } = "";
    public int TotalRows { get; set; }
    public int Importable { get; set; }
    public int Imported { get; set; }
    public int Skipped { get; set; }
    public int Invalid { get; set; }
    public int Failed { get; set; }
    public List<string> Warnings { get; set; } = new();
    public List<TextLedgerRow> Rows { get; set; } = new();
}

internal sealed class PlannedRow
{
    public TextLedgerRow Row { get; init; } = new();
    public RecordInput? Input { get; set; }
}

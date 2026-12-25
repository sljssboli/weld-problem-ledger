namespace ProblemLedger.Server.Domain;

public class Shift
{
    public string Id { get; set; } = "";
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public int SortOrder { get; set; }
    public bool Active { get; set; }
}

public class ShiftSegment
{
    public string ShiftId { get; set; } = "";
    public int StartMinute { get; set; } // 0..1439
    public int EndMinute { get; set; }   // 0..1440, 跨零点时小于 StartMinute
    public bool Wraps { get; set; }
}

public class ShiftRuleSet
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string EffectiveFrom { get; set; } = ""; // yyyy-MM-dd
    public string? EffectiveTo { get; set; }
    public string CreatedAt { get; set; } = "";
    public List<ShiftSegment> Segments { get; set; } = new();
}

public record ClassificationResult(string BusinessDate, string ShiftId, string RuleSetId);

public static class ShiftRules
{
    /// <summary>
    /// 校验班次规则：00:00–24:00 必须被恰好覆盖，不重叠、无空档。
    /// </summary>
    public static string? Validate(ShiftRuleSet ruleSet, IReadOnlyCollection<Shift> shifts)
    {
        if (ruleSet.Segments.Count == 0) return "班次规则至少需要一个时间段。";
        var shiftIds = shifts.Where(s => s.Active).Select(s => s.Id).ToHashSet();
        var owner = new int[1440];
        for (var i = 0; i < 1440; i++) owner[i] = -1;

        for (var idx = 0; idx < ruleSet.Segments.Count; idx++)
        {
            var seg = ruleSet.Segments[idx];
            if (!shiftIds.Contains(seg.ShiftId)) return $"第 {idx + 1} 段关联的班次不存在或已停用。";
            if (seg.StartMinute < 0 || seg.StartMinute > 1439) return $"第 {idx + 1} 段开始分钟非法。";
            if (seg.EndMinute < 0 || seg.EndMinute > 1440) return $"第 {idx + 1} 段结束分钟非法。";
            if (seg.StartMinute == seg.EndMinute) return $"第 {idx + 1} 段时间长度为 0。";
            var wraps = seg.StartMinute > seg.EndMinute;
            for (var m = 0; m < 1440; m++)
            {
                var covered = wraps ? (m >= seg.StartMinute || m < seg.EndMinute) : (m >= seg.StartMinute && m < seg.EndMinute);
                if (!covered) continue;
                if (owner[m] != -1) return $"时间段在 {m / 60:00}:{m % 60:00} 存在重叠。";
                owner[m] = idx;
            }
        }
        for (var m = 0; m < 1440; m++)
        {
            if (owner[m] == -1) return $"班次规则在 {m / 60:00}:{m % 60:00} 存在空档，未能覆盖 24 小时。";
        }
        return null;
    }

    /// <summary>
    /// 按发生开始时间计算业务日期与班次。规则集按生效日期匹配：取 effective_from 不大于事件本地日期的最新一条。
    /// 跨零点时段的后半段归到班次开始日（前一天）。
    /// </summary>
    public static ClassificationResult? Classify(DateTimeOffset occurredStartUtc, IEnumerable<ShiftRuleSet> ruleSets)
    {
        var local = TimeUtil.ToServerLocal(occurredStartUtc);
        var localDate = DateOnly.FromDateTime(local.DateTime);
        var minute = local.Hour * 60 + local.Minute;

        ShiftRuleSet? matched = null;
        foreach (var rs in ruleSets)
        {
            if (!DateOnly.TryParse(rs.EffectiveFrom, out var from)) continue;
            if (effectiveToDate(rs) is { } to && localDate > to) continue;
            if (localDate < from) continue;
            if (matched == null || string.CompareOrdinal(rs.EffectiveFrom, matched.EffectiveFrom) > 0) matched = rs;
        }
        if (matched == null) return null;

        foreach (var seg in matched.Segments)
        {
            bool covered;
            if (seg.StartMinute < seg.EndMinute)
                covered = minute >= seg.StartMinute && minute < seg.EndMinute;
            else if (seg.StartMinute > seg.EndMinute)
                covered = minute >= seg.StartMinute || minute < seg.EndMinute;
            else
                continue;
            if (!covered) continue;

            var businessDate = localDate;
            if (seg.StartMinute > seg.EndMinute && minute < seg.EndMinute)
                businessDate = localDate.AddDays(-1);

            return new ClassificationResult(
                businessDate.ToString("yyyy-MM-dd"),
                seg.ShiftId,
                matched.Id);
        }
        return null;

        static DateOnly? effectiveToDate(ShiftRuleSet rs)
            => DateOnly.TryParse(rs.EffectiveTo, out var d) ? d : null;
    }
}

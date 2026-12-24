namespace ProblemLedger.Server.Domain;

public class ValidationOutcome
{
    public Dictionary<string, string> FieldErrors { get; } = new();
    public bool IsValid => FieldErrors.Count == 0;
    public string? FirstErrorMessage => FieldErrors.Count == 0 ? null : FieldErrors.First().Value;
}

public static class RecordValidator
{
    public const int MaxPhotos = 4;
    public const int MaxProblemLength = 4000;
    public const int MaxAnalysisLength = 4000;
    public const int MaxResolutionLength = 4000;
    public static readonly TimeSpan ClockSkewTolerance = TimeSpan.FromMinutes(2);

    public static ValidationOutcome Validate(RecordInput input, DateTimeOffset serverNow, int photoCount, int minHistoricalDays = 90)
    {
        var result = new ValidationOutcome();

        if (string.IsNullOrWhiteSpace(input.Id) || !Guid.TryParse(input.Id, out _))
            result.FieldErrors["id"] = "记录 ID 必须为 UUID。";

        if (string.IsNullOrWhiteSpace(input.Problem))
            result.FieldErrors["problem"] = "请填写问题描述，不能仅为空白。";
        else if (input.Problem.Length > MaxProblemLength)
            result.FieldErrors["problem"] = $"问题描述不能超过 {MaxProblemLength} 字。";

        if (input.Analysis?.Length > MaxAnalysisLength)
            result.FieldErrors["analysis"] = $"简单分析不能超过 {MaxAnalysisLength} 字。";
        if (input.Resolution?.Length > MaxResolutionLength)
            result.FieldErrors["resolution"] = $"处理过程与解决方式不能超过 {MaxResolutionLength} 字。";

        if (input.Status is not ("open" or "closed"))
            result.FieldErrors["status"] = "记录状态只能为 open 或 closed。";

        DateTimeOffset? start = null;
        DateTimeOffset? end = null;

        if (string.IsNullOrWhiteSpace(input.OccurredStart))
            result.FieldErrors["occurred_start"] = "请填写问题发生开始时间。";
        else if (!TimeUtil.TryParseIso(input.OccurredStart, out var parsedStart))
            result.FieldErrors["occurred_start"] = "发生开始时间格式不正确。";
        else
            start = parsedStart;

        if (!string.IsNullOrWhiteSpace(input.OccurredEnd))
        {
            if (!TimeUtil.TryParseIso(input.OccurredEnd, out var parsedEnd))
                result.FieldErrors["occurred_end"] = "发生结束时间格式不正确。";
            else
            {
                end = parsedEnd;
                if (start.HasValue && parsedEnd < start.Value)
                    result.FieldErrors["occurred_end"] = "发生结束时间不得早于开始时间。";
            }
        }

        if (photoCount > MaxPhotos)
            result.FieldErrors["photos"] = $"每条记录最多 {MaxPhotos} 张照片。";

        return result;
    }

    public static bool IsClockSkew(string? occurredStart, DateTimeOffset serverNow)
    {
        return TimeUtil.TryParseIso(occurredStart, out var parsed) && parsed > serverNow + ClockSkewTolerance;
    }
}

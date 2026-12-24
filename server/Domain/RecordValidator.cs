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

        if (string.IsNullOrWhiteSpace(input.LineId))
            result.FieldErrors["line_id"] = "请选择线体。";
        if (string.IsNullOrWhiteSpace(input.StationId))
            result.FieldErrors["station_id"] = "请选择工位。";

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
        {
            start = parsedStart;
            if (parsedStart > serverNow + ClockSkewTolerance)
                result.FieldErrors["occurred_start"] = $"发生开始时间晚于服务器当前时间（允许 2 分钟误差），请检查手机时钟。服务器时间：{TimeUtil.ServerLocalIso(serverNow)}";
            else if (parsedStart < serverNow.AddDays(-minHistoricalDays))
                result.FieldErrors["occurred_start"] = $"发生开始时间不能早于当前时间 {minHistoricalDays} 天。";
        }

        if (!string.IsNullOrWhiteSpace(input.OccurredEnd))
        {
            if (!TimeUtil.TryParseIso(input.OccurredEnd, out var parsedEnd))
                result.FieldErrors["occurred_end"] = "发生结束时间格式不正确。";
            else
            {
                end = parsedEnd;
                if (parsedEnd > serverNow + ClockSkewTolerance)
                    result.FieldErrors["occurred_end"] = $"发生结束时间晚于服务器当前时间（允许 2 分钟误差），请检查手机时钟。服务器时间：{TimeUtil.ServerLocalIso(serverNow)}";
                if (start.HasValue && parsedEnd < start.Value)
                    result.FieldErrors["occurred_end"] = "发生结束时间不得早于开始时间。";
            }
        }

        if (photoCount < 1)
            result.FieldErrors["photos"] = "至少需要 1 张照片。";
        if (photoCount > MaxPhotos)
            result.FieldErrors["photos"] = $"每条记录最多 {MaxPhotos} 张照片。";

        if (input.Status == "closed")
        {
            if (end == null)
                result.FieldErrors["occurred_end"] = "标记为已完成时必须填写发生结束时间。";
            if (string.IsNullOrWhiteSpace(input.Analysis))
                result.FieldErrors["analysis"] = "标记为已完成时必须填写简单分析。";
            if (string.IsNullOrWhiteSpace(input.Resolution))
                result.FieldErrors["resolution"] = "标记为已完成时必须填写处理过程与解决方式。";
        }

        return result;
    }

    public static bool IsClockSkew(string? occurredStart, DateTimeOffset serverNow)
    {
        return TimeUtil.TryParseIso(occurredStart, out var parsed) && parsed > serverNow + ClockSkewTolerance;
    }
}

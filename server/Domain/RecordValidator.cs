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
    public const int MaxStationLength = 100;

    /// <summary>
    /// 校验规则：“问题描述”“发生开始时间”“工位（自由文本）”必填；结束时间/线体/分析/处理过程/照片均为选填；
    /// 时间不校验当前时间（允许任意修改）；结束时间填写时不得早于开始时间。
    /// </summary>
    public static ValidationOutcome Validate(RecordInput input, int photoCount)
    {
        var result = new ValidationOutcome();

        if (string.IsNullOrWhiteSpace(input.Id) || !Guid.TryParse(input.Id, out _))
            result.FieldErrors["id"] = "记录 ID 必须为 UUID。";

        var station = input.StationId?.Trim() ?? "";
        if (station.Length == 0)
            result.FieldErrors["station_id"] = "请填写工位。";
        else if (station.Length > MaxStationLength)
            result.FieldErrors["station_id"] = $"工位不能超过 {MaxStationLength} 字。";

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
}

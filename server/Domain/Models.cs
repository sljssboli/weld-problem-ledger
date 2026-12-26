namespace ProblemLedger.Server.Domain;

public class Line
{
    public string Id { get; set; } = "";
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public int SortOrder { get; set; }
    public bool Active { get; set; } = true;
    public string CreatedAt { get; set; } = "";
    public string UpdatedAt { get; set; } = "";
}

public class Station
{
    public string Id { get; set; } = "";
    public string LineId { get; set; } = "";
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public int SortOrder { get; set; }
    public bool Active { get; set; } = true;
    public string CreatedAt { get; set; } = "";
    public string UpdatedAt { get; set; } = "";
}

public class OwnershipOption
{
    public string Id { get; set; } = "";
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public int SortOrder { get; set; }
    public bool Active { get; set; } = true;
    public string CreatedAt { get; set; } = "";
    public string UpdatedAt { get; set; } = "";
}

public class PhotoDto
{
    public string Id { get; set; } = "";
    public string RecordId { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long SizeBytes { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public string? CapturedAt { get; set; }
    public string Source { get; set; } = "camera";
    public string? UploadedAt { get; set; }
    public int SortOrder { get; set; }
    public string? DeletedAt { get; set; }
    public string? DeletedBy { get; set; }
    public string? DeleteReason { get; set; }
    public string? Mime { get; set; }
}

public class RecordRow
{
    public string Id { get; set; } = "";
    public string? BusinessDate { get; set; }
    public string? ShiftId { get; set; }
    public string? ShiftName { get; set; }
    public string? ShiftRuleSetId { get; set; }
    public string LineId { get; set; } = "";
    public string StationId { get; set; } = "";
    public string? LineNameSnapshot { get; set; }
    public string? StationNameSnapshot { get; set; }
    /// <summary>当前主数据线体名称（主数据行已不存在时回退历史快照/ID）；用于显示与报表统计归并。</summary>
    public string? LineName { get; set; }
    /// <summary>当前主数据工位名称（自由文本或主数据行已不存在时回退历史快照/ID）。</summary>
    public string? StationName { get; set; }
    public string OwnershipId { get; set; } = "";
    public string? OwnershipName { get; set; }
    public string Problem { get; set; } = "";
    public string Analysis { get; set; } = "";
    public string Resolution { get; set; } = "";
    public string? OccurredStart { get; set; }
    public string? OccurredEnd { get; set; }
    public string Status { get; set; } = "open";
    public string? OperatorLabel { get; set; }
    public string? DeviceId { get; set; }
    public string? DeviceName { get; set; }
    public string Source { get; set; } = "mobile";
    public int Version { get; set; }
    public bool ClassificationOverridden { get; set; }
    public string? OverrideReason { get; set; }
    public string? CreatedAtClient { get; set; }
    public string CreatedAtServer { get; set; } = "";
    public string UpdatedAtServer { get; set; } = "";
    public string? DeletedAt { get; set; }
    public string? DeletedBy { get; set; }
    public string? DeleteReason { get; set; }
    public bool AiAssisted { get; set; }
    public int PhotoCount { get; set; }
    public List<PhotoDto>? Photos { get; set; }
}

public class RecordInput
{
    public string Id { get; set; } = "";
    public int ExpectedVersion { get; set; }
    /// <summary>null = 请求未提供（更新时保留原值）；"" = 显式清空。</summary>
    public string? LineId { get; set; }
    public string StationId { get; set; } = "";
    /// <summary>null = 请求未提供（更新时保留原值）；"" = 显式清空。</summary>
    public string? OwnershipId { get; set; }
    public string Problem { get; set; } = "";
    public string? Analysis { get; set; }
    public string? Resolution { get; set; }
    public string? OccurredStart { get; set; }
    public string? OccurredEnd { get; set; }
    public string Status { get; set; } = "open";
    public string? OperatorLabel { get; set; }
    public string? CreatedAtClient { get; set; }
    public List<PhotoRefInput>? Photos { get; set; }
    public bool? ConflictResolved { get; set; }
    public string? PhotoMode { get; set; } // replace（默认：客户端声明的完整集合，用于补充字段）/ merge
    public string? Source { get; set; }
    public string? AdminReason { get; set; }
    public bool ApplyAiAssisted { get; set; }
    public string? AiRunId { get; set; }
}

public class PhotoRefInput
{
    public string PhotoId { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public string? CapturedAt { get; set; }
    public string? Source { get; set; }
}

public class DeviceRow
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Platform { get; set; } = "";
    public string? AppVersion { get; set; }
    public string TokenHash { get; set; } = "";
    public string PairedAt { get; set; } = "";
    public string? LastSeenAt { get; set; }
    public string? LastIp { get; set; }
    public string? RevokedAt { get; set; }
    public int UploadCount { get; set; }
}

public class PhotoFileInfo
{
    public string Sha256 { get; set; } = "";
    public long SizeBytes { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public string Mime { get; set; } = "image/jpeg";
    public string Ext { get; set; } = "jpg";
}

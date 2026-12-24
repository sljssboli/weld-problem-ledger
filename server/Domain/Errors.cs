namespace ProblemLedger.Server.Domain;

public class ApiError
{
    public string Code { get; set; } = "INTERNAL_ERROR";
    public string Message { get; set; } = "";
    public Dictionary<string, object?>? Details { get; set; }
}

public class ApiException : Exception
{
    public int StatusCode { get; }
    public string Code { get; }
    public Dictionary<string, object?>? Details { get; }

    public ApiException(int statusCode, string code, string message, Dictionary<string, object?>? details = null)
        : base(message)
    {
        StatusCode = statusCode;
        Code = code;
        Details = details;
    }

    public static ApiException BadRequest(string message, Dictionary<string, object?>? details = null, string code = "VALIDATION_ERROR")
        => new(400, code, message, details);

    public static ApiException Unauthorized(string message = "未认证")
        => new(401, "UNAUTHORIZED", message);

    public static ApiException NotFound(string message = "资源不存在")
        => new(404, "NOT_FOUND", message);

    public static ApiException Conflict(string code, string message, Dictionary<string, object?>? details = null)
        => new(409, code, message, details);
}

public static class ErrorCodes
{
    public const string Unauthorized = "UNAUTHORIZED";
    public const string PairCodeInvalid = "PAIR_CODE_INVALID";
    public const string ValidationError = "VALIDATION_ERROR";
    public const string PhotoHashMismatch = "PHOTO_HASH_MISMATCH";
    public const string PhotoTooLarge = "PHOTO_TOO_LARGE";
    public const string PhotoMissing = "PHOTO_MISSING";
    public const string PhotoInvalid = "PHOTO_INVALID";
    public const string VersionConflict = "VERSION_CONFLICT";
    public const string NotFound = "NOT_FOUND";
    public const string ShiftUnclassified = "SHIFT_UNCLASSIFIED";
    public const string ServerBusy = "SERVER_BUSY";
    public const string InternalError = "INTERNAL_ERROR";
    public const string Forbidden = "FORBIDDEN";
}

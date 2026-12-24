using System.Globalization;

namespace ProblemLedger.Server.Domain;

public static class TimeUtil
{
    public const string UtcFormat = "yyyy-MM-ddTHH:mm:ss.fffZ";

    /// <summary>服务端业务时区：中国标准时间（UTC+8，无夏令时）。</summary>
    public static readonly TimeSpan ServerOffset = TimeSpan.FromHours(8);
    public static readonly TimeZoneInfo ServerTimeZone = ResolveServerTimeZone();

    private static TimeZoneInfo ResolveServerTimeZone()
    {
        foreach (var id in new[] { "China Standard Time", "Asia/Shanghai" })
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
            catch { /* try next */ }
        }
        return TimeZoneInfo.CreateCustomTimeZone("CST+8", ServerOffset, "China Standard Time", "China Standard Time");
    }

    public static string ToUtcIso(DateTimeOffset dto)
        => dto.ToUniversalTime().ToString(UtcFormat, CultureInfo.InvariantCulture);

    public static string NowUtcIso() => DateTimeOffset.UtcNow.ToString(UtcFormat, CultureInfo.InvariantCulture);

    public static string ServerLocalIso(DateTimeOffset dto)
    {
        var local = TimeZoneInfo.ConvertTime(dto, ServerTimeZone);
        return local.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);
    }

    public static bool TryParseIso(string? text, out DateTimeOffset result)
    {
        result = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out result))
            return true;
        if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out result))
            return true;
        return false;
    }

    public static DateTimeOffset ToServerLocal(DateTimeOffset utc)
        => TimeZoneInfo.ConvertTime(utc, ServerTimeZone);

    public static DateTime ServerLocalDate(DateTimeOffset dto)
        => TimeZoneInfo.ConvertTime(dto, ServerTimeZone).Date;

    public static DateTimeOffset ServerLocalDateStartUtc(DateOnly date)
    {
        var local = DateTime.SpecifyKind(date.ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified);
        return new DateTimeOffset(local, ServerTimeZone.GetUtcOffset(local)).ToUniversalTime();
    }
}

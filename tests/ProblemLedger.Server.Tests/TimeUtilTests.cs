using ProblemLedger.Server.Domain;

namespace ProblemLedger.Server.Tests;

public class TimeUtilTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-a-date")]
    public void TryParseIso_InvalidInput_ReturnsFalse(string? text)
    {
        Assert.False(TimeUtil.TryParseIso(text, out _));
    }

    [Fact]
    public void TryParseIso_ParsesUtcZulu()
    {
        Assert.True(TimeUtil.TryParseIso("2026-12-23T14:10:00Z", out var dto));
        Assert.Equal(TimeSpan.Zero, dto.Offset);
        Assert.Equal(new DateTimeOffset(2026, 12, 23, 14, 10, 0, TimeSpan.Zero), dto);
    }

    [Fact]
    public void TryParseIso_ParsesExplicitOffset()
    {
        Assert.True(TimeUtil.TryParseIso("2026-12-24T08:06:00+08:00", out var dto));
        Assert.Equal(TimeSpan.FromHours(8), dto.Offset);
        Assert.Equal(8, dto.Hour);
        Assert.Equal(6, dto.Minute);
    }

    [Fact]
    public void ToServerLocal_ConvertsUtcToChinaStandardTime()
    {
        var local = TimeUtil.ToServerLocal(new DateTimeOffset(2026, 12, 23, 14, 10, 0, TimeSpan.Zero));
        Assert.Equal(TimeSpan.FromHours(8), local.Offset);
        Assert.Equal(new DateTime(2026, 12, 23, 22, 10, 0), local.DateTime);
    }

    [Fact]
    public void ServerLocalDateAndStartUtc_UseChinaBusinessDay()
    {
        var utc = new DateTimeOffset(2026, 12, 23, 16, 30, 0, TimeSpan.Zero);
        Assert.Equal(new DateTime(2026, 12, 24), TimeUtil.ServerLocalDate(utc));
        Assert.Equal(
            new DateTimeOffset(2026, 12, 23, 16, 0, 0, TimeSpan.Zero),
            TimeUtil.ServerLocalDateStartUtc(new DateOnly(2026, 12, 24)));
    }

    [Fact]
    public void IsoFormatters_KeepExpectedOffsetAndPrecision()
    {
        Assert.Equal(
            "2026-12-23T22:10:00+08:00",
            TimeUtil.ServerLocalIso(new DateTimeOffset(2026, 12, 23, 14, 10, 0, TimeSpan.Zero)));
        Assert.Equal(
            "2026-12-23T14:10:05.123Z",
            TimeUtil.ToUtcIso(new DateTimeOffset(2026, 12, 23, 22, 10, 5, 123, TimeSpan.FromHours(8))));
    }
}

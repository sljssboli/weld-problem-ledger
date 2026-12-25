using ProblemLedger.Server.Domain;

namespace ProblemLedger.Server.Tests;

public class ShiftRulesTests
{
    private static List<Shift> Shifts() => new()
    {
        new Shift { Id = "day", Code = "DAY", Name = "白班", Active = true, SortOrder = 1 },
        new Shift { Id = "night", Code = "NIGHT", Name = "夜班", Active = true, SortOrder = 2 },
    };

    internal static ShiftRuleSet DefaultRuleSet() => new()
    {
        Id = "ruleset-v1",
        Name = "默认两班制",
        EffectiveFrom = "2020-01-01",
        Segments = new()
        {
            new ShiftSegment { ShiftId = "day", StartMinute = 480, EndMinute = 1200 },
            new ShiftSegment { ShiftId = "night", StartMinute = 1200, EndMinute = 480, Wraps = true },
        }
    };

    private static DateTimeOffset Local(int year, int month, int day, int hour, int minute)
        => new(year, month, day, hour, minute, 0, TimeSpan.FromHours(8));

    [Fact]
    public void Validate_DefaultRuleSet_CoversWholeDay()
    {
        Assert.Null(ShiftRules.Validate(DefaultRuleSet(), Shifts()));
    }

    [Fact]
    public void Validate_Gap_ReturnsError()
    {
        var rs = DefaultRuleSet();
        rs.Segments.Clear();
        rs.Segments.Add(new ShiftSegment { ShiftId = "day", StartMinute = 480, EndMinute = 1200 });
        var err = ShiftRules.Validate(rs, Shifts());
        Assert.NotNull(err);
        Assert.Contains("空档", err);
    }

    [Fact]
    public void Validate_Overlap_ReturnsError()
    {
        var rs = DefaultRuleSet();
        rs.Segments.Clear();
        rs.Segments.Add(new ShiftSegment { ShiftId = "day", StartMinute = 480, EndMinute = 1200 });
        rs.Segments.Add(new ShiftSegment { ShiftId = "night", StartMinute = 1000, EndMinute = 480, Wraps = true });
        var err = ShiftRules.Validate(rs, Shifts());
        Assert.NotNull(err);
        Assert.Contains("重叠", err);
    }

    [Theory]
    [InlineData(9, 15, "day", "2026-12-24")]
    [InlineData(22, 10, "night", "2026-12-24")] // 夜班前半段：业务日期为当天
    [InlineData(2, 0, "night", "2026-12-23")]   // 夜班后半段：业务日期为前一天
    [InlineData(7, 59, "night", "2026-12-23")]  // 白班开始前 1 分钟仍归夜班
    [InlineData(8, 0, "day", "2026-12-24")]     // 白班开始边界
    [InlineData(20, 0, "night", "2026-12-24")]  // 夜班开始边界
    [InlineData(19, 59, "day", "2026-12-24")]   // 白班结束边界
    [InlineData(0, 0, "night", "2026-12-23")]   // 跨零点边界
    public void Classify_DefaultRule(int hour, int minute, string expectedShift, string expectedDate)
    {
        var dt = Local(2026, 12, 24, hour, minute);
        var result = ShiftRules.Classify(dt, new[] { DefaultRuleSet() });
        Assert.NotNull(result);
        Assert.Equal(expectedShift, result!.ShiftId);
        Assert.Equal(expectedDate, result.BusinessDate);
        Assert.Equal("ruleset-v1", result.RuleSetId);
    }

    [Fact]
    public void Classify_ExampleFromSpec_NightShiftCrossingMidnight()
    {
        var start = Local(2026, 12, 23, 22, 10);
        var result = ShiftRules.Classify(start, new[] { DefaultRuleSet() });
        Assert.Equal("night", result!.ShiftId);
        Assert.Equal("2026-12-23", result.BusinessDate);
    }

    [Fact]
    public void Validate_SegmentWithInactiveShift_ReturnsError()
    {
        var shifts = Shifts();
        shifts[1].Active = false;
        var err = ShiftRules.Validate(DefaultRuleSet(), shifts);
        Assert.NotNull(err);
        Assert.Contains("停用", err);
    }

    [Fact]
    public void Validate_ZeroLengthSegment_ReturnsError()
    {
        var rs = DefaultRuleSet();
        rs.Segments.Add(new ShiftSegment { ShiftId = "day", StartMinute = 600, EndMinute = 600 });
        var err = ShiftRules.Validate(rs, Shifts());
        Assert.NotNull(err);
        Assert.Contains("长度为 0", err);
    }

    [Fact]
    public void Classify_HonorsEffectiveTo()
    {
        var rs = DefaultRuleSet();
        rs.EffectiveFrom = "2020-01-01";
        rs.EffectiveTo = "2026-11-30";
        Assert.Null(ShiftRules.Classify(Local(2026, 12, 1, 9, 0), new[] { rs }));
        var lastDay = ShiftRules.Classify(Local(2026, 11, 30, 9, 0), new[] { rs });
        Assert.Equal("day", lastDay!.ShiftId);
        Assert.Equal("2026-11-30", lastDay.BusinessDate);
    }

    [Fact]
    public void Classify_EarlierThanAllRuleSets_ReturnsNull()
    {
        var dt = Local(2019, 12, 31, 9, 0);
        Assert.Null(ShiftRules.Classify(dt, new[] { DefaultRuleSet() }));
    }

    [Fact]
    public void Classify_PicksLatestEffectiveRuleSet()
    {
        var v1 = DefaultRuleSet();
        var v2 = new ShiftRuleSet
        {
            Id = "ruleset-v2",
            Name = "新版",
            EffectiveFrom = "2026-12-01",
            Segments = new()
            {
                new ShiftSegment { ShiftId = "day", StartMinute = 420, EndMinute = 1140 },
                new ShiftSegment { ShiftId = "night", StartMinute = 1140, EndMinute = 420, Wraps = true },
            }
        };
        var r = ShiftRules.Classify(Local(2026, 12, 1, 7, 30), new[] { v1, v2 });
        Assert.Equal("day", r!.ShiftId); // 新版 07:00 起为白班
        Assert.Equal("ruleset-v2", r.RuleSetId);

        var r2 = ShiftRules.Classify(Local(2026, 11, 30, 7, 30), new[] { v1, v2 });
        Assert.Equal("night", r2!.ShiftId); // 旧版 07:30 仍为夜班
        Assert.Equal("ruleset-v1", r2.RuleSetId);
    }

    [Fact]
    public void Classify_UtcInputConvertedToServerTimezone()
    {
        // 2026-12-23T14:10:00Z = 2026-12-23 22:10 CST
        var utc = new DateTimeOffset(2026, 12, 23, 14, 10, 0, TimeSpan.Zero);
        var r = ShiftRules.Classify(utc, new[] { DefaultRuleSet() });
        Assert.Equal("night", r!.ShiftId);
        Assert.Equal("2026-12-23", r.BusinessDate);
    }
}

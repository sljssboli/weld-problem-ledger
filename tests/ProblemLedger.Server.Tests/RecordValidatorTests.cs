using ProblemLedger.Server.Domain;

namespace ProblemLedger.Server.Tests;

public class RecordValidatorTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 10, 0, 0, TimeSpan.FromHours(8));

    private static RecordInput ValidOpen() => new()
    {
        Id = Guid.NewGuid().ToString(),
        ExpectedVersion = 0,
        LineId = "line-main",
        StationId = "station-main-03",
        Problem = "夹具定位销异常",
        OccurredStart = Now.AddMinutes(-30).ToString("yyyy-MM-ddTHH:mm:sszzz"),
        Status = "open"
    };

    [Fact]
    public void Open_WithMinimumFields_IsValid()
    {
        var r = RecordValidator.Validate(ValidOpen(), Now, photoCount: 1);
        Assert.True(r.IsValid);
    }

    [Fact]
    public void Open_NoPhoto_IsInvalid()
    {
        var r = RecordValidator.Validate(ValidOpen(), Now, photoCount: 0);
        Assert.False(r.IsValid);
        Assert.Contains("photos", r.FieldErrors.Keys);
    }

    [Fact]
    public void TooManyPhotos_IsInvalid()
    {
        var r = RecordValidator.Validate(ValidOpen(), Now, photoCount: 5);
        Assert.False(r.IsValid);
    }

    [Fact]
    public void WhitespaceProblem_IsInvalid()
    {
        var input = ValidOpen();
        input.Problem = "   \t\n ";
        var r = RecordValidator.Validate(input, Now, 1);
        Assert.Contains("problem", r.FieldErrors.Keys);
    }

    [Fact]
    public void Closed_RequiresEndAnalysisResolution()
    {
        var input = ValidOpen();
        input.Status = "closed";
        var r = RecordValidator.Validate(input, Now, 1);
        Assert.Contains("occurred_end", r.FieldErrors.Keys);
        Assert.Contains("analysis", r.FieldErrors.Keys);
        Assert.Contains("resolution", r.FieldErrors.Keys);
    }

    [Fact]
    public void Closed_EndBeforeStart_IsInvalid()
    {
        var input = ValidOpen();
        input.Status = "closed";
        input.Analysis = "分析";
        input.Resolution = "处理";
        input.OccurredEnd = Now.AddMinutes(-40).ToString("yyyy-MM-ddTHH:mm:sszzz");
        var r = RecordValidator.Validate(input, Now, 1);
        Assert.Contains("occurred_end", r.FieldErrors.Keys);
    }

    [Fact]
    public void Closed_Complete_IsValid()
    {
        var input = ValidOpen();
        input.Status = "closed";
        input.Analysis = "分析";
        input.Resolution = "解决";
        input.OccurredEnd = Now.AddMinutes(-10).ToString("yyyy-MM-ddTHH:mm:sszzz");
        var r = RecordValidator.Validate(input, Now, 1);
        Assert.True(r.IsValid);
    }

    [Fact]
    public void FutureStart_BeyondTolerance_IsInvalid()
    {
        var input = ValidOpen();
        input.OccurredStart = Now.AddMinutes(3).ToString("yyyy-MM-ddTHH:mm:sszzz");
        var r = RecordValidator.Validate(input, Now, 1);
        Assert.Contains("occurred_start", r.FieldErrors.Keys);
        Assert.True(RecordValidator.IsClockSkew(input.OccurredStart, Now));
    }

    [Fact]
    public void FutureStart_WithinTolerance_IsValid()
    {
        var input = ValidOpen();
        input.OccurredStart = Now.AddMinutes(1).ToString("yyyy-MM-ddTHH:mm:sszzz");
        var r = RecordValidator.Validate(input, Now, 1);
        Assert.True(r.IsValid);
    }

    [Fact]
    public void TooOldStart_IsInvalid()
    {
        var input = ValidOpen();
        input.OccurredStart = Now.AddDays(-91).ToString("yyyy-MM-ddTHH:mm:sszzz");
        var r = RecordValidator.Validate(input, Now, 1);
        Assert.Contains("occurred_start", r.FieldErrors.Keys);
    }

    [Fact]
    public void MissingLineStation_IsInvalid()
    {
        var input = ValidOpen();
        input.LineId = "";
        input.StationId = "";
        var r = RecordValidator.Validate(input, Now, 1);
        Assert.Contains("line_id", r.FieldErrors.Keys);
        Assert.Contains("station_id", r.FieldErrors.Keys);
    }
}

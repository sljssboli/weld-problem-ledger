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
        var r = RecordValidator.Validate(ValidOpen(), photoCount: 1);
        Assert.True(r.IsValid);
    }

    [Fact]
    public void Open_WithOnlyProblemStartAndStation_IsValid()
    {
        var input = ValidOpen();
        input.LineId = "";
        input.StationId = "机舱线-自由文本工位";
        var r = RecordValidator.Validate(input, photoCount: 0);
        Assert.True(r.IsValid);
    }

    [Fact]
    public void Open_MissingStation_IsInvalid()
    {
        var input = ValidOpen();
        input.StationId = "   ";
        var r = RecordValidator.Validate(input, photoCount: 0);
        Assert.Contains("station_id", r.FieldErrors.Keys);
    }

    [Fact]
    public void Open_StationTooLong_IsInvalid()
    {
        var input = ValidOpen();
        input.StationId = new string('工', RecordValidator.MaxStationLength + 1);
        var r = RecordValidator.Validate(input, photoCount: 0);
        Assert.Contains("station_id", r.FieldErrors.Keys);
    }

    [Fact]
    public void Open_NoPhoto_IsValid()
    {
        var r = RecordValidator.Validate(ValidOpen(), photoCount: 0);
        Assert.True(r.IsValid);
    }

    [Fact]
    public void TooManyPhotos_IsInvalid()
    {
        var r = RecordValidator.Validate(ValidOpen(), photoCount: 5);
        Assert.False(r.IsValid);
    }

    [Fact]
    public void WhitespaceProblem_IsInvalid()
    {
        var input = ValidOpen();
        input.Problem = "   \t\n ";
        var r = RecordValidator.Validate(input, 1);
        Assert.Contains("problem", r.FieldErrors.Keys);
    }

    [Fact]
    public void MissingStart_IsInvalid()
    {
        var input = ValidOpen();
        input.OccurredStart = "";
        var r = RecordValidator.Validate(input, 0);
        Assert.Contains("occurred_start", r.FieldErrors.Keys);
    }

    [Fact]
    public void Closed_WithoutAnalysisResolution_IsValid()
    {
        var input = ValidOpen();
        input.Status = "closed";
        var r = RecordValidator.Validate(input, 0);
        Assert.True(r.IsValid);
    }

    [Fact]
    public void Closed_EndBeforeStart_IsInvalid()
    {
        var input = ValidOpen();
        input.Status = "closed";
        input.OccurredEnd = Now.AddMinutes(-40).ToString("yyyy-MM-ddTHH:mm:sszzz");
        var r = RecordValidator.Validate(input, 0);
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
        var r = RecordValidator.Validate(input, 1);
        Assert.True(r.IsValid);
    }

    [Fact]
    public void InvalidStatus_IsInvalid()
    {
        var input = ValidOpen();
        input.Status = "draft";
        var r = RecordValidator.Validate(input, 0);
        Assert.Contains("status", r.FieldErrors.Keys);
    }

    [Fact]
    public void NonUuidId_IsInvalid()
    {
        var input = ValidOpen();
        input.Id = "record-1";
        var r = RecordValidator.Validate(input, 0);
        Assert.Contains("id", r.FieldErrors.Keys);
    }

    [Fact]
    public void OverlongTextFields_AreInvalid()
    {
        var input = ValidOpen();
        input.Problem = new string('问', RecordValidator.MaxProblemLength + 1);
        input.Analysis = new string('析', RecordValidator.MaxAnalysisLength + 1);
        input.Resolution = new string('解', RecordValidator.MaxResolutionLength + 1);
        var r = RecordValidator.Validate(input, 0);
        Assert.Contains("problem", r.FieldErrors.Keys);
        Assert.Contains("analysis", r.FieldErrors.Keys);
        Assert.Contains("resolution", r.FieldErrors.Keys);
    }

    [Fact]
    public void StationAtMaxLength_IsValid()
    {
        var input = ValidOpen();
        input.StationId = new string('工', RecordValidator.MaxStationLength);
        Assert.True(RecordValidator.Validate(input, 0).IsValid);
    }

    [Fact]
    public void EndEqualsStart_IsValid()
    {
        var input = ValidOpen();
        input.OccurredEnd = input.OccurredStart;
        Assert.True(RecordValidator.Validate(input, 0).IsValid);
    }

    [Fact]
    public void Open_EndBeforeStart_IsInvalid()
    {
        var input = ValidOpen();
        input.OccurredEnd = Now.AddMinutes(-40).ToString("yyyy-MM-ddTHH:mm:sszzz");
        var r = RecordValidator.Validate(input, 0);
        Assert.Contains("occurred_end", r.FieldErrors.Keys);
    }

    [Fact]
    public void MalformedTimes_AreInvalid()
    {
        var input = ValidOpen();
        input.OccurredStart = "tomorrow";
        input.OccurredEnd = "later";
        var r = RecordValidator.Validate(input, 0);
        Assert.Contains("occurred_start", r.FieldErrors.Keys);
        Assert.Contains("occurred_end", r.FieldErrors.Keys);
    }

    [Fact]
    public void ArbitraryTimes_AreValid_NoCurrentTimeCheck()
    {
        var future = ValidOpen();
        future.OccurredStart = Now.AddDays(30).ToString("yyyy-MM-ddTHH:mm:sszzz");
        future.OccurredEnd = Now.AddDays(30).AddHours(2).ToString("yyyy-MM-ddTHH:mm:sszzz");
        Assert.True(RecordValidator.Validate(future, 0).IsValid);

        var old = ValidOpen();
        old.OccurredStart = Now.AddDays(-400).ToString("yyyy-MM-ddTHH:mm:sszzz");
        Assert.True(RecordValidator.Validate(old, 0).IsValid);
    }
}

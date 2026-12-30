using System.Net;
using System.Text.Json;
using Dapper;
using Microsoft.Data.Sqlite;
using ProblemLedger.Server.Domain;
using ProblemLedger.Server.Infrastructure;
using ProblemLedger.Server.Services;

namespace ProblemLedger.Server.Tests;

public class TextLedgerWorkflowTests : IDisposable
{
    private readonly string _dataDir;
    private readonly Db _db;
    private readonly MasterDataService _master;
    private readonly RecordsService _records;
    private readonly AiService _ai;
    private readonly TextLedgerWorkflowService _workflow;

    private const string SampleText = """
后地板白班
RF170APC PX03检测故障12:42-12:43
RF90 PX02检测故障13:40-13:41
后地板夜班
RF70_VU01-5.1加紧故障23:54-23:59（工艺减垫片）
RF60_VU01-PX07检测故障 1:10开始，记录5分钟（板件变形）
主线夜班
MB30左三风车位置检测故障 01:30-01:32
""";

    public TextLedgerWorkflowTests()
    {
        _dataDir = Path.Combine(Path.GetTempPath(), "pl-text-workflow-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dataDir);
        var paths = new AppPaths(_dataDir);
        _db = new Db(_dataDir);
        _db.Migrate();
        var settings = new SettingsService(_db);
        settings.EnsureInitialized(_dataDir);
        var photos = new PhotoStore(paths);
        _master = new MasterDataService(_db);
        _records = new RecordsService(_db, photos, settings);
        _ai = new AiService(_db, new SecretProtector(), _records, new StubHttpClientFactory());
        _workflow = new TextLedgerWorkflowService(_db, _master, _records, _ai);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dataDir, recursive: true); } catch { /* 文件仍被占用时忽略 */ }
    }

    private Task<TextLedgerResult> Run(string text, bool commit = false, string? operatorLabel = "张磊",
        string? businessDate = "2026-12-29", bool? useAi = null)
        => _workflow.RunAsync(new TextLedgerInput
        {
            Text = text,
            Commit = commit,
            OperatorLabel = operatorLabel,
            BusinessDate = businessDate,
            UseAi = useAi
        }, "admin");

    private int CountRecords()
    {
        using var conn = _db.Open();
        return conn.ExecuteScalar<int>("SELECT COUNT(*) FROM records");
    }

    private int CountAudit(string action)
    {
        using var conn = _db.Open();
        return conn.ExecuteScalar<int>("SELECT COUNT(*) FROM audit_logs WHERE action=@a", new { a = action });
    }

    [Fact]
    public async Task Preview_ParsesDailySummaryTextWithoutWriting()
    {
        var result = await Run(SampleText);

        Assert.False(result.Committed);
        Assert.Equal("rules", result.ParseMode);
        Assert.Equal("2026-12-29", result.BusinessDate);
        Assert.Equal(5, result.TotalRows);
        Assert.Equal(5, result.Importable);
        Assert.Equal(0, result.Imported);
        Assert.Equal(0, CountRecords());

        // 第 1 条：后地板白班
        var r1 = result.Rows[0];
        Assert.Equal("import", r1.Action);
        Assert.Equal("2026-12-29", r1.BusinessDate);
        Assert.Equal("day", r1.ShiftId);
        Assert.Equal("后地板线", r1.LineName);
        Assert.Equal("RF170APC", r1.Station);
        Assert.Equal("PX03检测故障", r1.Problem);
        Assert.Equal("2026-12-29T12:42:00+08:00", r1.OccurredStart);
        Assert.Equal("2026-12-29T12:43:00+08:00", r1.OccurredEnd);
        Assert.Equal("张磊", r1.OperatorLabel);

        // 第 2 条：RF90
        var r2 = result.Rows[1];
        Assert.Equal("RF90", r2.Station);
        Assert.Equal("PX02检测故障", r2.Problem);
        Assert.Equal("电气故障", r2.OwnershipName);

        // 第 3 条：夜班 23:54，括号备注“工艺减垫片”写处理与解决
        var r3 = result.Rows[2];
        Assert.Equal("2026-12-29", r3.BusinessDate);
        Assert.Equal("night", r3.ShiftId);
        Assert.Equal("RF70", r3.Station);
        Assert.Equal("RF70_VU01-5.1加紧故障", r3.Problem);
        Assert.Equal("", r3.Analysis);
        Assert.Equal("工艺减垫片", r3.Resolution);
        Assert.Equal("机械故障", r3.OwnershipName);
        Assert.Equal("2026-12-29T23:54:00+08:00", r3.OccurredStart);
        Assert.Equal("2026-12-29T23:59:00+08:00", r3.OccurredEnd);

        // 第 4 条：1:10 开始，记录 5 分钟 → 01:10–01:15，凌晨归前一日夜班；“板件变形”写简单分析
        var r4 = result.Rows[3];
        Assert.Equal("2026-12-29", r4.BusinessDate);
        Assert.Equal("night", r4.ShiftId);
        Assert.Equal("RF60", r4.Station);
        Assert.Equal("RF60_VU01-PX07检测故障", r4.Problem);
        Assert.Equal("板件变形", r4.Analysis);
        Assert.Equal("", r4.Resolution);
        Assert.Equal("板件原因", r4.OwnershipName);
        Assert.Equal("2026-12-30T01:10:00+08:00", r4.OccurredStart);
        Assert.Equal("2026-12-30T01:15:00+08:00", r4.OccurredEnd);

        // 第 5 条：主线夜班 01:30，凌晨归前一日夜班
        var r5 = result.Rows[4];
        Assert.Equal("2026-12-29", r5.BusinessDate);
        Assert.Equal("night", r5.ShiftId);
        Assert.Equal("主线", r5.LineName);
        Assert.Equal("MB30", r5.Station);
        Assert.Equal("左三风车位置检测故障", r5.Problem);
        Assert.Equal("机械故障", r5.OwnershipName);
        Assert.Equal("2026-12-30T01:30:00+08:00", r5.OccurredStart);
        Assert.Equal("2026-12-30T01:32:00+08:00", r5.OccurredEnd);
    }

    [Fact]
    public async Task Commit_SkipsDuplicateAndWritesRecordsAndAudit()
    {
        var existingId = Guid.NewGuid().ToString();
        _records.SaveFromAdmin(new RecordInput
        {
            Id = existingId,
            ExpectedVersion = 0,
            LineId = "line-rear-floor",
            StationId = "170APC",
            OwnershipId = "own-mechanical",
            Problem = "PX03传感器无信号",
            OccurredStart = "2026-12-29T04:42:00.000Z",
            OccurredEnd = "2026-12-29T04:43:00.000Z",
            Status = "open",
            OperatorLabel = "记录人员 - 张磊"
        }, "admin");

        var result = await Run(SampleText, commit: true);

        Assert.True(result.Committed);
        Assert.Equal(5, result.TotalRows);
        Assert.Equal(4, result.Imported);
        Assert.Equal(1, result.Skipped);
        Assert.Equal(0, result.Invalid);
        Assert.Equal(0, result.Failed);
        Assert.Equal(4, result.Importable);
        Assert.Equal("skip", result.Rows[0].Action);
        Assert.Contains("台账中已存在同一线体、同一发生时间的记录", result.Rows[0].Message);
        Assert.Equal(5, CountRecords());
        Assert.Equal(5, CountAudit("record.create"));
        Assert.Equal(1, CountAudit("import.text_ledger"));

        using var conn = _db.Open();
        var saved = conn.QueryFirstOrDefault<RecordRow>(
            @"SELECT id AS Id, business_date AS BusinessDate, shift_id AS ShiftId, line_id AS LineId, station_id AS StationId,
                     problem AS Problem, analysis AS Analysis, resolution AS Resolution, occurred_start AS OccurredStart,
                     occurred_end AS OccurredEnd, status AS Status, operator_label AS OperatorLabel, ownership_id AS OwnershipId,
                     source AS Source, version AS Version
              FROM records WHERE deleted_at IS NULL AND problem=@p",
            new { p = "RF70_VU01-5.1加紧故障" });
        Assert.NotNull(saved);
        Assert.Equal("2026-12-29", saved!.BusinessDate);
        Assert.Equal("night", saved.ShiftId);
        Assert.Equal("line-rear-floor", saved.LineId);
        Assert.Equal("RF70", saved.StationId);
        Assert.Equal("", saved.Analysis);
        Assert.Equal("工艺减垫片", saved.Resolution);
        Assert.Equal("2026-12-29T15:54:00.000Z", saved.OccurredStart);
        Assert.Equal("2026-12-29T15:59:00.000Z", saved.OccurredEnd);
        Assert.Equal("open", saved.Status);
        Assert.Equal("张磊", saved.OperatorLabel);
        Assert.Equal("own-mechanical", saved.OwnershipId);
        Assert.Equal("text_intake", saved.Source);
        Assert.Equal(1, saved.Version);

        var rf60 = conn.QueryFirstOrDefault<RecordRow>(
            @"SELECT business_date AS BusinessDate, shift_id AS ShiftId, station_id AS StationId, analysis AS Analysis,
                     occurred_start AS OccurredStart, occurred_end AS OccurredEnd, ownership_id AS OwnershipId
              FROM records WHERE deleted_at IS NULL AND problem=@p",
            new { p = "RF60_VU01-PX07检测故障" });
        Assert.NotNull(rf60);
        Assert.Equal("2026-12-29", rf60!.BusinessDate);
        Assert.Equal("night", rf60.ShiftId);
        Assert.Equal("板件变形", rf60.Analysis);
        Assert.Equal("2026-12-29T17:10:00.000Z", rf60.OccurredStart);
        Assert.Equal("2026-12-29T17:15:00.000Z", rf60.OccurredEnd);
        Assert.Equal("own-part", rf60.OwnershipId);
    }

    [Fact]
    public async Task Commit_RepeatingSameText_IsIdempotent()
    {
        var first = await Run(SampleText, commit: true);
        var second = await Run(SampleText, commit: true);

        Assert.Equal(5, first.Imported);
        Assert.Equal(0, second.Imported);
        Assert.Equal(5, second.Skipped);
        Assert.Equal(0, second.Importable);
        Assert.Equal(5, CountRecords());
        var audit = LatestSummaryAuditAfter();
        Assert.Equal(0, audit.GetProperty("imported").GetInt32());
        Assert.Equal(5, audit.GetProperty("skipped").GetInt32());
        Assert.Equal(5, audit.GetProperty("total_rows").GetInt32());
    }

    [Fact]
    public async Task Preview_MissingTimeIsInvalid_AndDuplicateLinesInTextSkipped()
    {
        var result = await Run("""
后地板夜班
RF60_VU01-PX07检测故障（板件变形）
RF70_VU01-5.1加紧故障 23:54-23:59
RF70_VU01-5.1加紧故障 23:54-23:59
""");

        Assert.Equal(3, result.TotalRows);
        Assert.Equal(1, result.Importable);
        Assert.Equal(1, result.Invalid);
        Assert.Equal(1, result.Skipped);
        Assert.Equal("invalid", result.Rows[0].Action);
        Assert.Contains("缺少发生时间", result.Rows[0].Message);
        Assert.Equal("import", result.Rows[1].Action);
        Assert.Equal("skip", result.Rows[2].Action);
        Assert.Contains("文本中重复", result.Rows[2].Message);
        Assert.Equal(0, CountRecords());
    }

    [Fact]
    public async Task UseAiWithoutProvider_FallsBackToRulesWithWarning()
    {
        var result = await Run("后地板白班\nRF170APC PX03检测故障12:42-12:43", useAi: true);

        Assert.Equal("rules", result.ParseMode);
        Assert.Contains(result.Warnings, w => w.Contains("已回退内置文本规则解析"));
        Assert.Equal(1, result.Importable);
        Assert.Equal("RF170APC", result.Rows[0].Station);
    }

    [Fact]
    public async Task AiMode_UsesAiRecordsAndLogsAiRun()
    {
        _ai.SaveProvider(new AiProviderInput
        {
            DisplayName = "测试 AI",
            BaseUrl = "http://ai.invalid/v1",
            ApiKey = "test-key",
            Model = "test-model",
            Enabled = true
        }, "admin");

        var content = JsonSerializer.Serialize(new
        {
            records = new[]
            {
                new
                {
                    line = "后地板线",
                    shift = "夜班",
                    station = "RF70",
                    problem = "RF70_VU01-5.1加紧故障",
                    occurred_start = "23:54",
                    occurred_end = "23:59",
                    date = "",
                    analysis = "",
                    resolution = "工艺减垫片",
                    ownership = "机械故障",
                    status = "open",
                    operator_label = "张磊",
                    raw_text = "RF70_VU01-5.1加紧故障23:54-23:59（工艺减垫片）"
                }
            }
        });
        var openAiBody = JsonSerializer.Serialize(new
        {
            choices = new[] { new { message = new { content } } },
            usage = new { prompt_tokens = 11, completion_tokens = 22 }
        });
        var aiMock = new AiService(_db, new SecretProtector(), _records,
            new StubHttpClientFactory(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(openAiBody, System.Text.Encoding.UTF8, "application/json")
            }));
        var workflow = new TextLedgerWorkflowService(_db, _master, _records, aiMock);

        var result = await workflow.RunAsync(new TextLedgerInput
        {
            Text = "后地板夜班\nRF70_VU01-5.1加紧故障23:54-23:59（工艺减垫片）",
            BusinessDate = "2026-12-29",
            OperatorLabel = "张磊",
            UseAi = true,
            Commit = false
        }, "admin");

        Assert.Equal("ai", result.ParseMode);
        Assert.Equal("测试 AI", result.Provider);
        Assert.Equal("test-model", result.Model);
        Assert.Equal(1, result.TotalRows);
        Assert.Equal(1, result.Importable);
        var row = Assert.Single(result.Rows);
        Assert.Equal("night", row.ShiftId);
        Assert.Equal("RF70", row.Station);
        Assert.Equal("工艺减垫片", row.Resolution);
        Assert.Equal("机械故障", row.OwnershipName);

        using var conn = _db.Open();
        var run = conn.QueryFirstOrDefault<(string TaskType, string Status)>(
            "SELECT task_type AS TaskType, status AS Status FROM ai_runs ORDER BY created_at DESC LIMIT 1");
        Assert.Equal("text_ledger_extract", run.TaskType);
        Assert.Equal("succeeded", run.Status);
    }

    private JsonElement LatestSummaryAuditAfter()
    {
        using var conn = _db.Open();
        var json = conn.ExecuteScalar<string>("SELECT after_json FROM audit_logs WHERE action='import.text_ledger' ORDER BY id DESC LIMIT 1");
        using var doc = JsonDocument.Parse(json ?? "{}");
        return doc.RootElement.Clone();
    }

    private sealed class StubHttpClientFactory : IHttpClientFactory
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage>? _responder;
        public StubHttpClientFactory(Func<HttpRequestMessage, HttpResponseMessage>? responder = null) => _responder = responder;
        public HttpClient CreateClient(string name)
            => new(new StubHandler(_responder));
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage>? _responder;
        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage>? responder) => _responder = responder;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(_responder?.Invoke(request) ?? new HttpResponseMessage(HttpStatusCode.InternalServerError));
    }
}

using System.Net;
using System.Text;
using Microsoft.Data.Sqlite;
using ProblemLedger.Server.Domain;
using ProblemLedger.Server.Infrastructure;
using ProblemLedger.Server.Services;

namespace ProblemLedger.Server.Tests;

public class UpdateServiceTests : IDisposable
{
    private readonly string _dir;
    private readonly Db _db;

    public UpdateServiceTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "pl-update-tests-" + Guid.NewGuid().ToString("N"));
        _db = new Db(_dir);
        _db.Migrate();
        new SettingsService(_db).EnsureInitialized(_dir);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch { /* 文件仍被占用时忽略 */ }
    }

    private UpdateService NewService(FakeHandler handler) => new(_db, new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) });

    private static string ReleaseJson(string tag, bool prerelease = false) => $$"""
        {
          "tag_name": "{{tag}}",
          "name": "{{tag}} 发布",
          "body": "## 更新内容\n- 问题修复\n- 新功能",
          "html_url": "https://github.com/sljssboli/weld-problem-ledger/releases/tag/{{tag}}",
          "published_at": "2026-12-26T01:00:00Z",
          "draft": false,
          "prerelease": {{(prerelease ? "true" : "false")}},
          "assets": [
            { "name": "ProblemLedger-android-{{tag}}.apk", "browser_download_url": "https://example.test/ProblemLedger-android-{{tag}}.apk", "size": 100 },
            { "name": "ProblemLedger-win-x64.exe", "browser_download_url": "https://example.test/ProblemLedger-win-x64.exe", "size": 200 },
            { "name": "SHA256SUMS-android.txt", "browser_download_url": "https://example.test/SHA256SUMS-android.txt", "size": 10 }
          ]
        }
        """;

    [Theory]
    [InlineData("v2.0.3", "2.0.2", true)]
    [InlineData("2.0.3", "2.0.2", true)]
    [InlineData("v2.1.0", "2.0.9", true)]
    [InlineData("v3.0.0", "2.9.9", true)]
    [InlineData("v2.0.2", "2.0.2", false)]
    [InlineData("v2.0.1", "2.0.2", false)]
    [InlineData("v2.0.2-beta.1", "2.0.2", false)]
    [InlineData("v2.0.2", "2.0.2-beta.1", true)]
    [InlineData("v3.0.0-rc1", "2.0.2", false)]
    [InlineData("not-a-version", "2.0.2", false)]
    [InlineData("v2.0.3", "invalid", false)]
    [InlineData(null, "2.0.2", false)]
    public void VersionCompare_IsNewerRelease(string? latest, string current, bool expected)
    {
        Assert.Equal(expected, VersionCompare.IsNewerRelease(latest, current));
    }

    [Fact]
    public async Task CheckAsync_ParsesRelease_AndCachesForSixHours()
    {
        var handler = new FakeHandler(_ => ReleaseJson("v99.0.0"));
        var svc = NewService(handler);

        var status = await svc.CheckAsync(force: true);

        Assert.Equal(1, handler.Calls);
        Assert.True(status.Enabled);
        Assert.True(status.HasUpdate);
        Assert.Equal("99.0.0", status.LatestVersion);
        Assert.Equal("v99.0.0 发布", status.ReleaseName);
        Assert.Contains("问题修复", status.ReleaseNotes);
        Assert.Equal("https://example.test/ProblemLedger-win-x64.exe", status.WindowsDownloadUrl);
        Assert.Equal("https://example.test/ProblemLedger-android-v99.0.0.apk", status.AndroidDownloadUrl);
        Assert.Null(status.Error);
        Assert.False(string.IsNullOrWhiteSpace(status.CheckedAt));

        var again = await svc.CheckAsync(force: false);
        Assert.Equal(1, handler.Calls); // 6 小时缓存内不重复访问 GitHub
        Assert.True(again.HasUpdate);
    }

    [Fact]
    public async Task CheckAsync_PrereleaseOrDraft_DoesNotReportUpdate()
    {
        var svc = NewService(new FakeHandler(_ => ReleaseJson("v99.0.0", prerelease: true)));
        var status = await svc.CheckAsync(force: true);

        Assert.Equal("99.0.0", status.LatestVersion);
        Assert.False(status.HasUpdate);
    }

    [Fact]
    public async Task CheckAsync_Failure_KeepsCachedRelease_AndRecordsError()
    {
        var fail = false;
        var handler = new FakeHandler(_ => fail ? throw new HttpRequestException("offline") : ReleaseJson("v99.0.0"));
        var svc = NewService(handler);

        await svc.CheckAsync(force: true);
        fail = true;
        var status = await svc.CheckAsync(force: true);

        Assert.Equal(2, handler.Calls);
        Assert.True(status.HasUpdate); // 仍保留上次成功的缓存
        Assert.Equal("99.0.0", status.LatestVersion);
        Assert.Contains("无法连接 GitHub", status.Error);
    }

    [Fact]
    public async Task CheckAsync_HttpError_RecordsError()
    {
        var handler = new FakeHandler(_ => "", statusCode: HttpStatusCode.Forbidden);
        var svc = NewService(handler);
        var status = await svc.CheckAsync(force: true);

        Assert.False(status.HasUpdate);
        Assert.Contains("HTTP 403", status.Error);
    }

    [Fact]
    public async Task GetStatus_ComparesAgainstClientVersion()
    {
        var handler = new FakeHandler(_ => ReleaseJson("v99.0.0"));
        var svc = NewService(handler);
        await svc.CheckAsync(force: true);

        Assert.True(svc.GetStatus("98.0.0").HasUpdate);
        Assert.False(svc.GetStatus("99.0.0").HasUpdate);
        Assert.False(svc.GetStatus("99.0.1").HasUpdate);
    }

    [Fact]
    public async Task GetForMobileAsync_NoCache_FetchesOnce_AndManualRefreshForces()
    {
        var handler = new FakeHandler(_ => ReleaseJson("v99.0.0"));
        var svc = NewService(handler);

        var status = await svc.GetForMobileAsync("1.0.0", refresh: false);
        Assert.Equal(1, handler.Calls);
        Assert.True(status.HasUpdate);

        await svc.GetForMobileAsync("1.0.0", refresh: false);
        Assert.Equal(1, handler.Calls);

        await svc.GetForMobileAsync("1.0.0", refresh: true);
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task CheckAsync_Disabled_DoesNotCallGitHub()
    {
        _db.SetSetting("update_enabled", "0");
        var handler = new FakeHandler(_ => ReleaseJson("v99.0.0"));
        var svc = NewService(handler);

        var status = await svc.CheckAsync(force: true);

        Assert.Equal(0, handler.Calls);
        Assert.False(status.Enabled);
        Assert.False(status.HasUpdate);
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, string> _respond;
        private readonly HttpStatusCode _statusCode;
        public int Calls { get; private set; }

        public FakeHandler(Func<HttpRequestMessage, string> respond, HttpStatusCode statusCode = HttpStatusCode.OK)
        {
            _respond = respond;
            _statusCode = statusCode;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            var body = _respond(request);
            return Task.FromResult(new HttpResponseMessage(_statusCode)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        }
    }
}

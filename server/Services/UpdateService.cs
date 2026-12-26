using System.Text.Json;
using ProblemLedger.Server.Domain;
using ProblemLedger.Server.Infrastructure;

namespace ProblemLedger.Server.Services;

/// <summary>
/// 依托 GitHub Releases 的更新检查：定时/手动拉取最新正式版并缓存到 settings 表，
/// PC 工作台与手机端（经 /api/v1/app-update 代理）共用同一份缓存；离线或 GitHub 不可达时静默降级。
/// </summary>
public class UpdateService
{
    public const string DefaultRepo = "sljssboli/weld-problem-ledger";

    private const string CacheKey = "update_latest_json";
    private const string ErrorKey = "update_last_error";
    private const string CheckedAtKey = "update_checked_at";
    private const string EnabledKey = "update_enabled";
    private const string RepoKey = "update_repo";
    private static readonly TimeSpan AutoInterval = TimeSpan.FromHours(6);
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    private readonly Db _db;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public UpdateService(Db db) : this(db, CreateDefaultHttpClient())
    {
    }

    public UpdateService(Db db, HttpClient http)
    {
        _db = db;
        _http = http;
    }

    private static HttpClient CreateDefaultHttpClient() => new() { Timeout = TimeSpan.FromSeconds(10) };

    public string Repo
    {
        get
        {
            var configured = (_db.GetSetting(RepoKey) ?? "").Trim();
            return configured.Length > 0 ? configured : DefaultRepo;
        }
    }

    public bool Enabled => _db.GetSetting(EnabledKey) != "0";

    /// <summary>读取缓存/错误并生成状态（不联网）。clientVersion 为空时使用服务端版本。</summary>
    public UpdateStatus GetStatus(string? clientVersion = null)
    {
        var current = string.IsNullOrWhiteSpace(clientVersion) ? AppInfo.Version : clientVersion!.Trim().TrimStart('v', 'V');
        var latest = ReadCache();
        var error = _db.GetSetting(ErrorKey);
        var checkedAt = _db.GetSetting(CheckedAtKey);
        return BuildStatus(latest, current, string.IsNullOrWhiteSpace(error) ? null : error, checkedAt);
    }

    /// <summary>手机端获取更新信息：手动刷新时强制访问 GitHub；无缓存时尝试拉取一次；失败返回缓存与错误提示。</summary>
    public async Task<UpdateStatus> GetForMobileAsync(string? currentVersion, bool refresh, CancellationToken ct = default)
    {
        var cache = ReadCache();
        var last = ParseTimestamp(_db.GetSetting(CheckedAtKey));
        var shouldTry = refresh || (cache == null && (last == null || DateTimeOffset.UtcNow - last.Value > TimeSpan.FromMinutes(2)));
        if (shouldTry && Enabled)
            await CheckAsync(force: refresh, ct: ct);
        return GetStatus(currentVersion);
    }

    /// <summary>
    /// 访问 GitHub Releases API。非强制且缓存未过期（6 小时）时直接返回；任何网络/解析失败都记录错误并保留旧缓存。
    /// </summary>
    public async Task<UpdateStatus> CheckAsync(bool force = false, CancellationToken ct = default)
    {
        if (!Enabled) return GetStatus();
        await _gate.WaitAsync(ct);
        try
        {
            var cache = ReadCache();
            var last = ParseTimestamp(_db.GetSetting(CheckedAtKey));
            if (!force && cache != null && last.HasValue && DateTimeOffset.UtcNow - last.Value < AutoInterval)
                return GetStatus();

            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repo}/releases/latest");
                req.Headers.UserAgent.ParseAdd("ProblemLedger-update-check");
                req.Headers.Accept.ParseAdd("application/vnd.github+json");
                using var resp = await _http.SendAsync(req, ct);
                if (!resp.IsSuccessStatusCode)
                {
                    _db.SetSetting(ErrorKey, $"GitHub 返回 HTTP {(int)resp.StatusCode}");
                }
                else
                {
                    var json = await resp.Content.ReadAsStringAsync(ct);
                    var release = JsonSerializer.Deserialize<GitHubRelease>(json, JsonOpts);
                    if (release == null || string.IsNullOrWhiteSpace(release.TagName))
                    {
                        _db.SetSetting(ErrorKey, "GitHub 返回内容无法解析");
                    }
                    else
                    {
                        var cached = new CachedRelease
                        {
                            TagName = release.TagName,
                            Name = release.Name ?? "",
                            Body = release.Body ?? "",
                            HtmlUrl = release.HtmlUrl ?? "",
                            PublishedAt = release.PublishedAt ?? "",
                            Prerelease = release.Prerelease,
                            Draft = release.Draft,
                            Assets = (release.Assets ?? new()).Select(a => new CachedAsset
                            {
                                Name = a.Name ?? "",
                                DownloadUrl = a.BrowserDownloadUrl ?? "",
                                Size = a.Size
                            }).ToList()
                        };
                        _db.SetSetting(CacheKey, JsonSerializer.Serialize(cached, JsonOpts));
                        _db.SetSetting(ErrorKey, "");
                    }
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException or JsonException)
            {
                _db.SetSetting(ErrorKey, ex is JsonException ? "GitHub 返回内容无法解析" : "无法连接 GitHub（网络不可用或超时）");
            }
            _db.SetSetting(CheckedAtKey, TimeUtil.NowUtcIso());
            return GetStatus();
        }
        finally
        {
            _gate.Release();
        }
    }

    private UpdateStatus BuildStatus(CachedRelease? latest, string currentVersion, string? error, string? checkedAt)
    {
        var tag = (latest?.TagName ?? "").Trim();
        var latestVersion = tag.TrimStart('v', 'V');
        var hasUpdate = latest != null && !latest.Draft && !latest.Prerelease && VersionCompare.IsNewerRelease(tag, currentVersion);
        return new UpdateStatus
        {
            CurrentVersion = currentVersion,
            LatestVersion = latestVersion.Length > 0 ? latestVersion : null,
            HasUpdate = hasUpdate,
            ReleaseName = string.IsNullOrWhiteSpace(latest?.Name) ? null : latest!.Name,
            ReleaseNotes = string.IsNullOrWhiteSpace(latest?.Body) ? null : latest!.Body,
            PublishedAt = string.IsNullOrWhiteSpace(latest?.PublishedAt) ? null : latest!.PublishedAt,
            ReleaseUrl = string.IsNullOrWhiteSpace(latest?.HtmlUrl) ? null : latest!.HtmlUrl,
            WindowsDownloadUrl = FindAssetUrl(latest, ".exe", "win") ?? (string.IsNullOrWhiteSpace(latest?.HtmlUrl) ? null : latest!.HtmlUrl),
            AndroidDownloadUrl = FindAssetUrl(latest, ".apk", "android") ?? (string.IsNullOrWhiteSpace(latest?.HtmlUrl) ? null : latest!.HtmlUrl),
            CheckedAt = checkedAt,
            Error = error,
            Enabled = Enabled,
            Repo = Repo
        };
    }

    private static string? FindAssetUrl(CachedRelease? latest, string extension, string hint)
    {
        if (latest?.Assets == null || latest.Assets.Count == 0) return null;
        var match = latest.Assets.FirstOrDefault(a =>
            a.Name.EndsWith(extension, StringComparison.OrdinalIgnoreCase) &&
            a.Name.Contains(hint, StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(a.DownloadUrl));
        if (match != null) return match.DownloadUrl;
        return latest.Assets.FirstOrDefault(a =>
            a.Name.EndsWith(extension, StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(a.DownloadUrl))?.DownloadUrl;
    }

    private CachedRelease? ReadCache()
    {
        var raw = _db.GetSetting(CacheKey);
        if (string.IsNullOrWhiteSpace(raw)) return null;
        try { return JsonSerializer.Deserialize<CachedRelease>(raw, JsonOpts); }
        catch (JsonException) { return null; }
    }

    private static DateTimeOffset? ParseTimestamp(string? text)
        => TimeUtil.TryParseIso(text, out var dto) ? dto : null;

    private sealed class GitHubRelease
    {
        public string? TagName { get; set; }
        public string? Name { get; set; }
        public string? Body { get; set; }
        public string? HtmlUrl { get; set; }
        public string? PublishedAt { get; set; }
        public bool Prerelease { get; set; }
        public bool Draft { get; set; }
        public List<GitHubAsset>? Assets { get; set; }
    }

    private sealed class GitHubAsset
    {
        public string? Name { get; set; }
        public string? BrowserDownloadUrl { get; set; }
        public long Size { get; set; }
    }

    private sealed class CachedRelease
    {
        public string TagName { get; set; } = "";
        public string Name { get; set; } = "";
        public string Body { get; set; } = "";
        public string HtmlUrl { get; set; } = "";
        public string PublishedAt { get; set; } = "";
        public bool Prerelease { get; set; }
        public bool Draft { get; set; }
        public List<CachedAsset> Assets { get; set; } = new();
    }

    private sealed class CachedAsset
    {
        public string Name { get; set; } = "";
        public string DownloadUrl { get; set; } = "";
        public long Size { get; set; }
    }
}

public sealed class UpdateStatus
{
    public string CurrentVersion { get; set; } = "";
    public string? LatestVersion { get; set; }
    public bool HasUpdate { get; set; }
    public string? ReleaseName { get; set; }
    public string? ReleaseNotes { get; set; }
    public string? PublishedAt { get; set; }
    public string? ReleaseUrl { get; set; }
    public string? WindowsDownloadUrl { get; set; }
    public string? AndroidDownloadUrl { get; set; }
    public string? CheckedAt { get; set; }
    public string? Error { get; set; }
    public bool Enabled { get; set; }
    public string Repo { get; set; } = "";
}

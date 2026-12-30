using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Dapper;
using ProblemLedger.Server.Domain;
using ProblemLedger.Server.Infrastructure;
using ProblemLedger.Server.Services;

namespace ProblemLedger.Server;

public static class ApiEndpoints
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static void Map(WebApplication app)
    {
        MapMobile(app);
        MapAdmin(app);
    }

    // ======================= 手机端 /api/v1 =======================

    private static void MapMobile(WebApplication app)
    {
        app.MapGet("/api/v1/probe", (SettingsService settings, CertificateStore certs, HttpContext ctx) =>
        {
            var cert = certs.GetOrCreate();
            return Results.Json(new
            {
                service = "weld-problem-ledger",
                protocol_version = 1,
                server_id = settings.ServerId,
                server_name = settings.ServerName,
                app_version = AppInfo.Version,
                requires_pairing = true,
                cert_fingerprint = CertificateStore.Fingerprint(cert)
            });
        });

        app.MapPost("/api/v1/pair", async (HttpContext ctx, DeviceService devices, SettingsService settings) =>
        {
            var req = await ReadJsonAsync<PairRequest>(ctx);
            var ip = NetworkUtil.NormalizeIp(ctx.Connection.RemoteIpAddress?.ToString());
            var result = devices.Pair(req, ip);
            return Results.Json(result);
        });

        app.MapMethods("/api/v1/presence", new[] { "GET", "POST" }, (HttpContext ctx, DeviceService devices, SettingsService settings, Db db) =>
        {
            var device = RequireDevice(ctx, devices);
            devices.Touch(device, NetworkUtil.NormalizeIp(ctx.Connection.RemoteIpAddress?.ToString()));
            return Results.Json(new
            {
                server_time = TimeUtil.ServerLocalIso(DateTimeOffset.UtcNow),
                config_version = settings.ConfigVersion,
                device_id = device.Id,
                device_name = device.Name,
                server_name = settings.ServerName,
                server_id = settings.ServerId
            });
        });

        app.MapGet("/api/v1/bootstrap", (HttpContext ctx, DeviceService devices, MasterDataService master, SettingsService settings) =>
        {
            var device = RequireDevice(ctx, devices);
            devices.Touch(device, NetworkUtil.NormalizeIp(ctx.Connection.RemoteIpAddress?.ToString()));
            return Results.Json(new
            {
                config_version = settings.ConfigVersion,
                server_time = TimeUtil.ServerLocalIso(DateTimeOffset.UtcNow),
                server_id = settings.ServerId,
                server_name = settings.ServerName,
                lines = master.GetLines().Select(l => new { id = l.Id, code = l.Code, name = l.Name }),
                stations = master.GetStations().Select(s => new { id = s.Id, line_id = s.LineId, code = s.Code, name = s.Name }),
                shifts = master.GetShifts().Select(s => new { id = s.Id, code = s.Code, name = s.Name }),
                ownership_options = master.GetOwnershipOptions().Select(o => new { id = o.Id, code = o.Code, name = o.Name }),
                shift_rule_sets = master.GetShiftRuleSets().Select(rs => new
                {
                    id = rs.Id, name = rs.Name, effective_from = rs.EffectiveFrom, effective_to = rs.EffectiveTo,
                    segments = rs.Segments.Select(g => new { shift_id = g.ShiftId, start_minute = g.StartMinute, end_minute = g.EndMinute, wraps = g.Wraps })
                }),
                limits = new
                {
                    max_photos_per_record = RecordValidator.MaxPhotos,
                    max_photo_mb = settings.MaxPhotoMb
                }
            });
        });

        app.MapGet("/api/v1/app-update", async (HttpContext ctx, DeviceService devices, UpdateService updates) =>
        {
            var device = RequireDevice(ctx, devices);
            devices.Touch(device, NetworkUtil.NormalizeIp(ctx.Connection.RemoteIpAddress?.ToString()));
            var q = ctx.Request.Query;
            var current = q["current_version"].FirstOrDefault();
            var refresh = q["refresh"].FirstOrDefault() is "1" or "true" or "True";
            var status = await updates.GetForMobileAsync(current, refresh);
            return Results.Json(new
            {
                current_version = status.CurrentVersion,
                latest_version = status.LatestVersion,
                has_update = status.HasUpdate,
                release_name = status.ReleaseName,
                release_notes = status.ReleaseNotes,
                published_at = status.PublishedAt,
                release_url = status.ReleaseUrl,
                download_url = status.AndroidDownloadUrl ?? status.ReleaseUrl,
                android_download_url = status.AndroidDownloadUrl,
                windows_download_url = status.WindowsDownloadUrl,
                checked_at = status.CheckedAt,
                error = status.Error,
                enabled = status.Enabled
            });
        });

        app.MapPut("/api/v1/photos/{sha256}", async (HttpContext ctx, string sha256, DeviceService devices, PhotoStore photos) =>
        {
            var device = RequireDevice(ctx, devices);
            devices.Touch(device, NetworkUtil.NormalizeIp(ctx.Connection.RemoteIpAddress?.ToString()));
            if (sha256.Length != 64 || !sha256.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
                throw ApiException.BadRequest("SHA-256 必须为 64 位小写十六进制。");
            var maxBytes = photos.MaxBytes;
            if (ctx.Request.ContentLength.HasValue && ctx.Request.ContentLength > maxBytes)
                throw new ApiException(413, ErrorCodes.PhotoTooLarge, $"照片超过大小上限 {maxBytes / (1024 * 1024)} MB。");
            using var ms = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = await ctx.Request.Body.ReadAsync(buffer, ctx.RequestAborted)) > 0)
            {
                if (ms.Length + read > maxBytes)
                    throw new ApiException(413, ErrorCodes.PhotoTooLarge, $"照片超过大小上限 {maxBytes / (1024 * 1024)} MB。");
                ms.Write(buffer, 0, read);
            }
            if (ms.Length == 0) throw new ApiException(400, ErrorCodes.PhotoInvalid, "照片内容为空。");
            var info = photos.Save(ms.ToArray(), sha256);
            return Results.Json(new
            {
                sha256 = info.Sha256,
                size_bytes = info.SizeBytes,
                width = info.Width,
                height = info.Height,
                mime = info.Mime
            });
        });

        app.MapPost("/api/v1/records", async (HttpContext ctx, DeviceService devices, RecordsService records, PhotoStore photos) =>
        {
            var device = RequireDevice(ctx, devices);
            var input = await ReadJsonAsync<RecordInput>(ctx);
            var idemKey = ctx.Request.Headers["Idempotency-Key"].FirstOrDefault();
            var rawBody = JsonSerializer.Serialize(input, JsonOpts);
            var requestHash = Db.Sha256Hex(rawBody);
            // 记录中的照片若未显式给 sha256，也校验
            var result = records.SaveFromDevice(device, input, idemKey, NetworkUtil.NormalizeIp(ctx.Connection.RemoteIpAddress?.ToString()), requestHash);
            return Results.Json(result);
        });

        app.MapGet("/api/v1/records/{id}", (HttpContext ctx, string id, DeviceService devices, RecordsService records) =>
        {
            var device = RequireDevice(ctx, devices);
            devices.Touch(device, NetworkUtil.NormalizeIp(ctx.Connection.RemoteIpAddress?.ToString()));
            var summary = records.GetForDevice(device, id);
            return Results.Json(summary);
        });

        app.MapDelete("/api/v1/records/{id}", async (HttpContext ctx, string id, DeviceService devices, RecordsService records) =>
        {
            var device = RequireDevice(ctx, devices);
            var body = await ReadOptionalJsonAsync<DeviceDeleteInput>(ctx) ?? new DeviceDeleteInput();
            int expectedVersion = body.ExpectedVersion;
            if (ctx.Request.Query.TryGetValue("expected_version", out var ev) && int.TryParse(ev, out var qv))
                expectedVersion = qv;
            records.SoftDeleteFromDevice(device, id, expectedVersion, body.Reason);
            return Results.Json(new { id, deleted = true });
        });

        // 设备下载服务端照片（用于对比/查看）
        app.MapGet("/api/v1/photos/{sha256}", (HttpContext ctx, string sha256, DeviceService devices, PhotoStore photos) =>
        {
            var device = RequireDevice(ctx, devices);
            if (sha256.Length == 64 && (sha256.All(c => c is >= '0' and <= '9') || sha256.All(c => c is >= 'a' and <= 'f')))
            {
                var path = photos.FindExistingPath(sha256, out var mime);
                if (path != null) return Results.File(path, mime ?? "image/jpeg");
            }
            throw ApiException.NotFound("照片不存在。");
        });
    }

    private class DeviceDeleteInput
    {
        public int ExpectedVersion { get; set; }
        public string? Reason { get; set; }
    }

    // ======================= PC 管理端 /api/admin =======================

    private static void MapAdmin(WebApplication app)
    {
        app.MapGet("/api/admin/health", () => Results.Json(new { ok = true }));

        app.MapGet("/api/admin/setup-status", (SettingsService settings) =>
            Results.Json(new { admin_password_set = settings.AdminPasswordSet, server_name = settings.ServerName, lan_port = settings.LanPort, local_port = settings.LocalPort }));

        app.MapPost("/api/admin/setup", async (HttpContext ctx, SettingsService settings, SessionService sessions) =>
        {
            if (settings.AdminPasswordSet)
                throw ApiException.Conflict("SETUP_COMPLETED", "系统已完成初始化设置。");
            var body = await ReadJsonAsync<SetupInput>(ctx);
            if (string.IsNullOrWhiteSpace(body.AdminPassword) || body.AdminPassword.Length < 8)
                throw ApiException.BadRequest("管理员密码至少 8 位。", new() { ["admin_password"] = "管理员密码至少 8 位。" });
            settings.SetAdminPassword(body.AdminPassword);
            if (!string.IsNullOrWhiteSpace(body.ServerName))
                settings.SetServerName(body.ServerName.Trim());
            var sessionId = sessions.CreateSession();
            sessions.AttachCookie(ctx, sessionId);
            return Results.Json(new { ok = true });
        });

        app.MapPost("/api/admin/login", async (HttpContext ctx, SessionService sessions) =>
        {
            var body = await ReadJsonAsync<LoginInput>(ctx);
            if (!sessions.TryLogin(body.Password, out var sessionId, out var error))
                throw new ApiException(401, ErrorCodes.Unauthorized, error ?? "密码不正确。");
            sessions.AttachCookie(ctx, sessionId!);
            var csrf = sessions.GetCsrf(sessionId!);
            return Results.Json(new { ok = true, csrf_token = csrf });
        });

        app.MapPost("/api/admin/logout", (HttpContext ctx, SessionService sessions) =>
        {
            var sid = ctx.Request.Cookies[SessionService.CookieName];
            if (!string.IsNullOrEmpty(sid)) sessions.DeleteSession(sid);
            ctx.Response.Cookies.Delete(SessionService.CookieName);
            return Results.Json(new { ok = true });
        });

        app.MapGet("/api/admin/me", (HttpContext ctx, SessionService sessions, SettingsService settings) =>
        {
            var admin = RequireAdmin(ctx, sessions, requireCsrf: false);
            return Results.Json(new { logged_in = true, csrf_token = admin.Csrf, server_name = settings.ServerName, config_version = settings.ConfigVersion });
        });

        // ---------- 台账 ----------
        app.MapGet("/api/admin/records", (HttpContext ctx, SessionService sessions, RecordsService records) =>
        {
            RequireAdmin(ctx, sessions);
            var filter = ParseRecordFilter(ctx.Request.Query);
            return Results.Json(records.Query(filter));
        });

        app.MapGet("/api/admin/records/{id}", (HttpContext ctx, string id, SessionService sessions, RecordsService records) =>
        {
            RequireAdmin(ctx, sessions);
            var row = records.GetById(id, includeDeleted: true);
            if (row == null) throw ApiException.NotFound("记录不存在。");
            var photos = row.Photos ?? new List<PhotoDto>();
            row.Photos = photos;
            return Results.Json(row);
        });

        app.MapPost("/api/admin/records", async (HttpContext ctx, SessionService sessions, RecordsService records) =>
        {
            var admin = RequireAdmin(ctx, sessions, requireCsrf: true);
            var input = await ReadJsonAsync<RecordInput>(ctx);
            input.ExpectedVersion = 0;
            if (string.IsNullOrWhiteSpace(input.Id)) input.Id = Guid.NewGuid().ToString();
            input.Source ??= "pc_manual";
            var row = records.SaveFromAdmin(input, admin.ActorId, input.ApplyAiAssisted, input.AiRunId);
            return Results.Json(row);
        });

        app.MapPut("/api/admin/records/{id}", async (HttpContext ctx, string id, SessionService sessions, RecordsService records) =>
        {
            var admin = RequireAdmin(ctx, sessions, requireCsrf: true);
            var input = await ReadJsonAsync<RecordInput>(ctx);
            input.Id = id;
            if (input.ExpectedVersion <= 0) throw ApiException.BadRequest("缺少 expected_version 版本号。");
            input.Source ??= "pc_manual";
            var row = records.SaveFromAdmin(input, admin.ActorId, input.ApplyAiAssisted, input.AiRunId);
            return Results.Json(row);
        });

        app.MapDelete("/api/admin/records/{id}", async (HttpContext ctx, string id, SessionService sessions, RecordsService records) =>
        {
            var admin = RequireAdmin(ctx, sessions, requireCsrf: true);
            var rawBody = await ReadRawBodyAsync(ctx);
            var reason = ctx.Request.Query["reason"].FirstOrDefault();
            if (string.IsNullOrWhiteSpace(reason) && !string.IsNullOrWhiteSpace(rawBody))
            {
                var body = ParseOptionalJson<ReasonInput>(rawBody);
                reason = body?.Reason;
            }
            if (string.IsNullOrWhiteSpace(reason)) reason = "管理员删除";
            int? version = null;
            if (int.TryParse(ctx.Request.Query["expected_version"].FirstOrDefault(), out var v)) version = v;
            var row = records.SoftDeleteFromAdmin(id, admin.ActorId, reason, version);
            return Results.Json(row);
        });

        app.MapPost("/api/admin/records/{id}/restore", async (HttpContext ctx, string id, SessionService sessions, RecordsService records) =>
        {
            var admin = RequireAdmin(ctx, sessions, requireCsrf: true);
            var rawBody = await ReadRawBodyAsync(ctx);
            var body = ParseOptionalJson<ReasonInput>(rawBody);
            var row = records.RestoreFromAdmin(id, admin.ActorId, body?.Reason);
            return Results.Json(row);
        });

        app.MapPost("/api/admin/records/{id}/reclassify", async (HttpContext ctx, string id, SessionService sessions, RecordsService records) =>
        {
            var admin = RequireAdmin(ctx, sessions, requireCsrf: true);
            var body = await ReadJsonAsync<ReclassifyInput>(ctx);
            var row = records.Reclassify(id, admin.ActorId, body.BusinessDate, body.ShiftId, body.Reason);
            return Results.Json(row);
        });

        // ---------- 照片 ----------
        app.MapPut("/api/admin/photos/{sha256}", async (HttpContext ctx, string sha256, SessionService sessions, PhotoStore photos) =>
        {
            RequireAdmin(ctx, sessions, requireCsrf: true);
            using var ms = new MemoryStream();
            await ctx.Request.Body.CopyToAsync(ms);
            if (ms.Length > photos.MaxBytes) throw new ApiException(413, ErrorCodes.PhotoTooLarge, "照片超过大小上限。");
            var info = photos.Save(ms.ToArray(), sha256);
            return Results.Json(new { sha256 = info.Sha256, size_bytes = info.SizeBytes, width = info.Width, height = info.Height, mime = info.Mime });
        });

        app.MapPost("/api/admin/records/{id}/photos", async (HttpContext ctx, string id, SessionService sessions, RecordsService records) =>
        {
            var admin = RequireAdmin(ctx, sessions, requireCsrf: true);
            var body = await ReadJsonAsync<AddPhotosInput>(ctx);
            var row = records.AddPhotosFromAdmin(id, admin.ActorId, body.Photos, body.ExpectedVersion, string.IsNullOrWhiteSpace(body.Source) ? "pc_import_photo" : body.Source);
            return Results.Json(row);
        });

        app.MapDelete("/api/admin/records/{recordId}/photos/{photoId}", async (HttpContext ctx, string recordId, string photoId, SessionService sessions, RecordsService records) =>
        {
            var admin = RequireAdmin(ctx, sessions, requireCsrf: true);
            var body = await ReadOptionalJsonAsync<ReasonInput>(ctx);
            var row = records.DeletePhotoFromAdmin(recordId, photoId, admin.ActorId, body?.Reason);
            return Results.Json(row);
        });

        app.MapGet("/api/admin/photos/{sha256}", (HttpContext ctx, string sha256, SessionService sessions, PhotoStore photos, bool? thumb) =>
        {
            RequireAdmin(ctx, sessions);
            if (sha256.Length != 64) throw ApiException.BadRequest("SHA-256 非法。");
            if (thumb == true)
            {
                var tp = photos.ThumbPath(sha256);
                if (File.Exists(tp)) return Results.File(tp, "image/jpeg");
            }
            var path = photos.FindExistingPath(sha256, out var mime);
            if (path == null) throw ApiException.NotFound("照片不存在。");
            return Results.File(path, mime ?? "image/jpeg");
        });

        // ---------- 主数据 ----------
        app.MapGet("/api/admin/master-data", (HttpContext ctx, SessionService sessions, MasterDataService master, SettingsService settings) =>
        {
            RequireAdmin(ctx, sessions);
            return Results.Json(new
            {
                config_version = settings.ConfigVersion,
                lines = master.GetLines(includeInactive: true),
                stations = master.GetStations(includeInactive: true),
                shifts = master.GetShifts(),
                ownership_options = master.GetOwnershipOptions(includeInactive: true),
                shift_rule_sets = master.GetShiftRuleSets()
            });
        });

        app.MapPut("/api/admin/master-data", async (HttpContext ctx, SessionService sessions, MasterDataService master) =>
        {
            var admin = RequireAdmin(ctx, sessions, requireCsrf: true);
            var input = await ReadJsonAsync<MasterDataInput>(ctx);
            var snapshot = master.SaveMasterData(input, admin.ActorId);
            return Results.Json(snapshot);
        });

        // ---------- 设备与配对码 ----------
        app.MapPost("/api/admin/pairing-codes", (HttpContext ctx, SessionService sessions, DeviceService devices) =>
        {
            var admin = RequireAdmin(ctx, sessions, requireCsrf: true);
            return Results.Json(devices.CreatePairingCode(admin.ActorId));
        });

        app.MapGet("/api/admin/devices", (HttpContext ctx, SessionService sessions, DeviceService devices) =>
        {
            RequireAdmin(ctx, sessions);
            var now = DateTimeOffset.UtcNow;
            var list = devices.List().Select(d => new
            {
                id = d.Id,
                name = d.Name,
                platform = d.Platform,
                app_version = d.AppVersion,
                paired_at = d.PairedAt,
                last_seen_at = d.LastSeenAt,
                last_ip = NetworkUtil.NormalizeIp(d.LastIp),
                revoked_at = d.RevokedAt,
                upload_count = d.UploadCount,
                status = !string.IsNullOrEmpty(d.RevokedAt) ? "已撤销"
                    : (d.LastSeenAt != null && TimeUtil.TryParseIso(d.LastSeenAt, out var ls) && now - ls <= TimeSpan.FromMinutes(2) ? "近期通信" : "已离线")
            }).ToList();
            return Results.Json(list);
        });

        app.MapPost("/api/admin/devices/{id}/revoke", async (HttpContext ctx, string id, SessionService sessions, DeviceService devices) =>
        {
            var admin = RequireAdmin(ctx, sessions, requireCsrf: true);
            var body = await ReadOptionalJsonAsync<ReasonInput>(ctx);
            devices.Revoke(id, admin.ActorId, body?.Reason);
            return Results.Json(new { ok = true });
        });

        // ---------- 探针 ----------
        app.MapGet("/api/admin/probe", (HttpContext ctx, SessionService sessions, SettingsService settings, DeviceService devices,
            AppPaths paths, MasterDataService master, CertificateStore certs, DataDirInfo dataDirInfo) =>
        {
            RequireAdmin(ctx, sessions);
            var db = ctx.RequestServices.GetRequiredService<Db>();
            using var conn = db.Open();
            var totalRecords = conn.ExecuteScalar<int>("SELECT COUNT(*) FROM records WHERE deleted_at IS NULL");
            var today = TimeUtil.ServerLocalDate(DateTimeOffset.UtcNow).ToString("yyyy-MM-dd");
            var todayRecords = conn.ExecuteScalar<int>("SELECT COUNT(*) FROM records WHERE deleted_at IS NULL AND business_date=@today", new { today });
            var lastUpload = conn.ExecuteScalar<string?>("SELECT MAX(last_seen_at) FROM devices WHERE last_seen_at IS NOT NULL");
            var lastRecord = conn.ExecuteScalar<string?>("SELECT MAX(updated_at_server) FROM records");
            var drive = new DriveInfo(Path.GetPathRoot(paths.DataDir)!);
            var freeBytes = drive.AvailableFreeSpace;
            var devicesList = devices.List();
            var now = DateTimeOffset.UtcNow;
            var cert = certs.GetOrCreate();
            var fw = FirewallService.Check(settings.LanPort);

            return Results.Json(new
            {
                status = "服务正常",
                version = AppInfo.Version,
                server_id = settings.ServerId,
                server_name = settings.ServerName,
                lan_ips = NetworkUtil.GetLanIPv4Addresses().Select(ip => ip.ToString()).ToList(),
                lan_port = settings.LanPort,
                local_port = settings.LocalPort,
                uptime_seconds = (long)(now - System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime()).TotalSeconds,
                data_dir = paths.DataDir,
                data_dir_source = dataDirInfo.Source,
                data_dir_changeable = dataDirInfo.Source is not ("arg" or "env"),
                disk_free_bytes = freeBytes,
                disk_warn = freeBytes < 5L * 1024 * 1024 * 1024,
                lan_firewall_allowed = fw.Allows,
                lan_firewall_detail = fw.Detail,
                lan_firewall_profiles = fw.CurrentProfiles,
                total_records = totalRecords,
                today_records = todayRecords,
                last_upload_at = lastUpload,
                last_record_update = lastRecord,
                cert_fingerprint_short = CertificateStore.Fingerprint(cert)[..8].ToUpperInvariant(),
                devices = devicesList.Select(d => new
                {
                    id = d.Id,
                    name = d.Name,
                    platform = d.Platform,
                    app_version = d.AppVersion,
                    last_seen_at = d.LastSeenAt,
                    last_ip = NetworkUtil.NormalizeIp(d.LastIp),
                    upload_count = d.UploadCount,
                    paired_at = d.PairedAt,
                    revoked_at = d.RevokedAt,
                    status = !string.IsNullOrEmpty(d.RevokedAt) ? "已撤销"
                        : (d.LastSeenAt != null && TimeUtil.TryParseIso(d.LastSeenAt, out var ls) && now - ls <= TimeSpan.FromMinutes(2) ? "近期通信" : "已离线")
                }).ToList(),
                server_time = TimeUtil.ServerLocalIso(now)
            });
        });

        app.MapPost("/api/admin/probe/port-check", (HttpContext ctx, SessionService sessions, SettingsService settings) =>
        {
            RequireAdmin(ctx, sessions, requireCsrf: true);
            var status = FirewallService.Check(settings.LanPort, useCache: false);
            return Results.Json(BuildPortCheckDto(status, settings.LocalPort));
        });

        // 自动放行局域网端口：管理员进程直接执行 netsh；非管理员弹出 UAC 授权（在服务端本机桌面确认）
        app.MapPost("/api/admin/probe/firewall-allow", async (HttpContext ctx, SessionService sessions, SettingsService settings) =>
        {
            RequireAdmin(ctx, sessions, requireCsrf: true);
            var port = settings.LanPort;
            var fix = await Task.Run(() => FirewallService.EnsureRule(port, promptElevation: true));
            return Results.Json(new
            {
                ok = fix.Ok,
                changed = fix.Changed,
                cancelled = fix.Cancelled,
                message = fix.Message,
                check = BuildPortCheckDto(fix.Status, settings.LocalPort)
            });
        });

        // ---------- 审计 ----------
        app.MapGet("/api/admin/audit", (HttpContext ctx, SessionService sessions, AuditServiceQueries audit) =>
        {
            RequireAdmin(ctx, sessions);
            var q = ctx.Request.Query;
            return Results.Json(audit.Query(new AuditQuery(
                q["entity_type"].FirstOrDefault(),
                q["entity_id"].FirstOrDefault(),
                q["action"].FirstOrDefault(),
                q["from"].FirstOrDefault(),
                q["to"].FirstOrDefault(),
                int.TryParse(q["page"].FirstOrDefault(), out var p) ? p : 1,
                int.TryParse(q["page_size"].FirstOrDefault(), out var ps) ? ps : 50)));
        });

        // ---------- 更新检查（GitHub Releases） ----------
        app.MapGet("/api/admin/update", (HttpContext ctx, SessionService sessions, UpdateService updates) =>
        {
            RequireAdmin(ctx, sessions);
            return Results.Json(ToUpdateDto(updates.GetStatus()));
        });

        app.MapPost("/api/admin/update/check", async (HttpContext ctx, SessionService sessions, UpdateService updates) =>
        {
            RequireAdmin(ctx, sessions, requireCsrf: true);
            return Results.Json(ToUpdateDto(await updates.CheckAsync(force: true)));
        });

        // ---------- 报表 ----------
        app.MapPost("/api/admin/reports", async (HttpContext ctx, SessionService sessions, ReportService reports) =>
        {
            var admin = RequireAdmin(ctx, sessions, requireCsrf: true);
            var body = await ReadJsonAsync<ReportInput>(ctx);
            var filter = body.Filter ?? new RecordFilter();
            if (string.Equals(body.Template, "fault", StringComparison.OrdinalIgnoreCase))
            {
                var (faultContent, faultName, faultType) = reports.GenerateFaultExcel(filter, admin.ActorId);
                return Results.File(faultContent, faultType, faultName, enableRangeProcessing: false);
            }
            var (content, fileName) = reports.GenerateExcel(filter, admin.ActorId, body.ReportType ?? "日报", body.AiSummary);
            return Results.File(content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                fileName, enableRangeProcessing: false);
        });

        app.MapPost("/api/admin/reports/preview", async (HttpContext ctx, SessionService sessions, RecordsService records) =>
        {
            RequireAdmin(ctx, sessions, requireCsrf: true);
            var body = await ReadJsonAsync<ReportInput>(ctx);
            var filter = body.Filter ?? new RecordFilter();
            filter.Page = 1; filter.PageSize = 1000;
            return Results.Json(records.Query(filter));
        });

        // ---------- AI ----------
        app.MapGet("/api/admin/ai/providers", (HttpContext ctx, SessionService sessions, AiService ai) =>
        {
            RequireAdmin(ctx, sessions);
            return Results.Json(ai.ListProviders());
        });

        app.MapPut("/api/admin/ai/providers", async (HttpContext ctx, SessionService sessions, AiService ai) =>
        {
            var admin = RequireAdmin(ctx, sessions, requireCsrf: true);
            var body = await ReadJsonAsync<AiProviderInput>(ctx);
            return Results.Json(ai.SaveProvider(body, admin.ActorId));
        });

        app.MapPost("/api/admin/ai/providers/{id}/test", async (HttpContext ctx, string id, SessionService sessions, AiService ai) =>
        {
            RequireAdmin(ctx, sessions, requireCsrf: true);
            return Results.Json(await ai.TestProviderAsync(id));
        });

        app.MapPost("/api/admin/ai/tasks", async (HttpContext ctx, SessionService sessions, AiService ai) =>
        {
            var admin = RequireAdmin(ctx, sessions, requireCsrf: true);
            var body = await ReadJsonAsync<AiTaskInput>(ctx);
            return Results.Json(await ai.RunTaskAsync(body, admin.ActorId));
        });

        app.MapGet("/api/admin/ai/runs", (HttpContext ctx, SessionService sessions, AiService ai) =>
        {
            RequireAdmin(ctx, sessions);
            return Results.Json(ai.ListRuns());
        });

        // ---------- 数据目录 ----------
        app.MapGet("/api/admin/data-dir", (HttpContext ctx, SessionService sessions, DataDirService dataDir) =>
        {
            RequireAdmin(ctx, sessions);
            return Results.Json(dataDir.GetInfo());
        });

        app.MapPost("/api/admin/data-dir", async (HttpContext ctx, SessionService sessions, DataDirService dataDir) =>
        {
            var admin = RequireAdmin(ctx, sessions, requireCsrf: true);
            var body = await ReadJsonAsync<DataDirChangeInput>(ctx);
            return Results.Json(dataDir.Change(body, admin.ActorId));
        });

        app.MapPost("/api/admin/data-dir/pick", (HttpContext ctx, SessionService sessions, AppPaths paths) =>
        {
            RequireAdmin(ctx, sessions, requireCsrf: true);
            return Results.Json(new { path = PickFolder(paths.DataDir) });
        });

        app.MapPost("/api/admin/data-dir/reset", (HttpContext ctx, SessionService sessions, DataDirService dataDir) =>
        {
            var admin = RequireAdmin(ctx, sessions, requireCsrf: true);
            return Results.Json(dataDir.Reset(admin.ActorId));
        });

        // ---------- 服务端预设工作流：文本台账补录（先预览，commit=true 才写库） ----------
        app.MapPost("/api/admin/workflows/text-ledger", async (HttpContext ctx, SessionService sessions, TextLedgerWorkflowService workflow) =>
        {
            var admin = RequireAdmin(ctx, sessions, requireCsrf: true);
            var body = await ReadJsonAsync<TextLedgerInput>(ctx);
            return Results.Json(await workflow.RunAsync(body, admin.ActorId, ctx.RequestAborted));
        });

        // ---------- 导入手机导出台账（zip） ----------
        // 请求体直接是 zip 字节流（application/octet-stream），?commit=true 才真正写库，默认只解析预览。
        app.MapPost("/api/admin/import/phone-export", async (HttpContext ctx, SessionService sessions, PhoneExportImportService importer) =>
        {
            var admin = RequireAdmin(ctx, sessions, requireCsrf: true);
            var commit = ctx.Request.Query["commit"].FirstOrDefault() is "1" or "true" or "True";
            var fileName = ctx.Request.Query["file_name"].FirstOrDefault();
            var maxBody = PhoneExportImportService.MaxUploadBytes;
            var sizeFeature = ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
            if (sizeFeature is { IsReadOnly: false }) sizeFeature.MaxRequestBodySize = maxBody + 1024 * 1024;
            if (ctx.Request.ContentLength is { } contentLength && contentLength > maxBody)
                throw new ApiException(413, ErrorCodes.ValidationError, $"压缩包超过上限 {maxBody / (1024 * 1024)} MB，请缩小手机端导出筛选范围后重试。");
            return Results.Json(await importer.ImportAsync(ctx.Request.Body, fileName, admin.ActorId, commit, ctx.RequestAborted));
        });

        // ---------- 备份 ----------
        app.MapPost("/api/admin/backup", (HttpContext ctx, SessionService sessions, AppPaths paths, Db db, SettingsService settings) =>
        {
            var admin = RequireAdmin(ctx, sessions, requireCsrf: true);
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var dir = Path.Combine(paths.BackupsDir, stamp);
            Directory.CreateDirectory(dir);
            var dest = Path.Combine(dir, "ledger.db");
            using (var src = db.Open())
            using (var dst = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={dest}"))
            {
                dst.Open();
                src.BackupDatabase(dst);
            }
            // 照片增量清单
            var photoCount = Directory.Exists(paths.PhotosDir) ? Directory.GetFiles(paths.PhotosDir, "*.*", SearchOption.AllDirectories).Length : 0;
            File.WriteAllText(Path.Combine(dir, "backup-info.txt"),
                $"备份时间: {TimeUtil.ServerLocalIso(DateTimeOffset.UtcNow)}\r\n数据库: ledger.db\r\n照片文件数: {photoCount}\r\n说明: 照片目录未复制，请单独复制 data/photos 增量。\r\n");
            using var conn = db.Open();
            AuditService.Write(conn, null, "admin", admin.ActorId, "backup.create", "backup", stamp, null, null, "手动备份");
            return Results.Json(new { ok = true, path = dir, photo_files = photoCount, created_at = TimeUtil.ServerLocalIso(DateTimeOffset.UtcNow) });
        });

        app.MapGet("/api/admin/backup", (HttpContext ctx, SessionService sessions, AppPaths paths) =>
        {
            RequireAdmin(ctx, sessions);
            var items = Directory.Exists(paths.BackupsDir)
                ? Directory.GetDirectories(paths.BackupsDir).Select(d => new
                {
                    name = Path.GetFileName(d),
                    created_at = Directory.GetCreationTime(d).ToString("yyyy-MM-dd HH:mm:ss"),
                    size_bytes = Directory.GetFiles(d, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length)
                }).OrderByDescending(x => x.name).ToList()
                : new();
            return Results.Json(new { backup_dir = paths.BackupsDir, items });
        });
    }

    // ======================= 辅助 =======================

    private record AdminContext(string ActorId, string Csrf);

    private static AdminContext RequireAdmin(HttpContext ctx, SessionService sessions, bool requireCsrf = false)
    {
        var sid = ctx.Request.Cookies[SessionService.CookieName];
        if (string.IsNullOrWhiteSpace(sid)) throw ApiException.Unauthorized("请先登录管理员账号。");
        var csrf = sessions.GetCsrf(sid);
        if (csrf == null) throw ApiException.Unauthorized("会话已过期，请重新登录。");
        if (requireCsrf)
        {
            var provided = ctx.Request.Headers["X-CSRF-Token"].FirstOrDefault();
            if (string.IsNullOrEmpty(provided) || !System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                    System.Text.Encoding.UTF8.GetBytes(provided), System.Text.Encoding.UTF8.GetBytes(csrf)))
                throw new ApiException(403, ErrorCodes.Forbidden, "CSRF 校验失败。");
            // 校验 Origin 仅允许本机回环或局域网来源的页面
            var origin = ctx.Request.Headers.Origin.FirstOrDefault();
            if (!string.IsNullOrEmpty(origin) && Uri.TryCreate(origin, UriKind.Absolute, out var uri))
            {
                var host = ctx.Request.Host.Host;
                var isLoopback = uri.Host is "127.0.0.1" or "localhost";
                if (!isLoopback && !string.Equals(uri.Host, host, StringComparison.OrdinalIgnoreCase))
                    throw new ApiException(403, ErrorCodes.Forbidden, "来源不被允许。");
            }
        }
        return new AdminContext("admin@" + Environment.MachineName, csrf);
    }

    private static DeviceRow RequireDevice(HttpContext ctx, DeviceService devices)
    {
        var auth = ctx.Request.Headers.Authorization.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(auth) || !auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            throw ApiException.Unauthorized("缺少设备令牌。");
        var token = auth["Bearer ".Length..].Trim();
        var device = devices.Authenticate(token);
        if (device == null) throw ApiException.Unauthorized("设备令牌无效或已被撤销，请重新配对。");
        return device;
    }

    private static object ToUpdateDto(UpdateStatus s) => new
    {
        current_version = s.CurrentVersion,
        latest_version = s.LatestVersion,
        has_update = s.HasUpdate,
        release_name = s.ReleaseName,
        release_notes = s.ReleaseNotes,
        published_at = s.PublishedAt,
        release_url = s.ReleaseUrl,
        download_url = s.WindowsDownloadUrl ?? s.ReleaseUrl,
        windows_download_url = s.WindowsDownloadUrl,
        android_download_url = s.AndroidDownloadUrl,
        checked_at = s.CheckedAt,
        error = s.Error,
        enabled = s.Enabled,
        repo = s.Repo
    };

    private static object BuildPortCheckDto(FirewallStatus fw, int localPort)
    {
        var tips = new List<string>();
        if (!fw.Listening)
            tips.Add($"本机局域网端口 {fw.Port} 未在监听：服务可能未启动或端口被占用（查看 data\\logs\\server.log）");
        if (fw.Listening && fw.FirewallEnabled && !fw.Allows)
            tips.Add($"Windows 防火墙尚未放行入站 TCP {fw.Port}（当前网络：{fw.CurrentProfiles}）——点击“自动放行端口”，或以管理员身份执行：netsh advfirewall firewall add rule name=\"{FirewallService.RuleName(fw.Port)}\" dir=in action=allow protocol=TCP localport={fw.Port} profile=any enable=yes");
        tips.Add("若手机扫描不到服务端：确认手机与服务器在同一局域网/网段、AP 未开启客户端隔离；建议把服务器网络设为“专用网络”");
        tips.Add("手机与电脑时间尽量保持一致，否则发生时间与班次预览可能偏差");
        return new
        {
            ok = fw.Listening && fw.Allows,
            lan_port = fw.Port,
            local_port = localPort,
            listening = fw.Listening,
            firewall_enabled = fw.FirewallEnabled,
            firewall_allows = fw.Allows,
            current_profiles = fw.CurrentProfiles,
            matched_rules = fw.MatchedRules,
            is_admin = fw.IsAdmin,
            summary = (fw.Listening ? "" : $"局域网端口 {fw.Port} 未在监听。") + fw.Detail,
            detail = fw.Detail,
            tips
        };
    }

    /// <summary>在服务端 PC 上弹出系统“选择文件夹”对话框，返回用户选择的目录（取消/无桌面会话返回 null）。</summary>
    private static string? PickFolder(string? initialDir)
    {
        string? picked = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var dlg = new System.Windows.Forms.FolderBrowserDialog
                {
                    Description = "选择数据存放目录（建议选择本机非系统盘的空文件夹）",
                    UseDescriptionForTitle = true,
                    ShowNewFolderButton = true
                };
                if (!string.IsNullOrWhiteSpace(initialDir) && Directory.Exists(initialDir)) dlg.SelectedPath = initialDir;
                if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK) picked = dlg.SelectedPath;
            }
            catch
            {
                // 无桌面会话或对话框失败时按取消处理，界面仍可手工输入路径
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        thread.Join(TimeSpan.FromMinutes(5));
        return picked;
    }

    private static async Task<T> ReadJsonAsync<T>(HttpContext ctx)
    {
        try
        {
            var result = await JsonSerializer.DeserializeAsync<T>(ctx.Request.Body, JsonOpts, ctx.RequestAborted);
            if (result == null) throw ApiException.BadRequest("请求体不能为空。");
            return result;
        }
        catch (JsonException ex)
        {
            throw ApiException.BadRequest("请求 JSON 格式不正确：" + ex.Message);
        }
    }

    private static async Task<string?> ReadRawBodyAsync(HttpContext ctx)
    {
        using var reader = new StreamReader(ctx.Request.Body, System.Text.Encoding.UTF8);
        var text = await reader.ReadToEndAsync();
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private static T? ParseOptionalJson<T>(string? raw) where T : class
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        try { return JsonSerializer.Deserialize<T>(raw, JsonOpts); }
        catch (JsonException) { return null; }
    }

    private static async Task<T?> ReadOptionalJsonAsync<T>(HttpContext ctx) where T : class
    {
        try
        {
            if (ctx.Request.ContentLength is 0) return null;
            var result = await JsonSerializer.DeserializeAsync<T>(ctx.Request.Body, JsonOpts, ctx.RequestAborted);
            return result;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static RecordFilter ParseRecordFilter(IQueryCollection q)
    {
        int page = 1, pageSize = 100;
        int.TryParse(q["page"].FirstOrDefault(), out page);
        int.TryParse(q["page_size"].FirstOrDefault(), out pageSize);
        return new RecordFilter
        {
            DateFrom = q["date_from"].FirstOrDefault(),
            DateTo = q["date_to"].FirstOrDefault(),
            ShiftId = q["shift_id"].FirstOrDefault(),
            LineId = q["line_id"].FirstOrDefault(),
            StationId = q["station_id"].FirstOrDefault(),
            Station = q["station"].FirstOrDefault(),
            Status = q["status"].FirstOrDefault(),
            Keyword = q["keyword"].FirstOrDefault(),
            IncludeDeleted = q["include_deleted"].FirstOrDefault() == "true",
            Page = Math.Max(1, page),
            PageSize = Math.Clamp(pageSize, 1, 1000),
            SortBy = q["sort_by"].FirstOrDefault(),
            SortDir = q["sort_dir"].FirstOrDefault()
        };
    }
}

public class SetupInput
{
    public string AdminPassword { get; set; } = "";
    public string? ServerName { get; set; }
}

public class LoginInput
{
    public string Password { get; set; } = "";
}

public class ReasonInput
{
    public string? Reason { get; set; }
}

public class ReclassifyInput
{
    public string BusinessDate { get; set; } = "";
    public string ShiftId { get; set; } = "";
    public string? Reason { get; set; }
}

public class AddPhotosInput
{
    public int? ExpectedVersion { get; set; }
    public string Source { get; set; } = "pc_import_photo";
    public List<PhotoRefInput> Photos { get; set; } = new();
}

public class ReportInput
{
    public RecordFilter? Filter { get; set; }
    public string? ReportType { get; set; }
    public string? AiSummary { get; set; }
    /// <summary>standard（默认）| fault（故障记录汇报表模板：按业务日期/班次/线体分页）。</summary>
    public string? Template { get; set; }
}

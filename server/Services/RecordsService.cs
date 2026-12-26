using System.Text.Json;
using System.Text.Json.Serialization;
using Dapper;
using Microsoft.Data.Sqlite;
using ProblemLedger.Server.Domain;
using ProblemLedger.Server.Infrastructure;

namespace ProblemLedger.Server.Services;

public class RecordFilter
{
    public string? DateFrom { get; set; }
    public string? DateTo { get; set; }
    public string? ShiftId { get; set; }
    public string? LineId { get; set; }
    public string? StationId { get; set; }
    public string? Station { get; set; }
    public string? Status { get; set; }
    public string? Keyword { get; set; }
    public bool IncludeDeleted { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 100;
    public string? SortBy { get; set; }
    public string? SortDir { get; set; }
}

public class RecordSummaryDto
{
    public string Id { get; set; } = "";
    public int Version { get; set; }
    public string LineId { get; set; } = "";
    public string StationId { get; set; } = "";
    public string OwnershipId { get; set; } = "";
    public string? OwnershipName { get; set; }
    public string Problem { get; set; } = "";
    public string Analysis { get; set; } = "";
    public string Resolution { get; set; } = "";
    public string OccurredStart { get; set; } = "";
    public string? OccurredEnd { get; set; }
    public string Status { get; set; } = "open";
    public string BusinessDate { get; set; } = "";
    public string ShiftId { get; set; } = "";
    public string? ShiftName { get; set; }
    public string? OperatorLabel { get; set; }
    public string? UpdatedAtServer { get; set; }
    public List<PhotoDto> Photos { get; set; } = new();
}

public class RecordQueryResult
{
    [JsonPropertyName("total")] public int Total { get; set; }
    [JsonPropertyName("page")] public int Page { get; set; }
    [JsonPropertyName("page_size")] public int PageSize { get; set; }
    [JsonPropertyName("items")] public List<RecordRow> Items { get; set; } = new();
}

public class RecordSaveResult
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("version")] public int Version { get; set; }
    [JsonPropertyName("business_date")] public string? BusinessDate { get; set; }
    [JsonPropertyName("shift")] public ShiftRef Shift { get; set; } = new();
    [JsonPropertyName("shift_rule_set_id")] public string? ShiftRuleSetId { get; set; }
    [JsonPropertyName("status")] public string Status { get; set; } = "";
    [JsonPropertyName("photos")] public List<string> Photos { get; set; } = new();
    [JsonPropertyName("server_time")] public string ServerTime { get; set; } = "";
}

public class ShiftRef
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
}

public class RecordsService
{
    private readonly Db _db;
    private readonly PhotoStore _photos;
    private readonly SettingsService _settings;

    public RecordsService(Db db, PhotoStore photos, SettingsService settings)
    {
        _db = db;
        _photos = photos;
        _settings = settings;
    }

    // ---------- 保存（设备/管理员共用核心） ----------

    public RecordSaveResult SaveFromDevice(DeviceRow device, RecordInput input, string? idempotencyKey, string? ip, string? requestHash)
    {
        // 幂等记录与保存放在同一事务：要么都成功，要么都回滚，避免重试产生重复版本
        var result = _db.WithTransaction((conn, tx) =>
        {
            if (!string.IsNullOrWhiteSpace(idempotencyKey))
            {
                var cached = conn.QueryFirstOrDefault<(int ResponseCode, string ResponseJson, string RequestHash)>(
                    "SELECT response_code,response_json,request_hash FROM sync_request_log WHERE idempotency_key=@k", new { k = idempotencyKey }, tx);
                if (cached.ResponseJson != null)
                {
                    if (!string.IsNullOrEmpty(requestHash) && cached.RequestHash != requestHash)
                        throw ApiException.Conflict(ErrorCodes.ValidationError, "幂等键已用于不同的请求内容。");
                    return JsonSerializer.Deserialize<RecordSaveResult>(cached.ResponseJson)
                        ?? throw new ApiException(500, ErrorCodes.InternalError, "幂等响应缓存损坏。");
                }
            }

            var saved = SaveCore(conn, tx, input, device, "device", device.Id, "mobile", allowConflictResolve: input.ConflictResolved == true);
            if (!string.IsNullOrWhiteSpace(idempotencyKey))
            {
                conn.Execute(@"INSERT OR REPLACE INTO sync_request_log(idempotency_key,request_hash,response_code,response_json,created_at)
                               VALUES(@k,@h,200,@j,@t)",
                    new { k = idempotencyKey, h = requestHash ?? "", j = JsonSerializer.Serialize(saved), t = TimeUtil.NowUtcIso() }, tx);
            }
            return saved;
        });

        using var conn2 = _db.Open();
        conn2.Execute("UPDATE devices SET last_seen_at=@now, last_ip=@ip, upload_count=upload_count+1 WHERE id=@id",
            new { now = TimeUtil.NowUtcIso(), ip, id = device.Id });
        return result;
    }

    public RecordRow SaveFromAdmin(RecordInput input, string actorId, bool applyAiAssisted = false, string? aiRunId = null)
    {
        using var conn = _db.Open();
        if (string.IsNullOrWhiteSpace(input.Id))
            input.Id = Guid.NewGuid().ToString();
        var existingRow = conn.QueryFirstOrDefault<RecordRow>("SELECT id, source, operator_label AS OperatorLabel FROM records WHERE id=@id", new { id = input.Id });
        if (string.IsNullOrWhiteSpace(input.OperatorLabel))
            input.OperatorLabel = existingRow?.OperatorLabel ?? "管理员";
        if (string.IsNullOrWhiteSpace(input.CreatedAtClient))
            input.CreatedAtClient = TimeUtil.NowUtcIso();

        var exists = existingRow != null;
        var row = _db.WithTransaction((c, tx) =>
        {
            var saved = SaveCore(c, tx, input, null, "admin", actorId, input.Source ?? "pc_manual", allowConflictResolve: true, applyAiAssisted: applyAiAssisted, aiRunId: aiRunId,
                adminReason: input.AdminReason);
            return LoadRow(c, tx, saved.Id, includeDeleted: true)!;
        });

        AuditService.Write(conn, null, "admin", actorId, applyAiAssisted ? "ai.apply" : (exists ? "record.update" : "record.create"),
            "record", row.Id, null, JsonSerializer.Serialize(SnapshotForAudit(row)), input.AdminReason);
        return row;
    }

    // 冲突处理：手机端“保留手机版本”会带 conflict_resolved=true，以服务端当前版本为基准覆盖；默认不允许静默覆盖
    private RecordSaveResult SaveCore(SqliteConnection conn, SqliteTransaction tx, RecordInput input, DeviceRow? device, string actorType, string? actorId, string source,
        bool allowConflictResolve, bool applyAiAssisted = false, string? aiRunId = null, string? adminReason = null)
    {
        var canResolveConflict = input.ConflictResolved == true;
        var now = DateTimeOffset.UtcNow;
        var nowIso = TimeUtil.ToUtcIso(now);

        if (string.IsNullOrWhiteSpace(input.Id) || !Guid.TryParse(input.Id, out _))
            throw ApiException.BadRequest("记录 ID 必须为 UUID。", new() { ["id"] = "记录 ID 必须为 UUID。" });

        var existing = LoadRow(conn, tx, input.Id, includeDeleted: true);

        if (existing != null && !string.IsNullOrEmpty(existing.DeletedAt))
            throw ApiException.NotFound("记录已被删除。");

        // 版本校验
        if (existing == null)
        {
            if (input.ExpectedVersion != 0)
                throw ApiException.NotFound("记录不存在，无法更新。");
        }
        else
        {
            if (existing.Version != input.ExpectedVersion)
            {
                if (!canResolveConflict)
                {
                    throw ApiException.Conflict(ErrorCodes.VersionConflict, "记录已被修改，请比较后重试。", new()
                    {
                        ["current_version"] = existing.Version,
                        ["client_expected_version"] = input.ExpectedVersion,
                        ["server_record"] = BuildSummary(conn, tx, existing)
                    });
                }
            }
        }

        // 线体为可选主数据（填写时校验有效性）；工位为必填自由文本，兼容旧客户端仍传工位主数据 ID 的情况
        // 线体/问题归属：null = 请求未提供（更新时保留原值与快照）；"" = 显式清空
        // 与库中现值相同的线体/归属（例如该主数据项后来被停用或删除的历史记录）视为“未变更”予以保留，
        // 不因主数据变更而拦截管理员改状态等其他字段的保存；只有新选择/新提交的值才要求是启用中的主数据。
        Line? line = null;
        Station? station = null;
        var stationText = (input.StationId ?? "").Trim();
        var fieldErrors = new Dictionary<string, string>();
        var effectiveLineId = existing?.LineId ?? "";
        var effectiveLineName = existing?.LineNameSnapshot ?? "";
        if (input.LineId != null)
        {
            effectiveLineId = input.LineId;
            effectiveLineName = "";
            if (!string.IsNullOrWhiteSpace(input.LineId))
            {
                var lineUnchanged = existing != null && string.Equals(input.LineId.Trim(), existing.LineId, StringComparison.Ordinal);
                if (lineUnchanged)
                {
                    effectiveLineName = existing!.LineNameSnapshot ?? "";
                }
                else
                {
                    line = conn.QueryFirstOrDefault<Line>("SELECT id,code,name,sort_order AS SortOrder,active,created_at AS CreatedAt,updated_at AS UpdatedAt FROM lines WHERE id=@id AND active=1", new { id = input.LineId }, tx);
                    if (line == null) fieldErrors["line_id"] = "线体不存在或已停用。";
                    else effectiveLineName = line.Name;
                }
            }
        }
        if (stationText.Length > 0)
        {
            station = conn.QueryFirstOrDefault<Station>("SELECT id,line_id AS LineId,code,name,sort_order AS SortOrder,active,created_at AS CreatedAt,updated_at AS UpdatedAt FROM stations WHERE id=@id AND active=1", new { id = stationText }, tx);
            if (station != null && line != null && station.LineId != line.Id) fieldErrors["station_id"] = "所选工位不属于所选线体。";
        }
        var savedStationId = station != null ? station.Id : stationText;
        var savedStationName = station != null ? station.Name : stationText;
        OwnershipOption? ownership = null;
        var effectiveOwnershipId = existing?.OwnershipId ?? "";
        if (input.OwnershipId != null)
        {
            var incomingOwnership = input.OwnershipId.Trim();
            effectiveOwnershipId = incomingOwnership;
            if (incomingOwnership.Length > 0)
            {
                var ownershipUnchanged = existing != null && string.Equals(incomingOwnership, existing.OwnershipId, StringComparison.Ordinal);
                if (!ownershipUnchanged)
                {
                    ownership = conn.QueryFirstOrDefault<OwnershipOption>("SELECT id,code,name,sort_order AS SortOrder,active,created_at AS CreatedAt,updated_at AS UpdatedAt FROM ownership_options WHERE id=@id AND active=1", new { id = incomingOwnership }, tx);
                    if (ownership == null) fieldErrors["ownership_id"] = "问题归属不存在或已停用。";
                    else effectiveOwnershipId = ownership.Id;
                }
            }
        }
        if (fieldErrors.Count > 0)
            throw ApiException.BadRequest(fieldErrors.First().Value, fieldErrors.ToDictionary(k => k.Key, v => (object?)v.Value));

        var effectiveAnalysis = input.Analysis ?? existing?.Analysis ?? "";
        var effectiveResolution = input.Resolution ?? existing?.Resolution ?? "";

        // 照片合并（只追加）：现有服务端照片保留；客户端新照片追加
        var finalPhotos = new List<PhotoRefInput>();
        var existingPhotos = existing == null
            ? new List<PhotoDto>()
            : LoadPhotos(conn, tx, existing.Id, activeOnly: true);
        foreach (var p in existingPhotos)
            finalPhotos.Add(new PhotoRefInput { PhotoId = p.Id, Sha256 = p.Sha256, CapturedAt = p.CapturedAt, Source = p.Source });

        if (input.Photos != null)
        {
            foreach (var p in input.Photos)
            {
                if (string.IsNullOrWhiteSpace(p.PhotoId) || !Guid.TryParse(p.PhotoId, out _))
                    throw ApiException.BadRequest("照片 ID 必须为 UUID。", new() { ["photos"] = "照片 ID 必须为 UUID。" });
                if (finalPhotos.Any(x => x.PhotoId == p.PhotoId)) continue;
                finalPhotos.Add(p);
            }
        }

        var validation = RecordValidator.Validate(input, finalPhotos.Count);
        if (!validation.IsValid)
        {
            throw ApiException.BadRequest(validation.FirstErrorMessage ?? "字段校验失败。",
                validation.FieldErrors.ToDictionary(k => k.Key, v => (object?)v.Value));
        }

        // 照片是否都已经上传到服务端
        var missing = new List<string>();
        foreach (var p in finalPhotos)
        {
            var sha = (p.Sha256 ?? "").ToLowerInvariant();
            if (sha.Length != 64) { missing.Add(p.PhotoId); continue; }
            if (_photos.FindExistingPath(sha, out _) == null) missing.Add(p.PhotoId);
        }
        if (missing.Count > 0)
            throw ApiException.Conflict(ErrorCodes.PhotoMissing, "记录引用的照片尚未上传到服务端，请先补传照片。", new() { ["missing_photo_ids"] = missing });

        // 归类
        TimeUtil.TryParseIso(input.OccurredStart, out var occurredStartUtc);
        string? businessDate = existing?.BusinessDate;
        string? shiftId = existing?.ShiftId;
        string? ruleSetId = existing?.ShiftRuleSetId;
        var classificationOverridden = existing?.ClassificationOverridden ?? false;
        var overrideReason = existing?.OverrideReason;
        var startChanged = existing == null || !TimeUtil.TryParseIso(existing.OccurredStart, out var oldStart) || oldStart != occurredStartUtc;

            if (existing != null && (!startChanged || classificationOverridden) && existing.BusinessDate != null && existing.ShiftId != null)
            {
                // 保留原归类
            }
            else if (!classificationOverridden)
            {
                var ruleSets = LoadRuleSets(conn, tx);
                var cls = ShiftRules.Classify(occurredStartUtc, ruleSets);
                if (cls == null)
                    throw ApiException.Conflict(ErrorCodes.ShiftUnclassified, "发生时间无法匹配任何班次规则，请联系管理员检查班次配置。",
                        new() { ["occurred_start"] = input.OccurredStart });
                businessDate = cls.BusinessDate;
                shiftId = cls.ShiftId;
                ruleSetId = cls.RuleSetId;
            }
            if (existing != null && classificationOverridden && startChanged)
            {
                classificationOverridden = false;
                overrideReason = null;
            }

        int newVersion;
        var updatedSource = existing != null && existing.Source == "mobile" && source == "pc_manual" ? existing.Source : source;
        if (existing == null)
        {
            newVersion = 1;
            conn.Execute(@"INSERT INTO records(id,business_date,shift_id,shift_rule_set_id,line_id,station_id,line_name_snapshot,station_name_snapshot,ownership_id,
                              problem,analysis,resolution,occurred_start,occurred_end,status,operator_label,device_id,source,version,
                              classification_overridden,override_reason,created_at_client,created_at_server,updated_at_server,ai_assisted)
                           VALUES(@Id,@businessDate,@shiftId,@ruleSetId,@LineId,@StationId,@LineName,@StationName,@OwnershipId,
                              @Problem,@Analysis,@Resolution,@OccurredStart,@OccurredEnd,@Status,@OperatorLabel,@DeviceId,@Source,1,
                              0,NULL,@CreatedAtClient,@now,@now,@aiAssisted)",
                new
                {
                    input.Id, businessDate, shiftId, ruleSetId, LineId = effectiveLineId, StationId = savedStationId,
                    LineName = effectiveLineName, StationName = savedStationName,
                    OwnershipId = effectiveOwnershipId,
                    Problem = input.Problem, Analysis = effectiveAnalysis, Resolution = effectiveResolution,
                    OccurredStart = TimeUtil.ToUtcIso(occurredStartUtc), OccurredEnd = ParseUtcOrNull(input.OccurredEnd),
                    input.Status, input.OperatorLabel, DeviceId = device?.Id, Source = source,
                    CreatedAtClient = input.CreatedAtClient, now = nowIso, aiAssisted = applyAiAssisted ? 1 : 0
                }, tx);
        }
        else
        {
            newVersion = existing.Version + 1;
            conn.Execute(@"UPDATE records SET business_date=@businessDate, shift_id=@shiftId, shift_rule_set_id=@ruleSetId,
                              line_id=@LineId, station_id=@StationId, line_name_snapshot=@LineName, station_name_snapshot=@StationName,
                              ownership_id=@OwnershipId,
                              problem=@Problem, analysis=@Analysis, resolution=@Resolution,
                              occurred_start=@OccurredStart, occurred_end=@OccurredEnd, status=@Status, operator_label=@OperatorLabel,
                              source=@Source,
                              version=@newVersion, classification_overridden=@classificationOverridden, override_reason=@overrideReason,
                              updated_at_server=@now, ai_assisted=CASE WHEN @aiAssisted=1 THEN 1 ELSE ai_assisted END
                           WHERE id=@Id",
                new
                {
                    input.Id, businessDate, shiftId, ruleSetId, LineId = effectiveLineId, StationId = savedStationId,
                    LineName = effectiveLineName, StationName = savedStationName,
                    OwnershipId = effectiveOwnershipId,
                    Problem = input.Problem, Analysis = effectiveAnalysis, Resolution = effectiveResolution,
                    OccurredStart = TimeUtil.ToUtcIso(occurredStartUtc), OccurredEnd = ParseUtcOrNull(input.OccurredEnd),
                    input.Status, OperatorLabel = input.OperatorLabel ?? existing.OperatorLabel,
                    Source = updatedSource, newVersion, classificationOverridden = classificationOverridden ? 1 : 0, overrideReason,
                    now = nowIso, aiAssisted = applyAiAssisted ? 1 : 0
                }, tx);
        }

        // 新照片关联
        var existingIds = existingPhotos.Select(p => p.Id).ToHashSet();
        var sortOrder = existingPhotos.Count;
        foreach (var p in finalPhotos)
        {
            if (existingIds.Contains(p.PhotoId)) continue;
            var sha = p.Sha256.ToLowerInvariant();
            var fsInfo = _photos.FindExistingPath(sha, out var mime);
            int w = 0, h = 0; long size = 0;
            if (fsInfo != null)
            {
                size = new FileInfo(fsInfo).Length;
                try
                {
                    using var bmp = SkiaSharp.SKBitmap.Decode(fsInfo);
                    if (bmp != null) { w = bmp.Width; h = bmp.Height; }
                }
                catch { /* ignore */ }
            }
            sortOrder++;
            conn.Execute(@"INSERT INTO record_photos(id,record_id,sha256,size_bytes,width,height,captured_at,source,uploaded_at,sort_order)
                           VALUES(@PhotoId,@RecordId,@sha,@size,@w,@h,@CapturedAt,@Source,@now,@sortOrder)",
                new
                {
                    p.PhotoId, RecordId = input.Id, sha, size, w, h,
                    CapturedAt = ParseUtcOrNull(p.CapturedAt), Source = string.IsNullOrWhiteSpace(p.Source) ? "camera" : p.Source,
                    now = nowIso, sortOrder
                }, tx);
        }

        // 版本快照
        var afterRow = LoadRow(conn, tx, input.Id, includeDeleted: true)!;
        var afterPhotos = LoadPhotos(conn, tx, input.Id, activeOnly: true);
        var snapshot = new
        {
            afterRow.Id, afterRow.Version, afterRow.LineId, afterRow.StationId, afterRow.OwnershipId, afterRow.Problem, afterRow.Analysis, afterRow.Resolution,
            afterRow.OccurredStart, afterRow.OccurredEnd, afterRow.Status, afterRow.BusinessDate, afterRow.ShiftId,
            afterRow.OperatorLabel, afterRow.Source,
            Photos = afterPhotos.Select(p => new { p.Id, p.Sha256, p.Source }).ToList()
        };
        conn.Execute("INSERT INTO record_versions(record_id,version,actor_type,actor_id,snapshot_json,created_at) VALUES(@r,@v,@at,@ai,@j,@now)",
            new { r = input.Id, v = newVersion, at = actorType, ai = actorId, j = JsonSerializer.Serialize(snapshot), now = nowIso }, tx);

        // 冲突解决覆盖写审计
        if (existing != null && existing.Version != input.ExpectedVersion && canResolveConflict)
        {
            var before = SnapshotForAudit(existing);
            AuditService.Write(conn, tx, actorType, actorId, "record.conflict_resolve", "record", input.Id,
                JsonSerializer.Serialize(before), JsonSerializer.Serialize(snapshot), adminReason ?? "冲突解决：保留提交方版本");
        }

        var shiftName = conn.ExecuteScalar<string?>("SELECT name FROM shifts WHERE id=@id", new { id = shiftId }, tx);
        return new RecordSaveResult
        {
            Id = input.Id,
            Version = newVersion,
            BusinessDate = businessDate,
            Shift = new ShiftRef { Id = shiftId ?? "", Name = shiftName ?? "" },
            ShiftRuleSetId = ruleSetId,
            Status = input.Status,
            Photos = afterPhotos.Select(p => p.Id).ToList(),
            ServerTime = TimeUtil.ServerLocalIso(now)
        };
    }

    // ---------- 查询 ----------

    public RecordQueryResult Query(RecordFilter f)
    {
        using var conn = _db.Open();
        var where = new List<string>();
        var args = new DynamicParameters();
        if (!f.IncludeDeleted) where.Add("r.deleted_at IS NULL");
        if (!string.IsNullOrWhiteSpace(f.DateFrom)) { where.Add("r.business_date >= @DateFrom"); args.Add("DateFrom", f.DateFrom); }
        if (!string.IsNullOrWhiteSpace(f.DateTo)) { where.Add("r.business_date <= @DateTo"); args.Add("DateTo", f.DateTo); }
        if (!string.IsNullOrWhiteSpace(f.ShiftId)) { where.Add("r.shift_id = @ShiftId"); args.Add("ShiftId", f.ShiftId); }
        if (!string.IsNullOrWhiteSpace(f.LineId)) { where.Add("r.line_id = @LineId"); args.Add("LineId", f.LineId); }
        if (!string.IsNullOrWhiteSpace(f.StationId)) { where.Add("(r.station_id = @StationId OR r.station_name_snapshot = @StationId)"); args.Add("StationId", f.StationId); }
        if (!string.IsNullOrWhiteSpace(f.Station))
        {
            where.Add("COALESCE(NULLIF(r.station_name_snapshot, ''), r.station_id) LIKE @Station");
            args.Add("Station", "%" + f.Station.Trim() + "%");
        }
        if (!string.IsNullOrWhiteSpace(f.Status)) { where.Add("r.status = @Status"); args.Add("Status", f.Status); }
        if (!string.IsNullOrWhiteSpace(f.Keyword))
        {
            where.Add("(r.problem LIKE @kw OR r.analysis LIKE @kw OR r.resolution LIKE @kw OR r.operator_label LIKE @kw OR r.id LIKE @kw)");
            args.Add("kw", "%" + f.Keyword + "%");
        }
        var clause = where.Count == 0 ? "" : "WHERE " + string.Join(" AND ", where);
        var pageSize = Math.Clamp(f.PageSize <= 0 ? 100 : f.PageSize, 1, 1000);
        var page = Math.Max(1, f.Page);

        var sortMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["occurred_start"] = "r.occurred_start",
            ["occurred_end"] = "r.occurred_end",
            ["line"] = "COALESCE(l.name, r.line_name_snapshot, r.line_id)",
            ["line_id"] = "r.line_id",
            ["station"] = "COALESCE(st.name, r.station_name_snapshot, r.station_id)",
            ["station_id"] = "r.station_id",
            ["status"] = "r.status",
            ["business_date"] = "r.business_date",
            ["updated_at"] = "r.updated_at_server",
            ["operator"] = "r.operator_label",
            ["ownership"] = "r.ownership_id",
            ["source"] = "r.source",
            ["version"] = "r.version",
            ["id"] = "r.id",
        };
        var sortCol = sortMap.TryGetValue(f.SortBy ?? "occurred_start", out var col) ? col : "r.occurred_start";
        var dir = string.Equals(f.SortDir, "asc", StringComparison.OrdinalIgnoreCase) ? "ASC" : "DESC";

        var total = conn.ExecuteScalar<int>($"SELECT COUNT(*) FROM records r {clause}", args);
        var rows = conn.Query<RecordRow>($@"SELECT r.id, r.business_date AS BusinessDate, r.shift_id AS ShiftId, s.name AS ShiftName,
                    r.shift_rule_set_id AS ShiftRuleSetId, r.line_id AS LineId, r.station_id AS StationId,
                    r.line_name_snapshot AS LineNameSnapshot, r.station_name_snapshot AS StationNameSnapshot,
                    COALESCE(NULLIF(l.name, ''), NULLIF(r.line_name_snapshot, ''), r.line_id) AS LineName,
                    COALESCE(NULLIF(st.name, ''), NULLIF(r.station_name_snapshot, ''), r.station_id) AS StationName,
                    r.ownership_id AS OwnershipId, (SELECT o.name FROM ownership_options o WHERE o.id = r.ownership_id) AS OwnershipName,
                    r.problem, r.analysis, r.resolution, r.occurred_start AS OccurredStart, r.occurred_end AS OccurredEnd,
                    r.status, r.operator_label AS OperatorLabel, r.device_id AS DeviceId, d.name AS DeviceName, r.source,
                    r.version, r.classification_overridden AS ClassificationOverridden, r.override_reason AS OverrideReason,
                    r.created_at_client AS CreatedAtClient, r.created_at_server AS CreatedAtServer, r.updated_at_server AS UpdatedAtServer,
                    r.deleted_at AS DeletedAt, r.deleted_by AS DeletedBy, r.delete_reason AS DeleteReason, r.ai_assisted AS AiAssisted,
                    (SELECT COUNT(*) FROM record_photos p WHERE p.record_id = r.id AND p.deleted_at IS NULL) AS PhotoCount
                  FROM records r
                  LEFT JOIN shifts s ON s.id = r.shift_id
                  LEFT JOIN devices d ON d.id = r.device_id
                  LEFT JOIN lines l ON l.id = r.line_id
                  LEFT JOIN stations st ON st.id = r.station_id
                  {clause} ORDER BY {sortCol} {dir}, r.id LIMIT {pageSize} OFFSET {(page - 1) * pageSize}",
                args).AsList();
        var photosByRecord = LoadPhotosForRecords(conn, rows.Select(r => r.Id).ToList());
        foreach (var row in rows)
        {
            row.Photos = photosByRecord.TryGetValue(row.Id, out var list) ? list : new List<PhotoDto>();
        }
        return new RecordQueryResult { Total = total, Page = page, PageSize = pageSize, Items = rows };
    }

    /// <summary>一次查询批量取回多条记录的未删除照片，避免按行 N+1 查询。</summary>
    private static Dictionary<string, List<PhotoDto>> LoadPhotosForRecords(SqliteConnection conn, List<string> recordIds)
    {
        var result = new Dictionary<string, List<PhotoDto>>();
        const int chunkSize = 400; // 低于 SQLite 默认参数上限
        for (var i = 0; i < recordIds.Count; i += chunkSize)
        {
            var chunk = recordIds.Skip(i).Take(chunkSize).ToList();
            var photos = conn.Query<PhotoDto>(@"SELECT id,record_id AS RecordId,sha256,size_bytes AS SizeBytes,width,height,captured_at AS CapturedAt,source,
                            uploaded_at AS UploadedAt,sort_order AS SortOrder,deleted_at AS DeletedAt,deleted_by AS DeletedBy,delete_reason AS DeleteReason
                     FROM record_photos WHERE record_id IN @ids AND deleted_at IS NULL ORDER BY record_id, sort_order, id", new { ids = chunk });
            foreach (var p in photos)
            {
                if (!result.TryGetValue(p.RecordId, out var list))
                {
                    list = new List<PhotoDto>();
                    result[p.RecordId] = list;
                }
                list.Add(p);
            }
        }
        return result;
    }

    public RecordRow? GetById(string id, bool includeDeleted = true, bool withPhotos = true)
    {
        using var conn = _db.Open();
        var row = LoadRow(conn, null, id, includeDeleted);
        if (row != null && withPhotos) row.Photos = LoadPhotos(conn, null, id, activeOnly: false);
        return row;
    }

    public RecordSummaryDto GetForDevice(DeviceRow device, string id)
    {
        using var conn = _db.Open();
        var row = LoadRow(conn, null, id, includeDeleted: false);
        if (row == null || row.DeviceId != device.Id)
            throw ApiException.NotFound("记录不存在。");
        return BuildSummary(conn, null, row);
    }

    private RecordSummaryDto BuildSummary(SqliteConnection conn, SqliteTransaction? tx, RecordRow row)
    {
        var photos = LoadPhotos(conn, tx, row.Id, activeOnly: true);
        return new RecordSummaryDto
        {
            Id = row.Id, Version = row.Version, LineId = row.LineId, StationId = row.StationId,
            OwnershipId = row.OwnershipId, OwnershipName = row.OwnershipName,
            Problem = row.Problem, Analysis = row.Analysis, Resolution = row.Resolution,
            OccurredStart = row.OccurredStart ?? "", OccurredEnd = row.OccurredEnd, Status = row.Status,
            BusinessDate = row.BusinessDate ?? "", ShiftId = row.ShiftId ?? "", ShiftName = row.ShiftName,
            OperatorLabel = row.OperatorLabel, UpdatedAtServer = row.UpdatedAtServer, Photos = photos
        };
    }

    // ---------- 删除 / 恢复 / 重新归类 ----------

    public void SoftDeleteFromDevice(DeviceRow device, string id, int expectedVersion, string? reason)
    {
        using var conn = _db.Open();
        using var tx = conn.BeginTransaction();
        var row = LoadRow(conn, tx, id, includeDeleted: true);
        if (row == null || row.DeviceId != device.Id || !string.IsNullOrEmpty(row.DeletedAt))
            throw ApiException.NotFound("记录不存在。");
        if (row.Version != expectedVersion)
            throw ApiException.Conflict(ErrorCodes.VersionConflict, "记录已被修改，请刷新后重试。", new() { ["current_version"] = row.Version, ["client_expected_version"] = expectedVersion });
        var now = TimeUtil.NowUtcIso();
        conn.Execute("UPDATE records SET deleted_at=@now, deleted_by=@by, delete_reason=@reason, version=version+1, updated_at_server=@now WHERE id=@id",
            new { now, by = "device:" + device.Id, reason = reason ?? "手机端删除", id }, tx);
        AuditService.Write(conn, tx, "device", device.Id, "record.delete", "record", id, JsonSerializer.Serialize(SnapshotForAudit(row)), null, reason ?? "手机端软删除");
        tx.Commit();
        conn.Execute("UPDATE devices SET last_seen_at=@now, last_ip=NULL WHERE id=@id", new { now, id = device.Id });
    }

    public RecordRow SoftDeleteFromAdmin(string id, string actorId, string? reason, int? expectedVersion = null)
    {
        using var conn = _db.Open();
        using var tx = conn.BeginTransaction();
        var row = LoadRow(conn, tx, id, includeDeleted: true);
        if (row == null) throw ApiException.NotFound("记录不存在。");
        if (!string.IsNullOrEmpty(row.DeletedAt)) throw ApiException.Conflict(ErrorCodes.ValidationError, "记录已处于删除状态。");
        if (expectedVersion.HasValue && row.Version != expectedVersion.Value)
            throw ApiException.Conflict(ErrorCodes.VersionConflict, "记录已被修改，请刷新后重试。", new() { ["current_version"] = row.Version, ["client_expected_version"] = expectedVersion });
        if (string.IsNullOrWhiteSpace(reason)) reason = "管理员删除";
        var now = TimeUtil.NowUtcIso();
        conn.Execute("UPDATE records SET deleted_at=@now, deleted_by=@by, delete_reason=@reason, version=version+1, updated_at_server=@now WHERE id=@id",
            new { now, by = actorId, reason, id }, tx);
        AuditService.Write(conn, tx, "admin", actorId, "record.delete", "record", id, JsonSerializer.Serialize(SnapshotForAudit(row)), null, reason);
        tx.Commit();
        var after = LoadRow(conn, null, id, includeDeleted: true)!;
        after.Photos = LoadPhotos(conn, null, id, activeOnly: false);
        return after;
    }

    public RecordRow RestoreFromAdmin(string id, string actorId, string? reason)
    {
        using var conn = _db.Open();
        using var tx = conn.BeginTransaction();
        var row = LoadRow(conn, tx, id, includeDeleted: true);
        if (row == null) throw ApiException.NotFound("记录不存在。");
        if (string.IsNullOrEmpty(row.DeletedAt)) throw ApiException.Conflict(ErrorCodes.ValidationError, "记录未处于删除状态。");
        var now = TimeUtil.NowUtcIso();
        conn.Execute("UPDATE records SET deleted_at=NULL, deleted_by=NULL, delete_reason=NULL, version=version+1, updated_at_server=@now WHERE id=@id",
            new { now, id }, tx);
        AuditService.Write(conn, tx, "admin", actorId, "record.restore", "record", id, JsonSerializer.Serialize(SnapshotForAudit(row)), null, reason ?? "恢复记录");
        tx.Commit();
        var after = LoadRow(conn, null, id, includeDeleted: true)!;
        after.Photos = LoadPhotos(conn, null, id, activeOnly: false);
        return after;
    }

    public RecordRow Reclassify(string id, string actorId, string businessDate, string shiftId, string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw ApiException.BadRequest("重新归类必须填写原因。", new() { ["reason"] = "重新归类必须填写原因。" });
        if (!DateOnly.TryParse(businessDate, out _)) throw ApiException.BadRequest("业务日期格式应为 yyyy-MM-dd。");
        using var conn = _db.Open();
        using var tx = conn.BeginTransaction();
        var row = LoadRow(conn, tx, id, includeDeleted: true);
        if (row == null) throw ApiException.NotFound("记录不存在。");
        var shiftExists = conn.ExecuteScalar<int>("SELECT COUNT(*) FROM shifts WHERE id=@id", new { id = shiftId }, tx) > 0;
        if (!shiftExists) throw ApiException.BadRequest("班次不存在。");
        var now = TimeUtil.NowUtcIso();
        conn.Execute(@"UPDATE records SET business_date=@businessDate, shift_id=@shiftId, classification_overridden=1, override_reason=@reason,
                          version=version+1, updated_at_server=@now WHERE id=@id",
            new { businessDate, shiftId, reason, now, id }, tx);
        var after = LoadRow(conn, tx, id, includeDeleted: true)!;
        AuditService.Write(conn, tx, "admin", actorId, "record.reclassify", "record", id,
            JsonSerializer.Serialize(new { row.BusinessDate, row.ShiftId, row.ShiftRuleSetId }),
            JsonSerializer.Serialize(new { after.BusinessDate, after.ShiftId }), reason);
        tx.Commit();
        return after;
    }

    // ---------- 照片管理（PC 端补录/删除） ----------

    public RecordRow AddPhotosFromAdmin(string recordId, string actorId, List<PhotoRefInput> photos, int? expectedVersion, string source)
    {
        using var conn = _db.Open();
        using var tx = conn.BeginTransaction();
        var row = LoadRow(conn, tx, recordId, includeDeleted: true);
        if (row == null) throw ApiException.NotFound("记录不存在。");
        if (string.IsNullOrEmpty(row.DeletedAt) && expectedVersion.HasValue && row.Version != expectedVersion.Value)
            throw ApiException.Conflict(ErrorCodes.VersionConflict, "记录已被修改，请刷新后重试。", new() { ["current_version"] = row.Version, ["client_expected_version"] = expectedVersion });
        var existing = LoadPhotos(conn, tx, recordId, activeOnly: true);
        var added = new List<object>();
        var now = TimeUtil.NowUtcIso();
        var order = existing.Count;
        foreach (var p in photos)
        {
            var sha = (p.Sha256 ?? "").ToLowerInvariant();
            var fs = _photos.FindExistingPath(sha, out _);
            if (fs == null) throw ApiException.Conflict(ErrorCodes.PhotoMissing, "照片尚未上传，无法关联。", new() { ["sha256"] = sha });
            if (existing.Any(x => x.Sha256 == sha)) continue; // 同内容已在记录中
            if (order >= RecordValidator.MaxPhotos) throw ApiException.BadRequest($"每条记录最多 {RecordValidator.MaxPhotos} 张照片。");
            var pid = string.IsNullOrWhiteSpace(p.PhotoId) || !Guid.TryParse(p.PhotoId, out _) ? Guid.NewGuid().ToString() : p.PhotoId;
            long size = new FileInfo(fs).Length; int w = 0, h = 0;
            try { using var bmp = SkiaSharp.SKBitmap.Decode(fs); if (bmp != null) { w = bmp.Width; h = bmp.Height; } } catch { }
            order++;
            conn.Execute(@"INSERT INTO record_photos(id,record_id,sha256,size_bytes,width,height,captured_at,source,uploaded_at,sort_order)
                           VALUES(@pid,@recordId,@sha,@size,@w,@h,@CapturedAt,@source,@now,@order)",
                new { pid, recordId, sha, size, w, h, CapturedAt = ParseUtcOrNull(p.CapturedAt), source, now, order }, tx);
            added.Add(new { photo_id = pid, sha256 = sha, source });
        }
        if (added.Count > 0)
        {
            conn.Execute("UPDATE records SET version=version+1, updated_at_server=@now WHERE id=@id", new { now, id = recordId }, tx);
            AuditService.Write(conn, tx, "admin", actorId, "record.add_photo", "record", recordId, null, JsonSerializer.Serialize(added), "PC 端补录照片：" + source);
        }
        tx.Commit();
        var after = LoadRow(conn, null, recordId, includeDeleted: true)!;
        after.Photos = LoadPhotos(conn, null, recordId, activeOnly: false);
        return after;
    }

    public RecordRow DeletePhotoFromAdmin(string recordId, string photoId, string actorId, string? reason)
    {
        using var conn = _db.Open();
        using var tx = conn.BeginTransaction();
        var row = LoadRow(conn, tx, recordId, includeDeleted: true);
        if (row == null) throw ApiException.NotFound("记录不存在。");
        var photo = conn.QueryFirstOrDefault<PhotoDto>("SELECT id,record_id AS RecordId,sha256,size_bytes AS SizeBytes,width,height,captured_at AS CapturedAt,source,uploaded_at AS UploadedAt,sort_order AS SortOrder,deleted_at AS DeletedAt FROM record_photos WHERE id=@id AND record_id=@recordId", new { id = photoId, recordId }, tx);
        if (photo == null) throw ApiException.NotFound("照片不存在。");
        if (!string.IsNullOrEmpty(photo.DeletedAt)) throw ApiException.Conflict(ErrorCodes.ValidationError, "照片已删除。");
        var now = TimeUtil.NowUtcIso();
        conn.Execute("UPDATE record_photos SET deleted_at=@now, deleted_by=@by, delete_reason=@reason WHERE id=@id",
            new { now, by = actorId, reason = reason ?? "管理员删除照片", id = photoId }, tx);
        conn.Execute("UPDATE records SET version=version+1, updated_at_server=@now WHERE id=@id", new { now, id = recordId }, tx);
        AuditService.Write(conn, tx, "admin", actorId, "record.delete_photo", "record", recordId, JsonSerializer.Serialize(new { photo_id = photoId, photo.Sha256 }), null, reason ?? "删除照片");
        tx.Commit();
        var after = LoadRow(conn, null, recordId, includeDeleted: true)!;
        after.Photos = LoadPhotos(conn, null, recordId, activeOnly: false);
        return after;
    }

    // ---------- 工具 ----------

    public static string? ParseUtcOrNull(string? iso)
    {
        if (string.IsNullOrWhiteSpace(iso)) return null;
        return TimeUtil.TryParseIso(iso, out var dto) ? TimeUtil.ToUtcIso(dto) : null;
    }

    internal static object SnapshotForAudit(RecordRow r) => new
    {
        r.Id, r.Version, r.BusinessDate, r.ShiftId, r.LineId, r.StationId, r.Problem, r.Analysis, r.Resolution,
        r.OccurredStart, r.OccurredEnd, r.Status, r.OperatorLabel, r.OwnershipId, r.PhotoCount, r.DeletedAt, r.ClassificationOverridden
    };

    internal RecordRow? LoadRow(SqliteConnection conn, SqliteTransaction? tx, string id, bool includeDeleted)
    {
        var sql = $@"SELECT r.id, r.business_date AS BusinessDate, r.shift_id AS ShiftId, s.name AS ShiftName,
                    r.shift_rule_set_id AS ShiftRuleSetId, r.line_id AS LineId, r.station_id AS StationId,
                    r.line_name_snapshot AS LineNameSnapshot, r.station_name_snapshot AS StationNameSnapshot,
                    COALESCE(NULLIF(l.name, ''), NULLIF(r.line_name_snapshot, ''), r.line_id) AS LineName,
                    COALESCE(NULLIF(st.name, ''), NULLIF(r.station_name_snapshot, ''), r.station_id) AS StationName,
                    r.ownership_id AS OwnershipId, (SELECT o.name FROM ownership_options o WHERE o.id = r.ownership_id) AS OwnershipName,
                    r.problem, r.analysis, r.resolution, r.occurred_start AS OccurredStart, r.occurred_end AS OccurredEnd,
                    r.status, r.operator_label AS OperatorLabel, r.device_id AS DeviceId, d.name AS DeviceName, r.source,
                    r.version, r.classification_overridden AS ClassificationOverridden, r.override_reason AS OverrideReason,
                    r.created_at_client AS CreatedAtClient, r.created_at_server AS CreatedAtServer, r.updated_at_server AS UpdatedAtServer,
                    r.deleted_at AS DeletedAt, r.deleted_by AS DeletedBy, r.delete_reason AS DeleteReason, r.ai_assisted AS AiAssisted,
                    (SELECT COUNT(*) FROM record_photos p WHERE p.record_id = r.id AND p.deleted_at IS NULL) AS PhotoCount
                  FROM records r
                  LEFT JOIN shifts s ON s.id = r.shift_id
                  LEFT JOIN devices d ON d.id = r.device_id
                  LEFT JOIN lines l ON l.id = r.line_id
                  LEFT JOIN stations st ON st.id = r.station_id
                  WHERE r.id = @id {(includeDeleted ? "" : "AND r.deleted_at IS NULL")}";
        return conn.QueryFirstOrDefault<RecordRow>(sql, new { id }, tx);
    }

    internal List<PhotoDto> LoadPhotos(SqliteConnection conn, SqliteTransaction? tx, string recordId, bool activeOnly)
    {
        var sql = $@"SELECT id,record_id AS RecordId,sha256,size_bytes AS SizeBytes,width,height,captured_at AS CapturedAt,source,
                            uploaded_at AS UploadedAt,sort_order AS SortOrder,deleted_at AS DeletedAt,deleted_by AS DeletedBy,delete_reason AS DeleteReason
                     FROM record_photos WHERE record_id=@recordId {(activeOnly ? "AND deleted_at IS NULL" : "")} ORDER BY sort_order, id";
        return conn.Query<PhotoDto>(sql, new { recordId }, tx).AsList();
    }

    internal List<ShiftRuleSet> LoadRuleSets(SqliteConnection conn, SqliteTransaction? tx)
    {
        var sets = conn.Query<ShiftRuleSet>("SELECT id,name,effective_from AS EffectiveFrom,effective_to AS EffectiveTo,created_at AS CreatedAt FROM shift_rule_sets ORDER BY effective_from", transaction: tx).AsList();
        var segs = conn.Query<(string RuleSetId, string ShiftId, int StartMinute, int EndMinute, int Wraps)>(
            "SELECT rule_set_id,shift_id,start_minute,end_minute,wraps FROM shift_segments", transaction: tx).AsList();
        var bySet = segs.GroupBy(s => s.RuleSetId).ToDictionary(g => g.Key, g => g.Select(s => new ShiftSegment
        {
            ShiftId = s.ShiftId, StartMinute = s.StartMinute, EndMinute = s.EndMinute, Wraps = s.Wraps != 0
        }).ToList());
        foreach (var set in sets)
            set.Segments = bySet.TryGetValue(set.Id, out var list) ? list : new();
        return sets;
    }
}

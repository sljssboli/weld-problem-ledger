using System.Security.Cryptography;
using Dapper;
using Microsoft.Data.Sqlite;
using ProblemLedger.Server.Domain;
using ProblemLedger.Server.Infrastructure;

namespace ProblemLedger.Server.Services;

public class DeviceService
{
    private readonly Db _db;
    private const int MaxPairAttempts = 5;

    public DeviceService(Db db) => _db = db;

    public object CreatePairingCode(string actorId)
    {
        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        var now = DateTimeOffset.UtcNow;
        var expires = now.AddMinutes(5);
        using var conn = _db.Open();
        var id = Guid.NewGuid().ToString();
        // 旧未使用配对码作废
        conn.Execute("UPDATE pairing_codes SET used_at=@now WHERE used_at IS NULL", new { now = TimeUtil.ToUtcIso(now) });
        conn.Execute(@"INSERT INTO pairing_codes(id,code_hash,expires_at,used_at,attempts,created_at) VALUES(@id,@h,@exp,@null,0,@now)",
            new { id, h = Db.Sha256Hex(code), exp = TimeUtil.ToUtcIso(expires), @null = (string?)null, now = TimeUtil.ToUtcIso(now) });
        AuditService.Write(conn, null, "admin", actorId, "pairing_code.create", "pairing_code", id, null, null, null);
        return new { code, expires_at = TimeUtil.ServerLocalIso(expires), expires_in_seconds = 300 };
    }

    public object Pair(PairRequest req, string? ip)
    {
        if (string.IsNullOrWhiteSpace(req.PairingCode) || req.PairingCode.Length != 6 || !req.PairingCode.All(char.IsDigit))
            throw new ApiException(400, ErrorCodes.PairCodeInvalid, "配对码格式不正确。");
        if (string.IsNullOrWhiteSpace(req.DeviceName))
            throw ApiException.BadRequest("故障信息记录人员不能为空。");

        using var conn = _db.Open();
        var now = DateTimeOffset.UtcNow;
        var nowIso = TimeUtil.ToUtcIso(now);

        using var tx = conn.BeginTransaction();
        var candidate = conn.QueryFirstOrDefault<PairingCodeRow>(
            "SELECT id,code_hash AS CodeHash,expires_at AS ExpiresAt,used_at AS UsedAt,attempts FROM pairing_codes WHERE used_at IS NULL ORDER BY created_at DESC LIMIT 1", transaction: tx);
        if (candidate == null)
            throw new ApiException(400, ErrorCodes.PairCodeInvalid, "配对码无效或已被使用，请在 PC 端重新生成。");

        if (candidate.Attempts >= MaxPairAttempts)
        {
            conn.Execute("UPDATE pairing_codes SET used_at=@now WHERE id=@id", new { now = nowIso, id = candidate.Id }, tx);
            tx.Commit();
            throw new ApiException(429, ErrorCodes.PairCodeInvalid, "配对尝试次数过多，配对码已失效，请在 PC 端重新生成。");
        }

        if (!TimeUtil.TryParseIso(candidate.ExpiresAt, out var exp) || exp < now)
        {
            conn.Execute("UPDATE pairing_codes SET used_at=@now WHERE id=@id", new { now = nowIso, id = candidate.Id }, tx);
            tx.Commit();
            throw new ApiException(400, ErrorCodes.PairCodeInvalid, "配对码已过期，请在 PC 端重新生成。");
        }

        if (!CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.UTF8.GetBytes(Db.Sha256Hex(req.PairingCode)),
                System.Text.Encoding.UTF8.GetBytes(candidate.CodeHash)))
        {
            conn.Execute("UPDATE pairing_codes SET attempts=attempts+1 WHERE id=@id", new { id = candidate.Id }, tx);
            tx.Commit();
            throw new ApiException(400, ErrorCodes.PairCodeInvalid, "配对码错误，请核对 PC 端屏幕上的 6 位数字。", new()
            {
                ["remaining_attempts"] = Math.Max(0, MaxPairAttempts - candidate.Attempts - 1)
            });
        }

        conn.Execute("UPDATE pairing_codes SET used_at=@now WHERE id=@id", new { now = nowIso, id = candidate.Id }, tx);

        var token = Base64Url(RandomNumberGenerator.GetBytes(32));
        var deviceId = Guid.NewGuid().ToString();
        conn.Execute(@"INSERT INTO devices(id,name,platform,app_version,token_hash,paired_at,last_seen_at,last_ip,revoked_at,upload_count)
                       VALUES(@deviceId,@name,@platform,@appVersion,@tokenHash,@now,@now,@ip,NULL,0)",
            new
            {
                deviceId,
                name = req.DeviceName.Trim(),
                platform = string.IsNullOrWhiteSpace(req.Platform) ? "android" : req.Platform,
                appVersion = req.AppVersion,
                tokenHash = Db.Sha256Hex(token),
                now = nowIso,
                ip
            }, tx);
        AuditService.Write(conn, tx, "device", deviceId, "device.pair", "device", deviceId, null,
            System.Text.Json.JsonSerializer.Serialize(new { name = req.DeviceName, req.Platform, req.AppVersion, ip }), null);
        tx.Commit();

        return new
        {
            device_id = deviceId,
            device_token = token,
            server_time = TimeUtil.ServerLocalIso(now),
            paired_at = TimeUtil.ServerLocalIso(now)
        };
    }

    private class PairingCodeRow
    {
        public string Id { get; set; } = "";
        public string CodeHash { get; set; } = "";
        public string ExpiresAt { get; set; } = "";
        public string? UsedAt { get; set; }
        public int Attempts { get; set; }
    }

    public DeviceRow? Authenticate(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        using var conn = _db.Open();
        var hash = Db.Sha256Hex(token);
        var device = conn.QueryFirstOrDefault<DeviceRow>(@"
            SELECT id,name,platform,app_version AS AppVersion,token_hash AS TokenHash,paired_at AS PairedAt,
                   last_seen_at AS LastSeenAt,last_ip AS LastIp,revoked_at AS RevokedAt,upload_count AS UploadCount
            FROM devices WHERE token_hash=@hash", new { hash });
        if (device == null || !string.IsNullOrEmpty(device.RevokedAt)) return null;
        return device;
    }

    public void Touch(DeviceRow device, string? ip, bool countUpload = false)
    {
        using var conn = _db.Open();
        conn.Execute("UPDATE devices SET last_seen_at=@now, last_ip=COALESCE(@ip,last_ip), upload_count = upload_count + @inc WHERE id=@id",
            new { now = TimeUtil.NowUtcIso(), ip, inc = countUpload ? 1 : 0, id = device.Id });
    }

    public List<DeviceRow> List()
    {
        using var conn = _db.Open();
        return conn.Query<DeviceRow>(@"
            SELECT id,name,platform,app_version AS AppVersion,token_hash AS TokenHash,paired_at AS PairedAt,
                   last_seen_at AS LastSeenAt,last_ip AS LastIp,revoked_at AS RevokedAt,upload_count AS UploadCount
            FROM devices ORDER BY paired_at DESC").AsList();
    }

    public void Revoke(string id, string actorId, string? reason)
    {
        using var conn = _db.Open();
        var device = conn.QueryFirstOrDefault<DeviceRow>("SELECT id,name FROM devices WHERE id=@id", new { id });
        if (device == null) throw ApiException.NotFound("设备不存在。");
        conn.Execute("UPDATE devices SET revoked_at=MAX(COALESCE(revoked_at,''), @now) WHERE id=@id", new { now = TimeUtil.NowUtcIso(), id });
        AuditService.Write(conn, null, "admin", actorId, "device.revoke", "device", id, null, null, reason ?? "管理员撤销设备");
    }

    public void CleanupExpired()
    {
        using var conn = _db.Open();
        var cutoff = TimeUtil.ToUtcIso(DateTimeOffset.UtcNow.AddHours(-24));
        conn.Execute("DELETE FROM pairing_codes WHERE used_at IS NULL AND expires_at < @cutoff", new { cutoff });
    }

    private static string Base64Url(byte[] bytes)
        => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

public class PairRequest
{
    public string PairingCode { get; set; } = "";
    public string DeviceName { get; set; } = "";
    public string? Platform { get; set; }
    public string? AppVersion { get; set; }
}

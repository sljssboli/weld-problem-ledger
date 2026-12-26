using System.Security.Cryptography;
using System.Text;
using Dapper;
using Microsoft.Data.Sqlite;
using ProblemLedger.Server.Domain;
using ProblemLedger.Server.Infrastructure;

namespace ProblemLedger.Server.Services;

public class SettingsService
{
    private readonly Db _db;
    public SettingsService(Db db) => _db = db;

    public string ServerId => _db.GetSetting("server_id") ?? "";
    public string ServerName => _db.GetSetting("server_name") ?? "焊装问题台账服务端";
    public int LanPort => int.TryParse(_db.GetSetting("lan_port"), out var p) ? p : 17860;
    public int LocalPort => int.TryParse(_db.GetSetting("local_port"), out var p) ? p : 17861;
    public int MaxPhotoMb => int.TryParse(_db.GetSetting("max_photo_mb"), out var m) ? m : 20;
    public bool AdminPasswordSet => !string.IsNullOrEmpty(_db.GetSetting("admin_password_hash"));
    public int ConfigVersion
    {
        get
        {
            using var conn = _db.Open();
            return _db.GetConfigVersion(conn);
        }
    }

    public void SetServerName(string name)
    {
        using var conn = _db.Open();
        _db.SetSetting("server_name", name, conn);
    }

    public void EnsureInitialized(string dataDir)
    {
        using var conn = _db.Open();
        if (string.IsNullOrEmpty(_db.GetSetting("server_id", conn)))
            _db.SetSetting("server_id", Guid.NewGuid().ToString(), conn);
        if (string.IsNullOrEmpty(_db.GetSetting("server_name", conn)))
            _db.SetSetting("server_name", Environment.MachineName + " 焊装台账", conn);
        if (string.IsNullOrEmpty(_db.GetSetting("lan_port", conn)))
            _db.SetSetting("lan_port", "17860", conn);
        if (string.IsNullOrEmpty(_db.GetSetting("local_port", conn)))
            _db.SetSetting("local_port", "17861", conn);
        if (string.IsNullOrEmpty(_db.GetSetting("config_version", conn)))
            _db.SetSetting("config_version", "1", conn);
        if (string.IsNullOrEmpty(_db.GetSetting("db_path", conn)))
            _db.SetSetting("db_path", dataDir, conn);

        SeedMasterData(conn);
    }

    private void SeedMasterData(SqliteConnection conn)
    {
        var now = TimeUtil.NowUtcIso();
        using var tx = conn.BeginTransaction();
        var lineCount = conn.ExecuteScalar<int>("SELECT COUNT(*) FROM lines", transaction: tx);
        if (lineCount == 0)
        {
            var defaults = new (string Id, string Code, string Name, int Sort)[]
            {
                ("line-cabin", "CABIN", "机舱线", 1),
                ("line-rear-floor", "REAR_FLOOR", "后地板线", 2),
                ("line-underbody", "UNDERBODY", "下部线", 3),
                ("line-main", "MAIN", "主线", 4),
            };
            foreach (var l in defaults)
            {
                conn.Execute(@"INSERT INTO lines(id,code,name,sort_order,active,created_at,updated_at)
                               VALUES(@Id,@Code,@Name,@Sort,1,@Now,@Now)", new { l.Id, l.Code, l.Name, l.Sort, Now = now }, tx);
            }
            var stations = new (string Id, string LineId, string Code, string Name, int Sort)[]
            {
                ("station-cabin-01", "line-cabin", "CABIN-01", "机舱-01", 1),
                ("station-cabin-02", "line-cabin", "CABIN-02", "机舱-02", 2),
                ("station-rear-floor-01", "line-rear-floor", "REAR-01", "后地板-01", 1),
                ("station-underbody-01", "line-underbody", "UNDER-01", "下部线-01", 1),
                ("station-main-01", "line-main", "MAIN-01", "主线-01", 1),
                ("station-main-03", "line-main", "MAIN-03", "主线-03", 3),
            };
            foreach (var s in stations)
            {
                conn.Execute(@"INSERT INTO stations(id,line_id,code,name,sort_order,active,created_at,updated_at)
                               VALUES(@Id,@LineId,@Code,@Name,@Sort,1,@Now,@Now)", new { s.Id, s.LineId, s.Code, s.Name, s.Sort, Now = now }, tx);
            }
        }

        var shiftCount = conn.ExecuteScalar<int>("SELECT COUNT(*) FROM shifts", transaction: tx);
        if (shiftCount == 0)
        {
            conn.Execute("INSERT INTO shifts(id,code,name,sort_order,active) VALUES('day','DAY','白班',1,1)", transaction: tx);
            conn.Execute("INSERT INTO shifts(id,code,name,sort_order,active) VALUES('night','NIGHT','夜班',2,1)", transaction: tx);
        }

        var ruleCount = conn.ExecuteScalar<int>("SELECT COUNT(*) FROM shift_rule_sets", transaction: tx);
        if (ruleCount == 0)
        {
            conn.Execute(@"INSERT INTO shift_rule_sets(id,name,effective_from,effective_to,created_at)
                           VALUES('ruleset-v1','默认两班制','2020-01-01',NULL,@Now)", new { Now = now }, tx);
            conn.Execute(@"INSERT INTO shift_segments(rule_set_id,shift_id,start_minute,end_minute,wraps)
                           VALUES('ruleset-v1','day',480,1200,0)", transaction: tx);
            conn.Execute(@"INSERT INTO shift_segments(rule_set_id,shift_id,start_minute,end_minute,wraps)
                           VALUES('ruleset-v1','night',1200,480,1)", transaction: tx);
        }

        var ownershipCount = conn.ExecuteScalar<int>("SELECT COUNT(*) FROM ownership_options", transaction: tx);
        if (ownershipCount == 0)
        {
            // 预设值取自《故障记录汇报表》模板的“故障分类”列
            var options = new (string Id, string Code, string Name, int Sort)[]
            {
                ("own-mechanical", "MECHANICAL", "机械故障", 1),
                ("own-electrical", "ELECTRICAL", "电气故障", 2),
                ("own-robot", "ROBOT", "机器人故障", 3),
                ("own-part", "PART", "板件原因", 4),
                ("own-human", "HUMAN", "人为故障", 5),
                ("own-rest", "REST", "吃饭+休息", 6),
                ("own-other", "OTHER", "其他", 7),
            };
            foreach (var o in options)
            {
                conn.Execute(@"INSERT INTO ownership_options(id,code,name,sort_order,active,created_at,updated_at)
                               VALUES(@Id,@Code,@Name,@Sort,1,@Now,@Now)", new { o.Id, o.Code, o.Name, o.Sort, Now = now }, tx);
            }
        }
        tx.Commit();
    }

    public string GetAdminPasswordHash()
        => _db.GetSetting("admin_password_hash") ?? "";

    public void SetAdminPassword(string password)
    {
        using var conn = _db.Open();
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, 120_000, HashAlgorithmName.SHA256, 32);
        var packed = $"pbkdf2-sha256$120000${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
        _db.SetSetting("admin_password_hash", packed, conn);
    }

    public void ClearAdminPassword()
    {
        using var conn = _db.Open();
        _db.SetSetting("admin_password_hash", "", conn);
    }

    public bool VerifyAdminPassword(string password)
    {
        var packed = GetAdminPasswordHash();
        if (string.IsNullOrEmpty(packed)) return false;
        var parts = packed.Split('$');
        if (parts.Length != 4 || parts[0] != "pbkdf2-sha256") return false;
        if (!int.TryParse(parts[1], out var iterations)) return false;
        var salt = Convert.FromBase64String(parts[2]);
        var expected = Convert.FromBase64String(parts[3]);
        var actual = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }
}

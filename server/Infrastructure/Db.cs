using System.Data;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using ProblemLedger.Server.Domain;

namespace ProblemLedger.Server.Infrastructure;

public class Db
{
    private readonly string _connectionString;
    public string DbPath { get; }

    public Db(string dataDir)
    {
        Directory.CreateDirectory(dataDir);
        DbPath = Path.Combine(dataDir, "ledger.db");
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            ForeignKeys = true,
            Pooling = true
        }.ToString();
    }

    public SqliteConnection Open()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var pragma = conn.CreateCommand();
        // synchronous=FULL：每次提交都确保 WAL 已落盘（断电不丢已提交数据）；
        // wal_autocheckpoint=100 页（约 400KB）：让已提交数据及时合并回主库 ledger.db，WAL 不会长期堆积。
        pragma.CommandText = "PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000; PRAGMA synchronous = FULL; PRAGMA wal_autocheckpoint = 100;";
        pragma.ExecuteNonQuery();
        return conn;
    }

    /// <summary>把 WAL 中已提交的数据合并回主库文件并截断 WAL（服务退出与定时任务调用）。</summary>
    public void Checkpoint()
    {
        try
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
            cmd.ExecuteNonQuery();
        }
        catch
        {
            // 数据库忙时忽略，下次定时任务或退出时再试
        }
    }

    public T WithTransaction<T>(Func<SqliteConnection, SqliteTransaction, T> action)
    {
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        try
        {
            var result = action(conn, tx);
            tx.Commit();
            return result;
        }
        catch
        {
            try { tx.Rollback(); } catch { /* ignore */ }
            throw;
        }
    }

    public void Migrate()
    {
        using var conn = Open();
        using (var wal = conn.CreateCommand())
        {
            wal.CommandText = "PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL;";
            wal.ExecuteNonQuery();
        }

        int currentVersion;
        using (var v = conn.CreateCommand())
        {
            v.CommandText = "PRAGMA user_version;";
            currentVersion = Convert.ToInt32(v.ExecuteScalar());
        }

        var migrations = new (int Version, string Sql)[]
        {
            (1, MigrationV1),
            (2, MigrationV2),
        };

        foreach (var m in migrations)
        {
            if (m.Version <= currentVersion) continue;
            using var tx = conn.BeginTransaction();
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = m.Sql;
                cmd.ExecuteNonQuery();
            }
            using (var ver = conn.CreateCommand())
            {
                ver.Transaction = tx;
                ver.CommandText = $"PRAGMA user_version = {m.Version};";
                ver.ExecuteNonQuery();
            }
            tx.Commit();
            currentVersion = m.Version;
        }
    }

    public static string Sha256Hex(string text)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    public static string Sha256Hex(byte[] bytes)
    {
        var hash = SHA256.HashData(bytes);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private const string MigrationV1 = """
CREATE TABLE IF NOT EXISTS settings (
  key TEXT PRIMARY KEY,
  value TEXT NOT NULL,
  updated_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS lines (
  id TEXT PRIMARY KEY,
  code TEXT NOT NULL UNIQUE,
  name TEXT NOT NULL,
  sort_order INTEGER NOT NULL DEFAULT 0,
  active INTEGER NOT NULL DEFAULT 1,
  created_at TEXT NOT NULL,
  updated_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS stations (
  id TEXT PRIMARY KEY,
  line_id TEXT NOT NULL REFERENCES lines(id),
  code TEXT NOT NULL,
  name TEXT NOT NULL,
  sort_order INTEGER NOT NULL DEFAULT 0,
  active INTEGER NOT NULL DEFAULT 1,
  created_at TEXT NOT NULL,
  updated_at TEXT NOT NULL,
  UNIQUE(line_id, code)
);
CREATE INDEX IF NOT EXISTS idx_stations_line ON stations(line_id);

CREATE TABLE IF NOT EXISTS shifts (
  id TEXT PRIMARY KEY,
  code TEXT NOT NULL UNIQUE,
  name TEXT NOT NULL,
  sort_order INTEGER NOT NULL DEFAULT 0,
  active INTEGER NOT NULL DEFAULT 1
);

CREATE TABLE IF NOT EXISTS shift_rule_sets (
  id TEXT PRIMARY KEY,
  name TEXT NOT NULL,
  effective_from TEXT NOT NULL,
  effective_to TEXT NULL,
  created_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS shift_segments (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  rule_set_id TEXT NOT NULL REFERENCES shift_rule_sets(id) ON DELETE CASCADE,
  shift_id TEXT NOT NULL REFERENCES shifts(id),
  start_minute INTEGER NOT NULL,
  end_minute INTEGER NOT NULL,
  wraps INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS idx_shift_segments_rs ON shift_segments(rule_set_id);

CREATE TABLE IF NOT EXISTS records (
  id TEXT PRIMARY KEY,
  business_date TEXT NULL,
  shift_id TEXT NULL,
  shift_rule_set_id TEXT NULL,
  line_id TEXT NOT NULL,
  station_id TEXT NOT NULL,
  line_name_snapshot TEXT NULL,
  station_name_snapshot TEXT NULL,
  problem TEXT NOT NULL,
  analysis TEXT NOT NULL DEFAULT '',
  resolution TEXT NOT NULL DEFAULT '',
  occurred_start TEXT NOT NULL,
  occurred_end TEXT NULL,
  status TEXT NOT NULL DEFAULT 'open',
  operator_label TEXT NULL,
  device_id TEXT NULL,
  source TEXT NOT NULL DEFAULT 'mobile',
  version INTEGER NOT NULL DEFAULT 1,
  classification_overridden INTEGER NOT NULL DEFAULT 0,
  override_reason TEXT NULL,
  created_at_client TEXT NULL,
  created_at_server TEXT NOT NULL,
  updated_at_server TEXT NOT NULL,
  deleted_at TEXT NULL,
  deleted_by TEXT NULL,
  delete_reason TEXT NULL,
  ai_assisted INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS idx_records_class ON records(business_date, shift_id, line_id, station_id, status);
CREATE INDEX IF NOT EXISTS idx_records_updated ON records(updated_at_server);
CREATE INDEX IF NOT EXISTS idx_records_device ON records(device_id);
CREATE INDEX IF NOT EXISTS idx_records_start ON records(occurred_start);

CREATE TABLE IF NOT EXISTS record_photos (
  id TEXT PRIMARY KEY,
  record_id TEXT NOT NULL REFERENCES records(id) ON DELETE CASCADE,
  sha256 TEXT NOT NULL,
  size_bytes INTEGER NOT NULL DEFAULT 0,
  width INTEGER NOT NULL DEFAULT 0,
  height INTEGER NOT NULL DEFAULT 0,
  captured_at TEXT NULL,
  source TEXT NOT NULL DEFAULT 'camera',
  uploaded_at TEXT NULL,
  sort_order INTEGER NOT NULL DEFAULT 0,
  deleted_at TEXT NULL,
  deleted_by TEXT NULL,
  delete_reason TEXT NULL
);
CREATE INDEX IF NOT EXISTS idx_record_photos_record ON record_photos(record_id);
CREATE INDEX IF NOT EXISTS idx_record_photos_sha ON record_photos(sha256);

CREATE TABLE IF NOT EXISTS record_versions (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  record_id TEXT NOT NULL,
  version INTEGER NOT NULL,
  actor_type TEXT NOT NULL,
  actor_id TEXT NULL,
  snapshot_json TEXT NOT NULL,
  created_at TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS idx_record_versions_record ON record_versions(record_id);

CREATE TABLE IF NOT EXISTS devices (
  id TEXT PRIMARY KEY,
  name TEXT NOT NULL,
  platform TEXT NOT NULL,
  app_version TEXT NULL,
  token_hash TEXT NOT NULL UNIQUE,
  paired_at TEXT NOT NULL,
  last_seen_at TEXT NULL,
  last_ip TEXT NULL,
  revoked_at TEXT NULL,
  upload_count INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS idx_devices_last_seen ON devices(last_seen_at);

CREATE TABLE IF NOT EXISTS pairing_codes (
  id TEXT PRIMARY KEY,
  code_hash TEXT NOT NULL,
  expires_at TEXT NOT NULL,
  used_at TEXT NULL,
  attempts INTEGER NOT NULL DEFAULT 0,
  created_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS audit_logs (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  actor_type TEXT NOT NULL,
  actor_id TEXT NULL,
  action TEXT NOT NULL,
  entity_type TEXT NOT NULL,
  entity_id TEXT NULL,
  before_json TEXT NULL,
  after_json TEXT NULL,
  reason TEXT NULL,
  created_at TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS idx_audit_entity ON audit_logs(entity_type, entity_id);
CREATE INDEX IF NOT EXISTS idx_audit_time ON audit_logs(created_at);

CREATE TABLE IF NOT EXISTS ai_providers (
  id TEXT PRIMARY KEY,
  display_name TEXT NOT NULL,
  base_url TEXT NOT NULL,
  api_key_enc TEXT NOT NULL,
  model TEXT NOT NULL,
  timeout_seconds INTEGER NOT NULL DEFAULT 60,
  max_tokens INTEGER NOT NULL DEFAULT 2048,
  enabled INTEGER NOT NULL DEFAULT 1,
  created_at TEXT NOT NULL,
  updated_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS ai_runs (
  id TEXT PRIMARY KEY,
  provider TEXT NOT NULL,
  model TEXT NOT NULL,
  provider_id TEXT NULL,
  task_type TEXT NOT NULL,
  record_ids TEXT NOT NULL,
  status TEXT NOT NULL,
  token_usage TEXT NULL,
  response_text TEXT NULL,
  error_message TEXT NULL,
  created_by TEXT NOT NULL,
  created_at TEXT NOT NULL,
  finished_at TEXT NULL
);

CREATE TABLE IF NOT EXISTS sync_request_log (
  idempotency_key TEXT PRIMARY KEY,
  request_hash TEXT NOT NULL,
  response_code INTEGER NOT NULL,
  response_json TEXT NOT NULL,
  created_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS sessions (
  id TEXT PRIMARY KEY,
  csrf_token TEXT NOT NULL,
  created_at TEXT NOT NULL,
  expires_at TEXT NOT NULL,
  last_seen_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS admin_reset_flags (
  id INTEGER PRIMARY KEY CHECK (id = 1),
  reset_at TEXT NOT NULL
);
""";

    private const string MigrationV2 = """
CREATE TABLE IF NOT EXISTS ownership_options (
  id TEXT PRIMARY KEY,
  code TEXT NOT NULL UNIQUE,
  name TEXT NOT NULL,
  sort_order INTEGER NOT NULL DEFAULT 0,
  active INTEGER NOT NULL DEFAULT 1,
  created_at TEXT NOT NULL,
  updated_at TEXT NOT NULL
);

ALTER TABLE records ADD COLUMN ownership_id TEXT NOT NULL DEFAULT '';
""";

    public string? GetSetting(string key, SqliteConnection? conn = null)
    {
        var own = conn == null;
        conn ??= Open();
        try
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT value FROM settings WHERE key = $k";
            cmd.Parameters.AddWithValue("$k", key);
            return cmd.ExecuteScalar() as string;
        }
        finally
        {
            if (own) conn.Dispose();
        }
    }

    public void SetSetting(string key, string value, SqliteConnection? conn = null)
    {
        var own = conn == null;
        conn ??= Open();
        try
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO settings(key,value,updated_at) VALUES($k,$v,$t) ON CONFLICT(key) DO UPDATE SET value=excluded.value, updated_at=excluded.updated_at";
            cmd.Parameters.AddWithValue("$k", key);
            cmd.Parameters.AddWithValue("$v", value);
            cmd.Parameters.AddWithValue("$t", TimeUtil.NowUtcIso());
            cmd.ExecuteNonQuery();
        }
        finally
        {
            if (own) conn.Dispose();
        }
    }

    public int GetConfigVersion(SqliteConnection conn)
    {
        var raw = GetSetting("config_version", conn);
        return int.TryParse(raw, out var v) ? v : 1;
    }

    public int BumpConfigVersion(SqliteConnection conn)
    {
        var next = GetConfigVersion(conn) + 1;
        SetSetting("config_version", next.ToString(), conn);
        return next;
    }
}

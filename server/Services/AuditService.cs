using System.Text.Json;
using Dapper;
using Microsoft.Data.Sqlite;
using ProblemLedger.Server.Domain;

namespace ProblemLedger.Server.Services;

public class AuditService
{
    public static void Write(SqliteConnection conn, SqliteTransaction? tx, string actorType, string? actorId,
        string action, string entityType, string? entityId, string? beforeJson, string? afterJson, string? reason)
    {
        conn.Execute(@"INSERT INTO audit_logs(actor_type,actor_id,action,entity_type,entity_id,before_json,after_json,reason,created_at)
                       VALUES(@actorType,@actorId,@action,@entityType,@entityId,@beforeJson,@afterJson,@reason,@createdAt)",
            new
            {
                actorType, actorId, action, entityType, entityId, beforeJson, afterJson, reason,
                createdAt = TimeUtil.NowUtcIso()
            }, tx);
    }
}

public record AuditQuery(string? EntityType, string? EntityId, string? Action, string? From, string? To, int Page, int PageSize);

public class AuditServiceQueries
{
    private readonly Infrastructure.Db _db;
    public AuditServiceQueries(Infrastructure.Db db) => _db = db;

    public object Query(AuditQuery q)
    {
        using var conn = _db.Open();
        var where = new List<string>();
        var args = new DynamicParameters();
        if (!string.IsNullOrWhiteSpace(q.EntityType)) { where.Add("entity_type = @EntityType"); args.Add("EntityType", q.EntityType); }
        if (!string.IsNullOrWhiteSpace(q.EntityId)) { where.Add("entity_id = @EntityId"); args.Add("EntityId", q.EntityId); }
        if (!string.IsNullOrWhiteSpace(q.Action)) { where.Add("action = @Action"); args.Add("Action", q.Action); }
        if (!string.IsNullOrWhiteSpace(q.From)) { where.Add("created_at >= @From"); args.Add("From", q.From); }
        if (!string.IsNullOrWhiteSpace(q.To)) { where.Add("created_at <= @To"); args.Add("To", q.To); }
        var clause = where.Count == 0 ? "" : "WHERE " + string.Join(" AND ", where);
        var total = conn.ExecuteScalar<int>($"SELECT COUNT(*) FROM audit_logs {clause}", args);
        var pageSize = Math.Clamp(q.PageSize <= 0 ? 50 : q.PageSize, 1, 500);
        var page = Math.Max(1, q.Page);
        var items = conn.Query($@"SELECT id,actor_type AS actorType,actor_id AS actorId,action,entity_type AS entityType,entity_id AS entityId,
                                         before_json AS beforeJson,after_json AS afterJson,reason,created_at AS createdAt
                                  FROM audit_logs {clause} ORDER BY id DESC LIMIT {pageSize} OFFSET {(page - 1) * pageSize}",
            args).ToList();
        return new { total, page, page_size = pageSize, items };
    }
}

using Dapper;
using Microsoft.Data.Sqlite;
using ProblemLedger.Server.Domain;
using ProblemLedger.Server.Infrastructure;

namespace ProblemLedger.Server.Services;

public class MasterDataService
{
    private readonly Db _db;
    public MasterDataService(Db db) => _db = db;

    public List<Line> GetLines(bool includeInactive = false)
    {
        using var conn = _db.Open();
        return conn.Query<Line>(
            $"SELECT id,code,name,sort_order AS SortOrder,active,created_at AS CreatedAt,updated_at AS UpdatedAt FROM lines {(includeInactive ? "" : "WHERE active = 1")} ORDER BY sort_order, id").AsList();
    }

    public List<Station> GetStations(bool includeInactive = false)
    {
        using var conn = _db.Open();
        return conn.Query<Station>(
            $"SELECT id,line_id AS LineId,code,name,sort_order AS SortOrder,active,created_at AS CreatedAt,updated_at AS UpdatedAt FROM stations {(includeInactive ? "" : "WHERE active = 1")} ORDER BY line_id, sort_order, id").AsList();
    }

    public List<Shift> GetShifts()
    {
        using var conn = _db.Open();
        return conn.Query<Shift>("SELECT id,code,name,sort_order AS SortOrder,active FROM shifts ORDER BY sort_order, id").AsList();
    }

    public List<OwnershipOption> GetOwnershipOptions(bool includeInactive = false)
    {
        using var conn = _db.Open();
        return conn.Query<OwnershipOption>(
            $"SELECT id,code,name,sort_order AS SortOrder,active,created_at AS CreatedAt,updated_at AS UpdatedAt FROM ownership_options {(includeInactive ? "" : "WHERE active = 1")} ORDER BY sort_order, id").AsList();
    }

    public List<ShiftRuleSet> GetShiftRuleSets()
    {
        using var conn = _db.Open();
        var sets = conn.Query<ShiftRuleSet>(
            "SELECT id,name,effective_from AS EffectiveFrom,effective_to AS EffectiveTo,created_at AS CreatedAt FROM shift_rule_sets ORDER BY effective_from").AsList();
        var segs = conn.Query<(string RuleSetId, string ShiftId, int StartMinute, int EndMinute, int Wraps)>(
            "SELECT rule_set_id,shift_id,start_minute,end_minute,wraps FROM shift_segments ORDER BY start_minute").AsList();
        var bySet = segs.GroupBy(s => s.RuleSetId).ToDictionary(g => g.Key, g => g.Select(s => new ShiftSegment
        {
            ShiftId = s.ShiftId,
            StartMinute = s.StartMinute,
            EndMinute = s.EndMinute,
            Wraps = s.Wraps != 0
        }).ToList());
        foreach (var set in sets)
            set.Segments = bySet.TryGetValue(set.Id, out var list) ? list : new();
        return sets;
    }

    public Dictionary<string, string> GetShiftNames()
    {
        using var conn = _db.Open();
        return conn.Query<(string Id, string Name)>("SELECT id,name FROM shifts").ToDictionary(x => x.Id, x => x.Name);
    }

    /// <summary>保存主数据（线体/工位/班次/问题归属/班次规则）并递增配置版本。</summary>
    public object SaveMasterData(MasterDataInput input, string actorId)
    {
        return _db.WithTransaction((conn, tx) =>
        {
            var now = TimeUtil.NowUtcIso();
            var beforeJson = System.Text.Json.JsonSerializer.Serialize(BuildSnapshot(conn, tx));

            // 线体
            foreach (var l in input.Lines)
            {
                var id = string.IsNullOrWhiteSpace(l.Id) ? "line-" + Guid.NewGuid().ToString("N")[..12] : l.Id;
                var exists = conn.ExecuteScalar<int>("SELECT COUNT(*) FROM lines WHERE id=@id", new { id }, tx) > 0;
                if (exists)
                    conn.Execute("UPDATE lines SET code=@Code,name=@Name,sort_order=@SortOrder,active=@Active,updated_at=@now WHERE id=@id",
                        new { id, l.Code, l.Name, l.SortOrder, Active = l.Active ? 1 : 0, now }, tx);
                else
                    conn.Execute("INSERT INTO lines(id,code,name,sort_order,active,created_at,updated_at) VALUES(@id,@Code,@Name,@SortOrder,@Active,@now,@now)",
                        new { id, l.Code, l.Name, l.SortOrder, Active = l.Active ? 1 : 0, now }, tx);
            }

            // 工位
            foreach (var s in input.Stations)
            {
                var id = string.IsNullOrWhiteSpace(s.Id) ? "station-" + Guid.NewGuid().ToString("N")[..12] : s.Id;
                var exists = conn.ExecuteScalar<int>("SELECT COUNT(*) FROM stations WHERE id=@id", new { id }, tx) > 0;
                if (exists)
                    conn.Execute("UPDATE stations SET line_id=@LineId,code=@Code,name=@Name,sort_order=@SortOrder,active=@Active,updated_at=@now WHERE id=@id",
                        new { id, s.LineId, s.Code, s.Name, s.SortOrder, Active = s.Active ? 1 : 0, now }, tx);
                else
                    conn.Execute("INSERT INTO stations(id,line_id,code,name,sort_order,active,created_at,updated_at) VALUES(@id,@LineId,@Code,@Name,@SortOrder,@Active,@now,@now)",
                        new { id, s.LineId, s.Code, s.Name, s.SortOrder, Active = s.Active ? 1 : 0, now }, tx);
            }

            // 班次
            foreach (var sh in input.Shifts)
            {
                var id = sh.Id;
                var exists = conn.ExecuteScalar<int>("SELECT COUNT(*) FROM shifts WHERE id=@id", new { id }, tx) > 0;
                if (exists)
                    conn.Execute("UPDATE shifts SET code=@Code,name=@Name,sort_order=@SortOrder,active=@Active WHERE id=@id",
                        new { id, sh.Code, sh.Name, sh.SortOrder, Active = sh.Active ? 1 : 0 }, tx);
                else
                    conn.Execute("INSERT INTO shifts(id,code,name,sort_order,active) VALUES(@id,@Code,@Name,@SortOrder,@Active)",
                        new { id, sh.Code, sh.Name, sh.SortOrder, Active = sh.Active ? 1 : 0 }, tx);
            }

            // 问题归属选项
            foreach (var o in input.OwnershipOptions ?? new())
            {
                var id = string.IsNullOrWhiteSpace(o.Id) ? "own-" + Guid.NewGuid().ToString("N")[..12] : o.Id;
                var exists = conn.ExecuteScalar<int>("SELECT COUNT(*) FROM ownership_options WHERE id=@id", new { id }, tx) > 0;
                if (exists)
                    conn.Execute("UPDATE ownership_options SET code=@Code,name=@Name,sort_order=@SortOrder,active=@Active,updated_at=@now WHERE id=@id",
                        new { id, o.Code, o.Name, o.SortOrder, Active = o.Active ? 1 : 0, now }, tx);
                else
                    conn.Execute("INSERT INTO ownership_options(id,code,name,sort_order,active,created_at,updated_at) VALUES(@id,@Code,@Name,@SortOrder,@Active,@now,@now)",
                        new { id, o.Code, o.Name, o.SortOrder, Active = o.Active ? 1 : 0, now }, tx);
            }

            // 班次规则
            if (input.ShiftRuleSets != null && input.ShiftRuleSets.Count > 0)
            {
                var shiftList = conn.Query<ShiftRow>("SELECT id,code,name,sort_order FROM shifts WHERE active=1", transaction: tx)
                    .Select(r => new Shift { Id = r.id, Code = r.code, Name = r.name, SortOrder = r.sort_order, Active = true }).ToList();
                foreach (var rs in input.ShiftRuleSets)
                {
                    var err = ShiftRules.Validate(rs, shiftList);
                    if (err != null)
                        throw ApiException.BadRequest(err);
                    var ruleSetId = rs.Id;
                    var exists = conn.ExecuteScalar<int>("SELECT COUNT(*) FROM shift_rule_sets WHERE id=@id", new { id = ruleSetId }, tx) > 0;
                    if (exists)
                    {
                        conn.Execute("UPDATE shift_rule_sets SET name=@Name,effective_from=@EffectiveFrom,effective_to=@EffectiveTo WHERE id=@id",
                            new { id = ruleSetId, rs.Name, rs.EffectiveFrom, EffectiveTo = string.IsNullOrWhiteSpace(rs.EffectiveTo) ? null : rs.EffectiveTo }, tx);
                        conn.Execute("DELETE FROM shift_segments WHERE rule_set_id=@id", new { id = ruleSetId }, tx);
                    }
                    else
                    {
                        conn.Execute("INSERT INTO shift_rule_sets(id,name,effective_from,effective_to,created_at) VALUES(@id,@Name,@EffectiveFrom,@EffectiveTo,@now)",
                            new { id = ruleSetId, rs.Name, rs.EffectiveFrom, EffectiveTo = string.IsNullOrWhiteSpace(rs.EffectiveTo) ? null : rs.EffectiveTo, now }, tx);
                    }
                    foreach (var seg in rs.Segments)
                    {
                        var wraps = seg.StartMinute > seg.EndMinute;
                        conn.Execute("INSERT INTO shift_segments(rule_set_id,shift_id,start_minute,end_minute,wraps) VALUES(@RuleSetId,@ShiftId,@StartMinute,@EndMinute,@wraps)",
                            new { RuleSetId = ruleSetId, seg.ShiftId, seg.StartMinute, seg.EndMinute, wraps = wraps ? 1 : 0 }, tx);
                    }
                }
            }

            var configVersion = _db.BumpConfigVersion(conn);
            var afterJson = System.Text.Json.JsonSerializer.Serialize(BuildSnapshot(conn, tx));
            AuditService.Write(conn, tx, "admin", actorId, "master_data.update", "master_data", null, beforeJson, afterJson, null);

            return BuildSnapshot(conn, tx);
        });
    }

    private object BuildSnapshot(SqliteConnection conn, SqliteTransaction tx)
    {
        var lines = conn.Query("SELECT * FROM lines ORDER BY sort_order, id", transaction: tx).ToList();
        var stations = conn.Query("SELECT * FROM stations ORDER BY line_id, sort_order, id", transaction: tx).ToList();
        var shifts = conn.Query("SELECT * FROM shifts ORDER BY sort_order, id", transaction: tx).ToList();
        var ownershipOptions = conn.Query("SELECT * FROM ownership_options ORDER BY sort_order, id", transaction: tx).ToList();
        var ruleSets = conn.Query("SELECT * FROM shift_rule_sets ORDER BY effective_from", transaction: tx).ToList();
        foreach (var rs in ruleSets)
        {
            var id = (string)rs.id;
            rs.segments = conn.Query("SELECT * FROM shift_segments WHERE rule_set_id=@id ORDER BY start_minute", new { id }, tx).ToList();
        }
        return new
        {
            config_version = _db.GetConfigVersion(conn),
            lines, stations, shifts, ownership_options = ownershipOptions, shift_rule_sets = ruleSets
        };
    }

    private class ShiftRow
    {
        public string id { get; set; } = "";
        public string code { get; set; } = "";
        public string name { get; set; } = "";
        public int sort_order { get; set; }
    }
}

public class MasterDataInput
{
    public List<Line> Lines { get; set; } = new();
    public List<Station> Stations { get; set; } = new();
    public List<Shift> Shifts { get; set; } = new();
    public List<OwnershipOption>? OwnershipOptions { get; set; }
    public List<ShiftRuleSet>? ShiftRuleSets { get; set; }
}

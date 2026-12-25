using System.Text.Json;
using Microsoft.Data.Sqlite;
using ProblemLedger.Server.Domain;
using ProblemLedger.Server.Infrastructure;

namespace ProblemLedger.Server.Services;

/// <summary>
/// PC 工作台“更改数据目录”：把新目录写入机器级配置（DataDirConfig），下次启动服务端时生效；
/// 可选择把现有数据（ledger.db + photos + certs）复制到新目录（原目录保留不动）。
/// </summary>
public class DataDirService
{
    private readonly Db _db;
    private readonly AppPaths _paths;
    private readonly DataDirInfo _info;
    private readonly string _configDir;

    public DataDirService(Db db, AppPaths paths, DataDirInfo info)
        : this(db, paths, info, null) { }

    public DataDirService(Db db, AppPaths paths, DataDirInfo info, string? configDir)
    {
        _db = db;
        _paths = paths;
        _info = info;
        _configDir = configDir ?? DataDirConfig.DefaultConfigDir;
    }

    private bool IsChangeable => _info.Source is not ("arg" or "env");

    public object GetInfo() => new
    {
        data_dir = _info.DataDir,
        source = _info.Source,
        changeable = IsChangeable,
        config_file = DataDirConfig.ConfigFile(_configDir),
        configured_dir = DataDirConfig.Read(_configDir),
        default_dir = DataDirConfig.ResolveDefaultDir()
    };

    public object Change(DataDirChangeInput input, string actorId)
    {
        if (!IsChangeable)
            throw ApiException.Conflict("DATA_DIR_LOCKED",
                "当前数据目录由启动参数（--data-dir）或环境变量（PROBLEMLEDGER_DATA_DIR）指定，界面无法修改；请去掉该参数/环境变量后重启服务端再试。");

        var target = (input.NewDir ?? "").Trim().Trim('"');
        if (target.Length == 0)
            throw ApiException.BadRequest("请填写或选择新的数据目录。", new() { ["new_dir"] = "必填" });
        if (!Path.IsPathFullyQualified(target))
            throw ApiException.BadRequest("数据目录必须是完整路径，例如 D:\\ProblemLedgerData。", new() { ["new_dir"] = "必须是完整路径" });
        target = Path.GetFullPath(target);
        var current = Path.GetFullPath(_paths.DataDir);
        if (SameDir(target, current))
            throw ApiException.BadRequest("新数据目录与当前数据目录相同，无需修改。", new() { ["new_dir"] = "与当前目录相同" });
        var currentPrefix = current.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        if (target.StartsWith(currentPrefix, StringComparison.OrdinalIgnoreCase))
            throw ApiException.BadRequest("新数据目录不能位于当前数据目录内部，请选择其他位置。", new() { ["new_dir"] = "不能位于当前数据目录内部" });
        var targetPrefix = target.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        if (current.StartsWith(targetPrefix, StringComparison.OrdinalIgnoreCase))
            throw ApiException.BadRequest("新数据目录不能是当前数据目录的上级目录，请选择其他位置。", new() { ["new_dir"] = "不能是当前数据目录的上级目录" });

        try
        {
            Directory.CreateDirectory(target);
        }
        catch (Exception ex)
        {
            throw ApiException.BadRequest($"无法创建数据目录：{ex.Message}", new() { ["new_dir"] = ex.Message });
        }
        if (!DataDirConfig.CanWrite(target))
            throw ApiException.BadRequest("目标目录不可写，请检查权限或换一个位置。", new() { ["new_dir"] = "不可写" });
        if (File.Exists(Path.Combine(target, "ledger.db")))
            throw ApiException.Conflict("DATA_DIR_NOT_EMPTY", "目标目录已存在台账数据库（ledger.db），请选择一个空目录。");

        var migrate = input.Migrate;
        long copiedBytes = 0;
        if (migrate)
        {
            _db.Checkpoint(); // 先把 WAL 合并回主库，保证复制的库文件包含全部最新数据
            var destDb = Path.Combine(target, "ledger.db");
            using (var src = _db.Open())
            using (var dst = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = destDb, Pooling = false }.ToString()))
            {
                dst.Open();
                src.BackupDatabase(dst);
            }
            if (Directory.Exists(_paths.PhotosDir)) CopyDirectory(_paths.PhotosDir, Path.Combine(target, "photos"), ref copiedBytes);
            if (Directory.Exists(_paths.CertsDir)) CopyDirectory(_paths.CertsDir, Path.Combine(target, "certs"), ref copiedBytes);
        }

        DataDirConfig.Write(target, _configDir);

        using (var conn = _db.Open())
        {
            AuditService.Write(conn, null, "admin", actorId, "data_dir.change", "data_dir", null,
                JsonSerializer.Serialize(new { from = current, source = _info.Source }),
                JsonSerializer.Serialize(new { to = target, migrate, copied_bytes = copiedBytes }),
                input.Reason ?? "界面更改数据目录");
        }

        return new
        {
            ok = true,
            data_dir = target,
            migrated = migrate,
            copied_bytes = copiedBytes,
            restart_required = true,
            message = migrate
                ? "已把现有数据复制到新目录；请重启服务端后生效（托盘右键“退出服务（关闭进程）”，再重新运行 ProblemLedger.exe）。"
                : "未迁移数据：重启服务端后将在新目录创建全新台账（原目录数据仍保留在原处）。"
        };
    }

    public object Reset(string actorId)
    {
        var configured = DataDirConfig.Read(_configDir);
        DataDirConfig.Clear(_configDir);
        if (!string.IsNullOrWhiteSpace(configured))
        {
            using var conn = _db.Open();
            AuditService.Write(conn, null, "admin", actorId, "data_dir.reset", "data_dir", null,
                JsonSerializer.Serialize(new { configured }), JsonSerializer.Serialize(new { cleared = true }),
                "取消已保存的数据目录设置");
        }
        return new { ok = true, configured_dir = (string?)null };
    }

    private static bool SameDir(string a, string b)
        => string.Equals(a.TrimEnd('\\', '/'), b.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    private static void CopyDirectory(string src, string dst, ref long bytes)
    {
        Directory.CreateDirectory(dst);
        foreach (var file in Directory.GetFiles(src))
        {
            var target = Path.Combine(dst, Path.GetFileName(file));
            File.Copy(file, target, overwrite: true);
            bytes += new FileInfo(target).Length;
        }
        foreach (var dir in Directory.GetDirectories(src))
            CopyDirectory(dir, Path.Combine(dst, Path.GetFileName(dir)), ref bytes);
    }
}

public class DataDirChangeInput
{
    public string? NewDir { get; set; }
    public bool Migrate { get; set; } = true;
    public string? Reason { get; set; }
}

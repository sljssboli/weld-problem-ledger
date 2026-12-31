using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using Dapper;
using ProblemLedger.Server.Domain;
using ProblemLedger.Server.Infrastructure;

namespace ProblemLedger.Server.Services;

/// <summary>
/// 导入手机端「导出本机台账」zip：台账.xlsx（问题明细/照片索引/概览）+ 照片/{记录ID}/ + 导出说明.txt。
/// 用于现场人员提前下班、无法当面交接时经微信/飞书传来 zip，由管理员在 PC 工作台直接导入服务器。
/// 规则：按记录ID判重（服务器已有则跳过，含已软删除）；业务日期/班次由服务端按班次规则按发生开始时间重算；
/// 手机端草稿不上传（与手机端上传规则一致）；重复导入同一个包不会产生重复记录。
/// </summary>
public class PhoneExportImportService
{
    public const long MaxUploadBytes = 512L * 1024 * 1024;
    private const long MaxWorkbookBytes = 64L * 1024 * 1024;

    private const string ColId = "记录ID";
    private const string ColLine = "线体";
    private const string ColLineId = "线体ID";
    private const string ColStation = "工位";
    private const string ColStart = "发生开始";
    private const string ColEnd = "发生结束";
    private const string ColStatus = "状态";
    private const string ColProblem = "问题";
    private const string ColAnalysis = "简单分析";
    private const string ColResolution = "处理与解决";
    private const string ColPhotoCount = "照片数";
    private const string ColPhotoPath = "照片路径";
    private const string ColOperator = "记录人";
    private const string ColUploadStatus = "上传状态";
    private const string ColOwnership = "问题归属";
    private const string ColOwnershipId = "问题归属ID";

    private readonly Db _db;
    private readonly AppPaths _paths;
    private readonly PhotoStore _photos;
    private readonly MasterDataService _master;
    private readonly RecordsService _records;

    public PhoneExportImportService(Db db, AppPaths paths, PhotoStore photos, MasterDataService master, RecordsService records)
    {
        _db = db;
        _paths = paths;
        _photos = photos;
        _master = master;
        _records = records;
    }

    public sealed class ImportRow
    {
        public int Row { get; set; }
        public string Id { get; set; } = "";
        public string Problem { get; set; } = "";
        public string Station { get; set; } = "";
        public string LineName { get; set; } = "";
        public string OccurredStart { get; set; } = "";
        public string? OccurredEnd { get; set; }
        public string Status { get; set; } = "";
        public string OperatorLabel { get; set; } = "";
        public string UploadStatus { get; set; } = "";
        public int PhotoCount { get; set; }
        /// <summary>import = 待导入；imported = 已导入；failed = 导入失败；skip = 跳过；invalid = 校验不通过。</summary>
        public string Action { get; set; } = "import";
        public string Message { get; set; } = "";
    }

    public sealed class ImportResult
    {
        public bool Committed { get; set; }
        public string FileName { get; set; } = "";
        public string DeviceName { get; set; } = "";
        public string ExportedAt { get; set; } = "";
        public string Filter { get; set; } = "";
        public int TotalRows { get; set; }
        /// <summary>本次可导入条数（提交后 = imported + failed）。</summary>
        public int Importable { get; set; }
        public int Imported { get; set; }
        public int Skipped { get; set; }
        public int Invalid { get; set; }
        public int Failed { get; set; }
        public int PhotoCount { get; set; }
        public List<ImportRow> Rows { get; set; } = new();
    }

    private sealed class PlannedRow
    {
        public ImportRow Row { get; init; } = new();
        public RecordInput? Input { get; set; }
        public DateTimeOffset StartUtc { get; set; }
        public List<PlannedPhoto> PhotoEntries { get; set; } = new();
        public List<string> Warnings { get; } = new();
        public bool Draft { get; set; }
    }

    private sealed record PlannedPhoto(ZipArchiveEntry Entry, PhotoMeta? Meta);
    private sealed record PhotoMeta(string? CapturedAt, string Source);

    /// <summary>解析 zip 并（commit=true 时）导入记录。commit=false 只做校验与预览，不写库。HTTP 请求体请用 <see cref="ImportAsync"/>。</summary>
    public ImportResult Import(Stream zipStream, string? fileName, string actorId, bool commit)
    {
        var tempPath = Path.Combine(_paths.TempDir, $"phone-import-{Guid.NewGuid():N}.zip");
        try
        {
            using (var target = File.Create(tempPath))
            {
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = zipStream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    total += read;
                    if (total > MaxUploadBytes)
                        throw new ApiException(413, ErrorCodes.ValidationError, $"压缩包超过上限 {MaxUploadBytes / (1024 * 1024)} MB，请缩小手机端导出筛选范围后重试。");
                    target.Write(buffer, 0, read);
                }
            }
            return ProcessTempFile(tempPath, fileName, actorId, commit);
        }
        finally
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { /* 临时文件清理失败不影响结果 */ }
        }
    }

    /// <summary>异步读取请求体（Kestrel 请求流不允许同步读取）后与 <see cref="Import"/> 走同一套解析导入逻辑。</summary>
    public async Task<ImportResult> ImportAsync(Stream zipStream, string? fileName, string actorId, bool commit, CancellationToken cancellationToken)
    {
        var tempPath = Path.Combine(_paths.TempDir, $"phone-import-{Guid.NewGuid():N}.zip");
        try
        {
            await using (var target = File.Create(tempPath))
            {
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await zipStream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken)) > 0)
                {
                    total += read;
                    if (total > MaxUploadBytes)
                        throw new ApiException(413, ErrorCodes.ValidationError, $"压缩包超过上限 {MaxUploadBytes / (1024 * 1024)} MB，请缩小手机端导出筛选范围后重试。");
                    await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                }
            }
            return ProcessTempFile(tempPath, fileName, actorId, commit);
        }
        finally
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { /* 临时文件清理失败不影响结果 */ }
        }
    }

    private ImportResult ProcessTempFile(string tempPath, string? fileName, string actorId, bool commit)
    {
        if (new FileInfo(tempPath).Length == 0)
            throw ApiException.BadRequest("上传内容为空，请选择手机端「导出本机台账」生成的 zip 文件。");
        using var fs = File.OpenRead(tempPath);
        using var zip = OpenZip(fs);
        var name = Path.GetFileName(fileName ?? "");
        var result = Process(zip, name, actorId, commit);
        result.FileName = name;
        return result;
    }

    private static ZipArchive OpenZip(Stream stream)
    {
        try
        {
            return new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        }
        catch (InvalidDataException)
        {
            throw ApiException.BadRequest("文件不是有效的 zip 压缩包，请选择手机端「导出本机台账」生成的 zip 文件。");
        }
    }

    private ImportResult Process(ZipArchive zip, string fileName, string actorId, bool commit)
    {
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in zip.Entries)
        {
            var key = NormalizePath(e.FullName);
            if (key.Length == 0 || key.EndsWith('/')) continue;
            entries[key] = e;
        }

        var workbookEntry = entries.TryGetValue("台账.xlsx", out var exact)
            ? exact
            : entries.Values.FirstOrDefault(e => e.Name.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase) && !e.Name.StartsWith("~$", StringComparison.Ordinal));
        if (workbookEntry == null)
            throw ApiException.BadRequest("压缩包内未找到「台账.xlsx」，请确认选择的是手机端「导出本机台账」生成的 zip。");
        if (workbookEntry.Length > MaxWorkbookBytes)
            throw ApiException.BadRequest("「台账.xlsx」异常过大，无法导入。");

        XLWorkbook workbook;
        try
        {
            using var wbStream = workbookEntry.Open();
            using var ms = new MemoryStream();
            wbStream.CopyTo(ms);
            ms.Position = 0;
            workbook = new XLWorkbook(ms);
        }
        catch (Exception ex) when (ex is not ApiException)
        {
            throw ApiException.BadRequest("「台账.xlsx」无法解析：" + ex.Message);
        }

        using (workbook)
        {
            var sheet = workbook.Worksheets.FirstOrDefault(s => s.Name.Trim() == "问题明细")
                ?? workbook.Worksheets.FirstOrDefault();
            if (sheet == null)
                throw ApiException.BadRequest("「台账.xlsx」为空，不是手机端「导出本机台账」生成的台账。");

            var header = FindHeader(sheet, ColId, ColStation, ColProblem, ColStart);
            if (header == null)
                throw ApiException.BadRequest("「台账.xlsx」缺少「问题明细」工作表或必要的列（记录ID / 工位 / 问题 / 发生开始），不是手机端「导出本机台账」生成的文件。");

            var result = new ImportResult { Committed = commit, FileName = fileName };
            ReadMeta(workbook, entries, result);

            var lines = _master.GetLines();
            var ownerships = _master.GetOwnershipOptions();
            var ruleSets = _master.GetShiftRuleSets();
            var photoMeta = ReadPhotoIndex(workbook);
            var photoEntriesById = IndexPhotoEntries(entries);
            var existing = LoadExistingIds();

            var planned = new List<PlannedRow>();
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var lastRow = sheet.LastRowUsed()?.RowNumber() ?? 0;
            var dataIndex = 0;
            for (var r = header.Row + 1; r <= lastRow; r++)
            {
                if (IsBlankRow(sheet, r, header)) continue;
                dataIndex++;
                var plan = PlanRow(sheet, r, dataIndex, header, lines, ownerships, ruleSets, photoEntriesById, photoMeta, existing, seenIds);
                planned.Add(plan);
            }

            result.TotalRows = planned.Count;

            if (commit)
            {
                foreach (var p in planned)
                {
                    if (p.Row.Action != "import" || p.Input == null) continue;
                    ImportPlannedRow(p, actorId);
                }
                foreach (var p in planned)
                {
                    var a = p.Row.Action;
                    if (a == "imported") result.Imported++;
                    else if (a == "failed") result.Failed++;
                }
                result.Importable = result.Imported + result.Failed;
            }
            else
            {
                foreach (var p in planned)
                {
                    if (p.Row.Action == "import") result.Importable++;
                }
            }

            foreach (var p in planned)
            {
                if (p.Row.Action == "skip") result.Skipped++;
                else if (p.Row.Action == "invalid") result.Invalid++;
                result.PhotoCount += p.Row.PhotoCount;
            }
            result.Rows = planned.Select(p => p.Row).ToList();

            if (commit)
            {
                // 汇总审计必须在统计完 skipped/invalid/photo_count 之后再写
                using var conn = _db.Open();
                AuditService.Write(conn, null, "admin", actorId, "import.phone_export", "import", null, null,
                    JsonSerializer.Serialize(new
                    {
                        file_name = fileName,
                        device_name = result.DeviceName,
                        exported_at = result.ExportedAt,
                        total_rows = result.TotalRows,
                        imported = result.Imported,
                        skipped = result.Skipped,
                        invalid = result.Invalid,
                        failed = result.Failed,
                        photo_count = result.PhotoCount
                    }),
                    $"导入手机导出台账：{fileName}（{result.DeviceName}）");
            }
            return result;
        }
    }

    private PlannedRow PlanRow(IXLWorksheet sheet, int r, int dataIndex, HeaderMap header, List<Line> lines,
        List<OwnershipOption> ownerships, List<ShiftRuleSet> ruleSets, Dictionary<string, List<ZipArchiveEntry>> photoEntriesById,
        Dictionary<string, PhotoMeta> photoMeta, Dictionary<string, bool> existing, HashSet<string> seenIds)
    {
        string Get(string col) => header.Cols.TryGetValue(col, out var c) ? CellText(sheet, r, c) : "";

        var idText = Get(ColId);
        var lineTextRaw = Get(ColLine);
        var lineText = lineTextRaw == "未选线体" ? "" : lineTextRaw;
        var lineIdHint = Get(ColLineId);
        var stationText = Get(ColStation);
        if (stationText == "未选工位") stationText = "";
        var startText = Get(ColStart);
        var endText = Get(ColEnd);
        var statusText = Get(ColStatus);
        var problem = Get(ColProblem);
        var analysis = Get(ColAnalysis);
        var resolution = Get(ColResolution);
        var operatorLabel = Get(ColOperator);
        var uploadStatus = Get(ColUploadStatus);
        var ownershipName = Get(ColOwnership);
        var ownershipIdHint = Get(ColOwnershipId);

        var row = new ImportRow
        {
            Row = dataIndex,
            Id = idText,
            Problem = problem,
            Station = stationText,
            LineName = lineText,
            OccurredStart = startText,
            OccurredEnd = endText.Length == 0 ? null : endText,
            Status = statusText,
            OperatorLabel = operatorLabel,
            UploadStatus = uploadStatus
        };
        var plan = new PlannedRow { Row = row };

        var lineResolved = ResolveLine(lineText, lineIdHint, lines);
        row.LineName = lineResolved.DisplayName;

        var status = MapStatus(statusText);
        if (status == null)
        {
            row.Action = "invalid";
            row.Message = $"状态无法识别：{statusText}";
            return plan;
        }
        if (status == "draft")
        {
            plan.Draft = true;
            row.Action = "skip";
            row.Message = "草稿记录不在手机上传范围（与手机端上传规则一致），已跳过";
            return plan;
        }

        if (!Guid.TryParse(idText, out _))
        {
            row.Action = "invalid";
            row.Message = idText.Length == 0 ? "缺少记录ID（无法判重）" : $"记录ID 不是合法 UUID：{idText}";
            return plan;
        }
        if (!seenIds.Add(idText))
        {
            row.Action = "skip";
            row.Message = "压缩包内存在重复的记录ID，已跳过";
            return plan;
        }
        if (existing.TryGetValue(idText, out var deleted))
        {
            row.Action = "skip";
            row.Message = deleted ? "服务器已存在该记录（已删除），跳过" : "服务器已存在该记录（已同步或已导入），跳过";
            return plan;
        }

        if (!TryParseServerLocalTime(startText, out var startUtc))
        {
            row.Action = "invalid";
            row.Message = startText.Length == 0 ? "缺少发生开始时间" : $"发生开始时间无法识别：{startText}";
            return plan;
        }
        plan.StartUtc = startUtc;
        row.OccurredStart = TimeUtil.ServerLocalIso(startUtc);

        DateTimeOffset? endUtc = null;
        if (endText.Length > 0)
        {
            if (!TryParseServerLocalTime(endText, out var parsedEnd))
            {
                row.Action = "invalid";
                row.Message = $"发生结束时间无法识别：{endText}";
                return plan;
            }
            endUtc = parsedEnd;
            row.OccurredEnd = TimeUtil.ServerLocalIso(endUtc.Value);
        }

        var photos = photoEntriesById.TryGetValue(idText, out var list) ? list : new List<ZipArchiveEntry>();
        if (photos.Count > RecordValidator.MaxPhotos)
        {
            plan.Warnings.Add($"照片 {photos.Count} 张，超过每条最多 {RecordValidator.MaxPhotos} 张，仅导入前 {RecordValidator.MaxPhotos} 张");
            photos = photos.Take(RecordValidator.MaxPhotos).ToList();
        }
        plan.PhotoEntries = photos
            .Select(e => new PlannedPhoto(e, photoMeta.TryGetValue(NormalizePath(e.FullName), out var pm) ? pm : null))
            .ToList();
        row.PhotoCount = photos.Count;
        if (photos.Count == 0 && int.TryParse(Get(ColPhotoCount), out var declaredPhotos) && declaredPhotos > 0)
            plan.Warnings.Add("包内没有该记录的照片文件（导出时可能未勾选“包含照片”），按无照片导入");

        if (lineResolved.Warning != null) plan.Warnings.Add(lineResolved.Warning);

        var ownershipResolved = ResolveOwnership(ownershipIdHint, ownershipName, ownerships);
        if (ownershipResolved.Warning != null) plan.Warnings.Add(ownershipResolved.Warning);
        else if (ownershipResolved.OwnershipId.Length == 0 && ownerships.Count > 0)
        {
            // 主数据已配置问题归属选项时，导入后归属为空必须提示：旧版手机导出包不含归属列，新版包也可能有行未填
            var hasOwnershipColumns = header.Cols.ContainsKey(ColOwnershipId) || header.Cols.ContainsKey(ColOwnership);
            plan.Warnings.Add(hasOwnershipColumns
                ? "未填写问题归属，导入后需在台账中补填"
                : "导出包缺少问题归属列（手机端版本较旧），导入后问题归属为空，需在台账中补填");
        }

        if (uploadStatus is "已同步" or "冲突" or "有冲突")
            plan.Warnings.Add($"导出时标记为“{uploadStatus}”，但服务器不存在该记录，已补充导入");

        if (ShiftRules.Classify(startUtc, ruleSets) == null)
        {
            row.Action = "invalid";
            row.Message = "发生时间无法匹配任何班次规则（请管理员检查班次配置）";
            return plan;
        }

        var input = new RecordInput
        {
            Id = idText,
            ExpectedVersion = 0,
            LineId = lineResolved.LineId,
            StationId = stationText,
            OwnershipId = ownershipResolved.OwnershipId,
            Problem = problem,
            Analysis = analysis,
            Resolution = resolution,
            OccurredStart = TimeUtil.ToUtcIso(startUtc),
            OccurredEnd = endUtc.HasValue ? TimeUtil.ToUtcIso(endUtc.Value) : "",
            Status = status,
            OperatorLabel = operatorLabel.Length > 0 ? operatorLabel : "手机导出导入",
            Source = "phone_export_import"
        };
        plan.Input = input;

        var validation = RecordValidator.Validate(input, photos.Count);
        if (!validation.IsValid)
        {
            row.Action = "invalid";
            row.Message = validation.FirstErrorMessage ?? "字段校验失败";
            return plan;
        }

        row.Action = "import";
        row.Message = plan.Warnings.Count == 0 ? "" : "待导入（注意：" + string.Join("；", plan.Warnings) + "）";
        return plan;
    }

    private void ImportPlannedRow(PlannedRow plan, string actorId)
    {
        var input = plan.Input!;
        var warnings = new List<string>();
        var photoRefs = new List<PhotoRefInput>();
        foreach (var photo in plan.PhotoEntries)
        {
            var entry = photo.Entry;
            try
            {
                if (entry.Length > _photos.MaxBytes)
                {
                    warnings.Add($"{entry.Name} 超过单张照片大小上限，已忽略");
                    continue;
                }
                using var es = entry.Open();
                using var ms = new MemoryStream();
                var buffer = new byte[81920];
                int read;
                while ((read = es.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (ms.Length + read > _photos.MaxBytes) throw new InvalidDataException("照片超过大小上限");
                    ms.Write(buffer, 0, read);
                }
                var bytes = ms.ToArray();
                if (bytes.Length == 0) { warnings.Add($"{entry.Name} 为空文件，已忽略"); continue; }
                var (mime, _) = _photos.SniffMime(bytes);
                if (mime == null) { warnings.Add($"{entry.Name} 不是受支持的图片格式，已忽略"); continue; }
                var sha = Db.Sha256Hex(bytes);
                _photos.Save(bytes, sha);
                photoRefs.Add(new PhotoRefInput
                {
                    PhotoId = Guid.NewGuid().ToString(),
                    Sha256 = sha,
                    CapturedAt = photo.Meta?.CapturedAt,
                    Source = photo.Meta?.Source ?? "camera"
                });
            }
            catch (Exception ex)
            {
                warnings.Add($"{entry.Name} 无法导入（{ex.Message}），已忽略");
            }
        }
        input.Photos = photoRefs;

        try
        {
            _records.SaveFromAdmin(input, actorId);
            plan.Row.Action = "imported";
            var notes = new List<string>(plan.Warnings);
            notes.AddRange(warnings);
            plan.Row.Message = notes.Count == 0 ? "" : "已导入（注意：" + string.Join("；", notes) + "）";
            plan.Row.PhotoCount = photoRefs.Count;
        }
        catch (ApiException ex)
        {
            plan.Row.Action = "failed";
            plan.Row.Message = "导入失败：" + ex.Message;
        }
        catch (Exception ex)
        {
            plan.Row.Action = "failed";
            plan.Row.Message = "导入失败：" + ex.Message;
        }
    }

    private Dictionary<string, bool> LoadExistingIds()
    {
        var result = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        using var conn = _db.Open();
        foreach (var id in conn.Query<string>("SELECT id FROM records"))
            result[id] = false;
        foreach (var id in conn.Query<string>("SELECT id FROM records WHERE deleted_at IS NOT NULL"))
            result[id] = true;
        return result;
    }

    private static Dictionary<string, List<ZipArchiveEntry>> IndexPhotoEntries(Dictionary<string, ZipArchiveEntry> entries)
    {
        var result = new Dictionary<string, List<ZipArchiveEntry>>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in entries)
        {
            var parts = pair.Key.Split('/');
            if (parts.Length < 3) continue;
            if (!string.Equals(parts[0], "照片", StringComparison.OrdinalIgnoreCase)) continue;
            var recordId = parts[1].Trim();
            if (recordId.Length == 0) continue;
            if (!result.TryGetValue(recordId, out var list))
            {
                list = new List<ZipArchiveEntry>();
                result[recordId] = list;
            }
            list.Add(pair.Value);
        }
        foreach (var list in result.Values)
            list.Sort((a, b) => string.CompareOrdinal(a.FullName, b.FullName));
        return result;
    }

    private static Dictionary<string, PhotoMeta> ReadPhotoIndex(XLWorkbook workbook)
    {
        var result = new Dictionary<string, PhotoMeta>(StringComparer.OrdinalIgnoreCase);
        var sheet = workbook.Worksheets.FirstOrDefault(s => s.Name.Trim() == "照片索引");
        if (sheet == null) return result;
        var header = FindHeader(sheet, ColPhotoPath);
        if (header == null) return result;
        var lastRow = sheet.LastRowUsed()?.RowNumber() ?? 0;
        for (var r = header.Row + 1; r <= lastRow; r++)
        {
            string Get(string col) => header.Cols.TryGetValue(col, out var c) ? CellText(sheet, r, c) : "";
            var path = NormalizePath(Get(ColPhotoPath));
            if (path.Length == 0) continue;
            var captured = Get("拍摄时间");
            var sourceText = Get("来源");
            result[path] = new PhotoMeta(
                TryParseServerLocalTime(captured, out var capturedUtc) ? TimeUtil.ToUtcIso(capturedUtc) : null,
                sourceText == "相册" ? "album" : "camera");
        }
        return result;
    }

    private static void ReadMeta(XLWorkbook workbook, Dictionary<string, ZipArchiveEntry> entries, ImportResult result)
    {
        var kv = new Dictionary<string, string>(StringComparer.Ordinal);
        if (entries.TryGetValue("导出说明.txt", out var noteEntry))
        {
            try
            {
                using var s = noteEntry.Open();
                using var reader = new StreamReader(s, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                string? line;
                while ((line = reader.ReadLine()) != null)
                {
                    var idx = line.IndexOfAny(new[] { '：', ':' });
                    if (idx <= 0) continue;
                    var key = line[..idx].Trim();
                    var value = line[(idx + 1)..].Trim();
                    if (key.Length > 0 && value.Length > 0 && !kv.ContainsKey(key)) kv[key] = value;
                }
            }
            catch
            {
                // 说明文件损坏时退回读取“概览”工作表
            }
        }
        var overview = workbook.Worksheets.FirstOrDefault(s => s.Name.Trim() == "概览");
        if (overview != null)
        {
            var lastRow = overview.LastRowUsed()?.RowNumber() ?? 0;
            for (var r = 1; r <= lastRow; r++)
            {
                var key = CellText(overview, r, 1);
                var value = CellText(overview, r, 2);
                if (key.Length > 0 && value.Length > 0 && !kv.ContainsKey(key)) kv[key] = value;
            }
        }
        result.DeviceName = kv.TryGetValue("导出设备", out var device) ? device : "";
        result.ExportedAt = kv.TryGetValue("导出时间", out var exportedAt) ? exportedAt : "";
        result.Filter = kv.TryGetValue("筛选条件", out var filter) ? filter : "";
    }

    private sealed class HeaderMap
    {
        public int Row { get; init; }
        public Dictionary<string, int> Cols { get; init; } = new(StringComparer.Ordinal);
    }

    private static HeaderMap? FindHeader(IXLWorksheet sheet, params string[] required)
    {
        var lastRow = sheet.LastRowUsed()?.RowNumber() ?? 0;
        for (var r = 1; r <= Math.Min(lastRow, 15); r++)
        {
            var cols = new Dictionary<string, int>(StringComparer.Ordinal);
            var lastCol = sheet.Row(r).LastCellUsed()?.Address.ColumnNumber ?? 0;
            for (var c = 1; c <= lastCol; c++)
            {
                var text = CellText(sheet, r, c);
                if (text.Length > 0 && !cols.ContainsKey(text)) cols[text] = c;
            }
            if (required.All(cols.ContainsKey)) return new HeaderMap { Row = r, Cols = cols };
        }
        return null;
    }

    private static bool IsBlankRow(IXLWorksheet sheet, int row, HeaderMap header)
    {
        foreach (var col in header.Cols.Values)
        {
            if (CellText(sheet, row, col).Length > 0) return false;
        }
        return true;
    }

    private static string CellText(IXLWorksheet sheet, int row, int col)
    {
        var cell = sheet.Cell(row, col);
        if (cell.IsEmpty()) return "";
        var v = cell.Value;
        if (v.IsBlank) return "";
        if (v.IsText) return (v.GetText() ?? "").Trim();
        if (v.IsNumber) return v.GetNumber().ToString(CultureInfo.InvariantCulture);
        if (v.IsDateTime) return v.GetDateTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        if (v.IsBoolean) return v.GetBoolean() ? "true" : "false";
        return "";
    }

    private static string NormalizePath(string path) => (path ?? "").Replace('\\', '/').Trim().TrimStart('/');

    private sealed record LineResolution(string LineId, string DisplayName, string? Warning);

    private static LineResolution ResolveLine(string lineName, string lineIdHint, List<Line> lines)
    {
        if (lineIdHint.Length > 0)
        {
            var byId = lines.FirstOrDefault(l => string.Equals(l.Id, lineIdHint, StringComparison.OrdinalIgnoreCase));
            if (byId != null) return new LineResolution(byId.Id, byId.Name, null);
        }
        if (lineName.Length > 0)
        {
            var match = lines.FirstOrDefault(l => string.Equals(l.Name.Trim(), lineName, StringComparison.OrdinalIgnoreCase))
                ?? lines.FirstOrDefault(l => string.Equals(l.Code.Trim(), lineName, StringComparison.OrdinalIgnoreCase))
                ?? lines.FirstOrDefault(l => string.Equals(l.Id, lineName, StringComparison.OrdinalIgnoreCase));
            if (match != null) return new LineResolution(match.Id, match.Name, null);
            return new LineResolution("", lineName, $"线体「{lineName}」未在主数据中找到，按未指定线体导入");
        }
        return new LineResolution("", "", null);
    }

    private sealed record OwnershipResolution(string OwnershipId, string? Warning);

    private static OwnershipResolution ResolveOwnership(string ownershipIdHint, string ownershipName, List<OwnershipOption> options)
    {
        if (ownershipIdHint.Length > 0)
        {
            var byId = options.FirstOrDefault(o => string.Equals(o.Id, ownershipIdHint, StringComparison.OrdinalIgnoreCase));
            if (byId != null) return new OwnershipResolution(byId.Id, null);
        }
        if (ownershipName.Length > 0)
        {
            var match = options.FirstOrDefault(o => string.Equals(o.Name.Trim(), ownershipName, StringComparison.OrdinalIgnoreCase))
                ?? options.FirstOrDefault(o => string.Equals(o.Code.Trim(), ownershipName, StringComparison.OrdinalIgnoreCase));
            if (match != null) return new OwnershipResolution(match.Id, null);
            return new OwnershipResolution("", $"问题归属「{ownershipName}」未匹配主数据，导入后需人工选择");
        }
        if (ownershipIdHint.Length > 0)
            return new OwnershipResolution("", $"问题归属「{ownershipIdHint}」未匹配主数据，导入后需人工选择");
        return new OwnershipResolution("", null);
    }

    private static string? MapStatus(string text) => text.Trim() switch
    {
        "" => "open",
        "已完成" or "已关闭" or "closed" => "closed",
        "进行中" or "处理中" or "未完成" or "open" => "open",
        "草稿" or "draft" => "draft",
        _ => null
    };

    /// <summary>手机导出的是设备本地时间文本（如 2026-12-30 05:02，无时区），按服务器业务时区（UTC+8）解析；带时区的 ISO 按原时区解析。</summary>
    public static bool TryParseServerLocalTime(string? text, out DateTimeOffset value)
    {
        value = default;
        var t = (text ?? "").Trim();
        if (t.Length == 0) return false;
        if (Regex.IsMatch(t, @"(Z|[+-]\d{2}:?\d{2})$", RegexOptions.IgnoreCase) && TimeUtil.TryParseIso(t, out var iso))
        {
            value = iso;
            return true;
        }
        var formats = new[]
        {
            "yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-ddTHH:mm", "yyyy-MM-ddTHH:mm:ss",
            "yyyy/MM/dd HH:mm", "yyyy/MM/dd HH:mm:ss"
        };
        if (DateTime.TryParseExact(t, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
        {
            var unspecified = DateTime.SpecifyKind(dt, DateTimeKind.Unspecified);
            value = new DateTimeOffset(unspecified, TimeUtil.ServerTimeZone.GetUtcOffset(unspecified));
            return true;
        }
        return false;
    }
}

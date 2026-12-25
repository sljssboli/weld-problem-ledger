import 'util.dart';

enum RecordStatus { draft, open, closed }

enum SyncStatus { local, pending, uploading, synced, conflict, failed }

extension RecordStatusX on RecordStatus {
  String get code => name;
  String get label => switch (this) {
        RecordStatus.draft => '草稿',
        RecordStatus.open => '进行中',
        RecordStatus.closed => '已完成',
      };
}

/// 表单保存后记录的目标状态：
/// 「标记完成」无论原来是草稿还是进行中，都置为已完成；
/// 「提交上传」时草稿转为进行中，其他状态保持不变；普通保存保持当前状态。
RecordStatus statusAfterSave(RecordStatus current, {required bool submitUpload, required bool markClosed}) {
  if (submitUpload) return current == RecordStatus.draft ? RecordStatus.open : current;
  if (markClosed) return RecordStatus.closed;
  return current;
}

extension SyncStatusX on SyncStatus {
  String get label => switch (this) {
        SyncStatus.local => '本地',
        SyncStatus.pending => '待上传',
        SyncStatus.uploading => '上传中',
        SyncStatus.synced => '已同步',
        SyncStatus.conflict => '有冲突',
        SyncStatus.failed => '上传失败',
      };
}

class PhotoMeta {
  String id;
  String? recordId;
  String filePath; // 本地文件路径
  String sha256;
  int sizeBytes;
  DateTime? capturedAt;
  String source; // camera / album
  int sortOrder;
  DateTime? uploadedAt;
  bool deleted;

  PhotoMeta({
    required this.id,
    this.recordId,
    required this.filePath,
    required this.sha256,
    this.sizeBytes = 0,
    this.capturedAt,
    this.source = 'camera',
    this.sortOrder = 0,
    this.uploadedAt,
    this.deleted = false,
  });

  Map<String, dynamic> toMap() => {
        'id': id,
        'record_id': recordId,
        'file_path': filePath,
        'sha256': sha256,
        'size_bytes': sizeBytes,
        'captured_at': capturedAt?.toIso8601String(),
        'source': source,
        'sort_order': sortOrder,
        'uploaded_at': uploadedAt?.toIso8601String(),
        'deleted': deleted ? 1 : 0,
      };

  factory PhotoMeta.fromMap(Map<String, dynamic> m) => PhotoMeta(
        id: m['id'] as String,
        recordId: m['record_id'] as String?,
        filePath: m['file_path'] as String,
        sha256: m['sha256'] as String,
        sizeBytes: (m['size_bytes'] as int?) ?? 0,
        capturedAt: parseIso(m['captured_at'] as String?),
        source: (m['source'] as String?) ?? 'camera',
        sortOrder: (m['sort_order'] as int?) ?? 0,
        uploadedAt: parseIso(m['uploaded_at'] as String?),
        deleted: (m['deleted'] as int? ?? 0) == 1,
      );
}

class RecordModel {
  String id;
  String lineId;
  String stationId;
  String ownershipId;
  String problem;
  String analysis;
  String resolution;
  DateTime occurredStart;
  DateTime? occurredEnd;
  RecordStatus status;
  String operatorLabel;
  String syncStatus; // SyncStatus.name
  int serverVersion;
  String? businessDate;
  String? shiftId;
  String? shiftName;
  String? serverUpdatedAt;
  String? lastError;
  bool conflictResolvedPending; // 用户已选择“保留手机版本”，下次提交用 conflict_resolved=true
  String? serverSummaryJson; // 冲突时服务端摘要
  bool deleted;
  DateTime? deletedAt;
  String source;
  DateTime createdAt;
  DateTime updatedAt;
  String? createdAtClient;
  int retryCount;
  int localRev; // 本地变更计数，用于触发界面刷新

  RecordModel({
    required this.id,
    required this.lineId,
    required this.stationId,
    this.ownershipId = '',
    required this.problem,
    this.analysis = '',
    this.resolution = '',
    required this.occurredStart,
    this.occurredEnd,
    this.status = RecordStatus.draft,
    this.operatorLabel = '',
    this.syncStatus = 'local',
    this.serverVersion = 0,
    this.businessDate,
    this.shiftId,
    this.shiftName,
    this.serverUpdatedAt,
    this.lastError,
    this.conflictResolvedPending = false,
    this.serverSummaryJson,
    this.deleted = false,
    this.deletedAt,
    this.source = 'mobile',
    required this.createdAt,
    required this.updatedAt,
    this.createdAtClient,
    this.retryCount = 0,
    this.localRev = 0,
  });

  SyncStatus get sync => SyncStatus.values.byName(syncStatus);

  set sync(SyncStatus v) => syncStatus = v.name;

  Map<String, dynamic> toMap() => {
        'id': id,
        'line_id': lineId,
        'station_id': stationId,
        'ownership_id': ownershipId,
        'problem': problem,
        'analysis': analysis,
        'resolution': resolution,
        'occurred_start': occurredStart.toIso8601String(),
        'occurred_end': occurredEnd?.toIso8601String(),
        'status': status.name,
        'operator_label': operatorLabel,
        'sync_status': syncStatus,
        'server_version': serverVersion,
        'business_date': businessDate,
        'shift_id': shiftId,
        'shift_name': shiftName,
        'server_updated_at': serverUpdatedAt,
        'last_error': lastError,
        'conflict_resolved_pending': conflictResolvedPending ? 1 : 0,
        'server_summary_json': serverSummaryJson,
        'deleted': deleted ? 1 : 0,
        'deleted_at': deletedAt?.toIso8601String(),
        'source': source,
        'created_at': createdAt.toIso8601String(),
        'updated_at': updatedAt.toIso8601String(),
        'created_at_client': createdAtClient,
        'retry_count': retryCount,
        'local_rev': localRev,
      };

  factory RecordModel.fromMap(Map<String, dynamic> m) => RecordModel(
        id: m['id'] as String,
        lineId: (m['line_id'] as String?) ?? '',
        stationId: (m['station_id'] as String?) ?? '',
        ownershipId: (m['ownership_id'] as String?) ?? '',
        problem: (m['problem'] as String?) ?? '',
        analysis: (m['analysis'] as String?) ?? '',
        resolution: (m['resolution'] as String?) ?? '',
        occurredStart: parseIso(m['occurred_start'] as String?) ?? DateTime.now(),
        occurredEnd: parseIso(m['occurred_end'] as String?),
        status: RecordStatus.values.byName((m['status'] as String?) ?? 'draft'),
        operatorLabel: (m['operator_label'] as String?) ?? '',
        syncStatus: (m['sync_status'] as String?) ?? 'local',
        serverVersion: (m['server_version'] as int?) ?? 0,
        businessDate: m['business_date'] as String?,
        shiftId: m['shift_id'] as String?,
        shiftName: m['shift_name'] as String?,
        serverUpdatedAt: m['server_updated_at'] as String?,
        lastError: m['last_error'] as String?,
        conflictResolvedPending: (m['conflict_resolved_pending'] as int? ?? 0) == 1,
        serverSummaryJson: m['server_summary_json'] as String?,
        deleted: (m['deleted'] as int? ?? 0) == 1,
        deletedAt: parseIso(m['deleted_at'] as String?),
        source: (m['source'] as String?) ?? 'mobile',
        createdAt: parseIso(m['created_at'] as String?) ?? DateTime.now(),
        updatedAt: parseIso(m['updated_at'] as String?) ?? DateTime.now(),
        createdAtClient: m['created_at_client'] as String?,
        retryCount: (m['retry_count'] as int?) ?? 0,
        localRev: (m['local_rev'] as int?) ?? 0,
      );
}

class PhotoInput {
  final String photoId;
  final String sha256;
  final String? capturedAt;
  final String source;
  PhotoInput({required this.photoId, required this.sha256, this.capturedAt, this.source = 'camera'});
  Map<String, dynamic> toJson() => {'photo_id': photoId, 'sha256': sha256, 'captured_at': capturedAt, 'source': source};
}

class RecordUploadPayload {
  final String id;
  final int expectedVersion;
  final String lineId;
  final String stationId;
  final String ownershipId;
  final String problem;
  final String analysis;
  final String resolution;
  final String occurredStart;
  final String? occurredEnd;
  final String status;
  final String operatorLabel;
  final String? createdAtClient;
  final List<PhotoInput> photos;
  final bool conflictResolved;

  RecordUploadPayload({
    required this.id,
    required this.expectedVersion,
    required this.lineId,
    required this.stationId,
    this.ownershipId = '',
    required this.problem,
    required this.analysis,
    required this.resolution,
    required this.occurredStart,
    required this.occurredEnd,
    required this.status,
    required this.operatorLabel,
    required this.createdAtClient,
    required this.photos,
    this.conflictResolved = false,
  });

  Map<String, dynamic> toJson() => {
        'id': id,
        'expected_version': expectedVersion,
        'line_id': lineId,
        'station_id': stationId,
        'ownership_id': ownershipId,
        'problem': problem,
        'analysis': analysis,
        'resolution': resolution,
        'occurred_start': occurredStart,
        'occurred_end': occurredEnd,
        'status': status,
        'operator_label': operatorLabel,
        'created_at_client': createdAtClient,
        'photos': photos.map((p) => p.toJson()).toList(),
        if (conflictResolved) 'conflict_resolved': true,
      };
}

class ServerConfig {
  String? serverId;
  String? serverName;
  String? host;
  int port;
  String? certFingerprint;
  String? deviceId;
  String? deviceName;
  String? token;
  int configVersion;
  String? lastSyncAt;
  String? pairedAt;

  ServerConfig({
    this.serverId,
    this.serverName,
    this.host,
    this.port = 17860,
    this.certFingerprint,
    this.deviceId,
    this.deviceName,
    this.token,
    this.configVersion = 0,
    this.lastSyncAt,
    this.pairedAt,
  });

  bool get isPaired => serverId != null && host != null;

  Map<String, dynamic> toMap() => {
        'server_id': serverId,
        'server_name': serverName,
        'host': host,
        'port': port,
        'cert_fingerprint': certFingerprint,
        'device_id': deviceId,
        'device_name': deviceName,
        'token': token,
        'config_version': configVersion,
        'last_sync_at': lastSyncAt,
        'paired_at': pairedAt,
      };

  factory ServerConfig.fromMap(Map<String, dynamic> m) => ServerConfig(
        serverId: m['server_id'] as String?,
        serverName: m['server_name'] as String?,
        host: m['host'] as String?,
        port: (m['port'] as int?) ?? 17860,
        certFingerprint: m['cert_fingerprint'] as String?,
        deviceId: m['device_id'] as String?,
        deviceName: m['device_name'] as String?,
        token: m['token'] as String?,
        configVersion: (m['config_version'] as int?) ?? 0,
        lastSyncAt: m['last_sync_at'] as String?,
        pairedAt: m['paired_at'] as String?,
      );
}

class ServerCandidate {
  final String host;
  final int port;
  final String serverName;
  final String serverId;
  final String appVersion;
  final String certFingerprint;
  ServerCandidate({
    required this.host,
    required this.port,
    required this.serverName,
    required this.serverId,
    required this.appVersion,
    required this.certFingerprint,
  });
}

class UploadItemResult {
  final String recordId;
  final String status; // success / conflict / failed / skipped
  final String message;
  UploadItemResult(this.recordId, this.status, this.message);
}

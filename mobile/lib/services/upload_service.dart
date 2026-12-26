import 'dart:async';
import 'dart:convert';
import 'dart:io';

import 'package:dio/dio.dart';
import 'package:flutter/foundation.dart';

import '../data/config_repository.dart';
import '../data/db.dart';
import '../data/master_cache.dart';
import '../data/preview_bus.dart';
import '../models/models.dart';
import '../models/util.dart';
import 'api_client.dart';
import 'scan_service.dart';

/// 上传任务：同一时间只允许一个；照片先传、记录后提交；每条任务结果写入本地。
class UploadService {
  UploadService._();
  static final UploadService _instance = UploadService._();
  static UploadService get instance => _instance;

  final ValueNotifier<bool> running = ValueNotifier<bool>(false);
  final ValueNotifier<int> done = ValueNotifier<int>(0);
  final ValueNotifier<int> total = ValueNotifier<int>(0);
  final ValueNotifier<String> currentLabel = ValueNotifier<String>('');
  final List<UploadItemResult> results = [];
  CancelToken? _cancelToken;
  bool _cancelled = false;

  void cancel() {
    _cancelled = true;
    _cancelToken?.cancel('用户取消');
  }

  String _now() => DateTime.now().toIso8601String();

  /// 收集待上传记录：本地/待上传/上传失败，以及冲突但用户已选择保留手机版本的。
  Future<List<Map<String, dynamic>>> collectPending() async {
    final rows = await AppDb.instance.listRecords();
    return rows.where((r) {
      final status = r['sync_status'] as String? ?? 'local';
      final statusField = r['status'] as String? ?? 'draft';
      if (statusField == 'draft') return false;
      if (r['deleted'] == 1 && status != 'synced') return false;
      if (status == 'synced' || status == 'conflict' || status == 'uploading') return false;
      return true;
    }).toList();
  }

  /// 执行上传（逐个记录）。返回每条记录的结果。
  Future<List<UploadItemResult>> runUpload({void Function(UploadItemResult r)? onItem}) async {
    if (running.value) return const [];
    running.value = true;
    _cancelled = false;
    results.clear();
    _cancelToken = CancelToken();
    try {
      // 1. presence 刷新探针状态并检查主数据版本（原地址连不上时自动在当前 WiFi 重新定位已配对服务器）
      final presence = await _presenceWithRelocate();
      final serverConfigVersion = presence['config_version'] as int? ?? 0;
      final cfgMap = ConfigRepository.instance.config.toMap();
      final localVersion = cfgMap['config_version'] as int? ?? 0;
      if (serverConfigVersion != localVersion) {
        final boot = await ApiClient.instance.bootstrap();
        await AppDb.instance.setMasterCache(boot);
        await PreviewBus.reload();
        cfgMap['config_version'] = serverConfigVersion;
      }
      cfgMap['last_sync_at'] = _now();
      await AppDb.instance.setSetting('server_config', jsonEncode(cfgMap));
      await ConfigRepository.instance.reload();

      final pending = await collectPending();
      final ownershipIds = (await MasterCache.load()).ownershipOptions.map((o) => o['id'] as String).toSet();
      total.value = pending.length;
      done.value = 0;
      for (final row in pending) {
        if (_cancelled) break;
        final rec = RecordModel.fromMap(row);
        currentLabel.value = '正在上传：${rec.stationId} ${rec.problem.length > 12 ? rec.problem.substring(0, 12) : rec.problem}';
        final result = await _uploadOne(row, rec, ownershipIds);
        results.add(result);
        done.value = done.value + 1;
        onItem?.call(result);
      }
      return List<UploadItemResult>.from(results);
    } on ApiException catch (e) {
      // 服务端不可用或未配对
      final msg = (e.code == 'CONNECTION_ERROR' || e.code == 'TIMEOUT')
          ? '${e.message}（配对信息已保留，无需重新输入配对码；请确认已连接厂内 WiFi 后重试）'
          : e.message;
      final list = results.isEmpty && done.value == 0 ? <UploadItemResult>[] : results;
      if (list.isEmpty) {
        currentLabel.value = msg;
        results.add(UploadItemResult('-', 'failed', msg));
        return List<UploadItemResult>.from(results);
      }
      return list;
    } catch (e) {
      results.add(UploadItemResult('-', 'failed', '上传失败：$e'));
      return List<UploadItemResult>.from(results);
    } finally {
      running.value = false;
      currentLabel.value = '';
      _cancelToken = null;
    }
  }

  /// 已配对设备在 WiFi 重连后服务器 IP 可能变化：先尝试原地址，连不上时扫描当前网段并按 server_id + 证书指纹找回，无需配对码。
  Future<Map<String, dynamic>> _presenceWithRelocate() async {
    try {
      return await ApiClient.instance.presence();
    } on ApiException catch (e) {
      if (e.code != 'CONNECTION_ERROR' && e.code != 'TIMEOUT') rethrow;
      final cfg = ConfigRepository.instance.config;
      if (cfg.serverId == null || cfg.serverId!.isEmpty) rethrow;
      currentLabel.value = '原服务器地址无法连接，正在当前 WiFi 查找已配对服务器…';
      final found = await ServerScanService.instance.locatePaired(
        serverId: cfg.serverId!,
        certFingerprint: cfg.certFingerprint,
        port: cfg.port,
      );
      if (found == null) rethrow;
      cfg.host = found.host;
      cfg.port = found.port;
      cfg.serverName = found.serverName;
      await ConfigRepository.instance.saveConfig(cfg);
      await ConfigRepository.instance.reload();
      currentLabel.value = '已找到已配对服务器 ${found.host}:${found.port}，正在重试上传…';
      return await ApiClient.instance.presence();
    }
  }

  Future<UploadItemResult> _uploadOne(Map<String, dynamic> row, RecordModel rec, Set<String> ownershipIds) async {
    try {
      // 服务端已停用/删除的问题归属：新建记录上传会被服务端拒绝（400），提前给出可操作的提示，避免误以为网络问题
      if (rec.serverVersion == 0 && rec.ownershipId.isNotEmpty && ownershipIds.isNotEmpty && !ownershipIds.contains(rec.ownershipId)) {
        const msg = '问题归属已被服务端停用或删除，请打开该记录重新选择问题归属后再上传。';
        await AppDb.instance.updateRecord(rec.id, {'sync_status': 'pending', 'last_error': msg, 'retry_count': rec.retryCount + 1});
        return UploadItemResult(rec.id, 'failed', msg);
      }
      await AppDb.instance.updateRecord(rec.id, {'sync_status': 'uploading', 'last_error': null});
      final photoRows = await AppDb.instance.listPhotos(rec.id);
      final photos = photoRows.map((p) => PhotoMeta.fromMap(p)).toList();
      // 2. 逐张上传照片（已上传的跳过）
      for (final ph in photos) {
        if (_cancelled) throw ApiException('CANCELLED', '已取消');
        if (ph.uploadedAt != null) continue;
        if (!await File(ph.filePath).exists()) {
          throw ApiException('PHOTO_MISSING', '本地照片文件缺失，无法上传该记录。');
        }
        await ApiClient.instance.uploadPhoto(ph.sha256, ph.filePath, cancelToken: _cancelToken);
        await AppDb.instance.db.then((d) => d.update('photos', {'uploaded_at': _now()}, where: 'id = ?', whereArgs: [ph.id]));
      }
      // 3. 提交记录
      final payload = RecordUploadPayload(
        id: rec.id,
        expectedVersion: rec.serverVersion,
        lineId: rec.lineId,
        stationId: rec.stationId,
        ownershipId: rec.ownershipId,
        problem: rec.problem,
        analysis: rec.analysis,
        resolution: rec.resolution,
        occurredStart: toIsoLocal(rec.occurredStart),
        occurredEnd: rec.occurredEnd == null ? null : toIsoLocal(rec.occurredEnd!),
        status: rec.status.code,
        operatorLabel: rec.operatorLabel,
        createdAtClient: rec.createdAtClient ?? toIsoLocal(rec.createdAt),
        photos: photos.where((p) => !p.deleted).map((p) => PhotoInput(photoId: p.id, sha256: p.sha256, capturedAt: p.capturedAt == null ? null : toIsoLocal(p.capturedAt!), source: p.source)).toList(),
        conflictResolved: rec.conflictResolvedPending,
      );
      final idemKey = 'record-${rec.id}-v${rec.serverVersion}-${rec.conflictResolvedPending ? 'resolved' : 'submit'}-${DateTime.now().millisecondsSinceEpoch}';
      final resp = await ApiClient.instance.submitRecord(payload, idempotencyKey: idemKey, cancelToken: _cancelToken);
      final version = resp['version'] as int? ?? rec.serverVersion + 1;
      final businessDate = resp['business_date'] as String?;
      final shiftMap = resp['shift'] is Map ? Map<String, dynamic>.from(resp['shift'] as Map) : null;
      await AppDb.instance.updateRecord(rec.id, {
        'sync_status': 'synced',
        'server_version': version,
        'business_date': businessDate,
        'shift_id': shiftMap?['id'],
        'shift_name': shiftMap?['name'],
        'server_updated_at': _now(),
        'last_error': null,
        'conflict_resolved_pending': 0,
        'server_summary_json': null,
        'retry_count': 0,
      });
      return UploadItemResult(rec.id, 'success', '已上传：${shiftMap?['name'] ?? ''} $businessDate');
    } on ApiException catch (e) {
      if (e.code == 'VERSION_CONFLICT') {
        String? summaryJson;
        try {
          final details = e.details;
          final serverRecord = details?['server_record'];
          if (serverRecord != null) summaryJson = jsonEncode(serverRecord);
          final server = await ApiClient.instance.getServerRecord(rec.id);
          summaryJson = jsonEncode(server);
        } catch (_) {
          // 保留 details 中的摘要
        }
        await AppDb.instance.updateRecord(rec.id, {
          'sync_status': 'conflict',
          'last_error': '服务端版本已变化（当前 v${e.details?['current_version'] ?? '?'}），请比较差异后选择处理方式。',
          'server_summary_json': summaryJson,
          'conflict_resolved_pending': 0,
        });
        return UploadItemResult(rec.id, 'conflict', '版本冲突：服务端已有更新版本，请比较后处理。');
      }
      final permanent = e.code == 'VALIDATION_ERROR' || e.code == 'PHOTO_MISSING' || e.code == 'PHOTO_HASH_MISMATCH' || e.code == 'PHOTO_TOO_LARGE' || e.code == 'UNAUTHORIZED' || e.code == 'PAIR_CODE_INVALID' || e.code == 'SHIFT_UNCLASSIFIED' || e.code == 'PHOTO_INVALID';
      final statusToSet = permanent ? 'pending' : 'failed';
      await AppDb.instance.updateRecord(rec.id, {
        'sync_status': statusToSet,
        'last_error': e.message,
        'retry_count': rec.retryCount + 1,
      });
      return UploadItemResult(rec.id, 'failed', e.message);
    } catch (e) {
      await AppDb.instance.updateRecord(rec.id, {
        'sync_status': _cancelled ? 'pending' : 'failed',
        'last_error': _cancelled ? '已取消' : '$e',
        'retry_count': rec.retryCount + 1,
      });
      return UploadItemResult(rec.id, 'failed', _cancelled ? '已取消' : '$e');
    }
  }

  /// 冲突处理：采用服务端版本（覆盖本地内容与版本，标记已同步）
  Future<void> acceptServerVersion(String recordId) async {
    final row = await AppDb.instance.getRecord(recordId);
    if (row == null) return;
    final rec = RecordModel.fromMap(row);
    final serverJson = rec.serverSummaryJson;
    if (serverJson == null) {
      await AppDb.instance.updateRecord(recordId, {'sync_status': 'pending'});
      return;
    }
    final s = Map<String, dynamic>.from(jsonDecode(serverJson) as Map);
    final serverPhotos = (s['photos'] as List? ?? const []).map((p) => Map<String, dynamic>.from(p as Map)).toList();
    await AppDb.instance.updateRecord(recordId, {
      'line_id': s['lineId'] ?? rec.lineId,
      'station_id': s['stationId'] ?? rec.stationId,
      'ownership_id': s['ownershipId'] ?? rec.ownershipId,
      'problem': s['problem'] ?? rec.problem,
      'analysis': s['analysis'] ?? rec.analysis,
      'resolution': s['resolution'] ?? rec.resolution,
      'occurred_start': parseIso(s['occurredStart'] as String?)?.toIso8601String() ?? row['occurred_start'],
      'occurred_end': s['occurredEnd'],
      'status': s['status'] ?? 'open',
      'operator_label': s['operatorLabel'] ?? rec.operatorLabel,
      'server_version': s['version'] ?? rec.serverVersion,
      'business_date': s['businessDate'],
      'shift_id': s['shiftId'],
      'shift_name': s['shiftName'],
      'sync_status': 'synced',
      'last_error': null,
      'server_summary_json': null,
      'conflict_resolved_pending': 0,
      'updated_at': _now(),
      'local_rev': rec.localRev + 1,
    });
    // 合并照片：保留本地已有 ID 的文件，服务端照片（按 SHA-256）追加本地记录
    final localPhotos = await AppDb.instance.listPhotos(recordId);
    final bySha = <String, Map<String, dynamic>>{};
    for (final p in localPhotos) {
      bySha[p['sha256'] as String] = p;
    }
    for (final sp in serverPhotos) {
      final sha = sp['sha256'] as String? ?? '';
      if (sha.isEmpty) continue;
      if (!bySha.containsKey(sha)) {
        bySha[sha] = {
          'id': sp['id'] ?? uuidV4(),
          'record_id': recordId,
          'file_path': '',
          'sha256': sha,
          'size_bytes': sp['sizeBytes'] ?? 0,
          'captured_at': sp['capturedAt'],
          'source': sp['source'] ?? 'camera',
          'sort_order': sp['sortOrder'] ?? 0,
          'uploaded_at': _now(),
          'deleted': 0,
        };
      }
    }
    await AppDb.instance.replacePhotos(recordId, bySha.values.toList());
  }

  /// 冲突处理：保留手机版本（下次上传时以服务端当前版本为基准覆盖，并写审计）
  Future<void> keepLocalVersion(String recordId) async {
    final row = await AppDb.instance.getRecord(recordId);
    if (row == null) return;
    final rec = RecordModel.fromMap(row);
    int serverVersion = rec.serverVersion;
    try {
      final s = await ApiClient.instance.getServerRecord(recordId);
      serverVersion = (s['version'] as int?) ?? serverVersion;
    } catch (_) {
      // 稍后重试时以服务端摘要版本为准
    }
    await AppDb.instance.updateRecord(recordId, {
      'server_version': serverVersion,
      'conflict_resolved_pending': 1,
      'sync_status': 'pending',
      'last_error': null,
      'retry_count': 0,
    });
  }

  /// 手机端软删除已同步记录（需要本机为已同步状态）
  Future<void> softDeleteSynced(RecordModel rec, String? reason) async {
    final resp = await ApiClient.instance.softDeleteRecord(rec.id, rec.serverVersion, reason);
    final version = resp['version'] as int? ?? rec.serverVersion + 1;
    await AppDb.instance.updateRecord(rec.id, {
      'deleted': 1,
      'deleted_at': _now(),
      'server_version': version,
      'sync_status': 'synced',
    });
  }
}

import 'dart:async';
import 'dart:convert';
import 'dart:io';

import 'package:camera/camera.dart';
import 'package:file_picker/file_picker.dart';
import 'package:flutter/services.dart';
import 'package:flutter/material.dart';

import '../data/db.dart';
import '../globals.dart';
import '../models/models.dart';
import '../models/util.dart';
import '../services/photo_service.dart';
import '../services/upload_service.dart';

/// 完整记录表单：新建/编辑/保存草稿/标记完成/提交上传；照片区在表单中部。
Future<void> openRecordForm(BuildContext context, {RecordModel? record}) async {
  await Navigator.of(context).push(MaterialPageRoute(
    builder: (_) => RecordFormPage(initial: record),
  ));
}

class RecordFormPage extends StatefulWidget {
  final RecordModel? initial;
  const RecordFormPage({super.key, this.initial});
  @override
  State<RecordFormPage> createState() => _RecordFormPageState();
}

class _RecordFormPageState extends State<RecordFormPage> {
  late String _id;
  late bool _isNew;
  String _lineId = '';
  String _ownershipId = '';
  final _stationCtrl = TextEditingController();
  final _problemCtrl = TextEditingController();
  final _analysisCtrl = TextEditingController();
  final _resolutionCtrl = TextEditingController();
  late DateTime _occurredStart;
  DateTime? _occurredEnd;
  RecordStatus _status = RecordStatus.draft;
  String _operatorLabel = '';
  final List<PhotoMeta> _photos = [];
  final List<PhotoMeta> _removedPhotos = []; // 编辑时标记删除
  bool _busy = false;
  bool _loading = true;
  String? _error;
  Map<String, String> _fieldErrors = {};
  List<Map<String, dynamic>> _lines = [];
  List<Map<String, dynamic>> _stations = [];
  List<Map<String, dynamic>> _shifts = [];
  List<Map<String, dynamic>> _ownershipOptions = [];
  List<Map<String, dynamic>> _ruleSets = [];
  Map<String, String> _shiftNames = {};
  String? _serverSummaryJson;

  @override
  void initState() {
    super.initState();
    final init = widget.initial;
    _isNew = init == null;
    _id = init?.id ?? uuidV4();
    _lineId = init?.lineId ?? '';
    _stationCtrl.text = init?.stationId ?? '';
    _ownershipId = init?.ownershipId ?? '';
    _problemCtrl.text = init?.problem ?? '';
    _analysisCtrl.text = init?.analysis ?? '';
    _resolutionCtrl.text = init?.resolution ?? '';
    _occurredStart = init?.occurredStart ?? DateTime.now();
    _occurredEnd = init?.occurredEnd;
    _status = init?.status ?? RecordStatus.draft;
    _operatorLabel = init?.operatorLabel ?? '';
    _serverSummaryJson = init?.serverSummaryJson;
    _load();
  }

  @override
  void dispose() {
    _stationCtrl.dispose();
    _problemCtrl.dispose();
    _analysisCtrl.dispose();
    _resolutionCtrl.dispose();
    super.dispose();
  }

  Future<void> _load() async {
    // 主数据：优先缓存；未来联网时由服务器页/上传时刷新
    final cache = await _loadCacheOnly();
    final rawLines = (cache['lines'] as List? ?? const []);
    _lines = rawLines.map((e) => Map<String, dynamic>.from(e as Map)).toList();
    final rawStations = (cache['stations'] as List? ?? const []);
    _stations = rawStations.map((e) => Map<String, dynamic>.from(e as Map)).toList();
    final rawShifts = (cache['shifts'] as List? ?? const []);
    _shifts = rawShifts.map((e) => Map<String, dynamic>.from(e as Map)).toList();
    final rawOwnership = (cache['ownership_options'] as List? ?? const []);
    _ownershipOptions = rawOwnership.map((e) => Map<String, dynamic>.from(e as Map)).toList();
    final rawRules = (cache['shift_rule_sets'] as List? ?? const []);
    _ruleSets = rawRules.map((e) => Map<String, dynamic>.from(e as Map)).toList();
    _shiftNames = {for (final s in _shifts) s['id'] as String: (s['name'] as String? ?? s['id'] as String)};
    if (_lineId.isEmpty && _lines.isNotEmpty) _lineId = _lines.first['id'] as String;
    // 兼容旧记录：历史记录里工位保存的是主数据 ID，显示时转换成工位名称
    final oldStationId = _stationCtrl.text.trim();
    if (oldStationId.isNotEmpty) {
      final matched = _stationName(oldStationId);
      if (matched != null) _stationCtrl.text = matched;
    }
    if (_operatorLabel.isEmpty) {
      _operatorLabel = await _deviceNickname();
    }
    final init = widget.initial;
    if (init != null) {
      final ph = await AppDb.instance.listPhotos(init.id);
      _photos.addAll(ph.map((p) => PhotoMeta.fromMap(p)));
    }
    if (mounted) setState(() => _loading = false);
  }

  Future<Map<String, dynamic>> _loadCacheOnly() async => await AppDb.instance.getMasterCache();

  Future<String> _deviceNickname() async {
    final n = await AppDb.instance.getSetting('device_nickname');
    if (n == null || n.isEmpty || n == legacyDefaultDeviceOperator) return defaultDeviceOperator;
    return n;
  }

  String? _lineName(String id) {
    for (final l in _lines) { if (l['id'] == id) return l['name'] as String?; }
    return null;
  }

  String? _stationName(String id) {
    for (final s in _stations) { if (s['id'] == id) return s['name'] as String?; }
    return null;
  }

  // ---------- 照片 ----------

  Future<void> _takePhoto() async {
    if (_photos.length >= 4) { _snack('每条记录最多 4 张照片'); return; }
    try {
      final hasPerm = await _requestCameraPermission();
      if (!hasPerm) {
        if (!mounted) return;
        final again = await showDialog<bool>(context: context, builder: (c) => AlertDialog(
          title: const Text('需要相机权限'),
          content: const Text('相机权限仅用于拍摄现场问题照片。已拒绝时不会反复弹系统权限框；请在系统设置中允许“相机”后重试。'),
          actions: [
            TextButton(onPressed: () => Navigator.of(c).pop(false), child: const Text('关闭')),
            FilledButton(onPressed: () => Navigator.of(c).pop(true), child: const Text('重试授权')),
          ],
        ));
        if (again == true && mounted) await _takePhoto();
        return;
      }
      final cameras = await availableCameras();
      if (cameras.isEmpty) { _snack('未检测到相机'); return; }
      // 优先后置相机
      final back = cameras.firstWhere((c) => c.lensDirection == CameraLensDirection.back, orElse: () => cameras.first);
      if (!mounted) return;
      final result = await Navigator.of(context).push<Uint8List>(MaterialPageRoute(
        builder: (_) => _CameraCapturePage(camera: back),
      ));
      if (result == null) return;
      setState(() => _busy = true);
      final meta = await PhotoService.instance.saveNewPhoto(result, source: 'camera');
      meta.sortOrder = _photos.length;
      setState(() { _photos.add(meta); _busy = false; });
    } catch (e) {
      setState(() => _busy = false);
      _snack('拍照失败：$e');
    }
  }

  /// 从系统相册选择照片（支持多选，最多补足到 4 张）；与拍照一样按“照片清晰度”设置压缩/原图保存。
  Future<void> _pickFromAlbum() async {
    final remaining = 4 - _photos.length;
    if (remaining <= 0) { _snack('每条记录最多 4 张照片'); return; }
    try {
      final picked = await FilePicker.platform.pickFiles(type: FileType.image, allowMultiple: true);
      if (picked == null || picked.files.isEmpty) return;
      final files = picked.files.where((f) => (f.path ?? '').isNotEmpty).toList();
      if (files.isEmpty) { _snack('未获取到所选图片文件'); return; }
      var take = files;
      if (files.length > remaining) {
        if (!mounted) return;
        final ok = await showDialog<bool>(context: context, builder: (c) => AlertDialog(
          title: const Text('照片数量超出上限'),
          content: Text('每条记录最多 4 张照片，当前还能添加 $remaining 张，本次选择了 ${files.length} 张。\n\n确定 = 只添加前 $remaining 张；取消 = 重新选择。'),
          actions: [
            TextButton(onPressed: () => Navigator.of(c).pop(false), child: const Text('重新选择')),
            FilledButton(onPressed: () => Navigator.of(c).pop(true), child: Text('只添加前 $remaining 张')),
          ],
        ));
        if (ok != true) return;
        take = files.take(remaining).toList();
      }
      setState(() => _busy = true);
      var added = 0;
      for (final f in take) {
        try {
          final bytes = await File(f.path!).readAsBytes();
          final meta = await PhotoService.instance.saveNewPhoto(bytes, source: 'album');
          meta.sortOrder = _photos.length;
          if (!mounted) break;
          setState(() => _photos.add(meta));
          added++;
        } catch (_) {
          _snack('读取图片失败，已跳过：${f.name}');
        }
      }
      if (mounted) setState(() => _busy = false);
      if (added > 0) _snack('已从相册添加 $added 张照片');
    } catch (e) {
      if (mounted) setState(() => _busy = false);
      _snack('从相册选择失败：$e');
    }
  }

  Future<bool> _requestCameraPermission() async {
    try {
      const ch = MethodChannel('com.weldledger/permissions');
      final granted = await ch.invokeMethod<bool>('ensureCamera');
      return granted == true;
    } catch (_) {
      return true;
    }
  }

  void _removePhoto(PhotoMeta ph) {
    setState(() {
      _photos.remove(ph);
      if (!_isNew && (!ph.id.startsWith('pending'))) _removedPhotos.add(ph);
    });
  }

  void _snack(String msg) {
    if (!mounted) return;
    ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(msg)));
  }

  // ---------- 校验与保存 ----------

  /// 必填：工位（自由填写）、问题描述、发生开始时间、问题归属（主数据已配置选项时）；其余字段选填。
  /// 开始/结束时间不校验当前时间，可任意修改；结束时间填写时不得早于开始时间。
  Map<String, String> _validate() {
    final errs = <String, String>{};
    if (_stationCtrl.text.trim().isEmpty) errs['station_id'] = '请填写工位';
    if (_problemCtrl.text.trim().isEmpty) errs['problem'] = '请填写问题描述';
    if (_ownershipOptions.isNotEmpty && _ownershipId.isEmpty) errs['ownership_id'] = '请选择问题归属';
    if (_occurredEnd != null && _occurredEnd!.isBefore(_occurredStart)) errs['occurred_end'] = '结束时间不得早于开始时间';
    return errs;
  }

  Future<void> _save({required bool submitUpload, required bool markClosed}) async {
    if (_busy) return;
    final errs = _validate();
    if (errs.isNotEmpty) {
      setState(() { _fieldErrors = errs; _error = '请修正标红的字段：${errs.values.first}'; });
      return;
    }
    setState(() { _busy = true; _error = null; _fieldErrors = {}; });
    try {
      final now = DateTime.now();
      final mode = await AppDb.instance.getSetting('photo_quality');
      if (mode == null) await AppDb.instance.setSetting('photo_quality', 'hd');
      final existing = await AppDb.instance.getRecord(_id);
      final createdAt = existing != null ? parseIso(existing['created_at'] as String?) ?? now : now;
      int serverVersion = (existing?['server_version'] as int?) ?? 0;
      String syncStatus;
      if (submitUpload) {
        syncStatus = 'pending'; // 提交上传：无论新建、已同步修改还是上传失败重试，都进入待上传队列
      } else {
        syncStatus = existing != null ? (existing['sync_status'] as String? ?? 'local') : 'local';
        if (syncStatus == 'synced') syncStatus = 'pending';
      }
      // 「标记完成」对进行中的记录也要生效（之前只在草稿上生效，导致进行中的记录点完成仍保持进行中）
      _status = statusAfterSave(_status, submitUpload: submitUpload, markClosed: markClosed);
      final record = RecordModel(
        id: _id,
        lineId: _lineId,
        stationId: _stationCtrl.text.trim(),
        ownershipId: _ownershipId,
        problem: _problemCtrl.text.trim(),
        analysis: _analysisCtrl.text.trim(),
        resolution: _resolutionCtrl.text.trim(),
        occurredStart: _occurredStart,
        occurredEnd: _occurredEnd,
        status: _status,
        operatorLabel: _operatorLabel,
        syncStatus: syncStatus,
        serverVersion: serverVersion,
        businessDate: existing?['business_date'] as String?,
        shiftId: existing?['shift_id'] as String?,
        shiftName: existing?['shift_name'] as String?,
        serverUpdatedAt: existing?['server_updated_at'] as String?,
        lastError: existing?['last_error'] as String?,
        conflictResolvedPending: (existing?['conflict_resolved_pending'] as int? ?? 0) == 1,
        serverSummaryJson: _serverSummaryJson,
        deleted: existing?['deleted'] == 1,
        deletedAt: parseIso(existing?['deleted_at'] as String?),
        source: 'mobile',
        createdAt: createdAt,
        updatedAt: now,
        createdAtClient: existing?['created_at_client'] as String? ?? toIsoLocal(createdAt),
        retryCount: (existing?['retry_count'] as int?) ?? 0,
        localRev: ((existing?['local_rev'] as int?) ?? 0) + 1,
      );
      // 照片元数据（保留已上传的照片记录）
      final photoMaps = <Map<String, dynamic>>[];
      for (var i = 0; i < _photos.length; i++) {
        final p = _photos[i];
        p.sortOrder = i;
        p.recordId = _id;
        photoMaps.add(p.toMap());
      }
      await AppDb.instance.saveRecordAndPhotos(record.toMap(), photoMaps);
      // 删除被移除的照片记录（如果用户删除本地照片，文件保留到确认？这里直接删除文件属于显式操作）
      for (final rm in _removedPhotos) {
        await AppDb.instance.replacePhotos(_id, photoMaps);
        await PhotoService.instance.deleteFile(rm.filePath);
      }
      if (!mounted) return;
      Navigator.of(context).pop();
      if (submitUpload) {
        _snackAsync('已加入待上传队列，请到“服务器”页点击“上传待传记录”');
      } else if (markClosed) {
        _snackAsync('已标记为已完成并保存');
      } else if (_status == RecordStatus.draft) {
        _snackAsync('已保存草稿');
      } else {
        _snackAsync('已保存');
      }
    } catch (e) {
      if (mounted) setState(() { _busy = false; _error = '保存失败：$e'; });
    }
  }

  void _snackAsync(String msg) {
    // 页面已关闭，使用根 ScaffoldMessenger
    Future<void>.delayed(Duration.zero, () {
      final m = rootScaffoldMessengerKey.currentState;
      m?.showSnackBar(SnackBar(content: Text(msg)));
    });
  }

  @override
  Widget build(BuildContext context) {
    if (_loading) {
      return Scaffold(appBar: AppBar(title: const Text('记录')), body: const Center(child: CircularProgressIndicator()));
    }
    final missingText = _missingText();
    return Scaffold(
      appBar: AppBar(
        title: Text(_isNew ? '新增记录' : '编辑记录'),
        actions: [
          if (!_isNew)
            PopupMenuButton<String>(
              onSelected: (v) async {
                if (v == 'delete') await _deleteLocal();
                if (v == 'conflict') await _showConflict();
              },
              itemBuilder: (_) => [
                if (_serverSummaryJson != null) const PopupMenuItem(value: 'conflict', child: Text('查看差异 / 处理冲突')),
                const PopupMenuItem(value: 'delete', child: Text('删除本地记录')),
              ],
            ),
        ],
      ),
      body: SingleChildScrollView(
        padding: const EdgeInsets.fromLTRB(14, 10, 14, 140),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            if (_error != null) Container(
              padding: const EdgeInsets.all(10),
              margin: const EdgeInsets.only(bottom: 10),
              decoration: BoxDecoration(color: const Color(0xFFFDE8E8), borderRadius: BorderRadius.circular(6)),
              child: Text(_error!, style: const TextStyle(color: Color(0xFF991B1B))),
            ),
            if (_lineId.isEmpty || _lines.isEmpty)
              Container(
                padding: const EdgeInsets.all(10),
                margin: const EdgeInsets.only(bottom: 10),
                decoration: BoxDecoration(color: const Color(0xFFFFF7E6), borderRadius: BorderRadius.circular(6)),
                child: const Text('尚未缓存线体主数据：请先在“服务器”页完成首次配对（需要服务端在线），之后即可完全离线记录。', style: TextStyle(fontSize: 12, color: Color(0xFF92400E))),
              ),
            const Text('线体', style: TextStyle(fontSize: 12, color: Colors.grey)),
            DropdownButtonFormField<String>(
              key: ValueKey('line-$_lineId-${_lines.length}'),
              initialValue: _lines.any((l) => l['id'] == _lineId) ? _lineId : null,
              isExpanded: true,
              decoration: const InputDecoration(hintText: '选择线体'),
              items: _lines.map((l) => DropdownMenuItem(value: l['id'] as String, child: Text((l['name'] as String?) ?? (l['id'] as String)))).toList(),
              onChanged: (v) => setState(() => _lineId = v ?? ''),
            ),
            if (_fieldErrors['line_id'] != null) Padding(padding: const EdgeInsets.only(top: 2), child: Text(_fieldErrors['line_id']!, style: const TextStyle(color: Colors.red, fontSize: 12))),
            const SizedBox(height: 10),
            const Text('工位 *（必填，直接填写）', style: TextStyle(fontSize: 12, color: Colors.grey)),
            TextField(
              controller: _stationCtrl,
              inputFormatters: [LengthLimitingTextInputFormatter(100)],
              decoration: const InputDecoration(hintText: '填写工位，如 机舱-01'),
              onChanged: (_) => setState(() {}),
            ),
            if (_fieldErrors['station_id'] != null) Padding(padding: const EdgeInsets.only(top: 2), child: Text(_fieldErrors['station_id']!, style: const TextStyle(color: Colors.red, fontSize: 12))),
            const SizedBox(height: 10),
            const Text('问题归属 *', style: TextStyle(fontSize: 12, color: Colors.grey)),
            DropdownButtonFormField<String>(
              key: ValueKey('ownership-$_ownershipId-${_ownershipOptions.length}'),
              initialValue: _ownershipOptions.any((o) => o['id'] == _ownershipId) ? _ownershipId : null,
              isExpanded: true,
              decoration: const InputDecoration(hintText: '选择问题归属'),
              items: _ownershipOptions.map((o) => DropdownMenuItem(value: o['id'] as String, child: Text((o['name'] as String?) ?? (o['id'] as String)))).toList(),
              onChanged: (v) => setState(() => _ownershipId = v ?? ''),
            ),
            if (_ownershipOptions.isEmpty) const Padding(padding: EdgeInsets.only(top: 2), child: Text('尚未缓存问题归属选项：请在“服务器”页联网同步主数据后再选择。', style: TextStyle(fontSize: 12, color: Color(0xFFB45309)))),
            if (_ownershipOptions.isNotEmpty && _ownershipId.isNotEmpty && !_ownershipOptions.any((o) => o['id'] == _ownershipId))
              const Padding(padding: EdgeInsets.only(top: 2), child: Text('原问题归属已被服务端停用或删除，请从下拉列表重新选择后再保存/上传。', style: TextStyle(fontSize: 12, color: Color(0xFFB45309)))),
            if (_fieldErrors['ownership_id'] != null) Padding(padding: const EdgeInsets.only(top: 2), child: Text(_fieldErrors['ownership_id']!, style: const TextStyle(color: Colors.red, fontSize: 12))),
            const SizedBox(height: 10),
            const Text('问题 *', style: TextStyle(fontSize: 12, color: Colors.grey)),
            TextField(
              controller: _problemCtrl,
              maxLines: 4,
              minLines: 2,
              textInputAction: TextInputAction.newline,
              decoration: const InputDecoration(hintText: '描述现场问题，保留换行'),
              onChanged: (_) => setState(() {}),
            ),
            if (_fieldErrors['problem'] != null) Padding(padding: const EdgeInsets.only(top: 2), child: Text(_fieldErrors['problem']!, style: const TextStyle(color: Colors.red, fontSize: 12))),
            const SizedBox(height: 10),
            const Text('简单分析', style: TextStyle(fontSize: 12, color: Colors.grey)),
            TextField(
              controller: _analysisCtrl,
              maxLines: 3,
              minLines: 2,
              decoration: const InputDecoration(hintText: '初步分析，可先留空'),
              onChanged: (_) => setState(() {}),
            ),
            if (_fieldErrors['analysis'] != null) Padding(padding: const EdgeInsets.only(top: 2), child: Text(_fieldErrors['analysis']!, style: const TextStyle(color: Colors.red, fontSize: 12))),
            const SizedBox(height: 10),
            const Text('发生开始时间 *（默认当前，可修改）', style: TextStyle(fontSize: 12, color: Colors.grey)),
            _dateTimeTile(_occurredStart, (dt) => setState(() => _occurredStart = dt)),
            const SizedBox(height: 6),
            Row(
              children: [
                const Text('发生结束时间（可留空，之后可补齐）', style: TextStyle(fontSize: 12, color: Colors.grey)),
                const Spacer(),
                if (_occurredEnd != null) TextButton(onPressed: () => setState(() => _occurredEnd = null), child: const Text('清空')),
              ],
            ),
            _dateTimeTile(_occurredEnd, (dt) => setState(() => _occurredEnd = dt), placeholder: '未结束（进行中）'),
            if (_fieldErrors['occurred_end'] != null) Padding(padding: const EdgeInsets.only(top: 2), child: Text(_fieldErrors['occurred_end']!, style: const TextStyle(color: Colors.red, fontSize: 12))),
            const SizedBox(height: 10),
            // 班次预览（缓存规则，以服务端为准）
            Container(
              width: double.infinity,
              padding: const EdgeInsets.all(10),
              decoration: BoxDecoration(color: const Color(0xFFEEF6FF), borderRadius: BorderRadius.circular(6)),
              child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                const Text('班次/业务日期预览（以服务端计算为准）', style: TextStyle(fontSize: 11, color: Color(0xFF1E40AF))),
                const SizedBox(height: 2),
                Text(previewShiftLabel(_occurredStart, _ruleSets, _shiftNames), style: const TextStyle(fontSize: 13, fontWeight: FontWeight.w600, color: Color(0xFF1E40AF))),
              ]),
            ),
            const SizedBox(height: 10),
            const Text('处理过程与解决方式', style: TextStyle(fontSize: 12, color: Colors.grey)),
            TextField(
              controller: _resolutionCtrl,
              maxLines: 3,
              minLines: 2,
              decoration: const InputDecoration(hintText: '处理过程与解决方式'),
              onChanged: (_) => setState(() {}),
            ),
            if (_fieldErrors['resolution'] != null) Padding(padding: const EdgeInsets.only(top: 2), child: Text(_fieldErrors['resolution']!, style: const TextStyle(color: Colors.red, fontSize: 12))),
            const SizedBox(height: 14),
            // 照片区（表单中部）
            Row(children: [
              Text('照片（${_photos.length}/4）', style: const TextStyle(fontSize: 13, fontWeight: FontWeight.w600)),
              const Spacer(),
              TextButton.icon(
                onPressed: _busy || _photos.length >= 4 ? null : _pickFromAlbum,
                icon: const Icon(Icons.photo_library_outlined),
                label: const Text('从相册'),
              ),
              TextButton.icon(
                onPressed: _busy || _photos.length >= 4 ? null : _takePhoto,
                icon: const Icon(Icons.camera_alt_outlined),
                label: const Text('拍照'),
              ),
            ]),
            if (_fieldErrors['photos'] != null) Padding(padding: const EdgeInsets.only(bottom: 4), child: Text(_fieldErrors['photos']!, style: const TextStyle(color: Colors.red, fontSize: 12))),
            if (_photos.isEmpty)
              const Padding(padding: EdgeInsets.symmetric(vertical: 8), child: Text('照片为选填项，可拍照或从相册选择（最多 4 张）', style: TextStyle(fontSize: 12, color: Colors.grey)))
            else
              Wrap(spacing: 8, runSpacing: 8, children: _photos.map((ph) => _PhotoThumb(photo: ph, onRemove: _photos.isNotEmpty ? () => _removePhoto(ph) : null, onTap: () => _previewPhoto(ph))).toList()),
            const SizedBox(height: 10),
            Text('同步状态：${widget.initial?.sync.label ?? '本地'}${widget.initial != null ? ' · 服务端版本 v${widget.initial!.serverVersion}' : ''}', style: const TextStyle(fontSize: 12, color: Colors.grey)),
            if (_isNew) const Padding(padding: EdgeInsets.only(top: 4), child: Text('仅上传到服务端后的数据可恢复；未上传数据会随卸载丢失。', style: TextStyle(fontSize: 11, color: Colors.grey))),
          ],
        ),
      ),
      bottomNavigationBar: SafeArea(
        child: Container(
          color: Colors.white,
          padding: const EdgeInsets.fromLTRB(12, 8, 12, 10),
          child: Column(
            mainAxisSize: MainAxisSize.min,
            children: [
              if (missingText.isNotEmpty)
                Padding(padding: const EdgeInsets.only(bottom: 6), child: Text(missingText, style: const TextStyle(fontSize: 12, color: Color(0xFFB45309)))),
              Row(
                children: [
                  Expanded(child: OutlinedButton(onPressed: _busy ? null : () => _save(submitUpload: false, markClosed: false), child: const Text('保存草稿'))),
                  const SizedBox(width: 8),
                  Expanded(child: OutlinedButton(onPressed: _busy ? null : () => _save(submitUpload: false, markClosed: true), child: const Text('标记完成'))),
                  const SizedBox(width: 8),
                  Expanded(child: FilledButton(onPressed: _busy ? null : () => _save(submitUpload: true, markClosed: false), child: const Text('提交上传'))),
                ],
              ),
              const SizedBox(height: 4),
              Text('提交上传 = 保存并进入待上传队列，之后到“服务器”页手动点击上传', style: TextStyle(fontSize: 11, color: Colors.grey[600])),
            ],
          ),
        ),
      ),
    );
  }

  String _missingText() {
    final missing = <String>[];
    if (_stationCtrl.text.trim().isEmpty) missing.add('工位');
    if (_problemCtrl.text.trim().isEmpty) missing.add('问题');
    if (_ownershipOptions.isNotEmpty && _ownershipId.isEmpty) missing.add('问题归属');
    if (missing.isEmpty) return '';
    return '还缺：${missing.join('、')}';
  }

  Widget _dateTimeTile(DateTime? value, void Function(DateTime) onChanged, {String? placeholder}) {
    return InkWell(
      onTap: () async {
        final base = value ?? DateTime.now();
        final d = await showDatePicker(
          context: context,
          initialDate: base,
          firstDate: DateTime(2000, 1, 1),
          lastDate: DateTime(2100, 12, 31),
          locale: const Locale('zh', 'CN'),
        );
        if (d == null || !mounted) return;
        final t = await showTimePicker(context: context, initialTime: TimeOfDay.fromDateTime(base));
        if (!mounted) return;
        final dt = DateTime(d.year, d.month, d.day, t?.hour ?? base.hour, t?.minute ?? base.minute);
        onChanged(dt);
      },
      child: Container(
        width: double.infinity,
        padding: const EdgeInsets.symmetric(horizontal: 10, vertical: 14),
        decoration: BoxDecoration(color: Colors.white, borderRadius: BorderRadius.circular(6), border: Border.all(color: Colors.grey.shade400)),
        child: Row(children: [
          const Icon(Icons.schedule, size: 18, color: Colors.grey),
          const SizedBox(width: 8),
          Text(value == null ? (placeholder ?? '请选择时间') : fmtDateTime(value), style: TextStyle(color: value == null ? Colors.grey : Colors.black)),
        ]),
      ),
    );
  }

  Future<void> _previewPhoto(PhotoMeta ph) async {
    final bytes = await PhotoService.instance.readBytes(ph);
    if (!mounted) return;
    if (bytes == null) { _snack('照片文件缺失'); return; }
    showDialog<void>(
      context: context,
      builder: (c) => Dialog(
        backgroundColor: Colors.black,
        child: Stack(children: [
          InteractiveViewer(child: Image.memory(bytes, fit: BoxFit.contain)),
          Positioned(top: 4, right: 4, child: IconButton(icon: const Icon(Icons.close, color: Colors.white), onPressed: () => Navigator.of(c).pop())),
        ]),
      ),
    );
  }

  Future<void> _deleteLocal() async {
    final rec = widget.initial;
    if (rec == null) return;
    if (rec.sync == SyncStatus.synced) {
      final ok = await showDialog<bool>(context: context, builder: (c) => AlertDialog(
        title: const Text('删除已同步记录'),
        content: const Text('该记录已同步到服务端。删除会向服务端发起软删除（保留审计，可在 PC 端恢复），并同时删除本机记录。'),
        actions: [
          TextButton(onPressed: () => Navigator.of(c).pop(false), child: const Text('取消')),
          FilledButton(onPressed: () => Navigator.of(c).pop(true), child: const Text('确认软删除')),
        ],
      ));
      if (ok != true) return;
      setState(() => _busy = true);
      try {
        await UploadService.instance.softDeleteSynced(rec, '手机端删除');
        if (mounted) Navigator.of(context).pop();
        _snackAsync('已软删除并同步到服务端');
      } catch (e) {
        if (mounted) { setState(() { _busy = false; _error = '软删除失败：$e'; }); }
      }
      return;
    }
    final ok = await showDialog<bool>(context: context, builder: (c) => AlertDialog(
      title: const Text('删除本机记录'),
      content: const Text('未上传的记录只存在于本机，删除后无法恢复。确定删除？'),
      actions: [
        TextButton(onPressed: () => Navigator.of(c).pop(false), child: const Text('取消')),
        FilledButton(style: FilledButton.styleFrom(backgroundColor: Colors.red), onPressed: () => Navigator.of(c).pop(true), child: const Text('删除')),
      ],
    ));
    if (ok != true) return;
    for (final ph in _photos) {
      await PhotoService.instance.deleteFile(ph.filePath);
    }
    await AppDb.instance.deleteRecordHard(rec.id);
    if (mounted) Navigator.of(context).pop();
    _snackAsync('已删除本地记录');
  }

  Future<void> _showConflict() async {
    final raw = _serverSummaryJson;
    if (raw == null || raw.isEmpty) { _snack('暂无服务端差异数据，请稍后重新上传获取'); return; }
    Map<String, dynamic> s = {};
    try { s = Map<String, dynamic>.from(jsonDecode(raw) as Map); } catch (_) {}
    final local = <String, String>{
      '问题': _problemCtrl.text.trim(),
      '简单分析': _analysisCtrl.text.trim(),
      '处理与解决': _resolutionCtrl.text.trim(),
      '开始时间': fmtDateTime(_occurredStart),
      '结束时间': _occurredEnd == null ? '（空）' : fmtDateTime(_occurredEnd),
      '状态': _status.label,
      '照片数': '${_photos.length}',
      '线体/工位': '${_lineName(_lineId) ?? _lineId} / ${_stationCtrl.text.trim()}',
    };
    final server = <String, String>{
      '问题': '${s['problem'] ?? ''}',
      '简单分析': '${s['analysis'] ?? ''}',
      '处理与解决': '${s['resolution'] ?? ''}',
      '开始时间': fmtDateTime(parseIso(s['occurredStart'] as String?)),
      '结束时间': s['occurredEnd'] == null ? '（空）' : fmtDateTime(parseIso(s['occurredEnd'] as String?)),
      '状态': (s['status'] == 'closed') ? '已完成' : '进行中',
      '照片数': '${(s['photos'] as List?)?.length ?? 0}',
      '线体/工位': '${s['lineId'] ?? ''} / ${s['stationId'] ?? ''}',
    };
    final action = await showDialog<String>(context: context, builder: (c) => AlertDialog(
      title: Text('版本冲突（服务端 v${s['version'] ?? '?'}）'),
      content: SizedBox(
        width: double.maxFinite,
        child: SingleChildScrollView(
          child: Table(
            border: TableBorder.all(color: Colors.grey.shade300),
            columnWidths: const {0: FlexColumnWidth(1.1), 1: FlexColumnWidth(2), 2: FlexColumnWidth(2)},
            children: [
              const TableRow(children: [Padding(padding: EdgeInsets.all(6), child: Text('字段', style: TextStyle(fontWeight: FontWeight.w600))), Padding(padding: EdgeInsets.all(6), child: Text('手机版本', style: TextStyle(fontWeight: FontWeight.w600))), Padding(padding: EdgeInsets.all(6), child: Text('服务器版本', style: TextStyle(fontWeight: FontWeight.w600)))]),
              for (final k in local.keys)
                TableRow(children: [
                  Padding(padding: const EdgeInsets.all(6), child: Text(k, style: const TextStyle(fontSize: 12))),
                  Padding(padding: const EdgeInsets.all(6), child: Text(local[k]!, style: TextStyle(fontSize: 12, color: local[k] == server[k] ? Colors.grey : Colors.black, fontWeight: local[k] == server[k] ? FontWeight.normal : FontWeight.w600))),
                  Padding(padding: const EdgeInsets.all(6), child: Text(server[k]!, style: TextStyle(fontSize: 12, color: local[k] == server[k] ? Colors.grey : Colors.black))),
                ]),
            ],
          ),
        ),
      ),
      actions: [
        TextButton(onPressed: () => Navigator.of(c).pop('later'), child: const Text('稍后处理')),
        OutlinedButton(onPressed: () => Navigator.of(c).pop('local'), child: const Text('保留手机版本')),
        FilledButton(onPressed: () => Navigator.of(c).pop('server'), child: const Text('采用服务端版本')),
      ],
    ));
    if (action == 'local') {
      await UploadService.instance.keepLocalVersion(_id);
      if (mounted) { Navigator.of(context).pop(); _snackAsync('已标记保留手机版本，下次上传时以服务端当前版本为基准覆盖并写审计'); }
    } else if (action == 'server') {
      await UploadService.instance.acceptServerVersion(_id);
      if (mounted) { Navigator.of(context).pop(); _snackAsync('已采用服务端版本'); }
    }
  }
}

class _CameraCapturePage extends StatefulWidget {
  final CameraDescription camera;
  const _CameraCapturePage({required this.camera});
  @override
  State<_CameraCapturePage> createState() => _CameraCapturePageState();
}

class _CameraCapturePageState extends State<_CameraCapturePage> {
  CameraController? _controller;
  bool _initializing = true;
  String? _error;
  bool _taking = false;

  @override
  void initState() {
    super.initState();
    _init();
  }

  Future<void> _init() async {
    try {
      final controller = CameraController(widget.camera, ResolutionPreset.high, enableAudio: false);
      await controller.initialize();
      if (!mounted) { await controller.dispose(); return; }
      setState(() { _controller = controller; _initializing = false; });
    } catch (e) {
      if (mounted) setState(() { _error = '相机初始化失败：$e'; _initializing = false; });
    }
  }

  @override
  void dispose() {
    _controller?.dispose();
    super.dispose();
  }

  Future<void> _capture() async {
    if (_controller == null || _taking) return;
    setState(() => _taking = true);
    try {
      final file = await _controller!.takePicture();
      final bytes = await File(file.path).readAsBytes();
      try { await File(file.path).delete(); } catch (_) {}
      if (mounted) Navigator.of(context).pop<Uint8List>(bytes);
    } catch (e) {
      setState(() => _taking = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    return Scaffold(
      backgroundColor: Colors.black,
      appBar: AppBar(title: const Text('拍摄现场照片'), backgroundColor: Colors.black),
      body: _error != null
          ? Center(child: Padding(padding: const EdgeInsets.all(24), child: Text(_error!, style: const TextStyle(color: Colors.white))))
          : _initializing || _controller == null
              ? const Center(child: CircularProgressIndicator())
              : Column(
                  children: [
                    Expanded(child: Center(child: CameraPreview(_controller!))),
                    Padding(
                      padding: const EdgeInsets.fromLTRB(0, 16, 0, 28),
                      child: FloatingActionButton.large(
                        onPressed: _taking ? null : _capture,
                        backgroundColor: Colors.white,
                        child: Icon(Icons.camera_alt, color: Colors.grey.shade800, size: 40),
                      ),
                    ),
                  ],
                ),
    );
  }
}

class _PhotoThumb extends StatelessWidget {
  final PhotoMeta photo;
  final VoidCallback? onRemove;
  final VoidCallback onTap;
  const _PhotoThumb({required this.photo, this.onRemove, required this.onTap});
  @override
  Widget build(BuildContext context) {
    return SizedBox(
      width: 104,
      height: 104,
      child: Stack(
        fit: StackFit.expand,
        children: [
          ClipRRect(
            borderRadius: BorderRadius.circular(6),
            child: FittedBox(
              fit: BoxFit.cover,
              child: Image.file(File(photo.filePath), width: 104, height: 104, errorBuilder: (_, _, _) => Container(color: Colors.grey.shade300, child: const Icon(Icons.broken_image, color: Colors.grey))),
            ),
          ),
          Positioned(
            left: 0, right: 0, bottom: 0,
            child: Container(
              color: Colors.black54,
              padding: const EdgeInsets.symmetric(horizontal: 4, vertical: 1),
              child: Text(photo.capturedAt == null ? '' : fmtTime(photo.capturedAt!), style: const TextStyle(color: Colors.white, fontSize: 10)),
            ),
          ),
          Positioned(
            right: 0, top: 0,
            child: GestureDetector(
              onTap: onRemove,
              child: Container(
                decoration: const BoxDecoration(color: Colors.black54, borderRadius: BorderRadius.only(bottomLeft: Radius.circular(6))),
                padding: const EdgeInsets.all(4),
                child: const Icon(Icons.close, size: 16, color: Colors.white),
              ),
            ),
          ),
          Positioned.fill(child: Material(color: Colors.transparent, child: InkWell(onTap: onTap, borderRadius: BorderRadius.circular(6)))),
        ],
      ),
    );
  }
}

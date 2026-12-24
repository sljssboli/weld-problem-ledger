import 'dart:io';

import 'package:file_picker/file_picker.dart';
import 'package:flutter/material.dart';

import '../data/db.dart';
import '../models/models.dart';
import '../models/util.dart';
import '../services/card_renderer.dart';
import '../services/local_export_service.dart';
import 'package:share_plus/share_plus.dart';
import 'package:path/path.dart' as p;
import 'package:path_provider/path_provider.dart';

/// “更多 → 导出本机台账”：筛选范围 → 预计条数/照片数 → 生成 zip → 保存到用户选择位置/分享。
Future<void> openLocalExport(BuildContext context, {required List<RecordModel> presetRecords, required String presetLabel}) async {
  await showDialog<void>(
    context: context,
    builder: (ctx) => _LocalExportDialog(initialFilterLabel: presetLabel),
  );
}

Future<Directory> getTempDir() async {
  final d = await getTemporaryDirectory();
  final sub = Directory(p.join(d.path, 'pl_export'));
  if (!await sub.exists()) await sub.create(recursive: true);
  return sub;
}

Future<Directory> getCardsDir() async {
  final d = await getTemporaryDirectory();
  final sub = Directory(p.join(d.path, 'pl_cards'));
  if (!await sub.exists()) await sub.create(recursive: true);
  return sub;
}

Future<String> _deviceNickname() async {
  final n = await AppDb.instance.getSetting('device_nickname');
  if (n == null || n.isEmpty || n == legacyDefaultDeviceOperator) return defaultDeviceOperator;
  return n;
}

Future<int> _freeBytes(Directory dir) async {
  try {
    // dart:io 无直接剩余空间 API；用 FileStat / 写入试探不可靠，此处返回 0 表示未知。
    return 0;
  } catch (_) {
    return 0;
  }
}

/// 分享卡片：选中记录（1–5 条）→ 确认 → 生成 1080×1920 卡片 → 系统分享面板 / 保存。
Future<void> openShareCardDialog(BuildContext context, List<RecordModel> selected) async {
  if (selected.isEmpty) return;
  if (selected.length > 5) {
    ScaffoldMessenger.of(context).showSnackBar(const SnackBar(content: Text('单次最多导出 5 张卡片，请缩小筛选或分批导出。')));
    return;
  }
  await showDialog<void>(
    context: context,
    builder: (ctx) => _ShareCardDialog(records: selected),
  );
}

class _LocalExportDialog extends StatefulWidget {
  final String initialFilterLabel;
  const _LocalExportDialog({required this.initialFilterLabel});
  @override
  State<_LocalExportDialog> createState() => _LocalExportDialogState();
}

class _LocalExportDialogState extends State<_LocalExportDialog> {
  int _days = 0;
  String _status = '';
  String _sync = '';
  bool _includeDraft = false;
  bool _includePhotos = true;
  bool _busy = false;
  bool _cancelRequested = false;
  double _progress = 0;
  String _progressText = '';
  bool _loaded = false;
  List<ExportEntry> _entries = [];
  int _photoCount = 0;
  int _photoBytes = 0;
  String? _error;

  @override
  void initState() {
    super.initState();
    _recompute();
  }

  Future<void> _recompute() async {
    setState(() { _loaded = false; _error = null; });
    try {
      final cache = await MasterCacheLite.load();
      final lines = (cache['lines'] as List? ?? const []);
      final stations = (cache['stations'] as List? ?? const []);
      final rows = await AppDb.instance.listRecords();
      final now = DateTime.now();
      final entries = <ExportEntry>[];
      var photoCount = 0;
      var photoBytes = 0;
      final now0 = DateTime(now.year, now.month, now.day);
      for (final row in rows) {
        final r = RecordModel.fromMap(row);
        if (r.deleted) continue;
        if (r.status == RecordStatus.draft && !_includeDraft) continue;
        if (_days > 0) {
          final cutoff = now0.subtract(Duration(days: _days - 1));
          if (r.occurredStart.toLocal().isBefore(cutoff)) continue;
        }
        if (_status == 'open' && r.status != RecordStatus.open) continue;
        if (_status == 'closed' && r.status != RecordStatus.closed) continue;
        if (_status == 'draft' && r.status != RecordStatus.draft) continue;
        if (_sync == 'unsynced' && (r.sync == SyncStatus.synced)) continue;
        if (_sync == 'synced' && r.sync != SyncStatus.synced) continue;
        if (_sync == 'conflict' && r.sync != SyncStatus.conflict) continue;
        final phRows = await AppDb.instance.listPhotos(r.id);
        final photos = _includePhotos ? phRows.map((p) => PhotoMeta.fromMap(p)).toList() : <PhotoMeta>[];
        for (final ph in photos) {
          photoCount++;
          photoBytes += ph.sizeBytes;
        }
        final lineName = r.lineId.isEmpty ? '未选线体' : _nameOf(lines, r.lineId);
        final stationName = r.stationId.isEmpty ? '未选工位' : _nameOf(stations, r.stationId);
        entries.add(ExportEntry(r, photos, lineName, stationName));
      }
      if (!mounted) return;
      setState(() {
        _entries = entries;
        _photoCount = photoCount;
        _photoBytes = photoBytes;
        _loaded = true;
      });
    } catch (e) {
      if (mounted) setState(() { _error = '$e'; _loaded = true; });
    }
  }

  String _nameOf(Object? list, String id) {
    if (list is List) {
      for (final item in list) {
        if (item is Map && item['id'] == id) return (item['name'] as String?) ?? id;
      }
    }
    return id;
  }

  String get _filterLabel {
    final parts = <String>[];
    if (_days == 1) parts.add('今天');
    if (_days == 3) parts.add('近3天');
    if (_days == 7) parts.add('近7天');
    if (_status.isNotEmpty) parts.add('状态：${_status == 'draft' ? '草稿' : _status == 'open' ? '进行中' : '已完成'}');
    if (_includeDraft) parts.add('包含草稿');
    if (!_includePhotos) parts.add('不含照片');
    return parts.isEmpty ? '全部记录' : parts.join('；');
  }

  Future<void> _export() async {
    if (_entries.isEmpty) { setState(() => _error = '当前筛选下没有可导出的记录'); return; }
    if (_entries.length > 500 || _photoCount > 2000) {
      setState(() => _error = '单次导出上限：500 条记录或 2,000 张照片（当前 ${_entries.length} 条 / $_photoCount 张），请缩小筛选范围。');
      return;
    }
    // 估算空间：照片总字节 + 10% + 1MB，检查剩余空间
    try {
      final dir = await getTempDir();
      final free = await _freeBytes(dir);
      final need = (_photoBytes * 1.1).ceil() + 1024 * 1024;
      if (free > 0 && free < need) {
        setState(() => _error = '存储空间不足：需要约 ${_mb(need)}，当前剩余 ${_mb(free)}');
        return;
      }
    } catch (_) {
      // 无法获取空间时不阻塞
    }
    setState(() { _busy = true; _progress = 0; _progressText = '正在生成…'; _error = null; });
    _cancelRequested = false;
    try {
      final deviceName = await _deviceNickname();
      final result = await LocalExportService.instance.buildZip(
        entries: _entries,
        deviceName: deviceName,
        filterDescriptions: [_filterLabel],
        onProgress: (done, total) {
          if (mounted) setState(() { _progress = total == 0 ? 0 : done / total; _progressText = '正在打包 $done / $total'; });
        },
        isCancelled: () => _cancelRequested,
      );
      if (result == null) {
        if (mounted) setState(() { _busy = false; _error = _cancelRequested ? '已取消导出' : '当前筛选下没有可导出的记录'; });
        return;
      }
      final safeName = deviceName.replaceAll(RegExp(r'[\\/:*?"<>|]'), '_');
      final zipName = '焊装问题台账_手机导出_${safeName}_${fmtDate(DateTime.now())}.zip';
      // 写入临时文件
      final tmpDir = await getTempDir();
      final tmpFile = File('${tmpDir.path}/$zipName');
      await tmpFile.writeAsBytes(result.bytes, flush: true);
      if (_cancelRequested) {
        await tmpFile.delete().catchError((_) => tmpFile);
        if (mounted) setState(() { _busy = false; _error = '已取消导出'; });
        return;
      }
      // 通过系统文件选择器（SAF）保存到用户选定位置
      try {
        final savedPath = await FilePicker.platform.saveFile(
          dialogTitle: '保存本机台账 zip',
          fileName: zipName,
          bytes: result.bytes,
          type: FileType.custom,
          allowedExtensions: const ['zip'],
        );
        if (mounted) setState(() => _busy = false);
        if (savedPath == null) {
          await tmpFile.delete().catchError((_) => tmpFile);
          if (mounted) setState(() => _error = '已取消保存位置');
          return;
        }
        if (mounted) {
          final missingNote = result.missingPhotos.isEmpty ? '' : '；${result.missingPhotos.length} 张照片缺失已标注';
          ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text('导出成功：${result.recordCount} 条记录，${result.photoCount} 张照片$missingNote'), duration: const Duration(seconds: 6), action: SnackBarAction(label: '分享', onPressed: () => _shareFile(XFile(tmpFile.path), zipName))));
        }
      } catch (e) {
        // 回退：分享临时文件
        if (mounted) {
          setState(() => _busy = false);
          await _shareFile(XFile(tmpFile.path), zipName);
        }
      }
    } catch (e) {
      if (mounted) setState(() { _busy = false; _error = '导出失败：$e'; });
    }
  }

  @override
  Widget build(BuildContext context) {
    return AlertDialog(
      title: const Text('导出本机台账（zip）'),
      content: SizedBox(
        width: double.maxFinite,
        child: SingleChildScrollView(
          child: Column(
            mainAxisSize: MainAxisSize.min,
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              const Text('只导出本机记录，不依赖服务器、不联网；包内包含 台账.xlsx（纯文字）+ 照片/记录ID/ + 导出说明.txt。未上传记录的班次/业务日期以服务器为准。', style: TextStyle(fontSize: 12, color: Colors.grey)),
              const SizedBox(height: 10),
              Wrap(spacing: 6, runSpacing: 4, children: [
                ChoiceChip(label: const Text('全部日期'), selected: _days == 0, onSelected: _busy ? null : (_) { setState(() => _days = 0); _recompute(); }),
                ChoiceChip(label: const Text('今天'), selected: _days == 1, onSelected: _busy ? null : (_) { setState(() => _days = 1); _recompute(); }),
                ChoiceChip(label: const Text('近3天'), selected: _days == 3, onSelected: _busy ? null : (_) { setState(() => _days = 3); _recompute(); }),
                ChoiceChip(label: const Text('近7天'), selected: _days == 7, onSelected: _busy ? null : (_) { setState(() => _days = 7); _recompute(); }),
              ]),
              const SizedBox(height: 6),
              Row(children: [
                const Text('状态：', style: TextStyle(fontSize: 13)),
                DropdownButton<String>(
                  value: _status,
                  onChanged: _busy ? null : (v) { setState(() => _status = v ?? ''); _recompute(); },
                  items: const [
                    DropdownMenuItem(value: '', child: Text('全部')),
                    DropdownMenuItem(value: 'open', child: Text('进行中')),
                    DropdownMenuItem(value: 'closed', child: Text('已完成')),
                  ],
                ),
                const SizedBox(width: 10),
                const Text('同步：', style: TextStyle(fontSize: 13)),
                DropdownButton<String>(
                  value: _sync,
                  onChanged: _busy ? null : (v) { setState(() => _sync = v ?? ''); _recompute(); },
                  items: const [
                    DropdownMenuItem(value: '', child: Text('全部')),
                    DropdownMenuItem(value: 'unsynced', child: Text('未上传')),
                    DropdownMenuItem(value: 'synced', child: Text('已同步')),
                    DropdownMenuItem(value: 'conflict', child: Text('冲突')),
                  ],
                ),
              ]),
              CheckboxListTile(dense: true, contentPadding: EdgeInsets.zero, title: const Text('包含草稿', style: TextStyle(fontSize: 13)), value: _includeDraft, onChanged: _busy ? null : (v) { setState(() => _includeDraft = v ?? false); _recompute(); }),
              CheckboxListTile(dense: true, contentPadding: EdgeInsets.zero, title: const Text('包含照片', style: TextStyle(fontSize: 13)), value: _includePhotos, onChanged: _busy ? null : (v) { setState(() => _includePhotos = v ?? true); _recompute(); }),
              const Divider(),
              if (!_loaded) const LinearProgressIndicator() else Text('预计导出：${_entries.length} 条记录，$_photoCount 张照片（约 ${_mb(_photoBytes)}）', style: const TextStyle(fontWeight: FontWeight.w600)),
              if (_error != null) Padding(padding: const EdgeInsets.only(top: 8), child: Text(_error!, style: const TextStyle(color: Colors.red, fontSize: 13))),
              if (_busy) Padding(
                padding: const EdgeInsets.only(top: 10),
                child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                  LinearProgressIndicator(value: _progress),
                  const SizedBox(height: 4),
                  Text(_progressText, style: const TextStyle(fontSize: 12, color: Colors.grey)),
                ]),
              ),
              const SizedBox(height: 8),
              const Text('本包含问题文本与现场照片，属于敏感数据，由你自行选择保存位置与传递对象。', style: TextStyle(fontSize: 11, color: Colors.grey)),
            ],
          ),
        ),
      ),
      actions: [
        if (_busy)
          TextButton(onPressed: () => setState(() => _cancelRequested = true), child: const Text('取消导出'))
        else ...[
          TextButton(onPressed: () => Navigator.of(context).pop(), child: const Text('关闭')),
          FilledButton(onPressed: _entries.isEmpty ? null : _export, child: const Text('导出')),
        ],
      ],
    );
  }

  Future<void> _shareFile(XFile file, String name) async {
    try {
      await SharePlus.instance.share(ShareParams(files: [file], text: name));
    } catch (e) {
      if (mounted) ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text('无法分享：$e')));
    }
  }
  String _mb(int bytes) {
    if (bytes >= 1024 * 1024 * 1024) return '${(bytes / 1024 / 1024 / 1024).toStringAsFixed(2)} GB';
    if (bytes >= 1024 * 1024) return '${(bytes / 1024 / 1024).toStringAsFixed(1)} MB';
    if (bytes >= 1024) return '${(bytes / 1024).toStringAsFixed(0)} KB';
    return '$bytes B';
  }
}

/// 轻量主数据访问（避免 dialog 直接依赖 sqflite 复杂封装）
class MasterCacheLite {
  static Future<Map<String, dynamic>> load() async {
    final raw = await AppDb.instance.getMasterCache();
    return raw;
  }
}

class _ShareCardDialog extends StatefulWidget {
  final List<RecordModel> records;
  const _ShareCardDialog({required this.records});
  @override
  State<_ShareCardDialog> createState() => _ShareCardDialogState();
}

class _ShareCardDialogState extends State<_ShareCardDialog> {
  bool _includePhotos = true;
  bool _showOperator = true;
  bool _busy = false;
  bool _cancel = false;
  double _progress = 0;
  String _progressText = '';
  List<String> _files = [];
  String? _error;

  Future<void> _generate() async {
    if (widget.records.isEmpty) return;
    if (widget.records.length > 5) { setState(() => _error = '单次最多 5 张'); return; }
    setState(() { _busy = true; _progress = 0; _progressText = '准备照片…'; _error = null; _files = []; });
    _cancel = false;
    try {
      final cache = await AppDb.instance.getMasterCache();
      final dir = await getCardsDir();
      final existing = await dir.list().where((e) => e is File && e.path.endsWith('.jpg')).toList();
      for (final e in existing) {
        try { await e.delete(); } catch (_) {}
      }
      final outFiles = <String>[];
      for (var i = 0; i < widget.records.length; i++) {
        if (_cancel) break;
        final r = widget.records[i];
        setState(() { _progressText = '正在生成第 ${i + 1} / ${widget.records.length} 张…'; _progress = i / widget.records.length; });
        final phRows = await AppDb.instance.listPhotos(r.id);
        final photos = _includePhotos ? phRows.map((p) => PhotoMeta.fromMap(p)).toList() : <PhotoMeta>[];
        final input = CardInput(
          record: r,
          photos: photos,
          lineName: _nameOf(cache['lines'], r.lineId, '未选线体'),
          stationName: _nameOf(cache['stations'], r.stationId, '未选工位'),
          showOperator: _showOperator,
        );
        final path = await CardRenderer.instance.renderToFile(input, dir, i);
        outFiles.add(path);
        setState(() { _files = List<String>.from(outFiles); _progress = (i + 1) / widget.records.length; });
      }
      if (_cancel) {
        for (final f in outFiles) { try { await File(f).delete(); } catch (_) {} }
        setState(() { _busy = false; _files = []; _error = '已取消'; });
        return;
      }
      setState(() { _busy = false; });
      // 打开系统分享面板
      await _shareFiles(outFiles);
    } catch (e) {
      if (mounted) setState(() { _busy = false; _error = '生成失败：$e'; });
    }
  }

  String _nameOf(Object? list, String id, String fallback) {
    if (list is List) {
      for (final item in list) {
        if (item is Map && item['id'] == id) return (item['name'] as String?) ?? id;
      }
    }
    return id.isEmpty ? fallback : id;
  }

  Future<void> _shareFiles(List<String> paths) async {
    try {
      final files = paths.map((pth) => XFile(pth)).toList();
      await SharePlus.instance.share(ShareParams(files: files, text: '焊装现场问题卡片（手机端导出）'));
    } catch (e) {
      if (mounted) setState(() => _error = '无法打开分享面板：$e；可点击“保存到文件”');
    }
  }

  Future<void> _saveToFile() async {
    for (var i = 0; i < _files.length; i++) {
      final bytes = await File(_files[i]).readAsBytes();
      final name = '焊装问题卡片_${i + 1}_${fmtDate(DateTime.now())}.jpg';
      final saved = await FilePicker.platform.saveFile(dialogTitle: '保存卡片图', fileName: name, bytes: bytes, type: FileType.image);
      if (saved == null) break;
    }
  }

  @override
  Widget build(BuildContext context) {
    return AlertDialog(
      title: Text('导出卡片（${widget.records.length} 张）'),
      content: SizedBox(
        width: double.maxFinite,
        child: SingleChildScrollView(
          child: Column(
            mainAxisSize: MainAxisSize.min,
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              const Text('每条记录生成一张 1080×1920 卡片图，可经系统分享面板发到群聊。卡片只使用本机数据，不依赖服务器、不联网。', style: TextStyle(fontSize: 12, color: Colors.grey)),
              const SizedBox(height: 8),
              CheckboxListTile(dense: true, contentPadding: EdgeInsets.zero, title: const Text('包含照片', style: TextStyle(fontSize: 13)), value: _includePhotos, onChanged: _busy ? null : (v) => setState(() => _includePhotos = v ?? true)),
              CheckboxListTile(dense: true, contentPadding: EdgeInsets.zero, title: const Text('显示记录人标签', style: TextStyle(fontSize: 13)), value: _showOperator, onChanged: _busy ? null : (v) => setState(() => _showOperator = v ?? true)),
              if (_error != null) Padding(padding: const EdgeInsets.only(top: 8), child: Text(_error!, style: const TextStyle(color: Colors.red, fontSize: 13))),
              if (_busy) Padding(
                padding: const EdgeInsets.only(top: 10),
                child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                  LinearProgressIndicator(value: _progress),
                  const SizedBox(height: 4),
                  Text(_progressText, style: const TextStyle(fontSize: 12, color: Colors.grey)),
                ]),
              ),
              const SizedBox(height: 8),
              const Text('卡片包含问题文本与现场照片，属于敏感数据；应用不会自动发送、也不记录分享目标。', style: TextStyle(fontSize: 11, color: Colors.grey)),
            ],
          ),
        ),
      ),
      actions: [
        if (_busy)
          TextButton(onPressed: () => setState(() => _cancel = true), child: const Text('取消生成'))
        else ...[
          TextButton(onPressed: () => Navigator.of(context).pop(), child: const Text('关闭')),
          if (_files.isNotEmpty)
            OutlinedButton(onPressed: _saveToFile, child: const Text('保存到文件')),
          FilledButton(onPressed: _generate, child: Text(_files.isEmpty ? '生成并分享' : '重新生成')),
        ],
      ],
    );
  }
}

import 'dart:io';

import 'package:flutter/material.dart';

import '../data/db.dart';
import '../data/preview_bus.dart';
import '../data/master_cache.dart';
import '../models/models.dart';
import '../models/util.dart';
import '../widgets/more_actions.dart';
import 'record_form_modal.dart';

export 'record_form_modal.dart' show openRecordForm;

class RecordsScreen extends StatefulWidget {
  const RecordsScreen({super.key});
  @override
  State<RecordsScreen> createState() => _RecordsScreenState();
}

class _RecordsScreenState extends State<RecordsScreen> {
  List<RecordModel> _records = [];
  Map<String, List<PhotoMeta>> _photos = {};
  int _filterDays = 0; // 0 = 全部
  String _filterStatus = '';
  Set<String> _selected = {};
  bool _selecting = false;
  bool _loading = true;

  @override
  void initState() {
    super.initState();
    AppDb.instance.changes.addListener(_reload);
    _reload();
  }

  @override
  void dispose() {
    AppDb.instance.changes.removeListener(_reload);
    super.dispose();
  }

  Future<void> _reload() async {
    final rows = await AppDb.instance.listRecords();
    final map = <String, List<PhotoMeta>>{};
    for (final r in rows) {
      final ph = await AppDb.instance.listPhotos(r['id'] as String);
      map[r['id'] as String] = ph.map((p) => PhotoMeta.fromMap(p)).toList();
    }
    if (!mounted) return;
    setState(() {
      _records = rows.map(RecordModel.fromMap).toList();
      _photos = map;
      _loading = false;
      // 清理不再存在的选中项
      _selected = _selected.where((id) => _records.any((r) => r.id == id)).toSet();
    });
  }

  List<RecordModel> get _filtered {
    final now = DateTime.now();
    return _records.where((r) {
      if (r.deleted) return false;
      if (_filterDays > 0) {
        final cutoff = DateTime(now.year, now.month, now.day).subtract(Duration(days: _filterDays - 1));
        if (r.occurredStart.toLocal().isBefore(cutoff)) return false;
      }
      if (_filterStatus == 'open' && r.status != RecordStatus.open) return false;
      if (_filterStatus == 'closed' && r.status != RecordStatus.closed) return false;
      if (_filterStatus == 'draft' && r.status != RecordStatus.draft) return false;
      return true;
    }).toList();
  }

  int get _pendingCount => _records.where((r) => !r.deleted && (r.sync == SyncStatus.local || r.sync == SyncStatus.pending || r.sync == SyncStatus.failed) && r.status != RecordStatus.draft).length;
  int get _conflictCount => _records.where((r) => !r.deleted && r.sync == SyncStatus.conflict).length;

  void _toggleSelect(RecordModel r) {
    if (r.status == RecordStatus.draft) {
      _snack('草稿不能导出卡片，请先标记完成或提交上传。');
      return;
    }
    setState(() {
      if (_selected.contains(r.id)) {
        _selected.remove(r.id);
      } else {
        _selected.add(r.id);
      }
    });
  }

  void _snack(String msg) {
    if (!mounted) return;
    ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(msg)));
  }

  @override
  Widget build(BuildContext context) {
    final filtered = _filtered;
    return Scaffold(
      appBar: AppBar(
        title: Text(_selecting ? '已选 ${_selected.length} 条' : '现场问题记录'),
        leading: _selecting
            ? IconButton(icon: const Icon(Icons.close), onPressed: () => setState(() { _selecting = false; _selected.clear(); }))
            : null,
        actions: [
          if (!_selecting)
            IconButton(
              tooltip: '选择',
              icon: const Icon(Icons.checklist),
              onPressed: () => setState(() { _selecting = true; _selected.clear(); }),
            ),
          if (!_selecting)
            PopupMenuButton<String>(
              onSelected: (v) async {
                if (v == 'export') await openLocalExport(context, presetRecords: _records.where((r) => !r.deleted).toList(), presetLabel: _filterLabel());
                if (v == 'about') { _snack('仅上传到服务端后的数据可恢复；未上传数据会随卸载丢失。'); }
              },
              itemBuilder: (_) => const [
                PopupMenuItem(value: 'export', child: Text('导出本机台账（zip）')),
                PopupMenuItem(value: 'about', child: Text('关于本机数据')),
              ],
            ),
        ],
      ),
      body: Column(
        children: [
          Padding(
            padding: const EdgeInsets.fromLTRB(12, 10, 12, 4),
            child: Wrap(
              spacing: 8,
              runSpacing: 6,
              crossAxisAlignment: WrapCrossAlignment.center,
              children: [
                if (_pendingCount > 0) _pill('待上传 $_pendingCount 条', const Color(0xFFE0EDFF), const Color(0xFF1E40AF)),
                if (_conflictCount > 0) _pill('有冲突 $_conflictCount 条', const Color(0xFFFDE8E8), const Color(0xFF991B1B)),
                ChoiceChip(label: const Text('全部日期'), selected: _filterDays == 0, onSelected: (_) => setState(() => _filterDays = 0)),
                ChoiceChip(label: const Text('今天'), selected: _filterDays == 1, onSelected: (_) => setState(() => _filterDays = 1)),
                ChoiceChip(label: const Text('近3天'), selected: _filterDays == 3, onSelected: (_) => setState(() => _filterDays = 3)),
                ChoiceChip(label: const Text('近7天'), selected: _filterDays == 7, onSelected: (_) => setState(() => _filterDays = 7)),
                DropdownButton<String>(
                  value: _filterStatus,
                  underline: const SizedBox.shrink(),
                  items: const [
                    DropdownMenuItem(value: '', child: Text('全部状态')),
                    DropdownMenuItem(value: 'draft', child: Text('草稿')),
                    DropdownMenuItem(value: 'open', child: Text('进行中')),
                    DropdownMenuItem(value: 'closed', child: Text('已完成')),
                  ],
                  onChanged: (v) => setState(() => _filterStatus = v ?? ''),
                ),
              ],
            ),
          ),
          if (_selecting)
            Padding(
              padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 4),
              child: Row(
                children: [
                  TextButton(
                    onPressed: () {
                      final selectable = _filtered.where((r) => r.status != RecordStatus.draft).toList();
                      setState(() {
                        if (_selected.length == selectable.length) {
                          _selected.clear();
                        } else {
                          _selected = selectable.map((r) => r.id).toSet();
                        }
                      });
                    },
                    child: Text(_selected.length == _filtered.where((r) => r.status != RecordStatus.draft).length ? '取消全选' : '全选（当前筛选 ${_filtered.where((r) => r.status != RecordStatus.draft).length} 条）'),
                  ),
                  const Spacer(),
                  const Text('草稿不可选', style: TextStyle(fontSize: 12, color: Colors.grey)),
                ],
              ),
            ),
          Expanded(
            child: _loading
                ? const Center(child: CircularProgressIndicator())
                : filtered.isEmpty
                    ? const Center(child: Text('当前筛选下没有记录\n点击右下角“新增”开始记录', textAlign: TextAlign.center, style: TextStyle(color: Colors.grey)))
                    : RefreshIndicator(
                        onRefresh: () async {
                          await PreviewBus.refreshIfChanged(forceRelocate: true);
                          await _reload();
                        },
                        child: ListView.builder(
                          padding: const EdgeInsets.fromLTRB(12, 4, 12, 96),
                          itemCount: filtered.length,
                          itemBuilder: (context, i) => _RecordCard(
                            record: filtered[i],
                            photos: _photos[filtered[i].id] ?? const [],
                            selecting: _selecting,
                            selected: _selected.contains(filtered[i].id),
                            onTap: () {
                              if (_selecting) {
                                _toggleSelect(filtered[i]);
                              } else {
                                openRecordForm(context, record: filtered[i]);
                              }
                            },
                            onLongPress: () {
                              setState(() {
                                _selecting = true;
                                if (!_selected.contains(filtered[i].id)) _selected.add(filtered[i].id);
                              });
                            },
                            onChanged: _reload,
                          ),
                        ),
                      ),
          ),
        ],
      ),
      floatingActionButton: _selecting
          ? FloatingActionButton.extended(
              onPressed: _selected.isEmpty ? null : () => openShareCardDialog(context, _selectedRecords()),
              backgroundColor: _selected.isEmpty ? Colors.grey : const Color(0xFF217346),
              icon: const Icon(Icons.image_outlined),
              label: const Text('导出卡片'),
            )
          : FloatingActionButton.extended(
              onPressed: () => openRecordForm(context, record: null),
              backgroundColor: const Color(0xFF217346),
              icon: const Icon(Icons.add),
              label: const Text('新增'),
            ),
    );
  }

  List<RecordModel> _selectedRecords() => _records.where((r) => _selected.contains(r.id)).toList();

  String _filterLabel() {
    final parts = <String>[];
    if (_filterDays == 1) parts.add('今天');
    if (_filterDays == 3) parts.add('近3天');
    if (_filterDays == 7) parts.add('近7天');
    if (_filterStatus.isNotEmpty) parts.add('状态：${_filterStatus == 'draft' ? '草稿' : _filterStatus == 'open' ? '进行中' : '已完成'}');
    return parts.isEmpty ? '全部记录' : parts.join('；');
  }

  Widget _pill(String text, Color bg, Color fg) => Container(
        padding: const EdgeInsets.symmetric(horizontal: 10, vertical: 5),
        decoration: BoxDecoration(color: bg, borderRadius: BorderRadius.circular(16)),
        child: Text(text, style: TextStyle(color: fg, fontSize: 12, fontWeight: FontWeight.w600)),
      );
}

class _RecordCard extends StatelessWidget {
  final RecordModel record;
  final List<PhotoMeta> photos;
  final bool selecting;
  final bool selected;
  final VoidCallback onTap;
  final VoidCallback onLongPress;
  final Future<void> Function() onChanged;

  const _RecordCard({
    required this.record,
    required this.photos,
    required this.selecting,
    required this.selected,
    required this.onTap,
    required this.onLongPress,
    required this.onChanged,
  });

  Color _syncColor() => switch (record.sync) {
        SyncStatus.synced => const Color(0xFF14532D),
        SyncStatus.pending => const Color(0xFF1E40AF),
        SyncStatus.uploading => const Color(0xFF1E40AF),
        SyncStatus.conflict => const Color(0xFF991B1B),
        SyncStatus.failed => const Color(0xFF991B1B),
        SyncStatus.local => const Color(0xFF475569),
      };
  Color _syncBg() => switch (record.sync) {
        SyncStatus.synced => const Color(0xFFDFF5E4),
        SyncStatus.pending => const Color(0xFFE0EDFF),
        SyncStatus.uploading => const Color(0xFFE0EDFF),
        SyncStatus.conflict => const Color(0xFFFDE8E8),
        SyncStatus.failed => const Color(0xFFFDE8E8),
        SyncStatus.local => const Color(0xFFECEFF1),
      };

  @override
  Widget build(BuildContext context) {
    final statusColor = record.status == RecordStatus.closed ? const Color(0xFF14532D) : (record.status == RecordStatus.open ? const Color(0xFF92400E) : const Color(0xFF475569));
    final statusBg = record.status == RecordStatus.closed ? const Color(0xFFDFF5E4) : (record.status == RecordStatus.open ? const Color(0xFFFFF1D6) : const Color(0xFFECEFF1));
    final preview = _latestShiftText(record);
    return Card(
      child: InkWell(
        onTap: onTap,
        onLongPress: onLongPress,
        borderRadius: BorderRadius.circular(8),
        child: Padding(
          padding: const EdgeInsets.all(12),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Row(
                children: [
                  if (selecting)
                    Padding(
                      padding: const EdgeInsets.only(right: 6),
                      child: Icon(selected ? Icons.check_circle : Icons.radio_button_unchecked, color: selected ? const Color(0xFF217346) : Colors.grey),
                    ),
                  Expanded(
                    child: Text(
                      _lineStationLabel(record),
                      style: const TextStyle(fontWeight: FontWeight.w600, fontSize: 15),
                      overflow: TextOverflow.ellipsis,
                    ),
                  ),
                  _tag(record.status.label, statusBg, statusColor),
                  const SizedBox(width: 6),
                  _tag(record.sync.label, _syncBg(), _syncColor()),
                ],
              ),
              const SizedBox(height: 6),
              Row(
                crossAxisAlignment: CrossAxisAlignment.center,
                children: [
                  Expanded(child: Text(record.problem.isEmpty ? '（问题未填写）' : record.problem, maxLines: 3, overflow: TextOverflow.ellipsis, style: const TextStyle(fontSize: 14))),
                  if (photos.isNotEmpty) ...[
                    const SizedBox(width: 10),
                    _photoThumb(photos.first, photos.length),
                  ],
                ],
              ),
              const SizedBox(height: 6),
              if (record.ownershipId.isNotEmpty)
                Padding(
                  padding: const EdgeInsets.only(bottom: 6),
                  child: Text(
                    '问题归属：${PreviewBus.cache?.ownershipName(record.ownershipId) ?? record.ownershipId}',
                    style: const TextStyle(fontSize: 12, color: Color(0xFF475569)),
                  ),
                ),
              Row(
                children: [
                  const Icon(Icons.schedule, size: 14, color: Colors.grey),
                  const SizedBox(width: 4),
                  Expanded(child: Text(fmtDateTime(record.occurredStart), style: const TextStyle(fontSize: 12, color: Colors.grey))),
                ],
              ),
              if (record.sync == SyncStatus.conflict || (record.lastError != null && record.lastError!.isNotEmpty && record.sync != SyncStatus.synced))
                Padding(
                  padding: const EdgeInsets.only(top: 6),
                  child: Text(
                    record.sync == SyncStatus.conflict ? '版本冲突：点击查看两边差异并选择处理方式' : '上次上传失败：${record.lastError}',
                    style: TextStyle(fontSize: 12, color: record.sync == SyncStatus.conflict ? const Color(0xFF991B1B) : const Color(0xFFB45309)),
                  ),
                ),
              if (preview != null)
                Padding(
                  padding: const EdgeInsets.only(top: 4),
                  child: Text(preview, style: const TextStyle(fontSize: 11, color: Colors.grey)),
                ),
            ],
          ),
        ),
      ),
    );
  }

  String _lineStationLabel(RecordModel r) {
    final cache = PreviewBus.cache;
    final line = r.lineId.isEmpty ? '未选线体' : (cache?.lineName(r.lineId) ?? r.lineId);
    final station = r.stationId.isEmpty ? '未选工位' : (cache?.stationName(r.stationId) ?? r.stationId);
    return '$line · $station';
  }

  String? _latestShiftText(RecordModel r) {
    if (r.businessDate != null && r.shiftName != null) return '业务日期/班次：${r.businessDate} ${r.shiftName}（服务端）';
    if (r.sync == SyncStatus.conflict) return null;
    final c = PreviewBus.cache;
    if (c == null) return null;
    return '预览：${shiftPreviewLabel(c, r.occurredStart)}';
  }

  Widget _photoThumb(PhotoMeta ph, int count) {
    Widget fallback() => Container(
          width: 64,
          height: 64,
          color: const Color(0xFFECEFF1),
          alignment: Alignment.center,
          child: const Icon(Icons.photo_outlined, color: Colors.grey),
        );
    return ClipRRect(
      borderRadius: BorderRadius.circular(6),
      child: Stack(
        children: [
          if (ph.filePath.isEmpty)
            fallback()
          else
            Image.file(
              File(ph.filePath),
              width: 64,
              height: 64,
              fit: BoxFit.cover,
              errorBuilder: (_, _, _) => fallback(),
            ),
          if (count > 1)
            Positioned(
              right: 0,
              bottom: 0,
              child: Container(
                padding: const EdgeInsets.symmetric(horizontal: 4, vertical: 1),
                decoration: const BoxDecoration(
                  color: Color(0xB3000000),
                  borderRadius: BorderRadius.only(topLeft: Radius.circular(4)),
                ),
                child: Text('$count', style: const TextStyle(color: Colors.white, fontSize: 10, fontWeight: FontWeight.w600)),
              ),
            ),
        ],
      ),
    );
  }

  Widget _tag(String text, Color bg, Color fg) => Container(
        padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 3),
        decoration: BoxDecoration(color: bg, borderRadius: BorderRadius.circular(10)),
        child: Text(text, style: TextStyle(fontSize: 11, fontWeight: FontWeight.w600, color: fg)),
      );
}

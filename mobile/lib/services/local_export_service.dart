import 'dart:convert';
import 'dart:io';

import 'package:archive/archive_io.dart';
import 'package:excel/excel.dart';
import 'package:flutter/foundation.dart';

import '../models/models.dart';
import '../models/util.dart';

class ExportResult {
  final Uint8List bytes;
  final int recordCount;
  final int photoCount;
  final List<String> missingPhotos;
  ExportResult(this.bytes, this.recordCount, this.photoCount, this.missingPhotos);
}

class ExportEntry {
  final RecordModel record;
  final List<PhotoMeta> photos;
  final String lineName;
  final String stationName;
  ExportEntry(this.record, this.photos, this.lineName, this.stationName);
}

/// 手机本地导出：不依赖服务器、不联网，把本机记录导出为 zip：
/// 台账.xlsx（纯文字）+ 照片/{记录ID}/01.jpg + 导出说明.txt
class LocalExportService {
  LocalExportService._();
  static final LocalExportService _instance = LocalExportService._();
  static LocalExportService get instance => _instance;

  String _syncStatusLabel(String sync) => switch (sync) {
        'synced' => '已同步',
        'conflict' => '冲突',
        'failed' => '上传失败',
        _ => '未上传',
      };

  String _statusName(RecordStatus s) => s == RecordStatus.closed ? '已完成' : (s == RecordStatus.open ? '进行中' : '草稿');

  /// 生成 zip 字节流。entries 为空时返回 null。
  Future<ExportResult?> buildZip({
    required List<ExportEntry> entries,
    required String deviceName,
    required List<String> filterDescriptions,
    void Function(int done, int total)? onProgress,
    bool Function()? isCancelled,
  }) async {
    if (entries.isEmpty) return null;

    final exporter = Excel.createExcel();
    final overview = exporter['概览'];
    final detail = exporter['问题明细'];
    final photoIndex = exporter['照片索引'];
    if (exporter.sheets.containsKey('Sheet1')) {
      exporter.delete('Sheet1');
    }

    var totalPhotos = 0;
    for (final e in entries) {
      totalPhotos += e.photos.length;
    }

    overview.appendRow([TextCellValue('焊装问题台账（手机本地导出）')]);
    overview.appendRow([TextCellValue('导出设备'), TextCellValue(deviceName)]);
    overview.appendRow([TextCellValue('导出时间'), TextCellValue(fmtDateTime(DateTime.now()))]);
    overview.appendRow([TextCellValue('筛选条件'), TextCellValue( filterDescriptions.isEmpty ? '无' : filterDescriptions.join('；'))]);
    overview.appendRow([TextCellValue('记录数'), IntCellValue(entries.length)]);
    overview.appendRow([TextCellValue('照片数'), IntCellValue(totalPhotos)]);
    overview.appendRow([TextCellValue('说明'), TextCellValue('导出的是本机快照，只包含本机记录，不代表服务器上的最终台账；未上传记录的班次/业务日期为手机预览值，以服务器为准。')]);

    detail.appendRow([
      TextCellValue('业务日期'), TextCellValue('班次'), TextCellValue('线体'), TextCellValue('工位'),
      TextCellValue('发生开始'), TextCellValue('发生结束'), TextCellValue('状态'), TextCellValue('问题'),
      TextCellValue('简单分析'), TextCellValue('处理与解决'), TextCellValue('照片数'), TextCellValue('照片路径'),
      TextCellValue('记录人'), TextCellValue('上传状态'), TextCellValue('记录来源设备'), TextCellValue('记录ID'),
      TextCellValue('线体ID'), TextCellValue('问题归属ID'),
    ]);

    photoIndex.appendRow([
      TextCellValue('记录ID'), TextCellValue('线体'), TextCellValue('工位'), TextCellValue('照片ID'),
      TextCellValue('拍摄时间'), TextCellValue('来源'), TextCellValue('照片路径'),
    ]);

    final missing = <String>[];
    final archive = Archive();
    var done = 0;
    final total = entries.length;

    for (final entry in entries) {
      if (isCancelled?.call() ?? false) return null;
      done++;
      onProgress?.call(done, total);
      final r = entry.record;
      final paths = <String>[];
      var idx = 0;
      for (final ph in entry.photos) {
        idx++;
        final rel = '照片/${r.id}/${idx.toString().padLeft(2, '0')}.jpg';
        final f = File(ph.filePath);
        if (await f.exists()) {
          paths.add(rel);
          final bytes = await f.readAsBytes();
          archive.addFile(ArchiveFile(rel, bytes.length, bytes));
        } else {
          paths.add('照片缺失');
          missing.add('${r.id} #$idx');
        }
        photoIndex.appendRow([
          TextCellValue(r.id), TextCellValue(entry.lineName), TextCellValue(entry.stationName), TextCellValue(ph.id),
          TextCellValue(fmtDateTime(ph.capturedAt)), TextCellValue(ph.source == 'camera' ? '相机' : '相册'),
          TextCellValue(rel),
        ]);
      }
      final pending = r.syncStatus != 'synced' && r.syncStatus != 'conflict';
      final businessDate = r.businessDate ?? fmtDate(r.occurredStart.toLocal());
      final shiftName = r.shiftName ?? '未确认';
      detail.appendRow([
        TextCellValue(pending ? '$businessDate（待服务器确认）' : businessDate),
        TextCellValue(pending ? '$shiftName（待服务器确认）' : shiftName),
        TextCellValue(entry.lineName), TextCellValue(entry.stationName),
        TextCellValue(fmtDateTime(r.occurredStart)), TextCellValue(fmtDateTime(r.occurredEnd)),
        TextCellValue(_statusName(r.status)), TextCellValue(r.problem),
        TextCellValue(r.analysis), TextCellValue(r.resolution),
        IntCellValue(entry.photos.length), TextCellValue(paths.isEmpty ? '照片缺失' : paths.join('\n')),
        TextCellValue(r.operatorLabel), TextCellValue(_syncStatusLabel(r.syncStatus)),
        TextCellValue(deviceName), TextCellValue(r.id),
        TextCellValue(r.lineId), TextCellValue(r.ownershipId),
      ]);
    }

    final xlsxBytes = exporter.save();
    if (xlsxBytes == null) {
      throw StateError('生成台账.xlsx 失败');
    }
    archive.addFile(ArchiveFile('台账.xlsx', xlsxBytes.length, xlsxBytes));

    final note = StringBuffer()
      ..writeln('焊装现场问题台账 - 手机本地导出说明')
      ..writeln('导出设备：$deviceName')
      ..writeln('导出时间：${fmtDateTime(DateTime.now())}')
      ..writeln('筛选条件：${filterDescriptions.isEmpty ? '无' : filterDescriptions.join('；')}')
      ..writeln('记录数：${entries.length}')
      ..writeln('照片数：$totalPhotos')
      ..writeln('缺失照片：${missing.isEmpty ? '无' : missing.join(', ')}')
      ..writeln('')
      ..writeln('1. 本包由手机端独立生成，不依赖服务器、不发起任何网络请求，导出的是本机快照，只包含本机记录。')
      ..writeln('2. 台账.xlsx 只含文字，不含内嵌图片；照片在 zip 的“照片/{记录ID}/”文件夹中，“问题明细”的“照片路径”列指向 zip 内相对路径。')
      ..writeln('3. 未上传记录的班次/业务日期为手机端按缓存规则预览的值，最终以服务器为准。')
      ..writeln('4. 本包含问题文本与现场照片，属于敏感数据，请按公司要求保管与传递。');
    final noteBytes = utf8.encode(note.toString());
    archive.addFile(ArchiveFile('导出说明.txt', noteBytes.length, noteBytes));

    final zipBytes = ZipEncoder().encode(archive)!;
    return ExportResult(Uint8List.fromList(zipBytes), entries.length, totalPhotos, missing);
  }
}

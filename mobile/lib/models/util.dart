import 'dart:convert';
import 'dart:math';

/// 故障信息记录人员（设备/记录人标签）的默认值与旧版默认值。
const String defaultDeviceOperator = '记录人员 - 张三';
const String legacyDefaultDeviceOperator = '焊装记录-手机';

String nowIsoLocal() {
  final d = DateTime.now();
  return toIsoLocal(d);
}

String toIsoLocal(DateTime d) {
  final off = d.timeZoneOffset;
  final sign = off.isNegative ? '-' : '+';
  final abs = off.abs();
  final oh = abs.inHours.toString().padLeft(2, '0');
  final om = (abs.inMinutes % 60).toString().padLeft(2, '0');
  final base = '${d.year.toString().padLeft(4, '0')}-${d.month.toString().padLeft(2, '0')}-${d.day.toString().padLeft(2, '0')}'
      'T${d.hour.toString().padLeft(2, '0')}:${d.minute.toString().padLeft(2, '0')}:${d.second.toString().padLeft(2, '0')}';
  return '$base$sign$oh:$om';
}

DateTime? parseIso(String? s) {
  if (s == null || s.isEmpty) return null;
  return DateTime.tryParse(s)?.toLocal();
}

String fmtDateTime(DateTime? d) {
  if (d == null) return '';
  final l = d.toLocal();
  String p(int n) => n.toString().padLeft(2, '0');
  return '${l.year}-${p(l.month)}-${p(l.day)} ${p(l.hour)}:${p(l.minute)}';
}

String fmtDate(DateTime d) {
  String p(int n) => n.toString().padLeft(2, '0');
  return '${d.year}-${p(d.month)}-${p(d.day)}';
}

String fmtTime(DateTime d) {
  String p(int n) => n.toString().padLeft(2, '0');
  return '${p(d.hour)}:${p(d.minute)}';
}

String uuidV4() {
  final rnd = Random.secure();
  final bytes = List<int>.generate(16, (_) => rnd.nextInt(256));
  bytes[6] = (bytes[6] & 0x0f) | 0x40;
  bytes[8] = (bytes[8] & 0x3f) | 0x80;
  String hex(List<int> b) => b.map((x) => x.toRadixString(16).padLeft(2, '0')).join();
  final h = hex(bytes);
  return '${h.substring(0, 8)}-${h.substring(8, 12)}-${h.substring(12, 16)}-${h.substring(16, 20)}-${h.substring(20)}';
}

String jsonPretty(Object? o) => const JsonEncoder.withIndent('  ').convert(o);

/// 按缓存主数据规则预览班次/业务日期（最终以服务端为准）。
/// 对字段缺失/类型异常保持容错，避免主数据不完整时导致页面构建抛异常。
String previewShiftLabel(DateTime occurredStart, List<Map<String, dynamic>> ruleSets, Map<String, String> shiftNames) {
  final local = occurredStart.toLocal();
  final dateStr = fmtDate(local);
  final minute = local.hour * 60 + local.minute;
  String str(dynamic v) => v is String ? v : '';
  int? toInt(dynamic v) => v is int ? v : (v is num ? v.toInt() : (v is String ? int.tryParse(v) : null));
  Map<String, dynamic>? matched;
  String matchedFrom = '';
  for (final rs in ruleSets) {
    final from = str(rs['effective_from'] ?? rs['effectiveFrom']);
    final to = str(rs['effective_to'] ?? rs['effectiveTo']);
    if (from.compareTo(dateStr) > 0) continue;
    if (to.isNotEmpty && dateStr.compareTo(to) > 0) continue;
    if (matched == null || from.compareTo(matchedFrom) > 0) {
      matched = rs;
      matchedFrom = from;
    }
  }
  if (matched == null) return '未归类';
  var businessDate = dateStr;
  for (final seg in (matched['segments'] as List? ?? const [])) {
    if (seg is! Map) continue;
    final start = toInt(seg['start_minute'] ?? seg['startMinute']);
    final end = toInt(seg['end_minute'] ?? seg['endMinute']);
    if (start == null || end == null) continue;
    bool covered;
    if (start < end) {
      covered = minute >= start && minute < end;
    } else if (start > end) {
      covered = minute >= start || minute < end;
    } else {
      continue;
    }
    if (!covered) continue;
    if (start > end && minute < end) {
      final prev = local.subtract(const Duration(days: 1));
      businessDate = fmtDate(prev);
    }
    final shiftId = str(seg['shift_id'] ?? seg['shiftId']);
    if (shiftId.isEmpty) return '未归类';
    final name = shiftNames[shiftId] ?? shiftId;
    return '$businessDate $name（手机预览，以服务端为准）';
  }
  return '未归类';
}

/// 把服务端主数据统一成 snake_case 结构（兼容旧的 camelCase 缓存数据）。
Map<String, dynamic> normalizeMasterData(Map<String, dynamic> raw) {
  final map = Map<String, dynamic>.from(raw);
  List<dynamic>? listOf(dynamic v) => v is List ? v : null;
  final stations = listOf(map['stations']);
  if (stations != null) {
    map['stations'] = stations.map((e) {
      if (e is! Map) return e;
      final m = Map<String, dynamic>.from(e);
      m['line_id'] ??= m['lineId'];
      return m;
    }).toList();
  }
  final ruleSets = listOf(map['shift_rule_sets']);
  if (ruleSets != null) {
    map['shift_rule_sets'] = ruleSets.map((e) {
      if (e is! Map) return e;
      final m = Map<String, dynamic>.from(e);
      m['effective_from'] ??= m['effectiveFrom'];
      m['effective_to'] ??= m['effectiveTo'];
      final segs = listOf(m['segments']);
      if (segs != null) {
        m['segments'] = segs.map((s) {
          if (s is! Map) return s;
          final sm = Map<String, dynamic>.from(s);
          sm['shift_id'] ??= sm['shiftId'];
          sm['start_minute'] ??= sm['startMinute'];
          sm['end_minute'] ??= sm['endMinute'];
          return sm;
        }).toList();
      }
      return m;
    }).toList();
  }
  return map;
}

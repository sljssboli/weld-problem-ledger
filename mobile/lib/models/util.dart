import 'dart:convert';
import 'dart:math';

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
String previewShiftLabel(DateTime occurredStart, List<Map<String, dynamic>> ruleSets, Map<String, String> shiftNames) {
  final local = occurredStart.toLocal();
  final dateStr = fmtDate(local);
  final minute = local.hour * 60 + local.minute;
  Map<String, dynamic>? matched;
  for (final rs in ruleSets) {
    final from = rs['effective_from'] as String? ?? '';
    final to = rs['effective_to'] as String?;
    if (from.compareTo(dateStr) > 0) continue;
    if (to != null && to.isNotEmpty && dateStr.compareTo(to) > 0) continue;
    if (matched == null || from.compareTo(matched['effective_from'] as String? ?? '') > 0) matched = rs;
  }
  if (matched == null) return '未归类';
  var businessDate = dateStr;
  for (final seg in (matched['segments'] as List? ?? const [])) {
    final start = seg['start_minute'] as int;
    final end = seg['end_minute'] as int;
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
    final name = shiftNames[seg['shift_id'] as String] ?? (seg['shift_id'] as String);
    return '$businessDate $name（手机预览，以服务端为准）';
  }
  return '未归类';
}

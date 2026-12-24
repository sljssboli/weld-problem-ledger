import '../models/util.dart';
import '../services/api_client.dart';
import 'db.dart';

class MasterCache {
  List<Map<String, dynamic>> lines = [];
  List<Map<String, dynamic>> stations = [];
  List<Map<String, dynamic>> shifts = [];
  List<Map<String, dynamic>> ownershipOptions = [];
  List<Map<String, dynamic>> shiftRuleSets = [];
  Map<String, dynamic> limits = {};
  int configVersion = 0;

  String lineName(String id) => lines.firstWhere((l) => l['id'] == id, orElse: () => {'name': id})['name'] as String? ?? id;

  String stationName(String id) => stations.firstWhere((s) => s['id'] == id, orElse: () => {'name': id})['name'] as String? ?? id;

  List<Map<String, dynamic>> stationsOf(String lineId) => stations.where((s) => s['line_id'] == lineId).toList();

  Map<String, String> get shiftNames => {for (final s in shifts) s['id'] as String: (s['name'] as String? ?? s['id'] as String)};

  String ownershipName(String id) => ownershipOptions.firstWhere((o) => o['id'] == id, orElse: () => {'name': id})['name'] as String? ?? id;

  static Future<MasterCache> load() async {
    final raw = await AppDb.instance.getMasterCache();
    final c = MasterCache();
    c.lines = (raw['lines'] as List? ?? const []).map((e) => Map<String, dynamic>.from(e as Map)).toList();
    c.stations = (raw['stations'] as List? ?? const []).map((e) => Map<String, dynamic>.from(e as Map)).toList();
    c.shifts = (raw['shifts'] as List? ?? const []).map((e) => Map<String, dynamic>.from(e as Map)).toList();
    c.ownershipOptions = (raw['ownership_options'] as List? ?? const []).map((e) => Map<String, dynamic>.from(e as Map)).toList();
    c.shiftRuleSets = (raw['shift_rule_sets'] as List? ?? const []).map((e) => Map<String, dynamic>.from(e as Map)).toList();
    c.limits = raw['limits'] is Map ? Map<String, dynamic>.from(raw['limits'] as Map) : {};
    c.configVersion = (raw['config_version'] as int?) ?? 0;
    return c;
  }

  /// 仅主数据缓存为空时尝试联网刷新（需要已配对且用户同意联网；首次配对成功后已拉取）。
  static Future<MasterCache> loadWithFallback() async {
    var c = await load();
    if (c.lines.isEmpty) {
      try {
        final boot = await ApiClient.instance.bootstrap();
        await AppDb.instance.setMasterCache(boot);
        c = await load();
      } catch (_) {
        // 离线时返回空缓存
      }
    }
    return c;
  }
}

String shiftPreviewLabel(MasterCache cache, DateTime occurredStart) {
  return previewShiftLabel(occurredStart, cache.shiftRuleSets, cache.shiftNames);
}

import 'dart:convert';

import '../data/db.dart';
import '../models/models.dart';
import '../models/util.dart';

/// 服务器配置（地址/端口/证书指纹/设备令牌）。令牌保存在安全存储里由调用方注入。
class ConfigRepository {
  ConfigRepository._();
  static final ConfigRepository instance = ConfigRepository._();

  ServerConfig _cfg = ServerConfig();
  String? _token;
  bool _loaded = false;

  ServerConfig get config => _cfg;
  String? get token => _token;
  bool get isPaired => _cfg.isPaired && (_token?.isNotEmpty ?? false);

  Future<ServerConfig> load() async {
    if (_loaded) return _cfg;
    final raw = await AppDb.instance.getSetting('server_config');
    if (raw != null && raw.isNotEmpty) {
      try {
        _cfg = ServerConfig.fromMap(jsonDecode(raw) as Map<String, dynamic>);
      } catch (_) {
        _cfg = ServerConfig();
      }
    }
    _token = await AppDb.instance.getSetting('device_token');
    _loaded = true;
    return _cfg;
  }

  /// 强制从数据库重新读取配置（忽略内存缓存）。
  Future<ServerConfig> reload() async {
    _loaded = false;
    return load();
  }

  Future<void> saveConfig(ServerConfig cfg, {String? token}) async {
    _cfg = cfg;
    if (token != null) _token = token;
    _loaded = true;
    await AppDb.instance.setSetting('server_config', jsonEncode(cfg.toMap()));
  }

  Future<void> saveToken(String? token) async {
    _token = token;
    await AppDb.instance.setSetting('device_token', token);
  }

  Future<String?> restoreToken() async {
    if (_token != null && _token!.isNotEmpty) return _token;
    _token = await AppDb.instance.getSetting('device_token');
    return _token;
  }

  /// 退出当前服务器：不删除本地记录，只清空服务器配置与令牌。
  Future<void> leaveServer() async {
    _cfg = ServerConfig(port: _cfg.port, deviceName: _cfg.deviceName);
    _token = null;
    _loaded = true;
    await AppDb.instance.setSetting('server_config', jsonEncode(_cfg.toMap()));
    await AppDb.instance.setSetting('device_token', null);
    await AppDb.instance.clearMasterCache();
  }

  Future<void> updateLastSync() async {
    _cfg.lastSyncAt = DateTime.now().toIso8601String();
    await AppDb.instance.setSetting('server_config', jsonEncode(_cfg.toMap()));
  }

  Future<String> getDeviceNickname() async {
    final n = await AppDb.instance.getSetting('device_nickname');
    if (n != null && n.isNotEmpty && n != legacyDefaultDeviceOperator) return n;
    await AppDb.instance.setSetting('device_nickname', defaultDeviceOperator);
    return defaultDeviceOperator;
  }

  Future<void> setDeviceNickname(String name) async {
    await AppDb.instance.setSetting('device_nickname', name.trim());
    _cfg.deviceName = name.trim();
    await AppDb.instance.setSetting('server_config', jsonEncode(_cfg.toMap()));
  }

  Future<int> getPort() async {
    final s = await AppDb.instance.getSetting('scan_port');
    final p = int.tryParse(s ?? '');
    return p ?? 17860;
  }

  Future<void> setPort(int port) async {
    await AppDb.instance.setSetting('scan_port', port.toString());
    _cfg.port = port;
  }

  Future<String> getPhotoQuality() async {
    return (await AppDb.instance.getSetting('photo_quality')) ?? 'hd';
  }

  Future<void> setPhotoQuality(String q) async {
    await AppDb.instance.setSetting('photo_quality', q);
  }
}

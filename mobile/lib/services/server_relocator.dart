import 'dart:async';

import '../data/config_repository.dart';
import '../models/models.dart';
import 'api_client.dart';
import 'scan_service.dart';

/// 已配对服务器在局域网内的地址迁移（DHCP 换 IP / 换路由器）：
/// 原地址连不上时，在当前 WiFi 按 server_id + 证书指纹找回并改写本机保存的 host，配对与设备令牌保持不变。
class ServerRelocator {
  ServerRelocator({
    required this.locate,
    required this.readTarget,
    required this.applyFound,
    this.now = DateTime.now,
    this.autoCooldown = const Duration(seconds: 30),
  });

  static final ServerRelocator instance = ServerRelocator(
    locate: (serverId, certFingerprint, port) =>
        ServerScanService.instance.locatePaired(serverId: serverId, certFingerprint: certFingerprint, port: port),
    readTarget: () {
      final cfg = ConfigRepository.instance.config;
      final serverId = cfg.serverId;
      if (serverId == null || serverId.isEmpty) return null;
      return PairedServer(serverId: serverId, certFingerprint: cfg.certFingerprint, port: cfg.port);
    },
    applyFound: (found) async {
      final cfg = ConfigRepository.instance.config;
      if (cfg.serverId != found.serverId) return;
      cfg.host = found.host;
      cfg.port = found.port;
      cfg.serverName = found.serverName;
      await ConfigRepository.instance.saveConfig(cfg);
      await ConfigRepository.instance.reload();
    },
  );

  final Future<ServerCandidate?> Function(String serverId, String? certFingerprint, int port) locate;
  final PairedServer? Function() readTarget;
  final Future<void> Function(ServerCandidate found) applyFound;
  final DateTime Function() now;

  /// 自动找回（非用户手动触发）的最小间隔：离线时避免每次请求失败都扫一遍网段。
  final Duration autoCooldown;

  Future<ServerCandidate?>? _inflight;
  DateTime? _lastAutoAttemptAt;

  bool get isRelocating => _inflight != null;

  /// 找回已配对服务器并改写本机 host。用户手动触发时传 [force] 跳过冷却。
  Future<ServerCandidate?> relocate({bool force = false}) {
    final running = _inflight;
    if (running != null) return running; // 并发调用共享同一次扫描
    final target = readTarget();
    if (target == null) return Future.value(null);
    final last = _lastAutoAttemptAt;
    if (!force && last != null && now().difference(last) < autoCooldown) return Future.value(null);
    if (!force) _lastAutoAttemptAt = now();
    final future = _run(target).whenComplete(() => _inflight = null);
    _inflight = future;
    return future;
  }

  Future<ServerCandidate?> _run(PairedServer target) async {
    try {
      final found = await locate(target.serverId, target.certFingerprint, target.port);
      if (found == null) return null;
      await applyFound(found);
      _lastAutoAttemptAt = null; // 成功后下一次地址变化可立即找回
      return found;
    } catch (_) {
      return null;
    }
  }

  /// 执行一次联网动作；仅当失败原因为“连不上服务器”（CONNECTION_ERROR/TIMEOUT）时找回新地址并重试一次。
  Future<T> runWithRelocate<T>(
    Future<T> Function() action, {
    bool force = false,
    void Function()? onBeforeScan,
    void Function(ServerCandidate found)? onRelocated,
  }) async {
    try {
      return await action();
    } on ApiException catch (e) {
      if (!isUnreachable(e)) rethrow;
      onBeforeScan?.call();
      final found = await relocate(force: force);
      if (found == null) rethrow;
      onRelocated?.call(found);
      return await action();
    }
  }

  static bool isUnreachable(ApiException e) => e.code == 'CONNECTION_ERROR' || e.code == 'TIMEOUT';
}

class PairedServer {
  final String serverId;
  final String? certFingerprint;
  final int port;
  const PairedServer({required this.serverId, required this.certFingerprint, required this.port});
}

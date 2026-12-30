import 'dart:async';
import 'dart:io';

import 'package:flutter/foundation.dart';

import '../models/models.dart';
import 'api_client.dart';
import 'network_info.dart';

class _ScanHandle {
  bool cancelled = false;
}

class ScanProgress {
  final int checked;
  final int total;
  final String current;
  final List<ServerCandidate> found;
  final int tcpRefused;
  final int nonSystem;
  const ScanProgress({required this.checked, required this.total, required this.current, required this.found, required this.tcpRefused, required this.nonSystem});
}

/// 扫描当前 WiFi 网段查找服务端：用户点击“查找服务器”手动扫描，或由 ServerRelocator 在已配对服务器地址失效时自动调用。
class ServerScanService {
  ServerScanService._();
  static final ServerScanService _instance = ServerScanService._();
  static ServerScanService get instance => _instance;

  final ValueNotifier<ScanProgress?> progress = ValueNotifier<ScanProgress?>(null);
  final Set<_ScanHandle> _active = {};

  void cancel() {
    for (final h in _active) {
      h.cancelled = true;
    }
  }

  /// 开始扫描。返回找到的候选列表。onProgress 在 UI 线程回调。
  /// 手动扫描与后台自动找回可能同时进行，每次扫描持有自己的取消标记，互不影响。
  Future<ScanResult> scan({
    required int port,
    void Function(ScanProgress p)? onProgress,
  }) async {
    final handle = _ScanHandle();
    _active.add(handle);
    try {
      return await _scan(handle, port: port, onProgress: onProgress);
    } finally {
      _active.remove(handle);
    }
  }

  Future<ScanResult> _scan(
    _ScanHandle handle, {
    required int port,
    void Function(ScanProgress p)? onProgress,
  }) async {
    final net = await NetworkInfoService().currentNetwork();
    final wifi = net['wifi'] == true;
    final ip = (net['ip'] as String?) ?? '';
    final prefix = (net['prefix'] as int?) ?? 24;
    final gateway = (net['gateway'] as String?) ?? '';
    final isVpn = net['isVpn'] == true;
    if (!wifi || ip.isEmpty) {
      return ScanResult(candidates: const [], checked: 0, total: 0, wifi: false, ip: ip, prefix: prefix, gateway: gateway, isVpn: isVpn, elapsedMs: 0, tcpRefused: 0, nonSystem: 0);
    }
    final addrs = NetworkInfoService().candidates(ip: ip, prefix: prefix, gateway: gateway);
    final sw = Stopwatch()..start();
    final found = <ServerCandidate>[];
    final queue = List<String>.from(addrs);
    var checked = 0;
    var tcpRefused = 0;
    var nonSystem = 0;
    const concurrency = 40;
    final total = queue.length;

    Future<void> worker() async {
      while (queue.isNotEmpty) {
        if (handle.cancelled) return;
        final host = queue.removeAt(0);
        final candidate = await _probeHost(host, port);
        checked++;
        if (candidate != null) {
          found.add(candidate);
        } else if (await _tcpRefused(host, port)) {
          tcpRefused++;
        }
        final prog = ScanProgress(checked: checked, total: total, current: host, found: List<ServerCandidate>.from(found), tcpRefused: tcpRefused, nonSystem: nonSystem);
        progress.value = prog;
        onProgress?.call(prog);
      }
    }

    final workers = List.generate(concurrency, (_) => worker());
    await Future.wait(workers);
    sw.stop();
    return ScanResult(
      candidates: found,
      checked: checked,
      total: total,
      wifi: true,
      ip: ip,
      prefix: prefix,
      gateway: gateway,
      isVpn: isVpn,
      elapsedMs: sw.elapsedMilliseconds,
      tcpRefused: tcpRefused,
      nonSystem: nonSystem,
    );
  }

  /// 在当前 WiFi 网段查找已配对的服务器（按 server_id + 证书指纹匹配，不要求 IP 不变）。
  Future<ServerCandidate?> locatePaired({
    required String serverId,
    required String? certFingerprint,
    required int port,
  }) async {
    if (serverId.isEmpty) return null;
    final result = await scan(port: port);
    for (final c in result.candidates) {
      if (c.serverId != serverId) continue;
      if (certFingerprint != null && certFingerprint.isNotEmpty && c.certFingerprint.toLowerCase() != certFingerprint.toLowerCase()) continue;
      return c;
    }
    return null;
  }

  Future<bool> _tcpRefused(String host, int port) async {
    try {
      final socket = await Socket.connect(host, port, timeout: const Duration(milliseconds: 350));
      socket.destroy();
      return false;
    } catch (_) {
      return false;
    }
  }

  Future<ServerCandidate?> _probeHost(String host, int port) async {
    try {
      final socket = await Socket.connect(host, port, timeout: const Duration(milliseconds: 350));
      socket.destroy();
    } catch (_) {
      return null;
    }
    final data = await ApiClient.instance.probe(host, port, timeout: const Duration(seconds: 2));
    if (data == null) return null;
    return ServerCandidate(
      host: host,
      port: port,
      serverName: (data['server_name'] as String?) ?? '未命名服务端',
      serverId: (data['server_id'] as String?) ?? '',
      appVersion: (data['app_version'] as String?) ?? '',
      certFingerprint: (data['cert_fingerprint'] as String?) ?? '',
    );
  }
}

class ScanResult {
  final List<ServerCandidate> candidates;
  final int checked;
  final int total;
  final bool wifi;
  final String ip;
  final int prefix;
  final String gateway;
  final bool isVpn;
  final int elapsedMs;
  final int tcpRefused;
  final int nonSystem;
  ScanResult({
    required this.candidates,
    required this.checked,
    required this.total,
    required this.wifi,
    required this.ip,
    required this.prefix,
    required this.gateway,
    required this.isVpn,
    required this.elapsedMs,
    required this.tcpRefused,
    required this.nonSystem,
  });
}

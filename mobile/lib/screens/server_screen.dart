import 'dart:convert';

import 'package:flutter/material.dart';

import '../data/config_repository.dart';
import '../data/db.dart';
import '../data/preview_bus.dart';
import '../globals.dart';
import '../models/models.dart';
import '../models/util.dart';
import '../services/api_client.dart';
import '../services/network_info.dart';
import '../services/scan_service.dart';
import '../services/server_relocator.dart';
import '../services/upload_service.dart';

class ServerScreen extends StatefulWidget {
  const ServerScreen({super.key});
  @override
  State<ServerScreen> createState() => _ServerScreenState();
}

class _ServerScreenState extends State<ServerScreen> {
  String _ip = '';
  int _prefix = 24;
  String _gateway = '';
  bool _wifi = false;
  bool _isVpn = false;
  bool _loadingNet = true;
  final _portCtrl = TextEditingController(text: '17860');
  final _manualIpCtrl = TextEditingController();
  final _manualPortCtrl = TextEditingController(text: '17860');
  final _pairCodeCtrl = TextEditingController();
  final _deviceNameCtrl = TextEditingController();
  bool _scanning = false;
  ScanProgress? _scanProgress;
  ScanResult? _scanResult;
  String? _scanError;
  ServerCandidate? _pairTarget;
  String? _pairFingerprintShort;
  bool _pairing = false;
  String? _pairError;
  bool _pairSucceeded = false;
  ServerConfig? _pendingConfig;
  int _pendingCount = 0;
  String? _lastSync;
  String? _serverName;
  int _configVersion = 0;

  @override
  void initState() {
    super.initState();
    ServerScanService.instance.progress.addListener(_onScanProgress);
    AppDb.instance.changes.addListener(_onDataChanged);
    _init();
  }

  @override
  void dispose() {
    ServerScanService.instance.progress.removeListener(_onScanProgress);
    AppDb.instance.changes.removeListener(_onDataChanged);
    _portCtrl.dispose();
    _manualIpCtrl.dispose();
    _manualPortCtrl.dispose();
    _pairCodeCtrl.dispose();
    _deviceNameCtrl.dispose();
    super.dispose();
  }

  void _onScanProgress() {
    if (mounted) setState(() => _scanProgress = ServerScanService.instance.progress.value);
  }

  void _onDataChanged() {
    _refreshPending();
  }

  Future<void> _init() async {
    await PreviewBus.reload();
    await ConfigRepository.instance.reload();
    final cfg = await AppDb.instance.getSetting('server_config');
    if (cfg != null) {
      try {
        final m = jsonDecode(cfg) as Map<String, dynamic>;
        _lastSync = m['last_sync_at'] as String?;
        _serverName = m['server_name'] as String?;
        _configVersion = (m['config_version'] as int?) ?? 0;
        final port = (m['port'] as int?) ?? 17860;
        _portCtrl.text = '$port';
        _manualPortCtrl.text = '$port';
      } catch (_) {}
    }
    final nickname = await AppDb.instance.getSetting('device_nickname');
    _deviceNameCtrl.text = (nickname == null || nickname.isEmpty || nickname == legacyDefaultDeviceOperator) ? defaultDeviceOperator : nickname;
    await _refreshNetwork();
    await _refreshPending();
  }

  Future<void> _refreshNetwork() async {
    setState(() => _loadingNet = true);
    final net = await NetworkInfoService().currentNetwork();
    if (!mounted) return;
    setState(() {
      _wifi = net['wifi'] == true;
      _ip = (net['ip'] as String?) ?? '';
      _prefix = (net['prefix'] as int?) ?? 24;
      _gateway = (net['gateway'] as String?) ?? '';
      _isVpn = net['isVpn'] == true;
      _loadingNet = false;
    });
  }

  Future<void> _refreshPending() async {
    final pending = await UploadService.instance.collectPending();
    final rawCfg = await AppDb.instance.getSetting('server_config');
    String? lastSync;
    int? cfgVersion;
    if (rawCfg != null) {
      try {
        final m = jsonDecode(rawCfg) as Map<String, dynamic>;
        lastSync = m['last_sync_at'] as String?;
        cfgVersion = (m['config_version'] as int?);
      } catch (_) {}
    }
    if (!mounted) return;
    setState(() {
      _pendingCount = pending.length;
      if (lastSync != null) _lastSync = lastSync;
      if (cfgVersion != null) _configVersion = cfgVersion;
    });
  }

  void _snack(String msg) {
    if (!mounted) return;
    ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(msg)));
  }

  Future<void> _startScan() async {
    final port = int.tryParse(_portCtrl.text.trim()) ?? 0;
    if (port <= 0 || port > 65535) { _snack('端口号不正确'); return; }
    await AppDb.instance.setSetting('scan_port', '$port');
    setState(() { _scanning = true; _scanProgress = null; _scanResult = null; _scanError = null; });
    try {
      final result = await ServerScanService.instance.scan(port: port);
      if (!mounted) return;
      setState(() { _scanResult = result; _scanning = false; });
    } catch (e) {
      if (mounted) setState(() { _scanning = false; _scanError = '扫描失败：$e'; });
    }
  }

  void _cancelScan() {
    ServerScanService.instance.cancel();
  }

  bool _isPairedCandidate(ServerCandidate c) {
    final cfg = ConfigRepository.instance.config;
    if (cfg.serverId == null || cfg.serverId != c.serverId) return false;
    final stored = (cfg.certFingerprint ?? '').toLowerCase();
    return stored.isEmpty || stored == c.certFingerprint.toLowerCase();
  }

  Future<void> _manualProbe() async {
    final host = _manualIpCtrl.text.trim();
    final port = int.tryParse(_manualPortCtrl.text.trim()) ?? 0;
    if (host.isEmpty || port <= 0) { _snack('请输入服务器 IP 和端口'); return; }
    setState(() => _scanning = true);
    try {
      final data = await ApiClient.instance.probe(host, port);
      if (!mounted) return;
      setState(() => _scanning = false);
      if (data == null) {
        _snack('该地址没有发现本系统服务端：请检查 IP、端口、服务是否启动、防火墙是否放行。');
        return;
      }
      final candidate = ServerCandidate(
        host: host,
        port: port,
        serverName: (data['server_name'] as String?) ?? '未命名服务端',
        serverId: (data['server_id'] as String?) ?? '',
        appVersion: (data['app_version'] as String?) ?? '',
        certFingerprint: (data['cert_fingerprint'] as String?) ?? '',
      );
      setState(() => _scanResult = ScanResult(candidates: [candidate], checked: 1, total: 1, wifi: _wifi, ip: _ip, prefix: _prefix, gateway: _gateway, isVpn: _isVpn, elapsedMs: 0, tcpRefused: 0, nonSystem: 0));
    } catch (e) {
      if (mounted) setState(() { _scanning = false; });
      _snack('连接失败：$e');
    }
  }

  /// 同 server_id 且证书指纹一致的已配对服务器：直接更新地址并校验令牌，无需重新输入配对码。
  Future<void> _reconnectTo(ServerCandidate c) async {
    setState(() { _pairing = true; _pairError = null; });
    final cfg = ConfigRepository.instance.config;
    cfg.host = c.host;
    cfg.port = c.port;
    cfg.serverName = c.serverName;
    await ConfigRepository.instance.saveConfig(cfg);
    await ConfigRepository.instance.reload();
    try {
      final presence = await ApiClient.instance.presence();
      final bootVersion = presence['config_version'] as int? ?? 0;
      if (bootVersion != cfg.configVersion) {
        final boot = await ApiClient.instance.bootstrap();
        await AppDb.instance.setMasterCache(boot);
        await PreviewBus.reload();
        cfg.configVersion = bootVersion;
        await ConfigRepository.instance.saveConfig(cfg);
        await ConfigRepository.instance.reload();
      }
      if (!mounted) return;
      setState(() {
        _pairing = false;
        _pairTarget = null;
        _pairSucceeded = false;
        _pendingConfig = null;
        _pairError = null;
        _serverName = c.serverName;
        _configVersion = bootVersion;
        _scanResult = null;
      });
      _snack('已连接已配对服务器 ${c.host}:${c.port}，无需重新输入配对码。');
      await _refreshPending();
    } on ApiException catch (e) {
      if (!mounted) return;
      if (e.code == 'UNAUTHORIZED') {
        setState(() => _pairing = false);
        _snack('服务端已撤销本机配对，需要重新输入配对码。');
        _chooseCandidate(c);
      } else {
        setState(() { _pairing = false; _pairError = e.message; });
        _snack('连接失败：${e.message}');
      }
    } catch (e) {
      if (mounted) setState(() => _pairing = false);
      _snack('连接失败：$e');
    }
  }

  Future<void> _relocatePaired() async {
    final cfg = ConfigRepository.instance.config;
    if (cfg.serverId == null || cfg.serverId!.isEmpty) { _snack('尚未配对服务器'); return; }
    setState(() => _pairing = true);
    _snack('正在当前 WiFi 查找已配对服务器…');
    try {
      final found = await ServerRelocator.instance.relocate(force: true);
      if (found == null) {
        if (mounted) setState(() => _pairing = false);
        _snack('未在当前 WiFi 找到已配对服务器（配对信息仍保留，无需重新输入配对码）；请确认手机与服务器在同一 WiFi 网段。');
        return;
      }
      await _reconnectTo(found);
    } catch (e) {
      if (mounted) setState(() => _pairing = false);
      _snack('查找失败：$e');
    }
  }

  void _chooseCandidate(ServerCandidate c) {
    setState(() {
      _pairTarget = c;
      _pairFingerprintShort = c.certFingerprint.length >= 8 ? c.certFingerprint.substring(0, 8).toUpperCase() : c.certFingerprint.toUpperCase();
      _pairError = null;
      _pairCodeCtrl.clear();
    });
  }

  Future<void> _doPair() async {
    final target = _pairTarget;
    if (target == null) return;
    final code = _pairCodeCtrl.text.trim();
    if (code.length != 6 || int.tryParse(code) == null) { setState(() => _pairError = '配对码应为 6 位数字'); return; }
    final deviceName = _deviceNameCtrl.text.trim();
    if (deviceName.isEmpty) { setState(() => _pairError = '请填写故障信息记录人员'); return; }
    setState(() { _pairing = true; _pairError = null; });
    try {
      await AppDb.instance.setSetting('device_nickname', deviceName);
      final pairResp = await ApiClient.instance.pair(
        host: target.host,
        port: target.port,
        pairingCode: code,
        deviceName: deviceName,
        platform: 'android',
        appVersion: appVersion,
        certFingerprint: target.certFingerprint,
      );
      final cfg = ServerConfig(
        serverId: target.serverId,
        serverName: target.serverName,
        host: target.host,
        port: target.port,
        certFingerprint: target.certFingerprint,
        deviceId: pairResp['device_id'] as String?,
        deviceName: deviceName,
        configVersion: 0,
        pairedAt: DateTime.now().toIso8601String(),
      );
      // 关键：同步更新内存中的 ConfigRepository（ApiClient 读取它获取 host/证书/令牌），
      // 否则后续 bootstrap 会误判“尚未配对服务器”。
      await ConfigRepository.instance.saveConfig(cfg, token: pairResp['device_token'] as String?);
      await PreviewBus.reload();
      await _finishBootstrap(cfg);
    } catch (e) {
      if (mounted) setState(() { _pairing = false; _pairError = e is ApiException ? e.message : '配对失败：$e'; });
    }
  }

  /// 配对成功后拉取主数据；失败时保留已配对状态并可重试，不需要重新输入配对码。
  Future<void> _finishBootstrap(ServerConfig cfg) async {
    setState(() { _pairing = true; _pairError = null; });
    try {
      final boot = await ApiClient.instance.bootstrap();
      await AppDb.instance.setMasterCache(boot);
      await PreviewBus.reload();
      final bootVersion = boot['config_version'] as int? ?? 0;
      cfg.configVersion = bootVersion;
      await ConfigRepository.instance.saveConfig(cfg);
      if (!mounted) return;
      setState(() {
        _pairing = false;
        _pairSucceeded = false;
        _pendingConfig = null;
        _pairTarget = null;
        _serverName = cfg.serverName;
        _configVersion = bootVersion;
        _pairCodeCtrl.clear();
        _pairError = null;
      });
      _snack('配对成功！已缓存线体/工位/班次主数据，可离线记录和手动上传。');
      await _refreshPending();
    } catch (e) {
      if (mounted) {
        setState(() {
          _pairing = false;
          _pairSucceeded = true;
          _pendingConfig = cfg;
          _pairError = '配对成功，但拉取主数据失败：${e is ApiException ? e.message : e}';
        });
      }
    }
  }

  /// 检查服务器状态：同时核对主数据版本，版本变化时自动重新拉取（线体名称/问题归属等随之更新）；
  /// 原地址连不上时内部已按 server_id + 证书指纹自动找回服务器，这里只负责提示结果。
  Future<void> _checkServerStatus() async {
    final res = await PreviewBus.refreshIfChanged(forceRelocate: true);
    if (!mounted) return;
    setState(() {}); // 自动找回后服务器地址可能已变化，刷新展示
    switch (res.status) {
      case MasterSyncStatus.notPaired:
        _snack('尚未配对服务器');
      case MasterSyncStatus.updated:
        _snack('服务器在线，主数据已更新到 v${res.version}（线体/问题归属/班次已同步）');
        setState(() { _configVersion = res.version; });
        await _refreshPending();
      case MasterSyncStatus.unchanged:
        _snack('服务器在线，主数据已是最新（v${res.version}）');
      case MasterSyncStatus.failed:
        if (res.errorCode == 'CONNECTION_ERROR' || res.errorCode == 'TIMEOUT') {
          _snack('原地址无法连接，且未在当前 WiFi 找到已配对服务器（配对信息仍保留，无需配对码）；请确认手机与服务器在同一 WiFi 网段后重试。');
        } else if (res.errorCode == 'UNAUTHORIZED') {
          _snack('已找到服务器，但服务端已撤销本机配对，需要重新输入配对码。');
        } else {
          _snack('无法连接服务器：${res.errorMessage ?? '请确认服务端已启动且手机与服务器在同一 WiFi 网段'}');
        }
    }
  }

  Future<void> _runUpload() async {
    if (UploadService.instance.running.value) return;
    final results = <UploadItemResult>[];
    // 进入上传任务页
    if (!mounted) return;
    await Navigator.of(context).push(MaterialPageRoute(
      builder: (_) => UploadTaskPage(onFinished: (r) { results.addAll(r); }),
    ));
    await _refreshPending();
    if (results.isNotEmpty) {
      final ok = results.where((r) => r.status == 'success').length;
      final conflict = results.where((r) => r.status == 'conflict').length;
      final failed = results.where((r) => r.status == 'failed').length;
      _snack('上传完成：成功 $ok，冲突 $conflict，失败 $failed');
    } else {
      _snack('没有待上传记录');
    }
  }

  @override
  Widget build(BuildContext context) {
    final cfg = ConfigRepository.instance.config;
    final paired = ConfigRepository.instance.isPaired;
    return Scaffold(
      appBar: AppBar(title: const Text('服务器')),
      body: RefreshIndicator(
        onRefresh: () async { await _refreshNetwork(); await _refreshPending(); },
        child: ListView(
          padding: const EdgeInsets.fromLTRB(14, 12, 14, 40),
          children: [
            _card(
              title: '当前网络',
              child: _loadingNet
                  ? const Center(child: Padding(padding: EdgeInsets.all(12), child: CircularProgressIndicator()))
                  : Column(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      children: [
                        _kv('是否 WiFi', _wifi ? '是' : '否（未连接 WiFi 或无局域网地址）', color: _wifi ? const Color(0xFF14532D) : const Color(0xFF991B1B)),
                        _kv('手机 IP', _ip.isEmpty ? '—' : _ip),
                        _kv('子网掩码/前缀', '/$_prefix'),
                        _kv('网关', _gateway.isEmpty ? '—' : _gateway),
                        if (_isVpn) const Padding(padding: EdgeInsets.only(top: 4), child: Text('检测到 VPN 接口，可能影响网段判断；建议关闭 VPN 后重试。', style: TextStyle(color: Color(0xFFB45309), fontSize: 12))),
                        const SizedBox(height: 8),
                        Row(children: [
                          const Text('扫描端口', style: TextStyle(fontSize: 12, color: Colors.grey)),
                          const SizedBox(width: 8),
                          SizedBox(width: 110, child: TextField(controller: _portCtrl, keyboardType: TextInputType.number, decoration: const InputDecoration(labelText: '端口'))),
                          const SizedBox(width: 8),
                          FilledButton(
                            onPressed: _scanning || !_wifi ? null : _startScan,
                            child: const Text('查找服务器'),
                          ),
                        ]),
                        if (!_wifi) const Padding(padding: EdgeInsets.only(top: 4), child: Text('请连接厂内 WiFi 后再扫描；也可在下方手动输入服务器 IP。', style: TextStyle(fontSize: 12, color: Color(0xFF991B1B)))),
                      ],
                    ),
            ),
            const SizedBox(height: 10),
            _card(
              title: '服务器地址（手动兜底）',
              child: Row(children: [
                Expanded(child: TextField(controller: _manualIpCtrl, decoration: const InputDecoration(labelText: '服务器 IP'), keyboardType: TextInputType.number)),
                const SizedBox(width: 8),
                SizedBox(width: 84, child: TextField(controller: _manualPortCtrl, keyboardType: TextInputType.number, decoration: const InputDecoration(labelText: '端口'))),
                const SizedBox(width: 8),
                OutlinedButton(onPressed: _scanning ? null : _manualProbe, child: const Text('连接')),
              ]),
            ),
            const SizedBox(height: 10),
            if (_scanning)
              _card(
                title: '扫描中',
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    LinearProgressIndicator(value: _scanProgress == null || _scanProgress!.total == 0 ? null : _scanProgress!.checked / _scanProgress!.total),
                    const SizedBox(height: 6),
                    Text(_scanProgress == null ? '正在检查当前 WiFi 网段…' : '已检查 ${_scanProgress!.checked}/${_scanProgress!.total} · 当前 ${_scanProgress!.current} · 已发现 ${_scanProgress!.found.length} 个服务端', style: const TextStyle(fontSize: 12, color: Colors.grey)),
                    const SizedBox(height: 8),
                    OutlinedButton(onPressed: _cancelScan, child: const Text('取消扫描')),
                  ],
                ),
              ),
            if (_scanError != null) _card(title: '扫描错误', child: Text(_scanError!, style: const TextStyle(color: Colors.red))),
            if (_scanResult != null && !_scanning) _scanResultCard(_scanResult!),
            const SizedBox(height: 10),
            if (_pairTarget != null) _pairCard(),
            if (_scanResult != null && _scanResult!.candidates.isNotEmpty && _pairTarget == null)
              _card(
                title: '扫描结果',
                child: Column(children: _scanResult!.candidates.map((c) {
                  final pairedCandidate = _isPairedCandidate(c);
                  return ListTile(
                    contentPadding: EdgeInsets.zero,
                    leading: Icon(Icons.dns_outlined, color: pairedCandidate ? const Color(0xFF217346) : Colors.grey.shade700),
                    title: Text(c.serverName),
                    subtitle: Text('${c.host}:${c.port} · 版本 ${c.appVersion} · 指纹 ${c.certFingerprint.length >= 8 ? c.certFingerprint.substring(0, 8).toUpperCase() : ''}${pairedCandidate ? ' · 已配对' : ''}'),
                    trailing: TextButton(
                      onPressed: _pairing ? null : (pairedCandidate ? () => _reconnectTo(c) : () => _chooseCandidate(c)),
                      child: Text(pairedCandidate ? '连接（无需配对码）' : '配对'),
                    ),
                  );
                }).toList()),
              ),
            const SizedBox(height: 10),
            _card(
              title: '当前服务器',
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  if (!paired)
                    const Text('尚未配对服务器。首次使用需服务端在线完成配对并缓存主数据；之后可完全离线记录。', style: TextStyle(color: Color(0xFF92400E)))
                  else ...[
                    _kv('服务器名称', cfg.serverName ?? _serverName ?? '—'),
                    _kv('地址', 'https://${cfg.host}:${cfg.port}'),
                    _kv('设备 ID', (cfg.deviceId ?? '').length >= 8 ? cfg.deviceId!.substring(0, 8) : '—'),
                    _kv('故障信息记录人员', _deviceNameCtrl.text),
                    _kv('证书指纹', (cfg.certFingerprint ?? '').length >= 16 ? cfg.certFingerprint!.substring(0, 16).toUpperCase() : '—'),
                    _kv('主数据版本', 'v$_configVersion'),
                    _kv('上次同步', _lastSync == null ? '从未' : fmtDateTime(parseIso(_lastSync))),
                    const Padding(
                      padding: EdgeInsets.only(top: 4),
                      child: Text('配对信息长期保留：WiFi 断开重连后无需重新输入配对码；若服务器 IP 变化，APP 在启动、下拉刷新、上传或检查状态时会自动找回，也可点下方“找回服务器”手动找回。', style: TextStyle(fontSize: 12, color: Colors.grey)),
                    ),
                    const SizedBox(height: 8),
                    FilledButton.icon(
                      onPressed: _runUpload,
                      icon: const Icon(Icons.cloud_upload_outlined),
                      label: Text('上传待传记录（$_pendingCount）'),
                    ),
                    const SizedBox(height: 6),
                    OutlinedButton.icon(
                      onPressed: _pairing ? null : _relocatePaired,
                      icon: const Icon(Icons.refresh_outlined),
                      label: const Text('找回服务器（保留配对，无需配对码）'),
                    ),
                    const SizedBox(height: 6),
                    OutlinedButton.icon(
                      onPressed: _checkServerStatus,
                      icon: const Icon(Icons.wifi_find_outlined),
                      label: const Text('检查服务器状态（手动）'),
                    ),
                  ],
                  if (_pairTarget == null)
                    Padding(
                      padding: const EdgeInsets.only(top: 6),
                      child: Row(children: [
                        Expanded(child: TextField(controller: _deviceNameCtrl, decoration: const InputDecoration(labelText: '故障信息记录人员（例如：记录人员 - 张三）'), onChanged: (v) async { await AppDb.instance.setSetting('device_nickname', v.trim()); })),
                      ]),
                    ),
                ],
              ),
            ),
          ],
        ),
      ),
    );
  }

  Widget _scanResultCard(ScanResult r) {
    final reasons = <String>[];
    if (r.candidates.isEmpty) {
      reasons.add('已扫描范围：${r.ip}/${r.prefix}（共 ${r.total} 个地址，已检查 ${r.checked}），耗时 ${(r.elapsedMs / 1000).toStringAsFixed(1)} 秒');
      reasons.add('常见原因：Windows 防火墙未放行端口、WiFi AP 开启客户端隔离、手机与服务器在不同网段、服务未启动、端口填写不一致（默认 17860）');
      reasons.add('可让管理员在服务端 PC 探针面板查看 IP 与端口，然后在上方“手动兜底”输入 IP 连接。');
    }
    return _card(
      title: '扫描完成（${(r.elapsedMs / 1000).toStringAsFixed(1)} 秒）',
      child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
        if (r.candidates.isEmpty) ...[
          const Text('未找到服务端', style: TextStyle(fontWeight: FontWeight.w600)), const SizedBox(height: 4),
          for (final t in reasons) Padding(padding: const EdgeInsets.only(bottom: 4), child: Text(t, style: const TextStyle(fontSize: 12, color: Colors.grey))),
          const SizedBox(height: 6),
          OutlinedButton.icon(onPressed: _scanning || !_wifi ? null : _startScan, icon: const Icon(Icons.refresh), label: const Text('重新扫描')),
        ] else
          Text('发现 ${r.candidates.length} 个服务端：已配对的服务器可直接连接，无需配对码；新服务器需输入配对码。', style: const TextStyle(fontSize: 12, color: Colors.grey)),
      ]),
    );
  }

  Widget _pairCard() {
    final t = _pairTarget!;
    return _card(
      title: '配对 · ${t.serverName}',
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Text('${t.host}:${t.port} · 版本 ${t.appVersion} · 服务器 ID ${t.serverId}', style: const TextStyle(fontSize: 12, color: Colors.grey)),
          const SizedBox(height: 6),
          Text('证书指纹短码：$_pairFingerprintShort（请与 PC 探针面板显示核对）', style: const TextStyle(fontSize: 12, fontWeight: FontWeight.w600)),
          const SizedBox(height: 8),
          TextField(controller: _deviceNameCtrl, decoration: const InputDecoration(labelText: '故障信息记录人员（例如：记录人员 - 张三）')),
          const SizedBox(height: 8),
          TextField(
            controller: _pairCodeCtrl,
            keyboardType: TextInputType.number,
            maxLength: 6,
            style: const TextStyle(fontSize: 26, letterSpacing: 8, fontWeight: FontWeight.w700),
            textAlign: TextAlign.center,
            decoration: const InputDecoration(labelText: '6 位配对码（在 PC 端生成，5 分钟内有效）'),
          ),
          if (_pairError != null) Padding(padding: const EdgeInsets.only(bottom: 6), child: Text(_pairError!, style: const TextStyle(color: Colors.red, fontSize: 13))),
          Row(children: [
            OutlinedButton(onPressed: _pairing ? null : () => setState(() { _pairTarget = null; _pairSucceeded = false; _pendingConfig = null; _pairError = null; }), child: Text(_pairSucceeded ? '关闭' : '取消')),
            const SizedBox(width: 8),
            Expanded(child: _pairSucceeded
                ? FilledButton(onPressed: _pairing ? null : () => _finishBootstrap(_pendingConfig!), child: Text(_pairing ? '拉取中…' : '重试拉取主数据'))
                : FilledButton(onPressed: _pairing ? null : _doPair, child: Text(_pairing ? '配对中…' : '配对并缓存主数据'))),
          ]),
        ],
      ),
    );
  }

  Widget _card({required String title, required Widget child}) => Card(
        child: Padding(
          padding: const EdgeInsets.all(12),
          child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Text(title, style: const TextStyle(fontWeight: FontWeight.w700, fontSize: 14)),
            const SizedBox(height: 8),
            child,
          ]),
        ),
      );

  Widget _kv(String k, String v, {Color? color}) => Padding(
        padding: const EdgeInsets.symmetric(vertical: 2),
        child: Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
          SizedBox(width: 100, child: Text(k, style: const TextStyle(fontSize: 12, color: Colors.grey))),
          Expanded(child: Text(v, style: TextStyle(fontSize: 13, color: color))),
        ]),
      );
}

class UploadTaskPage extends StatefulWidget {
  final void Function(List<UploadItemResult> results) onFinished;
  const UploadTaskPage({super.key, required this.onFinished});
  @override
  State<UploadTaskPage> createState() => _UploadTaskPageState();
}

class _UploadTaskPageState extends State<UploadTaskPage> {
  final List<UploadItemResult> _results = [];
  bool _done = false;
  bool _cancelled = false;

  @override
  void initState() {
    super.initState();
    UploadService.instance.done.addListener(_refresh);
    UploadService.instance.total.addListener(_refresh);
    UploadService.instance.currentLabel.addListener(_refresh);
    UploadService.instance.running.addListener(_refresh);
    _start();
  }

  @override
  void dispose() {
    UploadService.instance.done.removeListener(_refresh);
    UploadService.instance.total.removeListener(_refresh);
    UploadService.instance.currentLabel.removeListener(_refresh);
    UploadService.instance.running.removeListener(_refresh);
    super.dispose();
  }

  void _refresh() {
    if (mounted) setState(() {});
  }

  Future<void> _start() async {
    final res = await UploadService.instance.runUpload(onItem: (r) {
      if (mounted) setState(() => _results.add(r));
    });
    if (mounted) setState(() { _done = true; });
    widget.onFinished(res);
  }

  @override
  Widget build(BuildContext context) {
    final total = UploadService.instance.total.value;
    final done = UploadService.instance.done.value;
    return Scaffold(
      appBar: AppBar(title: const Text('上传任务')),
      body: Padding(
        padding: const EdgeInsets.all(14),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            if (!_done) ...[
              Text('正在上传 $done / $total', style: const TextStyle(fontWeight: FontWeight.w600, fontSize: 15)),
              const SizedBox(height: 8),
              LinearProgressIndicator(value: total == 0 ? null : done / total),
              const SizedBox(height: 6),
              Text(UploadService.instance.currentLabel.value, style: const TextStyle(fontSize: 12, color: Colors.grey)),
              const SizedBox(height: 12),
              OutlinedButton.icon(
                onPressed: _cancelled ? null : () { _cancelled = true; UploadService.instance.cancel(); setState(() {}); },
                icon: const Icon(Icons.cancel_outlined),
                label: Text(_cancelled ? '正在取消…' : '取消上传'),
              ),
            ] else
              Padding(
                padding: const EdgeInsets.symmetric(vertical: 16),
                child: Text(_results.isEmpty ? '没有待上传记录' : '上传完成', style: TextStyle(fontWeight: _results.isEmpty ? FontWeight.w500 : FontWeight.w700, fontSize: 16)),
              ),
            const SizedBox(height: 10),
            Expanded(
              child: ListView(children: _results.map((r) {
                final color = r.status == 'success' ? const Color(0xFF14532D) : (r.status == 'conflict' ? const Color(0xFF92400E) : const Color(0xFF991B1B));
                final bg = r.status == 'success' ? const Color(0xFFDFF5E4) : (r.status == 'conflict' ? const Color(0xFFFFF1D6) : const Color(0xFFFDE8E8));
                final label = r.status == 'success' ? '成功' : (r.status == 'conflict' ? '冲突' : '失败');
                return Card(
                  child: ListTile(
                    dense: true,
                    leading: Container(padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 3), decoration: BoxDecoration(color: bg, borderRadius: BorderRadius.circular(10)), child: Text(label, style: TextStyle(color: color, fontSize: 12, fontWeight: FontWeight.w600))),
                    title: Text(r.recordId.length >= 8 ? r.recordId.substring(0, 8) : r.recordId, style: const TextStyle(fontSize: 13, fontFamily: 'monospace')),
                    subtitle: Text(r.message, style: const TextStyle(fontSize: 12)),
                  ),
                );
              }).toList()),
            ),
            if (_done)
              SizedBox(
                width: double.infinity,
                child: FilledButton(onPressed: () => Navigator.of(context).pop(), child: const Text('返回服务器页')),
              ),
          ],
        ),
      ),
    );
  }
}

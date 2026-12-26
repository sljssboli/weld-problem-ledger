import 'dart:convert';
import 'dart:io';

import 'package:flutter/material.dart';

import '../data/config_repository.dart';
import '../data/db.dart';
import '../data/preview_bus.dart';
import '../globals.dart';
import '../models/util.dart';
import '../services/api_client.dart';
import '../services/app_update_service.dart';

class SettingsScreen extends StatefulWidget {
  const SettingsScreen({super.key});
  @override
  State<SettingsScreen> createState() => _SettingsScreenState();
}

class _SettingsScreenState extends State<SettingsScreen> {
  String _nickname = '';
  String _quality = 'hd';
  String? _serverName;
  String? _serverHost;
  int _serverPort = 17860;
  int _photoBytes = 0;
  int _photoCount = 0;
  int _pendingCount = 0;
  int _syncedPhotoCount = 0;
  bool _loading = true;
  bool _updateChecking = false;
  AppUpdateResult? _update;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    final n = await AppDb.instance.getSetting('device_nickname');
    final q = await AppDb.instance.getSetting('photo_quality');
    final cfgRaw = await AppDb.instance.getSetting('server_config');
    String? sName; String? sHost; int sPort = 17860;
    if (cfgRaw != null && cfgRaw.isNotEmpty) {
      try {
        final m = jsonDecode(cfgRaw) as Map<String, dynamic>;
        sName = m['server_name'] as String?;
        sHost = m['host'] as String?;
        sPort = (m['port'] as int?) ?? 17860;
      } catch (_) {}
    }
    final bytes = await AppDb.instance.totalPhotoBytes();
    final count = await AppDb.instance.countPhotos();
    final pending = (await AppDb.instance.listRecords()).where((r) => r['deleted'] != 1 && r['status'] != 'draft' && r['sync_status'] != 'synced' && r['sync_status'] != 'conflict').length;
    // 统计已同步记录的照片
    int syncedPhotos = 0;
    final rows = await AppDb.instance.listRecords();
    for (final r in rows) {
      if (r['sync_status'] == 'synced') {
        syncedPhotos += (await AppDb.instance.listPhotos(r['id'] as String)).length;
      }
    }
    if (!mounted) return;
    final normalizedNickname = (n == null || n.isEmpty || n == legacyDefaultDeviceOperator) ? defaultDeviceOperator : n;
    if (n != normalizedNickname) {
      await AppDb.instance.setSetting('device_nickname', normalizedNickname);
    }
    if (!mounted) return;
    setState(() {
      _nickname = normalizedNickname;
      _quality = q ?? 'hd';
      _serverName = sName;
      _serverHost = sHost;
      _serverPort = sPort;
      _photoBytes = bytes;
      _photoCount = count;
      _pendingCount = pending;
      _syncedPhotoCount = syncedPhotos;
      _loading = false;
    });
  }

  void _snack(String msg) {
    if (!mounted) return;
    ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(msg)));
  }

  Future<void> _checkUpdate() async {
    setState(() => _updateChecking = true);
    try {
      final res = await AppUpdateService.instance.check(refresh: true, throwOnError: true);
      if (!mounted || res == null) return;
      setState(() => _update = res);
      if (res.hasUpdate) {
        await showUpdateDialog(context, res);
      } else if (res.error != null && res.error!.isNotEmpty) {
        _snack('检查更新失败：${res.error}');
      } else {
        _snack('当前已是最新版本 v$appVersion');
      }
    } catch (_) {
      _snack('检查更新失败：无法连接服务器（请确认已配对且服务端在线）');
    } finally {
      if (mounted) setState(() => _updateChecking = false);
    }
  }

  String _mb(int bytes) {
    if (bytes >= 1024 * 1024 * 1024) return '${(bytes / 1024 / 1024 / 1024).toStringAsFixed(2)} GB';
    if (bytes >= 1024 * 1024) return '${(bytes / 1024 / 1024).toStringAsFixed(1)} MB';
    if (bytes >= 1024) return '${(bytes / 1024).toStringAsFixed(0)} KB';
    return '$bytes B';
  }

  Future<void> _leaveServer() async {
    final ok = await showDialog<bool>(context: context, builder: (c) => AlertDialog(
      title: const Text('退出当前服务器'),
      content: const Text('退出不会删除本地记录。退出后无法上传，再次使用需要重新配对（服务端在线时）。确定退出？'),
      actions: [
        TextButton(onPressed: () => Navigator.of(c).pop(false), child: const Text('取消')),
        FilledButton(onPressed: () => Navigator.of(c).pop(true), child: const Text('确认退出')),
      ],
    ));
    if (ok != true) return;
    await ApiClient.instance.clearToken();
    await ConfigRepository.instance.leaveServer();
    await AppDb.instance.clearMasterCache();
    await PreviewBus.reload();
    _snack('已退出当前服务器；本地记录保持不变。');
    await _load();
  }

  Future<void> _clearSyncedPhotos() async {
    if (_syncedPhotoCount == 0) { _snack('没有可清理的已同步照片'); return; }
    final ok = await showDialog<bool>(context: context, builder: (c) => AlertDialog(
      title: const Text('清理已同步照片'),
      content: Text('将删除本机 $_syncedPhotoCount 张已同步记录的照片文件以节省空间。\n\n请确认“服务端已有副本”；清理后这些记录在本机将不再显示照片，但服务端照片不受影响。\n\n此操作不可恢复。'),
      actions: [
        TextButton(onPressed: () => Navigator.of(c).pop(false), child: const Text('取消')),
        FilledButton(onPressed: () => Navigator.of(c).pop(true), child: const Text('我确认服务端已有副本，清理')),
      ],
    ));
    if (ok != true) return;
    final rows = await AppDb.instance.listRecords();
    var removed = 0;
    for (final r in rows) {
      if (r['sync_status'] != 'synced') continue;
      final id = r['id'] as String;
      final ph = await AppDb.instance.listPhotos(id);
      for (final p0 in ph) {
        final filePath = p0['file_path'] as String? ?? '';
        if (filePath.isEmpty) continue;
        final f = File(filePath);
        if (await f.exists()) {
          await f.delete();
          removed++;
        }
      }
      // 保留元数据（sha256 等），仅文件删除；已同步记录仍可查看服务端
      await AppDb.instance.replacePhotos(id, ph.map((e) => ({...Map<String, dynamic>.from(e), 'file_path': ''})).toList());
    }
    _snack('已清理 $removed 张已同步照片文件');
    await _load();
  }

  @override
  Widget build(BuildContext context) {
    return Scaffold(
      appBar: AppBar(title: const Text('设置')),
      body: _loading
          ? const Center(child: CircularProgressIndicator())
          : ListView(
              padding: const EdgeInsets.fromLTRB(14, 12, 14, 40),
              children: [
                Card(
                  child: Padding(
                    padding: const EdgeInsets.all(12),
                    child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                      const Text('设备', style: TextStyle(fontWeight: FontWeight.w700)),
                      const SizedBox(height: 8),
                      TextFormField(
                        initialValue: _nickname,
                        decoration: const InputDecoration(labelText: '故障信息记录人员（记录人标签默认使用）'),
                        onChanged: (v) async {
                          _nickname = v.trim();
                          await AppDb.instance.setSetting('device_nickname', _nickname);
                          await AppDb.instance.setSetting('operator_label', _nickname);
                        },
                      ),
                      const SizedBox(height: 8),
                      const Text('照片清晰度', style: TextStyle(fontSize: 12, color: Colors.grey)),
                      const SizedBox(height: 4),
                      SegmentedButton<String>(
                        segments: const [
                          ButtonSegment(value: 'hd', label: Text('高清（≤2560px, JPEG 85）')),
                          ButtonSegment(value: 'original', label: Text('原图上传')),
                        ],
                        selected: {_quality},
                        onSelectionChanged: (s) async {
                          setState(() => _quality = s.first);
                          await AppDb.instance.setSetting('photo_quality', _quality);
                        },
                      ),
                    ]),
                  ),
                ),
                const SizedBox(height: 8),
                Card(
                  child: Padding(
                    padding: const EdgeInsets.all(12),
                    child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                      const Text('当前服务器', style: TextStyle(fontWeight: FontWeight.w700)),
                      const SizedBox(height: 8),
                      if (_serverName == null)
                        const Text('未配对服务器（记录、导出、卡片仍可离线使用）', style: TextStyle(fontSize: 13, color: Colors.grey))
                      else ...[
                        Text('$_serverName · https://$_serverHost:$_serverPort', style: const TextStyle(fontSize: 13)),
                        const SizedBox(height: 8),
                        OutlinedButton.icon(onPressed: _leaveServer, icon: const Icon(Icons.logout), label: const Text('退出当前服务器（不删除本地记录）')),
                      ],
                    ]),
                  ),
                ),
                const SizedBox(height: 8),
                Card(
                  child: Padding(
                    padding: const EdgeInsets.all(12),
                    child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                      const Text('本地存储', style: TextStyle(fontWeight: FontWeight.w700)),
                      const SizedBox(height: 8),
                      Text('照片：$_photoCount 张，占用 ${_mb(_photoBytes)}', style: const TextStyle(fontSize: 13)),
                      Text('待上传记录：$_pendingCount 条', style: const TextStyle(fontSize: 13)),
                      Text('已同步记录的照片：$_syncedPhotoCount 张', style: const TextStyle(fontSize: 13)),
                      const SizedBox(height: 8),
                      OutlinedButton.icon(onPressed: _clearSyncedPhotos, icon: const Icon(Icons.cleaning_services_outlined), label: const Text('清理已同步照片')),
                      const SizedBox(height: 6),
                      const Text('照片默认不自动删除；清理前必须再次确认“服务端已有副本”。', style: TextStyle(fontSize: 12, color: Colors.grey)),
                    ]),
                  ),
                ),
                const SizedBox(height: 8),
                Card(
                  child: Padding(
                    padding: const EdgeInsets.all(12),
                    child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                      const Text('关于', style: TextStyle(fontWeight: FontWeight.w700)),
                      const SizedBox(height: 8),
                      const Text('焊装现场问题台账 · Android 离线版 v$appVersion', style: TextStyle(fontSize: 13)),
                      if (_update != null) ...[
                        const SizedBox(height: 4),
                        Text(
                          _update!.hasUpdate
                              ? '发现新版本 v${_update!.latestVersion}（当前 v$appVersion）'
                              : (_update!.error != null && _update!.error!.isNotEmpty
                                  ? '检查更新失败：${_update!.error}'
                                  : '当前已是最新版本'),
                          style: TextStyle(
                            fontSize: 12,
                            color: _update!.hasUpdate ? Colors.deepOrange : Colors.grey,
                            fontWeight: _update!.hasUpdate ? FontWeight.w600 : FontWeight.normal,
                          ),
                        ),
                      ],
                      const SizedBox(height: 8),
                      OutlinedButton.icon(
                        onPressed: _updateChecking ? null : _checkUpdate,
                        icon: const Icon(Icons.system_update_outlined),
                        label: Text(_updateChecking ? '检查更新中…' : '检查更新'),
                      ),
                      const SizedBox(height: 6),
                      const Text('更新检查经局域网服务端代理查询 GitHub 发布信息（启动时及每 6 小时自动检查一次，失败静默，不影响离线使用）。', style: TextStyle(fontSize: 12, color: Colors.grey)),
                      const SizedBox(height: 4),
                      const Text('仅上传到服务端后的数据可恢复；未上传数据会随卸载丢失。请在交班前完成上传或使用“导出本机台账”留存。', style: TextStyle(fontSize: 12, color: Colors.grey)),
                      const SizedBox(height: 4),
                      const Text('除更新检查外，应用不注册后台扫描或自动同步：只有点击“查找服务器”“检查服务器状态”“上传待传记录”时才联网。', style: TextStyle(fontSize: 12, color: Colors.grey)),
                    ]),
                  ),
                ),
              ],
            ),
    );
  }
}

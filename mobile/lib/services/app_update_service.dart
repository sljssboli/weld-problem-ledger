import 'dart:async';

import 'package:flutter/material.dart';
import 'package:flutter/services.dart';

import '../data/config_repository.dart';
import '../data/db.dart';
import '../globals.dart';
import 'api_client.dart';
import 'server_relocator.dart';

class AppUpdateResult {
  final String currentVersion;
  final String? latestVersion;
  final bool hasUpdate;
  final String? releaseName;
  final String? releaseNotes;
  final String? publishedAt;
  final String? releaseUrl;
  final String? downloadUrl;
  final String? checkedAt;
  final String? error;
  final bool enabled;

  AppUpdateResult({
    required this.currentVersion,
    required this.latestVersion,
    required this.hasUpdate,
    required this.releaseName,
    required this.releaseNotes,
    required this.publishedAt,
    required this.releaseUrl,
    required this.downloadUrl,
    required this.checkedAt,
    required this.error,
    required this.enabled,
  });

  factory AppUpdateResult.fromJson(Map<String, dynamic> m) => AppUpdateResult(
        currentVersion: (m['current_version'] as String?) ?? appVersion,
        latestVersion: m['latest_version'] as String?,
        hasUpdate: m['has_update'] == true,
        releaseName: m['release_name'] as String?,
        releaseNotes: m['release_notes'] as String?,
        publishedAt: m['published_at'] as String?,
        releaseUrl: m['release_url'] as String?,
        downloadUrl: (m['download_url'] as String?) ?? (m['android_download_url'] as String?),
        checkedAt: m['checked_at'] as String?,
        error: m['error'] as String?,
        enabled: m['enabled'] != false,
      );
}

/// 更新提示：手机端只访问局域网服务端的 /api/v1/app-update（服务端代理 GitHub Releases），
/// 失败静默；自动检查在 APP 启动与每 6 小时执行一次，也可在“设置 → 检查更新”手动触发。
class AppUpdateService {
  AppUpdateService._();
  static final AppUpdateService instance = AppUpdateService._();
  static const _channel = MethodChannel('com.weldledger/system');
  static const _dismissedKey = 'update_dismissed_version';

  Future<AppUpdateResult?> check({bool refresh = false, bool throwOnError = false}) async {
    try {
      final m = await ServerRelocator.instance.runWithRelocate(() => ApiClient.instance.appUpdate(refresh: refresh));
      return AppUpdateResult.fromJson(m);
    } catch (e) {
      if (throwOnError) rethrow;
      return null;
    }
  }

  /// 启动/定时自动检查：未配对不检查；同一版本被“忽略此版本”后不再自动弹出。
  Future<void> autoCheck() async {
    final cfg = ConfigRepository.instance.config;
    if (cfg.host == null) return;
    final res = await check(refresh: false);
    if (res == null || !res.hasUpdate || res.latestVersion == null) return;
    final dismissed = await AppDb.instance.getSetting(_dismissedKey);
    if (dismissed == res.latestVersion) return;
    final ctx = navigatorKey.currentContext;
    if (ctx == null || !ctx.mounted) return;
    await showUpdateDialog(ctx, res, auto: true);
  }

  Future<bool> openUrl(String url) async {
    try {
      final ok = await _channel.invokeMethod<bool>('openUrl', {'url': url});
      return ok == true;
    } catch (_) {
      return false;
    }
  }

  Future<void> copyUrl(String url) => Clipboard.setData(ClipboardData(text: url));
}

Future<void> showUpdateDialog(BuildContext context, AppUpdateResult res, {bool auto = false}) async {
  final notes = (res.releaseNotes ?? '').trim();
  final url = (res.downloadUrl ?? res.releaseUrl ?? '').trim();
  final action = await showDialog<String>(
    context: context,
    builder: (c) => AlertDialog(
      title: Text(res.hasUpdate ? '发现新版本 v${res.latestVersion ?? ''}' : '检查更新'),
      content: SingleChildScrollView(
        child: Column(
          mainAxisSize: MainAxisSize.min,
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Text('当前版本 v${res.currentVersion}', style: const TextStyle(fontSize: 12, color: Colors.grey)),
            if (res.error != null && res.error!.isNotEmpty) ...[
              const SizedBox(height: 8),
              Text(res.error!, style: const TextStyle(fontSize: 12, color: Colors.deepOrange)),
            ],
            const SizedBox(height: 8),
            Text(notes.isEmpty ? '（该版本未填写更新说明）' : notes, style: const TextStyle(fontSize: 13, height: 1.5)),
            const SizedBox(height: 8),
            const Text('点击“下载更新”将打开浏览器下载 APK，下载完成后安装即可覆盖旧版本（同一签名证书）。',
                style: TextStyle(fontSize: 12, color: Colors.grey)),
          ],
        ),
      ),
      actions: [
        if (auto)
          TextButton(onPressed: () => Navigator.of(c).pop('dismiss'), child: const Text('忽略此版本')),
        TextButton(onPressed: () => Navigator.of(c).pop('later'), child: const Text('稍后')),
        if (url.isNotEmpty)
          FilledButton(
            onPressed: () => Navigator.of(c).pop('download'),
            child: const Text('下载更新'),
          ),
      ],
    ),
  );
  if (action == 'dismiss' && res.latestVersion != null) {
    await AppDb.instance.setSetting(AppUpdateService._dismissedKey, res.latestVersion!);
  } else if (action == 'download' && url.isNotEmpty) {
    final ok = await AppUpdateService.instance.openUrl(url);
    if (!ok) {
      await AppUpdateService.instance.copyUrl(url);
      if (context.mounted) {
        ScaffoldMessenger.of(context).showSnackBar(const SnackBar(content: Text('无法打开浏览器，已复制下载链接')));
      }
    }
  }
}

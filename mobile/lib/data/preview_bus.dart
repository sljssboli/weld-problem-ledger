import '../services/api_client.dart';
import 'config_repository.dart';
import 'db.dart';
import 'master_cache.dart';

enum MasterSyncStatus { notPaired, unchanged, updated, failed }

class MasterSyncResult {
  final MasterSyncStatus status;
  final int version;
  final String? errorCode;
  final String? errorMessage;
  const MasterSyncResult(this.status, this.version, {this.errorCode, this.errorMessage});
}

/// 全局主数据缓存，供列表和表单预览班次使用。
class PreviewBus {
  static MasterCache? cache;

  static Future<void> reload() async {
    cache = await MasterCache.load();
  }

  /// 联网核对服务端主数据版本（presence）：版本变化时自动拉取 bootstrap 并刷新本地缓存。
  /// 服务端改线体名称/问题归属等后，手机端在启动、回到前台、下拉刷新或点“检查服务器状态”时即可同步；
  /// 未配对或离线时静默返回 failed，不影响离线使用。
  static Future<MasterSyncResult> refreshIfChanged() async {
    final cfg = ConfigRepository.instance.config;
    final localVersion = cfg.configVersion;
    if (!cfg.isPaired) return MasterSyncResult(MasterSyncStatus.notPaired, localVersion);
    try {
      final presence = await ApiClient.instance.presence();
      final serverVersion = presence['config_version'] as int? ?? 0;
      if (serverVersion == localVersion) {
        if (cache == null) await reload();
        return MasterSyncResult(MasterSyncStatus.unchanged, serverVersion);
      }
      final boot = await ApiClient.instance.bootstrap();
      await AppDb.instance.setMasterCache(boot);
      await reload();
      final newVersion = (boot['config_version'] as int?) ?? serverVersion;
      cfg.configVersion = newVersion;
      await ConfigRepository.instance.saveConfig(cfg);
      await ConfigRepository.instance.reload();
      await AppDb.instance.notifyChanged();
      return MasterSyncResult(MasterSyncStatus.updated, newVersion);
    } on ApiException catch (e) {
      return MasterSyncResult(MasterSyncStatus.failed, localVersion, errorCode: e.code, errorMessage: e.message);
    } catch (e) {
      return MasterSyncResult(MasterSyncStatus.failed, localVersion, errorMessage: '$e');
    }
  }
}

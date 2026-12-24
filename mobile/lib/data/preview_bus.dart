import 'master_cache.dart';

/// 全局主数据缓存，供列表和表单预览班次使用。
class PreviewBus {
  static MasterCache? cache;

  static Future<void> reload() async {
    cache = await MasterCache.load();
  }
}

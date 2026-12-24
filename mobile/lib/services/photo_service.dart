import 'dart:io';
import 'dart:typed_data';

import 'package:crypto/crypto.dart' as crypto;
import 'package:image/image.dart' as img;
import 'package:path/path.dart' as p;
import 'package:path_provider/path_provider.dart';

import '../data/config_repository.dart';
import '../models/models.dart';
import '../models/util.dart';

/// 照片处理：保存上传版本（最长边 2560px、JPEG 85；可切换原图），计算 SHA-256。
class PhotoService {
  PhotoService._();
  static final PhotoService _instance = PhotoService._();
  static PhotoService get instance => _instance;

  Future<Directory> _photosDir() async {
    final base = await getApplicationDocumentsDirectory();
    final dir = Directory(p.join(base.path, 'photos'));
    if (!await dir.exists()) await dir.create(recursive: true);
    return dir;
  }

  Future<Directory> cardsCacheDir() async {
    final base = await getApplicationCacheDirectory();
    final dir = Directory(p.join(base.path, 'cards'));
    if (!await dir.exists()) await dir.create(recursive: true);
    return dir;
  }

  /// 处理相机/相册图片：按设置压缩或保留原图，写入 APP 私有目录，返回照片元数据。
  Future<PhotoMeta> saveNewPhoto(Uint8List rawBytes, {String source = 'camera'}) async {
    final quality = await ConfigRepository.instance.getPhotoQuality();
    var bytes = rawBytes;
    if (quality != 'original') {
      final decoded = img.decodeImage(rawBytes);
      if (decoded != null) {
        var image = decoded;
        const maxEdge = 2560;
        final longest = image.width > image.height ? image.width : image.height;
        if (longest > maxEdge) {
          final scale = maxEdge / longest;
          image = img.copyResize(
            image,
            width: (image.width * scale).round(),
            height: (image.height * scale).round(),
            interpolation: img.Interpolation.average,
          );
        }
        bytes = Uint8List.fromList(img.encodeJpg(image, quality: 85));
      }
    }
    final dir = await _photosDir();
    final id = uuidV4();
    final path = p.join(dir.path, '$id.jpg');
    await File(path).writeAsBytes(bytes, flush: true);
    return PhotoMeta(
      id: id,
      filePath: path,
      sha256: sha256OfBytes(bytes),
      sizeBytes: bytes.length,
      capturedAt: DateTime.now(),
      source: source,
      sortOrder: 0,
    );
  }

  Future<Uint8List?> readBytes(PhotoMeta photo) async {
    try {
      final f = File(photo.filePath);
      if (await f.exists()) return await f.readAsBytes();
    } catch (_) {
      // ignore
    }
    return null;
  }

  Future<void> deleteFile(String path) async {
    try {
      final f = File(path);
      if (await f.exists()) await f.delete();
    } catch (_) {
      // ignore
    }
  }

  Future<int> dirSize(Directory dir) async {
    if (!await dir.exists()) return 0;
    var total = 0;
    await for (final e in dir.list(recursive: true)) {
      if (e is File) total += await e.length();
    }
    return total;
  }
}

String sha256OfBytes(Uint8List bytes) => crypto.sha256.convert(bytes).toString();

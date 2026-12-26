import 'dart:async';
import 'dart:io';

import 'package:crypto/crypto.dart' as crypto;
import 'package:dio/dio.dart';
import 'package:dio/io.dart';
import 'package:flutter_secure_storage/flutter_secure_storage.dart';

import '../data/config_repository.dart';
import '../globals.dart';
import '../models/models.dart';
import '../models/util.dart';

class ApiException implements Exception {
  final int? statusCode;
  final String code;
  final String message;
  final Map<String, dynamic>? details;
  ApiException(this.code, this.message, {this.statusCode, this.details});
  @override
  String toString() => '$message（$code）';
}

/// 与局域网服务端的 HTTPS 通信。证书指纹固定：只信任已配对服务器的自签证书。
class ApiClient {
  ApiClient._();
  static final ApiClient instance = ApiClient._();

  final FlutterSecureStorage _secure = const FlutterSecureStorage();

  Dio _createDio(String host, int port, {String? pinnedFingerprint, bool acceptAnyDuringPairing = false, void Function(String fingerprint)? onCertificateSeen}) {
    final dio = Dio(BaseOptions(
      baseUrl: 'https://$host:$port',
      connectTimeout: const Duration(seconds: 4),
      receiveTimeout: const Duration(seconds: 20),
      sendTimeout: const Duration(seconds: 120),
      validateStatus: (s) => s != null && s < 500,
    ));
    dio.httpClientAdapter = IOHttpClientAdapter(
      createHttpClient: () {
        final client = HttpClient();
        client.connectionTimeout = const Duration(seconds: 4);
        client.badCertificateCallback = (cert, host, port) {
          final fp = fingerprintOfDer(cert.der);
          onCertificateSeen?.call(fp);
          if (acceptAnyDuringPairing) return true;
          if (pinnedFingerprint == null || pinnedFingerprint.isEmpty) return false;
          return fp.toLowerCase() == pinnedFingerprint.toLowerCase();
        };
        return client;
      },
    );
    return dio;
  }

  static String fingerprintOfDer(List<int> der) {
    final digest = crypto.sha256.convert(der);
    return digest.toString().toLowerCase();
  }

  Future<String?> _loadStoredToken() async {
    // 以应用数据库中的令牌为准（每次配对成功都会同步写入），安全存储作为兜底，避免读到旧令牌。
    final local = await ConfigRepository.instance.restoreToken();
    if (local != null && local.isNotEmpty) return local;
    try {
      final t = await _secure.read(key: 'device_token');
      if (t != null && t.isNotEmpty) return t;
    } catch (_) {
      // ignore
    }
    return null;
  }

  Future<void> _storeToken(String token) async {
    try {
      await _secure.write(key: 'device_token', value: token);
    } catch (_) {
      // ignore
    }
    await ConfigRepository.instance.saveToken(token);
  }

  Future<void> clearToken() async {
    try {
      await _secure.delete(key: 'device_token');
    } catch (_) {
      // ignore
    }
    await ConfigRepository.instance.saveToken(null);
  }

  /// 探针：扫描阶段不发送任何凭据，但会记录 TLS 握手时实际看到的证书指纹，
  /// 并要求与服务端探针响应中声明的 cert_fingerprint 一致，得到可供后续配对固定（pin）的指纹。
  Future<Map<String, dynamic>?> probe(String host, int port, {Duration timeout = const Duration(seconds: 3)}) async {
    String? seenFingerprint;
    final dio = _createDio(host, port, acceptAnyDuringPairing: true, onCertificateSeen: (fp) => seenFingerprint ??= fp);
    try {
      final resp = await dio.get('/api/v1/probe', options: Options(receiveTimeout: timeout, sendTimeout: timeout));
      if (resp.statusCode == 200 && resp.data is Map) {
        final map = Map<String, dynamic>.from(resp.data as Map);
        if (map['service'] != 'weld-problem-ledger') return null;
        final declared = ((map['cert_fingerprint'] as String?) ?? '').toLowerCase();
        final seen = seenFingerprint?.toLowerCase() ?? '';
        if (declared.isNotEmpty && seen.isNotEmpty && declared != seen) {
          return null; // 响应声明的指纹与握手证书不一致，拒绝该候选
        }
        final verified = declared.isNotEmpty ? declared : seen;
        if (verified.isEmpty) return null; // 没有可用指纹，无法安全配对
        map['cert_fingerprint'] = verified;
        return map;
      }
      return null;
    } catch (_) {
      return null;
    }
  }

  /// 配对：用配对码换取设备令牌；同时固定服务器证书指纹。
  Future<Map<String, dynamic>> pair({
    required String host,
    required int port,
    required String pairingCode,
    required String deviceName,
    required String platform,
    required String appVersion,
    required String certFingerprint,
  }) async {
    if (certFingerprint.isEmpty) {
      throw ApiException('CERT_CHANGED', '缺少服务器证书指纹，无法校验服务器身份，请重新扫描服务器后再配对。');
    }
    // 配对请求必须固定到探针已核验的证书指纹上，防止配对码/设备令牌在握手阶段被中间人截取
    final dio = _createDio(host, port, pinnedFingerprint: certFingerprint);
    try {
      final resp = await dio.post('/api/v1/pair', data: {
        'pairing_code': pairingCode,
        'device_name': deviceName,
        'platform': platform,
        'app_version': appVersion,
      });
      final data = resp.data is Map ? Map<String, dynamic>.from(resp.data as Map) : <String, dynamic>{};
      if (resp.statusCode == 200 && data['device_token'] != null) {
        await _storeToken(data['device_token'] as String);
        return data;
      }
      final err = _extractError(data, resp.statusCode);
      throw err;
    } on DioException catch (e) {
      throw _dioError(e);
    }
  }

  Future<Dio> _authedDio() async {
    final cfg = ConfigRepository.instance.config;
    final token = await _loadStoredToken();
    if (cfg.host == null || token == null || token.isEmpty) {
      throw ApiException('UNAUTHORIZED', '尚未配对服务器，请先在“服务器”页完成配对。');
    }
    final dio = _createDio(cfg.host!, cfg.port, pinnedFingerprint: cfg.certFingerprint);
    dio.options.headers['Authorization'] = 'Bearer $token';
    return dio;
  }

  Future<Map<String, dynamic>> _getJson(String path) async {
    final dio = await _authedDio();
    try {
      final resp = await dio.get(path);
      if (resp.statusCode == 200 && resp.data is Map) {
        return Map<String, dynamic>.from(resp.data as Map);
      }
      throw _extractError(resp.data is Map ? Map<String, dynamic>.from(resp.data as Map) : {}, resp.statusCode);
    } on DioException catch (e) {
      throw _dioError(e);
    }
  }

  Future<Map<String, dynamic>> presence() async {
    final dio = await _authedDio();
    try {
      final resp = await dio.post('/api/v1/presence', data: <String, dynamic>{});
      if (resp.statusCode == 200 && resp.data is Map) {
        return Map<String, dynamic>.from(resp.data as Map);
      }
      throw _extractError(resp.data is Map ? Map<String, dynamic>.from(resp.data as Map) : {}, resp.statusCode);
    } on DioException catch (e) {
      throw _dioError(e);
    }
  }

  Future<Map<String, dynamic>> bootstrap() async => normalizeMasterData(await _getJson('/api/v1/bootstrap'));

  /// 更新检查（经局域网服务端代理查询 GitHub Releases 缓存结果）。
  Future<Map<String, dynamic>> appUpdate({bool refresh = false}) async {
    final q = 'platform=android&current_version=${Uri.encodeQueryComponent(appVersion)}${refresh ? '&refresh=1' : ''}';
    return _getJson('/api/v1/app-update?$q');
  }

  Future<Map<String, dynamic>> getServerRecord(String id) => _getJson('/api/v1/records/$id');

  Future<void> uploadPhoto(String sha256, String filePath, {CancelToken? cancelToken}) async {
    final dio = await _authedDio();
    try {
      final bytes = await File(filePath).readAsBytes();
      final resp = await dio.put(
        '/api/v1/photos/$sha256',
        data: Stream.fromIterable([bytes]),
        options: Options(
          headers: {
            Headers.contentTypeHeader: 'application/octet-stream',
            Headers.contentLengthHeader: bytes.length,
          },
          sendTimeout: const Duration(seconds: 120),
        ),
        cancelToken: cancelToken,
      );
      if (resp.statusCode == 200) return;
      throw _extractError(resp.data is Map ? Map<String, dynamic>.from(resp.data as Map) : {}, resp.statusCode);
    } on DioException catch (e) {
      throw _dioError(e);
    }
  }

  Future<Map<String, dynamic>> submitRecord(RecordUploadPayload payload, {required String idempotencyKey, CancelToken? cancelToken}) async {
    final dio = await _authedDio();
    try {
      final resp = await dio.post(
        '/api/v1/records',
        data: payload.toJson(),
        options: Options(headers: {'Idempotency-Key': idempotencyKey, Headers.contentTypeHeader: 'application/json'}),
        cancelToken: cancelToken,
      );
      final data = resp.data is Map ? Map<String, dynamic>.from(resp.data as Map) : <String, dynamic>{};
      if (resp.statusCode == 200) return data;
      throw _extractError(data, resp.statusCode);
    } on DioException catch (e) {
      throw _dioError(e);
    }
  }

  Future<Map<String, dynamic>> softDeleteRecord(String id, int expectedVersion, String? reason) async {
    final dio = await _authedDio();
    try {
      final resp = await dio.delete('/api/v1/records/$id', data: {
        'expected_version': expectedVersion,
        'reason': reason ?? '手机端删除',
      });
      final data = resp.data is Map ? Map<String, dynamic>.from(resp.data as Map) : <String, dynamic>{};
      if (resp.statusCode == 200) return data;
      throw _extractError(data, resp.statusCode);
    } on DioException catch (e) {
      throw _dioError(e);
    }
  }

  ApiException _extractError(Map<String, dynamic> data, int? status) {
    final err = data['error'];
    if (err is Map) {
      final code = (err['code'] as String?) ?? 'INTERNAL_ERROR';
      final msg = (err['message'] as String?) ?? '服务端返回错误';
      final details = err['details'] is Map ? Map<String, dynamic>.from(err['details'] as Map) : null;
      return ApiException(code, msg, statusCode: status, details: details);
    }
    return ApiException('INTERNAL_ERROR', '服务端返回 HTTP $status', statusCode: status);
  }

  ApiException _dioError(DioException e) {
    switch (e.type) {
      case DioExceptionType.connectionTimeout:
      case DioExceptionType.receiveTimeout:
      case DioExceptionType.sendTimeout:
        return ApiException('TIMEOUT', '连接服务器超时，请确认服务端已启动、手机与服务器在同一 WiFi 网段且防火墙已放行端口。');
      case DioExceptionType.connectionError:
        return ApiException('CONNECTION_ERROR', '无法连接服务器，请检查 WiFi、服务器地址和端口。');
      case DioExceptionType.cancel:
        return ApiException('CANCELLED', '已取消');
      default:
        final msg = e.message ?? '';
        if (msg.toLowerCase().contains('certificate') || msg.toLowerCase().contains('handshake')) {
          return ApiException('CERT_CHANGED', '服务器证书指纹与配对时不一致（可能被替换或服务器重装），已拒绝连接，请管理员确认后重新配对。');
        }
        return ApiException('NETWORK_ERROR', '网络错误：$msg');
    }
  }
}

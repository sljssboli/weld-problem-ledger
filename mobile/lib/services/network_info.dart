import 'dart:async';
import 'dart:io';

import 'package:flutter/services.dart';

/// 原生通道：读取当前 WiFi/局域网 IPv4 与掩码（不申请定位权限，不读 WiFi 名称）。
class NetworkInfoService {
  static const MethodChannel _channel = MethodChannel('com.weldledger/netinfo');

  /// 返回 { wifi: bool, ip: String, prefix: int, gateway: String, isVpn: bool, names: [], interfaces: [] }
  Future<Map<String, dynamic>> currentNetwork() async {
    try {
      final result = await _channel.invokeMethod<Map>('getWifiNetwork');
      if (result != null) return Map<String, dynamic>.from(result);
    } catch (_) {
      // 原生通道不可用时退化为 Dart 侧检测
    }
    return _fallback();
  }

  Future<Map<String, dynamic>> _fallback() async {
    final interfaces = <Map<String, String>>[];
    String ip = '';
    try {
      for (final ni in await NetworkInterface.list(type: InternetAddressType.IPv4, includeLoopback: false)) {
        for (final addr in ni.addresses) {
          interfaces.add({'name': ni.name, 'ip': addr.address});
        }
        if (ip.isEmpty && ni.addresses.isNotEmpty) ip = ni.addresses.first.address;
      }
    } catch (_) {
      // ignore
    }
    final isPrivate = _isPrivate(ip);
    return {
      'wifi': isPrivate && ip.isNotEmpty,
      'ip': ip,
      'prefix': 24,
      'gateway': _guessGateway(ip),
      'isVpn': interfaces.any((e) => (e['name'] ?? '').toLowerCase().contains('tun') || (e['name'] ?? '').toLowerCase().contains('ppp')),
      'interfaces': interfaces,
    };
  }

  bool _isPrivate(String ip) {
    if (ip.isEmpty) return false;
    final parts = ip.split('.');
    if (parts.length != 4) return false;
    final a = int.tryParse(parts[0]) ?? -1;
    final b = int.tryParse(parts[1]) ?? -1;
    if (a == 10) return true;
    if (a == 192 && b == 168) return true;
    if (a == 172 && b >= 16 && b <= 31) return true;
    return false;
  }

  String _guessGateway(String ip) {
    final parts = ip.split('.');
    if (parts.length != 4) return '';
    return '${parts[0]}.${parts[1]}.${parts[2]}.1';
  }

  /// 生成候选扫描地址：前缀 >= 24 扫本机子网；前缀 < 24 只扫本机 /24（若网关不在同 /24 额外加入网关所在 /24）；上限 512。
  List<String> candidates({required String ip, required int prefix, required String gateway}) {
    final octets = ip.split('.');
    if (octets.length != 4) return const [];
    final a = int.parse(octets[0]);
    final b = int.parse(octets[1]);
    final c = int.parse(octets[2]);
    final result = <String>[];
    final seen = <String>{};
    void addSubnet24(int sa, int sb, int sc) {
      for (var host = 1; host <= 254; host++) {
        final addr = '$sa.$sb.$sc.$host';
        if (addr == ip) continue;
        if (seen.add(addr)) result.add(addr);
      }
    }

    if (prefix >= 24) {
      // 本机 /24（/25 等更小网段保守扫所在 /24 的 254 个地址，上限内）
      addSubnet24(a, b, c);
    } else {
      addSubnet24(a, b, c);
      if (gateway.isNotEmpty) {
        final gw = gateway.split('.');
        if (gw.length == 4) {
          final ga = int.tryParse(gw[0]);
          final gb = int.tryParse(gw[1]);
          final gc = int.tryParse(gw[2]);
          if (ga != null && gb != null && gc != null && !(ga == a && gb == b && gc == c)) {
            addSubnet24(ga, gb, gc);
          }
        }
      }
    }
    // 网关优先
    if (gateway.isNotEmpty && seen.add(gateway)) {
      result.insert(0, gateway);
    }
    if (result.length > 512) return result.sublist(0, 512);
    return result;
  }
}

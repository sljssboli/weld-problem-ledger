import 'dart:async';

import 'package:flutter_test/flutter_test.dart';
import 'package:problem_ledger_app/models/models.dart';
import 'package:problem_ledger_app/services/api_client.dart';
import 'package:problem_ledger_app/services/server_relocator.dart';

ServerCandidate cand(String host) => ServerCandidate(
      host: host,
      port: 17860,
      serverName: '测试服务端',
      serverId: 'srv-1',
      appVersion: '2.0.6',
      certFingerprint: 'fp-1',
    );

const paired = PairedServer(serverId: 'srv-1', certFingerprint: 'fp-1', port: 17860);

void main() {
  test('原地址连不上时自动找回、改写地址并重试一次', () async {
    final applied = <String>[];
    var calls = 0;
    final r = ServerRelocator(
      locate: (id, fp, port) async {
        expect(id, 'srv-1');
        expect(fp, 'fp-1');
        expect(port, 17860);
        return cand('192.168.1.23');
      },
      readTarget: () => paired,
      applyFound: (f) async => applied.add(f.host),
    );
    final result = await r.runWithRelocate<String>(() async {
      calls++;
      if (calls == 1) throw ApiException('CONNECTION_ERROR', '无法连接服务器');
      return 'ok';
    });
    expect(result, 'ok');
    expect(calls, 2);
    expect(applied, ['192.168.1.23']);
  });

  test('并发找回共享同一次扫描', () async {
    final gate = Completer<ServerCandidate?>();
    var scans = 0;
    final r = ServerRelocator(
      locate: (_, _, _) {
        scans++;
        return gate.future;
      },
      readTarget: () => paired,
      applyFound: (_) async {},
    );
    final a = r.relocate();
    final b = r.relocate();
    gate.complete(cand('192.168.1.23'));
    final results = await Future.wait([a, b]);
    expect(scans, 1);
    expect(results, everyElement(isNotNull));
  });

  test('自动找回有冷却，手动 force 不受冷却限制', () async {
    var now = DateTime(2026, 12, 30, 9, 0, 0);
    var scans = 0;
    final r = ServerRelocator(
      locate: (_, _, _) async {
        scans++;
        return null;
      },
      readTarget: () => paired,
      applyFound: (_) async {},
      now: () => now,
    );
    await r.relocate();
    expect(scans, 1);
    now = now.add(const Duration(seconds: 10));
    await r.relocate();
    expect(scans, 1, reason: '冷却期内不重复扫描网段');
    await r.relocate(force: true);
    expect(scans, 2, reason: '手动找回立即重扫');
    now = now.add(const Duration(seconds: 31));
    await r.relocate();
    expect(scans, 3);
  });

  test('非连接类错误不触发找回，直接抛出', () async {
    var scans = 0;
    final r = ServerRelocator(
      locate: (_, _, _) async {
        scans++;
        return null;
      },
      readTarget: () => paired,
      applyFound: (_) async {},
    );
    await expectLater(
      r.runWithRelocate<void>(() async => throw ApiException('UNAUTHORIZED', '未授权')),
      throwsA(isA<ApiException>().having((e) => e.code, 'code', 'UNAUTHORIZED')),
    );
    expect(scans, 0);
  });

  test('未配对时不扫描', () async {
    var scans = 0;
    final r = ServerRelocator(
      locate: (_, _, _) async {
        scans++;
        return null;
      },
      readTarget: () => null,
      applyFound: (_) async {},
    );
    expect(await r.relocate(), isNull);
    expect(scans, 0);
  });
}

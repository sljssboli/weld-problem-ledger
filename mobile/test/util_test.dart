import 'package:flutter_test/flutter_test.dart';
import 'package:problem_ledger_app/models/util.dart';

void main() {
  test('uuidV4 format', () {
    final id = uuidV4();
    expect(RegExp(r'^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$').hasMatch(id), isTrue);
  });

  test('previewShiftLabel matches default two-shift rules', () {
    final rules = [
      {
        'id': 'ruleset-v1',
        'effective_from': '2020-01-01',
        'effective_to': null,
        'segments': [
          {'shift_id': 'day', 'start_minute': 480, 'end_minute': 1200},
          {'shift_id': 'night', 'start_minute': 1200, 'end_minute': 480},
        ],
      }
    ];
    final names = {'day': '白班', 'night': '夜班'};

    final day = previewShiftLabel(DateTime(2026, 12, 24, 9, 15), rules, names);
    expect(day, contains('2026-12-24 白班'));

    final nightBeforeMidnight = previewShiftLabel(DateTime(2026, 12, 24, 22, 10), rules, names);
    expect(nightBeforeMidnight, contains('2026-12-24 夜班'));

    final nightAfterMidnight = previewShiftLabel(DateTime(2026, 12, 24, 2, 0), rules, names);
    expect(nightAfterMidnight, contains('2026-12-23 夜班'));

    final justBeforeDay = previewShiftLabel(DateTime(2026, 12, 24, 7, 59), rules, names);
    expect(justBeforeDay, contains('2026-12-23 夜班'));
  });
}

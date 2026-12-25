import 'package:flutter_test/flutter_test.dart';
import 'package:problem_ledger_app/models/models.dart';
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

  test('normalizeMasterData maps camelCase server payload to snake_case', () {
    final raw = <String, dynamic>{
      'stations': [
        {'id': 'st-1', 'lineId': 'line-1', 'name': '工位1'},
      ],
      'shift_rule_sets': [
        {
          'id': 'rs-1',
          'effectiveFrom': '2020-01-01',
          'effectiveTo': null,
          'segments': [
            {'shiftId': 'day', 'startMinute': 480, 'endMinute': 1200},
          ],
        },
      ],
    };
    final out = normalizeMasterData(raw);
    expect((out['stations'] as List).first['line_id'], 'line-1');
    final rs = (out['shift_rule_sets'] as List).first as Map<String, dynamic>;
    expect(rs['effective_from'], '2020-01-01');
    final seg = (rs['segments'] as List).first as Map<String, dynamic>;
    expect(seg['shift_id'], 'day');
    expect(seg['start_minute'], 480);
    expect(seg['end_minute'], 1200);

    final label = previewShiftLabel(DateTime(2026, 12, 24, 9, 15), [rs], {'day': '白班'});
    expect(label, contains('2026-12-24 白班'));
  });

  test('previewShiftLabel tolerates malformed segments instead of throwing', () {
    final rules = [
      {
        'effective_from': '2020-01-01',
        'segments': [
          {'shift_id': 'day'},
          {'shift_id': 'day', 'start_minute': 480},
          null,
        ],
      }
    ];
    expect(() => previewShiftLabel(DateTime(2026, 12, 24, 9, 15), rules.cast<Map<String, dynamic>>(), {'day': '白班'}), returnsNormally);
    expect(previewShiftLabel(DateTime(2026, 12, 24, 9, 15), rules.cast<Map<String, dynamic>>(), {'day': '白班'}), '未归类');
  });

  test('statusAfterSave closes open/draft records when marking complete', () {
    expect(statusAfterSave(RecordStatus.draft, submitUpload: false, markClosed: true), RecordStatus.closed);
    expect(statusAfterSave(RecordStatus.open, submitUpload: false, markClosed: true), RecordStatus.closed);
    expect(statusAfterSave(RecordStatus.closed, submitUpload: false, markClosed: true), RecordStatus.closed);
    expect(statusAfterSave(RecordStatus.open, submitUpload: false, markClosed: false), RecordStatus.open);
    expect(statusAfterSave(RecordStatus.closed, submitUpload: false, markClosed: false), RecordStatus.closed);
    expect(statusAfterSave(RecordStatus.draft, submitUpload: true, markClosed: false), RecordStatus.open);
    expect(statusAfterSave(RecordStatus.closed, submitUpload: true, markClosed: false), RecordStatus.closed);
  });
}

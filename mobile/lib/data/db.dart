import 'dart:convert';

import 'package:flutter/material.dart';
import 'package:path/path.dart' as p;
import 'package:path_provider/path_provider.dart';
import 'package:sqflite/sqflite.dart';

import '../models/util.dart';

/// 本地 SQLite：记录、照片元数据、主数据缓存、服务器配置。
class AppDb {
  AppDb._();
  static final AppDb instance = AppDb._();

  Database? _db;
  final ValueNotifier<int> changes = ValueNotifier<int>(0);

  Future<String> ensureAppDir() async {
    final dir = await getApplicationDocumentsDirectory();
    return dir.path;
  }

  Future<Database> get db async {
    if (_db != null) return _db!;
    final base = await ensureAppDir();
    final path = p.join(base, 'problem_ledger.db');
    _db = await openDatabase(
      path,
      version: 2,
      onConfigure: (db) async {
        await db.execute('PRAGMA foreign_keys = ON');
      },
      onCreate: (db, version) async {
        await _createSchema(db);
      },
      onUpgrade: (db, oldVersion, newVersion) async {
        if (oldVersion < 2) {
          await db.execute("ALTER TABLE records ADD COLUMN ownership_id TEXT NOT NULL DEFAULT ''");
        }
      },
    );
    return _db!;
  }

  Future<void> _createSchema(Database db) async {
    await db.execute('''
      CREATE TABLE records (
        id TEXT PRIMARY KEY,
        line_id TEXT NOT NULL DEFAULT '',
        station_id TEXT NOT NULL DEFAULT '',
        ownership_id TEXT NOT NULL DEFAULT '',
        problem TEXT NOT NULL DEFAULT '',
        analysis TEXT NOT NULL DEFAULT '',
        resolution TEXT NOT NULL DEFAULT '',
        occurred_start TEXT NOT NULL,
        occurred_end TEXT,
        status TEXT NOT NULL DEFAULT 'draft',
        operator_label TEXT NOT NULL DEFAULT '',
        sync_status TEXT NOT NULL DEFAULT 'local',
        server_version INTEGER NOT NULL DEFAULT 0,
        business_date TEXT,
        shift_id TEXT,
        shift_name TEXT,
        server_updated_at TEXT,
        last_error TEXT,
        conflict_resolved_pending INTEGER NOT NULL DEFAULT 0,
        server_summary_json TEXT,
        deleted INTEGER NOT NULL DEFAULT 0,
        deleted_at TEXT,
        source TEXT NOT NULL DEFAULT 'mobile',
        created_at TEXT NOT NULL,
        updated_at TEXT NOT NULL,
        created_at_client TEXT,
        retry_count INTEGER NOT NULL DEFAULT 0,
        local_rev INTEGER NOT NULL DEFAULT 0
      )
    ''');
    await db.execute('''
      CREATE TABLE photos (
        id TEXT PRIMARY KEY,
        record_id TEXT NOT NULL REFERENCES records(id) ON DELETE CASCADE,
        file_path TEXT NOT NULL,
        sha256 TEXT NOT NULL,
        size_bytes INTEGER NOT NULL DEFAULT 0,
        captured_at TEXT,
        source TEXT NOT NULL DEFAULT 'camera',
        sort_order INTEGER NOT NULL DEFAULT 0,
        uploaded_at TEXT,
        deleted INTEGER NOT NULL DEFAULT 0
      )
    ''');
    await db.execute('CREATE INDEX idx_photos_record ON photos(record_id)');
    await db.execute('''
      CREATE TABLE master_cache (
        key TEXT PRIMARY KEY,
        value TEXT NOT NULL,
        updated_at TEXT NOT NULL
      )
    ''');
    await db.execute('''
      CREATE TABLE settings (
        key TEXT PRIMARY KEY,
        value TEXT NOT NULL
      )
    ''');
  }

  Future<void> notifyChanged() async {
    changes.value = changes.value + 1;
  }

  // ---------- records ----------

  Future<List<Map<String, dynamic>>> listRecords({bool includeDeleted = false}) async {
    final d = await db;
    return d.query('records', where: includeDeleted ? null : 'deleted = 0', orderBy: 'occurred_start DESC');
  }

  Future<Map<String, dynamic>?> getRecord(String id) async {
    final d = await db;
    final rows = await d.query('records', where: 'id = ?', whereArgs: [id], limit: 1);
    return rows.isEmpty ? null : rows.first;
  }

  Future<List<Map<String, dynamic>>> listPhotos(String recordId, {bool includeDeleted = false}) async {
    final d = await db;
    return d.query(
      'photos',
      where: includeDeleted ? 'record_id = ?' : 'record_id = ? AND deleted = 0',
      whereArgs: [recordId],
      orderBy: 'sort_order, id',
    );
  }

  Future<void> saveRecordAndPhotos(Map<String, dynamic> record, List<Map<String, dynamic>> photos) async {
    final d = await db;
    await d.transaction((txn) async {
      await txn.insert('records', record, conflictAlgorithm: ConflictAlgorithm.replace);
      await txn.delete('photos', where: 'record_id = ?', whereArgs: [record['id']]);
      for (final ph in photos) {
        await txn.insert('photos', ph, conflictAlgorithm: ConflictAlgorithm.replace);
      }
    });
    await notifyChanged();
  }

  Future<void> insertRecord(Map<String, dynamic> record) async {
    final d = await db;
    await d.insert('records', record, conflictAlgorithm: ConflictAlgorithm.replace);
    await notifyChanged();
  }

  Future<void> updateRecord(String id, Map<String, dynamic> patch) async {
    final d = await db;
    await d.update('records', patch, where: 'id = ?', whereArgs: [id]);
    await notifyChanged();
  }

  Future<void> deleteRecordHard(String id) async {
    final d = await db;
    await d.delete('records', where: 'id = ?', whereArgs: [id]);
    await notifyChanged();
  }

  Future<void> replacePhotos(String recordId, List<Map<String, dynamic>> photos) async {
    final d = await db;
    await d.transaction((txn) async {
      await txn.delete('photos', where: 'record_id = ?', whereArgs: [recordId]);
      for (final ph in photos) {
        await txn.insert('photos', ph, conflictAlgorithm: ConflictAlgorithm.replace);
      }
    });
    await notifyChanged();
  }

  Future<Map<String, dynamic>?> getPhoto(String id) async {
    final d = await db;
    final rows = await d.query('photos', where: 'id = ?', whereArgs: [id], limit: 1);
    return rows.isEmpty ? null : rows.first;
  }

  // ---------- settings / master cache ----------

  Future<String?> getSetting(String key) async {
    final d = await db;
    final rows = await d.query('settings', where: 'key = ?', whereArgs: [key], limit: 1);
    return rows.isEmpty ? null : rows.first['value'] as String?;
  }

  Future<void> setSetting(String key, String? value) async {
    final d = await db;
    if (value == null) {
      await d.delete('settings', where: 'key = ?', whereArgs: [key]);
    } else {
      await d.insert('settings', {'key': key, 'value': value}, conflictAlgorithm: ConflictAlgorithm.replace);
    }
  }

  Future<void> setMasterCache(Map<String, dynamic> bootstrap) async {
    final d = await db;
    final normalized = normalizeMasterData(bootstrap);
    final now = DateTime.now().toIso8601String();
    await d.transaction((txn) async {
      for (final key in ['lines', 'stations', 'shifts', 'ownership_options', 'shift_rule_sets', 'limits', 'config_version', 'server_time']) {
        if (normalized.containsKey(key)) {
          await txn.insert(
            'master_cache',
            {'key': key, 'value': jsonEncode(normalized[key]), 'updated_at': now},
            conflictAlgorithm: ConflictAlgorithm.replace,
          );
        }
      }
    });
    await notifyChanged();
  }

  Future<Map<String, dynamic>> getMasterCache() async {
    final d = await db;
    final rows = await d.query('master_cache');
    final map = <String, dynamic>{};
    for (final r in rows) {
      try {
        map[r['key'] as String] = jsonDecode(r['value'] as String);
      } catch (_) {
        map[r['key'] as String] = null;
      }
    }
    return normalizeMasterData(map);
  }

  Future<void> clearMasterCache() async {
    final d = await db;
    await d.delete('master_cache');
    await notifyChanged();
  }

  Future<void> clearAllData() async {
    final d = await db;
    await d.transaction((txn) async {
      await txn.delete('photos');
      await txn.delete('records');
      await txn.delete('master_cache');
      await txn.delete('settings');
    });
    await notifyChanged();
  }

  Future<int> totalPhotoBytes() async {
    final d = await db;
    final result = await d.rawQuery('SELECT COALESCE(SUM(size_bytes),0) AS total FROM photos WHERE deleted = 0');
    return (result.first['total'] as int?) ?? 0;
  }

  Future<int> countPhotos() async {
    final d = await db;
    final result = await d.rawQuery('SELECT COUNT(*) AS c FROM photos WHERE deleted = 0');
    return (result.first['c'] as int?) ?? 0;
  }
}

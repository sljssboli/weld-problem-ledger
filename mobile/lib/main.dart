import 'dart:async';

import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_localizations/flutter_localizations.dart';

import 'data/config_repository.dart';
import 'data/preview_bus.dart';
import 'globals.dart';
import 'screens/records_screen.dart';
import 'screens/server_screen.dart';
import 'screens/settings_screen.dart';
import 'services/app_update_service.dart';


Future<void> main() async {
  WidgetsFlutterBinding.ensureInitialized();
  await SystemChrome.setPreferredOrientations([DeviceOrientation.portraitUp]);
  await ConfigRepository.instance.load();
  runApp(const ProblemLedgerApp());
}

class ProblemLedgerApp extends StatelessWidget {
  const ProblemLedgerApp({super.key});

  @override
  Widget build(BuildContext context) {
    const green = Color(0xFF217346);
    return MaterialApp(
      title: '焊装现场问题台账',
      debugShowCheckedModeBanner: false,
      navigatorKey: navigatorKey,
      scaffoldMessengerKey: rootScaffoldMessengerKey,
      localizationsDelegates: const [
        GlobalMaterialLocalizations.delegate,
        GlobalWidgetsLocalizations.delegate,
        GlobalCupertinoLocalizations.delegate,
      ],
      supportedLocales: const [Locale('zh', 'CN'), Locale('en', 'US')],
      locale: const Locale('zh', 'CN'),
      theme: ThemeData(
        useMaterial3: true,
        colorScheme: ColorScheme.fromSeed(seedColor: green, primary: green, surface: Colors.white),
        scaffoldBackgroundColor: const Color(0xFFF3F4F6),
        appBarTheme: const AppBarTheme(backgroundColor: green, foregroundColor: Colors.white, elevation: 0, centerTitle: false),
        cardTheme: CardThemeData(elevation: 1, shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(8)), margin: const EdgeInsets.symmetric(vertical: 4)),
        inputDecorationTheme: InputDecorationTheme(
          filled: true,
          fillColor: Colors.white,
          isDense: true,
          contentPadding: const EdgeInsets.symmetric(horizontal: 10, vertical: 12),
          border: OutlineInputBorder(borderRadius: BorderRadius.circular(6)),
        ),
        filledButtonTheme: FilledButtonThemeData(style: FilledButton.styleFrom(minimumSize: const Size(88, 46), textStyle: const TextStyle(fontSize: 15, fontWeight: FontWeight.w600))),
        outlinedButtonTheme: OutlinedButtonThemeData(style: OutlinedButton.styleFrom(minimumSize: const Size(88, 46))),
        snackBarTheme: const SnackBarThemeData(
          behavior: SnackBarBehavior.floating,
          // 浮动 SnackBar 默认贴底：会盖住记录列表右下角的“新增/导出卡片”悬浮按钮（该按钮在嵌套 Scaffold 里，
          // 而 SnackBar 挂在外层 RootShell Scaffold 上不会自动避让），这里统一抬高到悬浮按钮之上。
          insetPadding: EdgeInsets.fromLTRB(12, 0, 12, 84),
        ),
      ),
      home: const RootShell(),
    );
  }
}

class RootShell extends StatefulWidget {
  const RootShell({super.key});
  @override
  State<RootShell> createState() => _RootShellState();
}

class _RootShellState extends State<RootShell> with WidgetsBindingObserver {
  int _index = 0;
  Timer? _updateTimer;

  Future<void> _syncMasterData({bool forceRelocate = false}) async {
    // 主数据版本核对：服务端改线体名称/问题归属等后，启动与回到前台时静默同步；离线时静默失败。
    try { await PreviewBus.refreshIfChanged(forceRelocate: forceRelocate); } catch (_) { /* 静默 */ }
  }

  @override
  void initState() {
    super.initState();
    WidgetsBinding.instance.addObserver(this);
    // 更新提示：启动后检查一次（经局域网服务端代理），之后每 6 小时检查；未配对/离线时静默跳过。
    WidgetsBinding.instance.addPostFrameCallback((_) {
      AppUpdateService.instance.autoCheck();
      _syncMasterData();
    });
    _updateTimer = Timer.periodic(const Duration(hours: 6), (_) {
      AppUpdateService.instance.autoCheck();
    });
  }

  @override
  void didChangeAppLifecycleState(AppLifecycleState state) {
    // 回到前台常伴随 WiFi 重连（服务器 IP 可能已变化），这里跳过自动找回冷却立即重试一次
    if (state == AppLifecycleState.resumed) _syncMasterData(forceRelocate: true);
  }

  @override
  void dispose() {
    WidgetsBinding.instance.removeObserver(this);
    _updateTimer?.cancel();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final pages = <Widget>[
      const RecordsScreen(),
      const ServerScreen(),
      const SettingsScreen(),
    ];
    return Scaffold(
      body: IndexedStack(index: _index, children: pages),
      bottomNavigationBar: NavigationBar(
        selectedIndex: _index,
        onDestinationSelected: (i) => setState(() => _index = i),
        destinations: const [
          NavigationDestination(icon: Icon(Icons.list_alt_outlined), selectedIcon: Icon(Icons.list_alt), label: '记录'),
          NavigationDestination(icon: Icon(Icons.wifi_outlined), selectedIcon: Icon(Icons.wifi), label: '服务器'),
          NavigationDestination(icon: Icon(Icons.settings_outlined), selectedIcon: Icon(Icons.settings), label: '设置'),
        ],
      ),
    );
  }
}

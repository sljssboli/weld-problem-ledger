import 'package:flutter/material.dart';

/// 应用级全局 Key，供卡片渲染 Overlay 与全局 SnackBar 使用。
final GlobalKey<NavigatorState> navigatorKey = GlobalKey<NavigatorState>();
final GlobalKey<ScaffoldMessengerState> rootScaffoldMessengerKey = GlobalKey<ScaffoldMessengerState>();

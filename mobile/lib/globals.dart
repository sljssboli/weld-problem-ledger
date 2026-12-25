import 'package:flutter/material.dart';

/// 应用版本号（与 pubspec.yaml version 保持一致，避免多处硬编码）。
const String appVersion = '1.0.15';

/// 应用级全局 Key，供卡片渲染 Overlay 与全局 SnackBar 使用。
final GlobalKey<NavigatorState> navigatorKey = GlobalKey<NavigatorState>();
final GlobalKey<ScaffoldMessengerState> rootScaffoldMessengerKey = GlobalKey<ScaffoldMessengerState>();

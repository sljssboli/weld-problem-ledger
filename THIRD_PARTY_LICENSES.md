# 第三方依赖与许可证清单

本工程分发三个产物：Windows 单 exe（`server/`，.NET 10）、内嵌 PC 前端（`web/`，React + AG Grid Community）、Android APK（`mobile/`，Flutter）。
下表汇总各产物的直接依赖与传递依赖许可证，数据提取日期 **2026-12-25**（对应版本 `v1.0.13`）。

> 说明：
> - 版本以锁文件解析的实际安装版本为准（`web/package-lock.json`、`mobile/pubspec.lock`、`server/obj/project.assets.json`）。
> - 本清单只做汇总，不改变任何组件的原有许可；再分发时请保留各组件自带的 `LICENSE` / `NOTICE` 文本。
> - 升级依赖后请重新核对并更新本文件（生成方法见文末）。

---

## 1. 服务端 Windows 单 exe（.NET / NuGet）

### 1.1 直接依赖

| 包 | 版本 | 许可证 | 用途 |
|---|---|---|---|
| ClosedXML | 0.105.1 | MIT | 生成 Excel `.xlsx` 报表 |
| Dapper | 2.1.100 | Apache-2.0 | SQLite 数据访问 |
| Microsoft.Data.Sqlite | 11.0.1 | MIT | SQLite 驱动 |
| SkiaSharp | 4.159.0 | MIT | 服务端图片处理/缩略图 |
| SkiaSharp.NativeAssets.Win32 | 4.159.0 | MIT | SkiaSharp Windows 原生库（随 exe 分发） |
| System.Security.Cryptography.ProtectedData | 11.0.1 | MIT | Windows DPAPI（AI Key 加密） |

### 1.2 传递依赖（共 13 个，均随发布产物解析）

| 包 | 版本 | 许可证 |
|---|---|---|
| ClosedXML.Parser | 2.0.0 | MIT |
| DocumentFormat.OpenXml | 3.1.1 | MIT |
| DocumentFormat.OpenXml.Framework | 3.1.1 | MIT |
| ExcelNumberFormat | 1.1.0 | MIT |
| Microsoft.Data.Sqlite.Core | 11.0.1 | MIT |
| RBush.Signed | 4.0.0 | MIT |
| SixLabors.Fonts | 1.0.0 | Apache-2.0 |
| SkiaSharp.NativeAssets.macOS | 4.159.0 | MIT（非 Windows 资产，发布到 win-x64 时不会打包） |
| SQLite | 3.53.4 | Public Domain（SQLite） |
| SQLitePCLRaw.bundle_e_sqlite3 | 3.0.5 | Apache-2.0 |
| SQLitePCLRaw.config.e_sqlite3 | 3.0.5 | Apache-2.0 |
| SQLitePCLRaw.core | 3.0.5 | Apache-2.0 |
| SQLitePCLRaw.provider.e_sqlite3 | 3.0.5 | Apache-2.0 |

许可分布：MIT 15 个、Apache-2.0 4 个（含 SixLabors.Fonts）、Public Domain 1 个。

---

## 2. PC 工作台前端（npm，构建期依赖；产物为打包后的 JS/CSS）

### 2.1 直接依赖（`web/package.json`）

| 包 | 版本 | 许可证 | 用途 |
|---|---|---|---|
| ag-grid-community | 34.3.1 | MIT | 台账表格（AG Grid **Community** 版，非 Enterprise） |
| ag-grid-react | 34.3.1 | MIT | AG Grid React 适配 |
| react | 19.3.1 | MIT | UI 框架 |
| react-dom | 19.3.1 | MIT | React DOM |
| @types/react | 19.3.4 | MIT | 类型（开发期） |
| @types/react-dom | 19.3.0 | MIT | 类型（开发期） |
| @vitejs/plugin-react | 4.7.0 | MIT | Vite React 插件（开发期） |
| typescript | 5.9.3 | Apache-2.0 | 类型检查/编译（开发期） |
| vite | 6.4.6 | MIT | 构建工具（开发期） |

### 2.2 传递依赖（共 64 个）

| 许可证 | 数量 | 包 |
|---|---|---|
| MIT | 56 | @babel/code-frame、@babel/compat-data、@babel/core、@babel/generator、@babel/helper-compilation-targets、@babel/helper-globals、@babel/helper-module-imports、@babel/helper-module-transforms、@babel/helper-plugin-utils、@babel/helper-string-parser、@babel/helper-validator-identifier、@babel/helper-validator-option、@babel/helpers、@babel/parser、@babel/plugin-transform-react-jsx-self、@babel/plugin-transform-react-jsx-source、@babel/template、@babel/traverse、@babel/types、@jridgewell/gen-mapping、@jridgewell/remapping、@jridgewell/resolve-uri、@jridgewell/sourcemap-codec、@jridgewell/trace-mapping、@rolldown/pluginutils、@types/babel__core、@types/babel__generator、@types/babel__template、@types/babel__traverse、@types/estree、ag-charts-types、browserslist、convert-source-map、csstype、debug、esbuild、escalade、fdir、gensync、js-tokens、jsesc、json5、loose-envify、ms、nanoid、node-releases、object-assign、picomatch、postcss、prop-types、react-is、react-refresh、rollup、scheduler、tinyglobby、update-browserslist-db |
| ISC | 5 | electron-to-chromium、lru-cache、picocolors、semver、yallist |
| Apache-2.0 | 1 | baseline-browser-mapping |
| BSD-3-Clause | 1 | source-map-js |
| CC-BY-4.0 | 1 | caniuse-lite（构建期数据，产物内不包含其数据文件以外的源码；保留署名） |

> 前端依赖仅用于构建出 `server/wwwroot/assets/*` 后内嵌进服务端；发布产物不包含 `node_modules`。

---

## 3. 手机端 Android APP（Flutter / pub）

### 3.1 直接依赖（`mobile/pubspec.yaml`）

| 包 | 锁定版本 | 许可证 | 用途 |
|---|---|---|---|
| flutter / flutter_localizations（SDK） | — | BSD-3-Clause（Flutter SDK） | 框架与中文本地化 |
| sqflite | 2.4.8 | BSD-2-Clause | 本机 SQLite |
| path | 1.9.1 | BSD-3-Clause | 路径处理 |
| path_provider | 2.1.7 | BSD-3-Clause | 应用目录 |
| camera | 0.11.4 | BSD-3-Clause | APP 内拍照（CameraX） |
| flutter_secure_storage | 9.2.4 | BSD-3-Clause | 设备令牌安全存储 |
| dio | 5.11.1 | MIT | HTTPS 请求（证书指纹固定） |
| intl | 20.0.3 | BSD-3-Clause | 日期时间格式 |
| excel | 4.0.6 | MIT | 生成本地导出 `台账.xlsx` |
| archive | 3.6.1 | MIT | 生成导出 zip |
| share_plus | 11.1.0 | BSD-3-Clause | 系统分享面板（分享卡片/zip） |
| file_picker | 10.3.10 | MIT | 保存导出文件（SAF） |
| cupertino_icons | 1.0.9 | MIT | 图标字体 |
| crypto | 3.0.8 | BSD-3-Clause | SHA-256 照片哈希 |
| image | 4.3.0 | MIT | 照片压缩/EXIF |
| flutter_lints（dev） | 6.0.0 | BSD-3-Clause | 静态检查（开发期） |
| flutter_test（SDK，dev） | — | BSD-3-Clause | 单元测试（开发期） |

### 3.2 传递依赖（共 82 个，来自 `mobile/pubspec.lock`）

| 许可证 | 数量 | 主要包 |
|---|---|---|
| BSD-3-Clause | 65 | Flutter/Dart 团队包（flutter_plugin_android_lifecycle、path_provider_*、plugin_platform_interface、collection、meta、async、matcher、test_api、vector_math、leak_tracker*、camera_platform_interface、camera_android_camerax、camera_avfoundation、camera_web、share_plus_platform_interface、file、ffi、pub_semver 等）、flutter_secure_storage_*、win32、xdg_directories 等 |
| MIT | 7 | dio_web_adapter、equatable、petitparser、synchronized、uuid、xml、yaml |
| BSD-2-Clause | 4 | sqflite_android、sqflite_common、sqflite_darwin、sqflite_platform_interface |
| Apache-2.0 | 3 | clock、fake_async、material_color_utilities |
| MPL-2.0 | 1 | dbus（仅 Linux 桌面目标的传递依赖，Android 产物不包含） |
| SDK（Flutter） | 2 | flutter_web_plugins、sky_engine |

> Android 构建还会通过 Gradle 拉取 AndroidX / Kotlin / CameraX 等 Maven 依赖（不随仓库分发，由构建时解析），其许可证随对应 AAR 提供（以 Apache-2.0 为主）。正式分发前建议用 `flutter build apk` 产物的依赖清单做一次完整核对。

---

## 4. 许可证义务速查

| 许可证 | 义务概要 |
|---|---|
| MIT / BSD-2-Clause / BSD-3-Clause / ISC | 保留版权与许可声明；BSD-3 不得用作者名义背书 |
| Apache-2.0 | 保留 LICENSE、NOTICE（如有）与修改说明；专利授权条款 |
| MPL-2.0 | 修改过的 MPL 文件需公开源码（本项目未修改 dbus，且 Android 产物不包含） |
| CC-BY-4.0 | 保留署名（caniuse-lite 仅构建期使用，不随产物分发源码） |
| Public Domain（SQLite） | 无义务，保留声明即可 |

---

## 5. 生成与核对方法

```powershell
# .NET：project.assets.json + NuGet 缓存里的 .nuspec（license / licenseUrl）
# npm ：web/node_modules/<pkg>/package.json 的 license 字段（沿 dependencies 递归），
#       版本以 web/package-lock.json 为准
# pub ：mobile/pubspec.lock 的 packages 段 + %PUB_CACHE%/hosted/pub.dev/<pkg>-<ver>/LICENSE
```

改动依赖（`*.csproj` / `package.json` / `pubspec.yaml`）或升级版本后，重新运行上述核对并更新本清单日期与版本号。

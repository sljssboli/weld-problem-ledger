# 焊装现场问题台账 · Android 离线 App

Flutter Android APP，配合服务端 `server/` 使用。核心能力：

- SQLite 本地记录（新增/编辑/保存草稿/标记完成/提交上传），离线可用；
- 相机拍照（高清/原图两档），内容寻址 SHA-256 去重上传；
- 手动扫描局域网服务器（探针 + 证书指纹固定）、6 位配对码配对；
- 手动上传待传记录，版本冲突时可对比/保留手机版本/采用服务端版本；
- 离线导出台账 zip（xlsx + 照片 + 说明）与 1080×1920 分享卡片；
- 记录字段：仅“问题描述 + 发生开始时间”必填；问题归属下拉（选项来自服务端主数据）；线体/工位/分析/处理过程/照片/结束时间均选填；开始/结束时间可任意修改。

## 开发

```powershell
flutter pub get
flutter analyze
flutter test
```

## 打包

APK 由 GitHub Actions 构建并发布到 Release（见 `.github/workflows/build.yml`）。本机无 Android SDK 时不用本地打包，推送 `v*` tag 即可生成 `ProblemLedger-android-v<版本>.apk`。
可选正式签名：配置仓库 Secrets `ANDROID_KEYSTORE_BASE64` / `ANDROID_KEYSTORE_PASSWORD` / `ANDROID_KEY_PASSWORD` / `ANDROID_KEY_ALIAS`；未配置时使用 CI 临时调试签名（每次构建签名不同，安装新包前需先卸载旧包）。

## 版本号

- `pubspec.yaml` 的 `version`（`X.Y.Z+N`，发布时由 `scripts/release.ps1` 同步）与 `lib/globals.dart` 的 `appVersion` 保持一致。

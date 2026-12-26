# 焊装现场问题台账 · Android 离线 App

Flutter Android APP，配合服务端 `server/` 使用。核心能力：

- SQLite 本地记录（新增/编辑/保存草稿/标记完成/提交上传），离线可用；
- 照片：相机拍照 + 从相册选择（系统图片选择器，支持多选、按剩余名额截取，最多 4 张；相册来源记为“相册”）；高清（最长边 ≤2560px，JPEG 85）/原图两档；内容寻址 SHA-256 去重上传；
- 手动扫描局域网服务器（探针 + 证书指纹固定）、6 位配对码配对；
- 手动上传待传记录，版本冲突时可对比/保留手机版本/采用服务端版本；
- 离线导出台账 zip（xlsx + 照片 + 说明）与 1080×1920 分享卡片；
- 启动时及每 6 小时经服务端缓存检查更新（有新版时提示改动并打开浏览器下载 APK）；
- 记录字段：“工位”（自由文本，≤100 字）+“问题描述”+“发生开始时间”必填；问题归属下拉（主数据已配置归属选项时必选，选项来自服务端主数据）；线体/分析/处理过程/照片/结束时间均选填；开始/结束时间可任意修改（结束时间填写时不得早于开始时间）。

## 开发

```powershell
flutter pub get
flutter analyze
flutter test
```

## 打包

APK 由 GitHub Actions 构建并发布到 Release（见 `.github/workflows/build.yml`）。本机无 Android SDK 时不用本地打包，推送 `v*` tag 即可生成 `ProblemLedger-android-v<版本>.apk`。
仓库已配置固定正式签名（Secrets `ANDROID_KEYSTORE_BASE64` / `ANDROID_KEYSTORE_PASSWORD` / `ANDROID_KEY_PASSWORD` / `ANDROID_KEY_ALIAS`，证书 `CN=ProblemLedger`），v2.0.0 起同证书版本可直接覆盖升级；未配 Secrets 时会回退 CI 临时调试签名（每次构建签名不同，安装新包前需先卸载旧包）。签名规则详见 `docs/BUILD_AND_RELEASE.md` §4.5。

## 版本号

- `pubspec.yaml` 的 `version`（`X.Y.Z+N`，发布时由 `scripts/release.ps1` 同步）与 `lib/globals.dart` 的 `appVersion` 保持一致。

# AGENTS.md — 给后续 Agent 的操作说明

本仓库是「焊装现场问题台账系统」：ASP.NET Core (.NET 10) 服务端（内嵌 React SPA + 托盘 exe）、React/TS/AG Grid PC 工作台、Flutter Android 离线 APP。
**构建、打包、发布、分发的完整流程与命令见 [docs/BUILD_AND_RELEASE.md](docs/BUILD_AND_RELEASE.md)**（遇到构建/发布相关任务先读它）。

## 快速定位

| 位置 | 内容 |
|---|---|
| `server/` | 服务端：`Program.cs`（WinExe 托盘入口 + 命令行开关）、`TrayApp.cs`（托盘图标/菜单）、`WebServerHost.cs`（Kestrel：HTTPS `0.0.0.0:17860` + HTTP `127.0.0.1:17861`）、`Api/ApiEndpoints.cs`（`/api/v1` 手机端 + `/api/admin` PC 端）、`Domain/`（校验、班次规则、模型、错误码、文本台账内置解析 `TextLedgerParser.cs`、`AppInfo.cs` 版本、`VersionCompare.cs`）、`Infrastructure/`（SQLite 迁移、存储、证书、网络、`FirewallService.cs` 防火墙检测/自动放行）、`Services/`（设备/记录/主数据/报表与 `FaultReportExcel.cs` 故障模板/手机导出台账导入 `PhoneExportImportService.cs`/文本台账补录预设工作流 `TextLedgerWorkflowService.cs`/更新检查 `UpdateService.cs`/AI/会话/设置/审计/数据目录） |
| `web/` | PC 工作台：`src/api.ts`（fetch 封装、CSRF、错误解析）、`src/components/Workbench.tsx`（Ribbon/AG Grid/详情抽屉/探针/报表/AI/审计/配对/主数据）、`RecordDrawer.tsx`、`RecordEditorModal.tsx`、`MasterDataModal.tsx`、`RecordsExport.tsx`、`PhoneExportImport.tsx`（导入手机导出台账 zip）、`TextLedgerImport.tsx`（文本补录台账预设工作流）、`ReclassifyModal.tsx` |
| `mobile/` | Flutter APP：`lib/main.dart`（RootShell 三 Tab + 更新提示定时器）、`lib/screens/`（记录列表/表单/服务器/设置）、`lib/services/`（`api_client.dart` 证书固定与令牌、`upload_service.dart` 上传/冲突、`scan_service.dart` 局域网扫描、`server_relocator.dart` 服务器 IP 变化自动找回（单飞+30s 冷却，`runWithRelocate`）、`photo_service.dart` 拍照/相册压缩、`local_export_service.dart`、`card_renderer.dart`、`app_update_service.dart` 更新检查、`network_info.dart`）、`lib/data/`（sqflite、`config_repository.dart`、`master_cache.dart`、`preview_bus.dart` 主数据版本核对）、`lib/models/`（`models.dart` 状态与保存规则、`util.dart` 班次预览）、`lib/widgets/more_actions.dart`（本地导出/分享卡片） |
| `scripts/` | `local-run.ps1`（最新代码本机使用验证实例：Web+Release 构建、现有数据目录重启并写 `.local-verify.json`）、`release.ps1`（升版本+验证+提交+tag+推送，发版前校验本地使用验证与每日单版本；git 失败自动回退 REST API）、`source-fingerprint.ps1`（源码指纹，供上述两脚本共用）、`publish.ps1`（本地单 exe 发布）、`smoke.ps1`（接口冒烟，需全新数据目录） |
| `contracts/openapi.json` | 接口契约概要（改接口时同步更新） |
| `tests/ProblemLedger.Server.Tests` | 服务端单元测试（xUnit，`net10.0-windows`） |
| `docs/BUILD_AND_RELEASE.md` | **打包/发布/分发/运行参数/踩坑清单** |
| `docs/DEPLOYMENT.md` | 现场部署与运维手册（防火墙/自启/备份恢复/升级/密码重置/故障排查） |
| `docs/USER_GUIDE.md` | 手机端与 PC 工作台使用说明 |
| `docs/TEST_REPORT.md` | 测试报告：**只留「当前版本 + 最近一次命令输出摘要」**，由 `release.ps1` 验证/发版时自动重写（用例数取自实际命令输出），勿手工追加历史 |
| `docs/test-reports/` | 历史版本测试报告归档（`vX.Y.Z.md`；含 §14.2 验收用例对照、已知限制；发版时自动归档上一版，已存在则保留） |
| `THIRD_PARTY_LICENSES.md` | 第三方依赖许可证清单（升级依赖后重新核对） |

## 常用命令（仓库根目录，Windows PowerShell）

```powershell
# 一键本地验证（web 构建 + dotnet test + flutter analyze/test）
powershell -ExecutionPolicy Bypass -File scripts\release.ps1 -VerifyOnly

# 最新改动先在本机使用验证（Web+Release 构建 → 停旧实例 → 用现有数据目录 publish\data 启动 → 写 .local-verify.json）
powershell -ExecutionPolicy Bypass -File scripts\local-run.ps1

# 发布新版本（同步四处版本号 → 验证 → 本地使用验证/每日单版本校验 → 提交 → 打 tag → 推送，触发 GitHub Actions 出 APK + exe + Release）
powershell -ExecutionPolicy Bypass -File scripts\release.ps1 -Version 2.0.6 -Push

# 只发布本地 Windows 单 exe（publish\ProblemLedger.exe）
powershell -ExecutionPolicy Bypass -File scripts\publish.ps1

# 单元测试 / 冒烟（冒烟需全新数据目录的临时实例：--no-open --no-tray --data-dir <临时目录>）
dotnet test tests\ProblemLedger.Server.Tests -v q --nologo
powershell -ExecutionPolicy Bypass -File scripts\smoke.ps1
```

本机工具（若不在 PATH 则用绝对路径，脚本会自动探测）：
`D:\6666\.tools\flutter\flutter\bin\flutter.bat`（`PUB_CACHE=D:\6666\.tools\pub-cache`）、
`D:\6666\.tools\node\node-v22.12.0-win-x64\node.exe`（npm 用 `node.exe ...\node_modules\npm\bin\npm-cli.js`，因执行策略禁 `npm.ps1`）、
`dotnet` 10.0.400。**本机无 Android SDK，APK 只能由 GitHub Actions 构建。**

## 发布要点（详见 docs/BUILD_AND_RELEASE.md）

1. **最新改动先本地使用验证，再发布分发版**：改动完成后运行 `scripts\local-run.ps1`（Web 构建 + 服务端 Release 构建 + 停旧实例 + 用现有数据目录 `publish\data` 启动 `server\bin\Release\net10.0-windows\ProblemLedger.exe`），在本机工作台用真实数据验证通过后，才执行 `release.ps1 -Version ... -Push` 打 tag 触发 CI 分发版。`release.ps1` 打 tag 前会校验仓库根 `.local-verify.json` 的源码指纹是否与当前代码一致（本地验证后改过运行时代码会被拒绝，需重新运行 `local-run.ps1`；确需跳过用 `-SkipLocalVerify`），并执行「每天只发布一个版本号」约束（当天已有 tag 时拒绝，打 tag 时写入 `.release-tags.json` 本地记录；确需再发用 `-SkipDailyLimit`），避免未验证或高频发版浪费 CI/分发资源（见 `D:\6666\版本发布约束口径.md`）。
2. 版本号必须四处同步：`mobile/pubspec.yaml`（`X.Y.Z+N`）、`mobile/lib/globals.dart`（`appVersion`）、`server/ProblemLedger.Server.csproj`（`<Version>`）、`web/package.json`（`version`）。用 `scripts\release.ps1 -Version X.Y.Z` 自动改。
   **发版必须写清楚本次改动**：`-Message` 写作摘要，`-Notes` 写改动清单（新增/修复/验证）；`-Notes` 会写入提交正文并在 CI 生成 Release 后写入 GitHub Release 说明（PC 工作台与手机端更新提示直接展示该内容）。
   **测试报告自动生成**：`-VerifyOnly` 与发版验证跑完后 `release.ps1` 会重写 `docs/TEST_REPORT.md`（当前版本 + 最近一次命令输出摘要，服务端/手机端用例数取自实际输出）；版本变化时先把上一版报告归档到 `docs/test-reports/vX.Y.Z.md`（已存在则保留，不覆盖）。不要在 `TEST_REPORT.md` 里手工维护用例数或追加历史记录。
3. tag `vX.Y.Z` 推送 → `.github/workflows/build.yml` 构建 `android-apk` 与 `windows-exe`，并由 `release` job 生成 GitHub Release（4 个资产）。
4. 本机 `github.com:443` 常超时但 `api.github.com` 可用：`git push` 失败时脚本会改用 GitHub REST API 推送；手动回退步骤与「重跑 CI 而不需要 actions:write 权限」的做法见文档 §4.4。
5. 下载地址模板：`https://github.com/sljssboli/weld-problem-ledger/releases/download/v<X.Y.Z>/ProblemLedger-android-v<X.Y.Z>.apk` 与 `.../ProblemLedger-win-x64.exe`。
6. Android 签名：仓库已配置 `ANDROID_KEYSTORE_BASE64` / `ANDROID_KEYSTORE_PASSWORD` / `ANDROID_KEY_PASSWORD` / `ANDROID_KEY_ALIAS` 4 条 Secrets（2026-12-25 起），CI 用固定正式证书 `CN=ProblemLedger`（指纹 `67:E7:0A:35:…:93:E1`）签名，**同证书版本可直接覆盖升级**；未配 Secrets 时会回退 debug 签名（每次证书不同 → 装新包前需先卸载旧版）。**ColorOS 17 等国产 ROM 覆盖安装签名不同的包时提示的是“解析失败：安装包没有签名文件”（误导文案，不是真没签名）**。release 构建强制 v1(JAR)+v2+v3 三种签名（`mobile/android/app/build.gradle.kts`），`storeFile` 在 `mobile/android` 或 `mobile/android/app` 下都能解析。**keystore 与密码不要入库、务必离线备份。**

## 必须保持的行为约定（改代码前先看）

- **记录校验**：`工位 station_id`（自由文本，≤100 字）、`问题描述 problem`、`发生开始时间 occurred_start` 必填；线体、简单分析、处理过程、照片、结束时间选填；**时间不按“当前时间”校验**（开始/结束可任意修改），仅结束时间不得早于开始时间；每条最多 4 张照片。
- **问题归属**（`ownership_id`）：选项来自主数据 `ownership_options`（PC 端“主数据配置”维护）；手机端/PC 端表单在已配置选项时为必选；记录接口返回 `ownershipId` / `ownershipName`。**历史兼容**：记录原有的归属选项被停用/删除、或历史记录本身无归属时，编辑其他字段（如改状态）不得被归属校验拦截——服务端对“与库中现值相同的 `ownership_id`/`line_id`”跳过启用校验并保留原值与快照，前端仅在“清空已有归属”或新建记录时强制选择。
- **主数据**：线体 / 工位（历史兼容）/ 班次 / 班次规则 / 问题归属；`config_version` 递增后手机端 presence/上传时自动重新 `bootstrap`。`/api/v1/bootstrap` 与 `/api/v1/*` JSON 统一 **snake_case**（`ApiEndpoints.JsonOpts` 为 SnakeCaseLower+大小写不敏感读取），mobile 侧有 `normalizeMasterData` 兜底。
- **时间与班次**：`occurred_start` 由服务端按 `shift_rule_sets`（按生效日期匹配、覆盖 24h、不重叠）计算 `business_date`/`shift`；跨零点后半段归前一天。
- **同步模型**：照片先 `PUT /api/v1/photos/{sha256}`（内容寻址幂等），再 `POST /api/v1/records`（`expected_version` 乐观锁 + `Idempotency-Key`；冲突返回 409 `VERSION_CONFLICT`）。手机端联网动作全部由用户点击触发，无后台自动同步。照片来源：`camera`（拍照）/`album`（相册，走系统图片选择器，工具 `file_picker`）。
- **手机导出台账导入**：`POST /api/admin/import/phone-export`（请求体为 zip 字节流；`?commit=true` 才写库，默认只解析预览）读 `台账.xlsx`「问题明细」（按表头名取列：记录ID/工位/问题/发生开始必填，线体/线体ID/问题归属/问题归属ID/发生结束/状态/简单分析/处理与解决/记录人/上传状态等可选）与 zip 内 `照片/{记录ID}/`（每条最多 4 张，超限只取前 4 张并提示）。按记录ID判重（`records` 已存在含软删除即跳过，重复导入同包不产生重复记录）；草稿状态跳过（与手机端上传规则一致）；业务日期/班次由服务端按发生开始时间与班次规则重算（手机导出的业务日期/班次列仅预览值，忽略）；无时区时间文本按服务器时区 UTC+8 解析；线体/问题归属按 ID 或名称/编码匹配主数据（未匹配按未指定导入/留空并在结果提示，不自动创建主数据；主数据已配置归属选项而包内缺归属列（旧版手机导出）或未填归属时，导入后归属为空并在该行结果提示需人工补填）；导入记录 `source=phone_export_import`、`operator_label` 取导出「记录人」；写审计 `import.phone_export`（逐条另有 `record.create`）。
- **文本台账补录预设工作流**：`POST /api/admin/workflows/text-ledger`（JSON：`text`、`business_date`（默认昨天）、`operator_label`、`use_ai`/`provider_id`、`commit`）默认只预览、`commit=true` 才写库；解析分组标题（`后地板白班`/`主线夜班`）与明细行（`RF170APC PX03检测故障 12:42-12:43`，支持 `1:10开始，记录5分钟`），括号备注按关键词写 `analysis`/`resolution`（可显式 `分析：/处理：/归属：/记录人：`）；业务日期/班次仍由服务端按发生开始时间与班次规则重算；按「同一线体 + 同一发生开始时间」判重跳过（含文本内重复）；优先调用已启用 AI（`ai_runs.task_type=text_ledger_extract`），未配置/失败/空结果自动回退 `TextLedgerParser` 内置规则并在 `warnings` 提示；记录 `source=text_intake`，逐条 `record.create` + 汇总 `import.text_ledger` 审计。
- **更新提示**：服务端启动及每 6 小时访问 GitHub Releases 缓存最新正式版；PC 工作台横幅/“检查更新”与手机端 `/api/v1/app-update` 展示 `release_notes`（发版 `-Notes` 写入 Release 正文）；离线/超时静默失败；`settings` 表 `update_enabled=0` 可关闭。手机端仅更新检查这一项联网会随启动/定时器自动发起。
- **Windows 防火墙**：服务端启动时自动检测入站 TCP `lan_port`（默认 17860），缺失时自动添加规则 `ProblemLedger LAN {port}`（`dir=in action=allow protocol=TCP localport={port} profile=any enable=yes`）——管理员进程直接执行 `netsh advfirewall firewall add rule ...`，非管理员弹一次 UAC（`Verb=runas`）授权，取消则跳过不影响启动。状态用 COM `HNetCfg.FwPolicy2` 实测当前网络配置下有效、启用的入站允许规则（仅 TCP/任意协议、端口匹配或任意、未限定程序或限定为本 exe、远程地址为任意/本地子网；排除仅限应用容器 `LocalAppPackageId` 或指定用户的规则），结果缓存 20 秒。`POST /api/admin/probe/port-check` 返回真实监听（读系统 TCP 监听表）与防火墙放行状态（`ok = 监听 && 放行`）；`POST /api/admin/probe/firewall-allow` 一键放行；`/api/admin/probe` 带 `lan_firewall_allowed/lan_firewall_detail/lan_firewall_profiles`，未放行时探针面板显示黄色提示。
- **安全**：管理员单密码（PBKDF2 120k）+ HttpOnly/SameSite=Strict Cookie + `X-CSRF-Token`；`/api/admin/*` 仅允许回环来源（`NetworkUtil.IsLoopback`，局域网访问返回 403）；手机端自签证书指纹固定（探针响应指纹须与握手证书一致，配对请求即固定指纹）；AI Key 用 DPAPI 加密只写不读（接口只返回固定掩码）；所有删除为软删除并写审计。**不要把管理员密码、令牌、keystore 等敏感信息写入仓库或文档。**
- **更新记录的字段语义**：`line_id` / `ownership_id` 为 `null`（请求未提供）时保留原值，`""` 为显式清空；`analysis` / `resolution` 为 `null` 时保留原值。手机端与 PC 端表单都会显式发送全部字段，仅做部分更新的调用方据此避免误清空。
- **服务端形态**：`WinExe` 无控制台，日志写到 `data/logs/server.log`；启动后收敛为托盘图标；开关 `--no-open` / `--open` / `--no-tray` / `--data-dir <目录>` / `--reset-password [新密码]`（本机离线重置管理员密码：退出码 0 成功 / 5 服务仍在运行 / 6 新密码不足 8 位）；单实例互斥（重复启动只打开工作台）。
- **数据目录**：解析优先级 `--data-dir` 参数 > `PROBLEMLEDGER_DATA_DIR` 环境变量 > `%LOCALAPPDATA%\ProblemLedger\data-dir.txt`（PC 工作台“数据目录”标签/探针面板保存；`DataDirConfig`/`DataDirService`，可迁移复制 ledger.db+photos+certs，重启后生效）> 默认 exe 同目录 `data\`。参数/环境变量指定时界面只读。数据库落盘：每个连接 `synchronous=FULL` + `wal_autocheckpoint=100`，每 5 分钟与退出时 `wal_checkpoint(TRUNCATE)`。
- **前端/手机显示**：线体/工位/问题归属在列表与卡片中使用名称（来自主数据缓存），不要直接显示 ID；时间选择器需要 `flutter_localizations` 的 zh_CN delegates（`MaterialApp` 已配置）。
- **名称与统计口径**：记录接口返回 `lineName`/`stationName`（当前主数据名称，主数据行不存在时回退快照/ID）与历史快照 `lineNameSnapshot`/`stationNameSnapshot`；PC 台账/抽屉/打印/报表页与两种 Excel 模板统一显示当前名称，并按线体 ID 归并统计（线体改名后历史记录不再按旧快照名分列）。标准报表导出与故障模板导出均为筛选条件下全量记录（`QueryAll` 分页取全，不受台账单页 500 条或服务端单页 1000 条限制）；线体汇总“工位数”= 本期记录涉及的不同工位名称数。报表页（PC）自行按页取全后统计，不用台账页单页数据。「故障记录汇报表」固定按业务日期/班次/线体分页（页名 `yyyy.MM.dd班次-线体`，每页只含该线体当班故障，页底统计该线体当日总生产时间/单班总产量/开动率）；不再提供按线体分文件（zip）。

## 提交与仓库惯例

- 提交信息用 `type(scope): 英文或中文摘要`，并在末尾加：
  `Co-authored-by: Copilot <223556219+Copilot@users.noreply.github.com>`
- 不要提交：`publish/`、`server/bin|obj`、`web/node_modules`、`mobile/build`、`*.db*`、`*.pfx/*.jks/key.properties`、`server/wwwroot/assets/`（`.gitignore` 已处理）；`server/wwwroot/index.html` 是例外，**需要提交**。
- 改了接口/字段请同步更新 `contracts/openapi.json` 和 `README.md` 的“关键约定”。
- 本机正在运行的测试实例（`publish\ProblemLedger.exe`）重启前先 `Stop-Process -Id <PID> -Force`，避免文件占用与端口冲突；测试完的临时数据目录（`D:\6666\tmp-*`）与临时脚本请清理。

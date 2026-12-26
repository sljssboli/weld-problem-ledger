# 测试报告

- **项目**：焊装现场问题台账系统
- **版本**：`v2.0.6`（v1.0.17 后版本号重置为 2.0.0 作为正式签名新基线；本版本含：**Windows 防火墙端口自动放行与真实状态检测**、标准报表全量导出与按当前线体名归并、PC 端统一显示当前主数据名称、报表页按全量统计、探针标签口径对齐；此前版本含：手机端从相册选图、主数据版本自动核对同步、版本更新提示（GitHub Releases）、「故障记录汇报表」模板；服务端测试 133 项、手机端测试 7 项）
- **报告日期**：2026-12-26
- **验收基线**：《焊装现场问题台账系统 开发文档 v1.5》§14.2 关键验收用例、§15.4 完成定义

---

## 1. 测试环境

| 项 | 值 |
|---|---|
| 操作系统 | Windows 10/11 x64（本机） |
| 服务端 | ASP.NET Core / .NET SDK 10.0.400（`net10.0-windows`，WinExe） |
| PC 前端 | Node.js 22.12.0、React 19、TypeScript 5.9、Vite 6.4、AG Grid Community 34 |
| 手机端 | Flutter 3.50.4 / Dart 3.14.4（本机**无 Android SDK**，APK 由 GitHub Actions `ubuntu-latest` + Java 17 构建） |
| CI 最近一次构建 | Actions run `51891189775`（tag `v2.0.6`）：`completed / success`（Windows single exe / Android APK / Publish GitHub Release 三个 job 均 success），Release 4 个资产齐全（`ProblemLedger-android-v2.0.6.apk` 63,996,185 字节 / `ProblemLedger-win-x64.exe` 73,834,086 字节 + 两个 SHA256SUMS）；APK SHA-256 `73acb2be…5185e2`、exe SHA-256 `46cdc722…8f6099` 与 SHA256SUMS 一致；Release 正文（更新提示内容）为 `release.ps1 -Notes` 写入的 `## 本次改动`（末尾带 `<!-- pl-release-notes -->` 标记）。APK 沿用固定正式签名流程（证书 `CN=ProblemLedger`，`build.gradle.kts` 强制 v1+v2+v3；该签名配置在 v1.0.16/v1.0.17 已逐项验签，v2.0.5/v2.0.6 未再解包复核），版本号由 tag 推导为 `versionName=2.0.6`、`versionCode=20006` |
| 冒烟实例 | `publish\ProblemLedger.exe`（win-x64 自包含单文件，本次重新发布），全新临时数据目录 |

---

## 2. 自动化测试结果汇总

| 层次 | 命令 | 结果 |
|---|---|---|
| 一键本地验证 | `powershell -ExecutionPolicy Bypass -File scripts\release.ps1 -VerifyOnly` | **通过** |
| Web 构建 | `tsc -b && vite build`（含在 VerifyOnly） | 通过（41 modules；JS 1404.99 kB / gzip 399.65 kB，CSS 15.11 kB / gzip 3.84 kB） |
| 服务端单元测试 | `dotnet test tests\ProblemLedger.Server.Tests` | **133 通过 / 0 失败 / 0 跳过** |
| 服务端 Release 编译 | `dotnet build server\ProblemLedger.Server.csproj -c Release -t:Rebuild` | **0 警告 / 0 错误** |
| 手机端静态检查 | `flutter analyze` | **No issues found!** |
| 手机端单元测试 | `flutter test` | **7 通过**（`util_test.dart` 5（含新增 `statusAfterSave` 用例）、`localization_test.dart` 1、`widget_test.dart` 1 占位） |
| 接口冒烟 | `scripts\smoke.ps1`（全新数据目录实例） | **FAILURES: 0**（全部断言 ok；本次复跑并新增字段校验断言：`VALIDATION_ERROR` + `details` 含 `station_id`/`problem`/`occurred_start`） |
| 单文件发布 | `scripts\publish.ps1` | 通过，产出 `publish\ProblemLedger.exe`（SHA-256 见发布输出） |
| 未授权访问 | 无 Cookie 调 `/api/admin/records`；无令牌调 `https://127.0.0.1:17860/api/v1/bootstrap` | 均返回 `401 UNAUTHORIZED` |

### 2.1 服务端单元测试明细（133 个用例）

| 测试文件 | 用例数 | 覆盖点 |
|---|---|---|
| `RecordValidatorTests` | 19 | 必填规则（问题描述/发生开始时间/工位自由文本）、工位长度上限与恰好等于上限、图片/文本长度上限、状态非法、非 UUID 记录 ID、结束早于开始（含 open 状态）、结束等于开始合法、格式错误时间、照片数 > 4、任意时间不按“当前时间”拦截 |
| `ShiftRulesTests` | 18 | 24 小时覆盖校验（空档/重叠/停用班次/零长度段）、默认两班制 8 个边界点（白班开始/结束±1 分、夜班开始、跨零点、00:00、07:59）、跨零点后半段归前一天、生效日期匹配（`effective_from` 取最新、`effective_to` 上界）、UTC 输入换算为服务端时区 |
| `TimeUtilTests` | 9 | ISO 解析（Z / 显式偏移 / 非法 / 空值）、UTC→中国标准时间（UTC+8）、业务日归属与日起点 UTC、ISO 格式化精度（`+08:00` 与 `.fffZ`） |
| `SettingsServiceTests` | 3 | `EnsureInitialized` 默认主数据（4 线体，其中 UNDERBODY=下部线 / 2 班次 / 7 问题归属 MECHANICAL、ELECTRICAL、ROBOT、PART、HUMAN、REST、OTHER（机械故障 / 电气故障 / 机器人故障 / 板件原因 / 人为故障 / 吃饭+休息 / 其他）/ 1 班次规则）与默认端口 17860/17861、管理员密码 PBKDF2 哈希（含不存在明文、格式前缀、错误密码、清除密码）、同密码不同盐 |
| `RecordsServiceTests` | 14 | 真实 SQLite + 临时数据目录：创建时线体名称/归属快照；更新未提供 `line_id`/`ownership_id`/`analysis`/`resolution` 时保留原值；显式空串清空；幂等键重放不产生新版本；幂等键复用但请求内容不同 409；旧版本冲突 409 不覆盖；`conflict_resolved=true` 覆盖并升版本；查询结果类型化且照片批量加载；保存结果 JSON 字段名符合手机端契约（`business_date`/`shift`/`shift_rule_set_id`/`server_time`）；**归属选项被删除后原值未变更仍可改状态并保留归属**；**线体停用后原值未变更仍可改状态并保留线体名称快照**；**改选不存在/已删除的归属仍 400 且不落库**；**历史无归属记录改状态成功**；**主数据线体/工位改名后 `Query` 返回当前名称（`lineName`/`stationName`）且历史快照保持不变** |
| `NetworkUtilTests` | 11 | 回环判断：`127.0.0.1`、`127.8.9.10`、`::1`、`::ffff:127.0.0.1` 为真；`192.168.1.20`、`::ffff:192.168.1.20` 为假；`null` 视为进程内调用；IP 规整：`::ffff:192.168.0.20` → `192.168.0.20`、普通 IPv4/`::1`/`null` 原样 |
| `DbTests` | 2 | 每个连接启用 `synchronous=FULL` 与 `wal_autocheckpoint=100`；`Checkpoint()` 后只复制主库文件（不带 `-wal`/`-shm`）也能读到已提交数据（WAL 已合并落盘） |
| `MasterDataServiceTests` | 2 | `SaveMasterData` 返回值包含递增后的 `config_version`（修复保存提示 “vundefined”）；线体改名持久化 |
| `DataDirServiceTests` | 7 | 界面更改数据目录：迁移（复制 ledger.db 且包含最新提交、photos、certs 并写入配置）；不迁移不复制；拒绝相同/子目录/上级目录/相对路径/空路径/已含 ledger.db 的目标；`--data-dir` 或环境变量指定时返回 `DATA_DIR_LOCKED`；重置清除配置并写审计；`GetInfo` 报告来源/可修改/待生效目录 |
| `UpdateServiceTests` | 19 | 版本比较（12 组：v 前缀/不同位/预发布/非法/current 为预发布）；GitHub Releases 解析与 6 小时缓存节流；预发布/草稿不提示更新；网络失败保留旧缓存并记录错误；HTTP 非 200 记录错误；按手机端版本号判断 has_update；手机端无缓存自动拉取、手动 refresh 强制刷新；`update_enabled=0` 不访问 GitHub |
| `FirewallServiceTests` | 21 | 防火墙规则/端口判定纯函数：`PortSpecMatches`（单端口/逗号列表/范围/`*`/`Any`/空与不匹配，11 组）、`ProfilesOverlap`（专用↔专用、专用↔公用、全网络 `2147483647`、专用+公用↔公用、域↔公用，5 组）、`ProfilesLabel`（域/专用/公用/未知）、`AppNameMatches`（`*`/空/大小写不同的本 exe 路径匹配，其他程序不匹配）、`RemoteAllowsLan`（`*`/`Any`/`LocalSubnet` 匹配，指定 IP 不匹配）、`RuleName`（`ProblemLedger LAN 17860`）、`IsListening`（TcpListener 打开→检测到、停止→检测不到） |
| `ReportServiceTests` | 9 | 标准台账报表导出：**传入 `page_size=1` 仍导出全部记录（不受服务端单页 1000 条上限截断，概览/明细/交接-未关闭一致）**；**线体改名后按线体 ID 归并为一行、显示当前主数据名称（旧快照名不再出现），线体汇总“工位数”= 本期记录涉及的不同工位名称数**。 「故障记录汇报表」模板导出：按业务日期/班次分页（sheet 名 `2026.12.24白班` 等）、字段映射（区域/故障现象/处理方法/原因描述/频次/影响时间/状态/类别）、分类 SUMIF 与比例公式、开动率公式（排除“其他/吃饭+休息”）、说明与合并单元格、下拉校验与 Logo；按线体分文件（多条线体打包 zip、每条线体单独工作簿且仅含本线记录）、单条线体直接返回 xlsx；不按线体合并为按天分页总表；超过 16 行自动扩展并保持公式行号对齐；无记录时生成占位页 |

### 2.2 接口冒烟覆盖（`scripts/smoke.ps1`，`FAILURES: 0`）

| 场景 | 断言结果 |
|---|---|
| 首次初始化 + 管理员登录 | `setup: 200`、`admin login` ok、初始台账为空 |
| 默认主数据 | 4 条线体、2 个班次 |
| 配对码与设备配对 | 6 位数字；配对成功返回 `device_id` / `device_token` / `server_time`；同一配对码二次使用被拒（400 `PAIR_CODE_INVALID`） |
| `bootstrap` / `presence` | 返回 4 条线体且 `config_version >= 1`；presence 返回 `server_time`、`config_version`、`server_id` |
| 照片上传 | `PUT /api/v1/photos/{sha256}` 成功并返回宽高/mime；重复上传幂等；哈希不匹配 400 |
| 记录创建与幂等 | 新建 version=1，返回服务端计算的 `business_date` / `shift`；同 `Idempotency-Key` 重放仍为 version=1 |
| 字段校验 | 缺必填字段返回 400 `VALIDATION_ERROR`，`details` 含 `station_id`、`problem`、`occurred_start` 字段级错误 |
| PC 人工编辑 | 管理员 GET/PUT 记录 200，version 递增到 2 |
| 版本冲突 | 设备用旧 `expected_version=1` 提交 → 409 `VERSION_CONFLICT`，`details` 含 `current_version`、`client_expected_version`、`server_record` |
| 台账/探针/设备/审计 | 列表 total=1；探针 `total_records=1`；设备数 1；审计存在 |
| 报表 Excel | `POST /api/admin/reports` 返回 xlsx（约 11 KB） |
| 软删除与恢复 | 删除 200（写 `deleted_at`/`deleted_by`/`delete_reason`、version=3）；恢复 200 |

---

## 3. 本次新增/修改项的验证

| 变更 | 验证方式 | 结果 |
|---|---|---|
| 新增 `--reset-password [新密码]` 本机重置管理员密码 | 用发布 exe 对临时数据目录实测 4 种路径 | 服务运行中 → 退出码 **5**；无参数清除 → **0**；新密码 `short`（<8 位）→ **6**；新密码 `NewPass@2026` → **0**；日志依次记录“已清除管理员密码… / 新密码至少 8 位… / 管理员密码已重置…” |
| 修复 SYSLIB0057（`X509Certificate2` 过时构造）改用 `X509CertificateLoader.LoadPkcs12` | Release 重新编译 + 启动发布 exe（自签证书加载/生成） | 0 警告；证书指纹与 HTTPS 服务正常 |
| 新增 19 个服务端边界用例 | `dotnet test` | 49/49 通过 |
| 修正端口检测提示文案（不再声称“时钟差超过 2 分钟会被拒绝提交”） | 编译 + 冒烟 | 通过 |
| 登录页密码找回提示与实际 `--reset-password` 命令对齐 | Web 构建（`tsc -b && vite build`） | 通过 |
| 移除未使用的 `openRecordEditorPlaceholder`、Android 模板遗留 TODO 注释 | Web 构建 / `flutter analyze` | 通过 |
| 整改：`/api/admin/*` 强制仅回环来源可访问（非回环 403），`NetworkUtil.IsLoopback` 辅助函数 | `dotnet test`（`NetworkUtilTests`）+ Release 编译 0 警告；局域网实际 403 待现场验证 | 通过（判断函数自动化） |
| 整改：更新记录时 `line_id`/`ownership_id`/`analysis`/`resolution` 未提供（null）保留原值与快照，`""` 显式清空 | `dotnet test`（`RecordsServiceTests` 3 个更新语义用例） | 通过 |
| 整改：幂等缓存写入与记录保存在同一事务；幂等键复用但内容不同 409；旧版本冲突不覆盖；`conflict_resolved=true` 覆盖 | `dotnet test`（`RecordsServiceTests` 4 个用例） | 通过 |
| 整改：查询结果类型化（`RecordQueryResult`/`RecordSaveResult`）替代反射取值；照片改为批量查询（消除 N+1） | `dotnet test`（查询返回类型与照片加载、JSON 字段名契约用例）+ Release 编译 | 通过 |
| 整改：手机端探针校验响应指纹与 TLS 握手证书一致，配对请求固定该指纹（不再接受任意证书） | `flutter analyze` / `flutter test`；真机配对与证书替换拒绝待现场验证 | 通过（静态检查与单测） |
| 整改：AI Key 不再解密回显（固定掩码）；移除死代码（`WithTransactionAsync`、`DeleteOrphaned`、未用常量）、重复 DI 注册；会话过期清理纳入每日任务；Web 版本号纳入发布脚本（四处同步） | Release 编译 / `flutter analyze` / 版本脚本检查 | 通过 |
| 整改（UI 走查）：窄屏“筛选”按钮打开左侧抽屉并聚焦关键词；台账列宽按实际内容测量后调整（时间/状态/记录人/工位等不再截断）；导出弹窗班次/线体改为主数据下拉；照片查看弹窗图片自适应放大；未勾选“显示已删除”时删除后立即移出列表；新增记录同步“服务端总计”；设备 IP 显示规整为纯 IPv4 | 浏览器实测（1024×768 窄屏 + 1600×900 宽屏）逐项核对 + `dotnet test` + Web 构建 | 通过 |
| 整改（数据落盘）：`synchronous=FULL` + `wal_autocheckpoint=100`，每 5 分钟与退出时 `wal_checkpoint(TRUNCATE)`；主库 `ledger.db` 始终最新 | `DbTests` + 实测重启后仅复制 `ledger.db`（不带 `-wal`）即读到最新数据，`-wal` 约 4KB | 通过 |
| 新增：PC 工作台“数据目录”（顶部标签 + 探针面板“更改数据目录…”）可修改/保存数据目录并迁移现有数据 | 隔离实例实测：从配置指针目录启动 → 界面更改为新目录并迁移（ledger.db+16 张照片+2 个证书文件、写指针与审计）→ 重启后按新目录运行（7 条记录正常）→ “恢复默认数据目录”清除指针；`DataDirServiceTests` 7 例 | 通过 |
| 修复：管理员在 PC 端无法把记录状态改为关闭（历史记录所属归属选项已被删除/停用，或历史记录无归属时保存被拦） | 隔离实例浏览器实测：`机舱60大勾销`（归属 `own-process` 已删除）改“已完成”保存成功（v1→v2，归属保留显示“原归属（已停用/删除）”）；`vghhhhjjn`（历史无归属）改“已完成”保存成功（v2→v3）；新增 `RecordsServiceTests` 4 例（归属被删/线体停用原值不变可改状态、改选已删除归属仍 400、历史无归属改状态成功） | 通过 |
| 修复：Android APK 安装提示“解析失败：安装包没有签名文件” | ① `mobile/android/app/build.gradle.kts` release 分支强制 `enableV1Signing/enableV2Signing/enableV3Signing`；② 下载 v1.0.16 APK 逐项验签：`META-INF/CERT.SF`+`CERT.RSA`（`X-Android-APK-Signed: 2, 3`）、签名块 v2（`0x7109871a`）+v3（`0xf05368c0`）均存在且密码学验证通过（v2/v3 内容摘要匹配、v1 清单摘要匹配）、SHA-256 与 `SHA256SUMS-android.txt` 一致；③ **真机实测**（一加 15T / ColorOS 17.0.2）：该机已装 v1.0.1（旧的 CI debug 证书），覆盖安装 v1.0.15/v1.0.16 都报此文案；**卸载旧版后再装 v1.0.16 成功**（“安装完成”，版本 1.0.16）。结论：ColorOS 把“覆盖安装签名不一致”显示成“没有签名文件” | 通过（真机安装成功，根因已确认为签名不一致而非缺签名） |
| 修复：正式签名（`ANDROID_KEYSTORE_*` Secrets）路径解析（`storeFile` 由 `rootProject` 解析成 `mobile/android/keystore.jks`，而 CI 写到 `mobile/android/app/keystore.jks`，配置 Secrets 后构建会找不到 keystore） | `build.gradle.kts` 改为两处都能解析 `storeFile`，`signingConfigs.release` 与 debug 兜底分支统一用 `useReleaseKeystore` 判断，并支持可选 `storeType`（默认 PKCS12）；本地已用 keytool 17 生成正式 keystore（CN=ProblemLedger，RSA 2048，SHA256withRSA，30 年）并配置仓库 Secrets | CI `workflow_dispatch` run `51738650434`（`0.0.0-signcheck`，不发 Release）：构建成功；产物 APK 的 v1 `CERT.RSA` 证书为 `C=CN, O=ProblemLedger, CN=ProblemLedger`、SHA-256 指纹 `67:E7:0A:35:EE:66:83:CA:50:4C:D7:16:F4:09:CA:16:99:52:E1:AF:1F:DA:62:1E:95:35:2E:81:88:22:93:E1`（与 keystore 一致），签名块含 v2+v3，`META-INF/CERT.SF` 存在 | 通过（正式签名路径已在 CI 验证） |
| 修复：手机端“标记完成”对进行中的记录不生效（`record_form_modal._save` 里只在 `_status == draft` 时才把状态改成 closed，进行中记录点完提示“已标记为已完成并保存”但状态仍是进行中） | 抽出纯函数 `statusAfterSave(current, submitUpload, markClosed)`（`models.dart`）：标记完成 → closed（草稿/进行中/已完成都适用）、提交上传时草稿 → open、其余保持；`_save` 改用它；`util_test.dart` 新增 `statusAfterSave` 用例 | `flutter analyze` 0 issues、`flutter test` 7/7 通过 |
| 修复：手机端文字提示（浮动 SnackBar）遮挡右下角“新增/导出卡片”悬浮按钮（SnackBar 挂在最外层 RootShell Scaffold 上，不会避让内层 RecordsScreen 的 FAB） | `main.dart` 的 `snackBarTheme` 加 `insetPadding: EdgeInsets.fromLTRB(12, 0, 12, 84)`，SnackBar 整体抬到 FAB 之上（FAB 高 56 + 底边距 16） | `flutter analyze` 0 issues；真机确认待 v2.0.0 安装后 |
| 新增：台账导出「故障记录汇报表」EXCEL 模板（按现场模板版式：固定按业务日期/班次分页；可选按线体分文件，多条线体打包 zip；不按线体则合并为一张按天分页总表） | `dotnet test`（`ReportServiceTests` 6 例）+ 真实数据样例导出核对（工作表名/标题/字段映射/公式/下拉校验/隐藏辅助列/Logo/打印区域）+ Web 构建（导出弹窗新增模板与按线体分文件选项） | 90/90 通过；Web 构建通过 |
| 新增：版本更新提示（服务端代理 GitHub Releases：`/api/admin/update`、`/api/admin/update/check`、`/api/v1/app-update`；启动及每 6 小时自动检查 + 手动检查；PC 工作台横幅/说明弹窗/下载；手机端启动与 6 小时自动提示 + 设置页检查更新 + 打开浏览器下载 APK；离线/超时静默；发版 `release.ps1 -Notes` 写入 Release 说明） | `dotnet test`（`UpdateServiceTests` 19 例）；`flutter analyze` 0 issues、`flutter test` 7/7；Web 构建通过；真机与 GitHub 实际发布联调待 CI 新版本验证 | 服务端/前端/静态检查通过 |
| 修复：服务端改线体名称/问题归属后手机端主数据不同步（手机端此前只在“上传待传记录/重新配对”时才拉取 `bootstrap`，点“检查服务器状态”只显示版本号不刷新缓存） | 手机端新增 `PreviewBus.refreshIfChanged()`：核对 `presence.config_version`，变化即重新 `bootstrap` 并刷新缓存与 `server_config.config_version`；接入 APP 启动/回到前台（静默）、记录页下拉刷新、服务器页“检查服务器状态（手动）”（提示“主数据已更新到 vN”）；上传前对新建记录预检已停用/删除的问题归属并给出可操作提示；编辑页对失效归属显示黄色提示 | `flutter analyze` 0 issues、`flutter test` 7/7；服务端 109 项通过；真机待安装 v2.0.4 验证 |
| 新增：手机端记录表单支持「从相册」选择照片（此前只能拍照） | `record_form_modal.dart` 照片区新增“从相册”按钮，用 `file_picker`（`FileType.image`，多选）调用系统图片选择器，超 4 张时提示只取前 N 张，按“照片清晰度”压缩/原图保存，照片来源记为 `album`（PC 照片索引/服务端显示“相册”）；空态提示同步更新 | `flutter analyze` 0 issues、`flutter test` 7/7；真机待 v2.0.5 验证 |
| 整改（口径）：标准台账报表导出此前被服务端单页 1000 条上限截断（`Query` 单页），而故障模板用 `QueryAll` 取全 | `ReportService.GenerateExcel` 改用 `QueryAll(filter)`；`ReportServiceTests` 新增「`page_size=1` 仍导出全部记录」用例 | 112/112 通过 |
| 整改（口径）：标准报表按历史快照名分组，线体改名后同一条线在概览/线体汇总被拆成两行（开发文档 §17.B「线体统计以记录当前线体 ID 为准」；故障模板已按线体 ID 归并）；线体汇总“工位数”取自主数据 stations 表（工位已改自由文本，与实际记录无关） | 标准报表概览按线体统计、线体汇总、问题明细、交接-未关闭、照片索引统一按线体 ID 归并并显示当前主数据线体名（主数据已删除才回退快照）；“工位数”改为本期记录涉及的不同工位名称数；`ReportServiceTests` 新增改名归并 + 工位数用例 | 112/112 通过 |
| 整改（口径）：PC 台账/抽屉/打印/报表页显示历史快照名（`下铺线`），与手机端/主数据当前名（`下部线`）不一致；报表页概览只统计台账单页 500 条 | 记录接口（Query/LoadRow）新增当前主数据名称 `lineName`/`stationName`（快照字段保留为历史字段）；Web 台账、抽屉、编辑弹窗、重新归类、打印、照片标题、导出弹窗统一显示当前名称；报表页自行按 1000 条/页取全后统计（不再使用台账单页数据）；线体汇总按 `lineId` 归并；`RecordsServiceTests` 新增改名后返回新名用例 + Web 构建 | 112/112 通过；Web 构建通过 |
| 整改（口径）：探针“今日新增”实为业务日期=今天的记录数、“最近上传”实为各设备最近一次认证通信（`devices.last_seen_at`） | 标签改为“今日记录（业务日期）”“最近设备通信”；USER_GUIDE/DEPLOYMENT 同步说明口径 | Web 构建通过；代码核对 |
| 文档口径/过时内容清理：mobile/README 字段规则（仅问题+开始时间必填、工位选填）与签名说明过期；AGENTS 目录清单缺项；BUILD_AND_RELEASE / DEPLOYMENT / README / TEST_REPORT “当前版本”与用例数过期；THIRD_PARTY 版本日期过期、file_picker 用途；smoke.ps1 注释过期 | 逐项按代码与锁文件核对并更新（版本 `v2.0.5`、服务端用例 112→133、AGENTS 补 `lineName`/`stationName` 名称与统计口径约定） | 与 `git tag` / GitHub Release `v2.0.5` / 锁文件 / 测试输出核对一致 |
| 修复：分发 exe 在新主机不会主动放行 Windows 防火墙端口（手机连不上）；「检测端口 / 防火墙」此前只测本机 `127.0.0.1:17861` 监听（且误报成功），不检查防火墙 → UI 返回“正常”但实际 17860 未放行 | 新增 `server/Infrastructure/FirewallService.cs`：COM `HNetCfg.FwPolicy2` 读取当前网络配置下有效启用的入站允许规则（TCP/任意协议、端口匹配或任意、未限定程序或本程序、远程任意/本地子网；排除应用容器 `LocalAppPackageId` 与限定用户规则），20 秒缓存；启动时自动检测并添加规则 `ProblemLedger LAN 17860`（管理员直接 `netsh advfirewall firewall add rule ... profile=any`，非管理员 `Verb=runas` 弹一次 UAC）；`/api/admin/probe/port-check` 改为真实「TCP 监听表 + 防火墙放行」检测（`ok=监听&&放行`），新增 `/api/admin/probe/firewall-allow` 一键放行，探针带 `lan_firewall_allowed/lan_firewall_detail/lan_firewall_profiles`；PC 探针未放行时显示黄色提示，点“检测端口 / 防火墙”弹窗显示明细并可“自动放行端口（需管理员授权）” | `FirewallServiceTests` 21 例（133/133 通过）；本机调试实例实测：规则缺失时启动自动执行放行（本机 UAC 设为自动提权，实测添加成功并可复查命中 `ProblemLedger LAN 17860`）；有规则时 `/api/admin/probe`、`port-check` 返回 `lan_firewall_allowed=true`、`matched_rules=["ProblemLedger LAN 17860"]`、`ok=true`；早期一次验证中 `ok=false` + `firewall_allows=false` + `summary` 指明“当前网络：公用、未放行”且启动日志打印 `[防火墙] ... 未放行，尝试自动放行`；Web 构建通过。**正常 UAC 提权（点“是”）与新主机首次安装待现场验证** |

---

## 4. 验收用例对照（开发文档 §14.2）

状态说明：**自动化通过** = 本次有自动化结果直接支撑；**部分验证** = 服务端/单元测试覆盖了核心逻辑，但端到端还需真机或现场；**待现场验证** = 依赖真机、现场网络或外网服务，本次环境无法执行。

| # | 验收用例 | 状态 | 证据 / 说明 |
|---|---|---|---|
| 1 | 离线记录（飞行模式、杀进程后数据保留） | 待现场验证 | 本机无 Android 设备；本地 SQLite + 照片存储为离线实现，待真机执行 |
| 2 | 不自动联网（静置 10 分钟无请求） | 部分验证 | 代码审查：无后台定时任务，联网仅由按钮触发；待真机抓包确认 |
| 3 | 查找服务器（同 WiFi 扫描、可取消、手动兜底） | 待现场验证 | 扫描实现与手动兜底入口已核对；需现场 WiFi/防火墙环境 |
| 4 | 配对（错误/过期/重复使用被拒，设备列表更新） | 部分验证 | 冒烟覆盖 6 位配对码、一次性使用、配对成功、bootstrap/presence、设备列表；过期与 5 次尝试上限由 `DeviceService` 实现并有单元逻辑，未单独自动化；配对请求已固定探针核验过的证书指纹，真机验证待现场 |
| 5 | 上传与幂等（照片/记录重试不重复） | 自动化通过 | 冒烟：照片幂等、记录幂等重放、哈希不匹配 400 |
| 6 | 中断恢复（上传中断不丢数据、无脏记录） | 部分验证 | 本地队列 + 幂等 + 乐观锁机制；待真机断网/杀进程实测 |
| 7 | 版本冲突（比较并选择，不丢服务端版本） | 部分验证 | 冒烟：409 + 差异数据；手机端差异对比 UI 已实现，待真机操作验证 |
| 8 | 班次跨零点（23:50/00:10、白班前 1 分钟、报表一致） | 自动化通过 | `ShiftRulesTests` 8 个边界点 + 示例用例 + 生效日期；`TimeUtilTests`；手机预览 `util_test.dart` |
| 9 | 报表核对（筛选、条数、未关闭数、照片索引） | 部分验证 | 冒烟生成 xlsx 成功；`line-summary/待关闭/照片索引` 表结构已核对（样例报表 `test-report.xlsx`）；标准报表新增单测覆盖全量导出（不受分页截断）、按当前线体名归并、工位数口径，报表页改为按全量筛选结果统计；条数比对需现场数据 |
| 10 | 人工编辑（改/补照片/软删/恢复/审计/冲突提示） | 部分验证 | 冒烟覆盖编辑、软删、恢复、审计存在；补照片与手机冲突提示待真机 |
| 11 | 界面适配（1920×1080 居中、1366×768 可用） | 待现场验证 | 窄屏折叠逻辑已实现（`max-width:1500px` 收起左右栏为抽屉）；需在目标分辨率人工确认 |
| 12 | 单 exe 部署（干净 Windows 无 .NET） | 部分验证 | 本次单文件发布 + 本机启动 + 探针/健康检查通过；干净机器验收待现场 |
| 13 | AI 流程（测试连接、发送确认、引用、AI 标识、失败提示） | 部分验证 | 界面与接口已核对（发送确认列明条数/字段/服务商/模型，结果带引用与“AI 生成，需人工复核”）；未配置真实 AI 服务，待用 DeepSeek/厂内网关实测 |
| 14 | 备份恢复（模拟损坏后恢复） | 待现场验证 | 备份 API 与文件级备份/恢复步骤已写入 [DEPLOYMENT.md](DEPLOYMENT.md) §6；本次未做破坏性恢复演练，现场需演练并登记 |
| 15 | 权限与安全（撤销设备、证书变化拒绝、未登录拒绝） | 部分验证 | 未登录管理 API 401、无设备令牌 401 已实测；`/api/admin/*` 非回环来源 403 由中间件强制（`NetworkUtil.IsLoopback` 有单测，局域网端到端待现场）；设备撤销、证书固定拒绝待真机 |
| 16 | 全离线运行（断外网仅局域网） | 待现场验证 | 除 AI 外无公网请求的设计约束；需断网现场验证 |
| 17 | 手机本地导出（飞行模式导出 zip、可打开 xlsx、照片路径） | 待现场验证 | 导出逻辑（筛选、上限 500 条/2000 张、zip 结构）已核对；待真机导出并解压验证 |
| 18 | 分享卡片（1080×1920、最多 5 张、系统分享面板） | 待现场验证 | 生成与分享实现已核对；待真机验证微信/企业微信分享 |

---

## 5. 已知限制与未覆盖项

1. **本机无 Android SDK**：APK 只能由 CI 构建。最新 CI 为 `v2.0.6`（run `51891189775`，资产数量与 SHA256SUMS 已核对；签名配置与 v2.0.0 相同，v1+v2+v3 由 `build.gradle.kts` 强制、证书 `CN=ProblemLedger`）；真机安装曾在 v1.0.16（未配正式签名、卸载旧版后）一加 15T（ColorOS 17.0.2）验证成功，v2.0.0 起的固定正式签名包真机安装/覆盖升级待现场确认。CI 自 v1.0.17 起改用固定正式签名（Secrets 已配置）→ 同证书版本可直接覆盖升级；本机仍未跑过真机功能/联动测试（配对、离线记录等仍需现场试点）。
2. **无真机/现场试点**：离线记录、相机权限、扫描失败提示、冲突 UI、分享面板、飞行模式导出等 14.2 中依赖设备与网络环境的用例需按 §14.3 现场试点执行。
3. **AI 外部服务未实网调用**：超时/限流/无外网错误映射与结果校验逻辑已实现，但未连接真实服务商验证。
4. **备份恢复演练未执行**：仅有 API/脚本与文档流程，未模拟数据库损坏恢复。
5. **未做性能与并发压测**：当前定位单管理员、少量配对手机、人工触发上传；无自动同步并发压力。
6. **未做第三方安全渗透测试**：安全结论基于设计与实现控制（回环管理端、CSRF/Origin 校验、设备令牌、证书指纹固定、DPAPI、审计与软删除）。
7. **依赖版本提示**：`flutter pub get` 提示 24 个包有更新版本（与当前约束不兼容），不影响构建与测试；升级依赖时需重新核对 [THIRD_PARTY_LICENSES.md](../THIRD_PARTY_LICENSES.md)。

---

## 6. 结论

- 服务端单元测试 133/133、接口冒烟 `FAILURES: 0`、Web 构建、`flutter analyze`（0 issues）与 `flutter test`（7/7）全部通过；Release 编译 0 警告 0 错误；单文件 exe 可启动并服务。
- 与自动化覆盖直接相关的验收用例（5、8）通过；核心逻辑（4、6、7、9、10、13、15）有部分验证；依赖真机/现场/外网的用例（1、2、3、11、12、14、16、17、18）列入现场试点清单，按 [DEPLOYMENT.md](DEPLOYMENT.md) 与开发文档 §14.3 执行后补充本报告。

---

## 7. 复现命令

```powershell
# 全量本地验证（web 构建 + 133 项服务端单测 + flutter analyze/test）
powershell -ExecutionPolicy Bypass -File scripts\release.ps1 -VerifyOnly

# 仅服务端单测 / 仅编译
dotnet test tests\ProblemLedger.Server.Tests -v q --nologo
dotnet build server\ProblemLedger.Server.csproj -c Release -t:Rebuild -v q --nologo

# 接口冒烟（全新临时数据目录 + 无托盘）
Stop-Process -Id <旧PID> -Force -ErrorAction SilentlyContinue
Remove-Item D:\6666\tmp-smoke-data -Recurse -Force -ErrorAction SilentlyContinue
$p = Start-Process -FilePath 'D:\6666\ProblemLedger\publish\ProblemLedger.exe' `
  -ArgumentList '--no-open','--no-tray','--data-dir','D:\6666\tmp-smoke-data' -PassThru
Start-Sleep -Seconds 6
powershell -ExecutionPolicy Bypass -File scripts\smoke.ps1     # 期望 FAILURES: 0
Stop-Process -Id $p.Id -Force
Remove-Item D:\6666\tmp-smoke-data -Recurse -Force
```

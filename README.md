# 焊装现场问题台账系统 v2.0.7

按《焊装现场问题台账系统_开发文档_v1.5》实现的完整工程：

| 目录 | 内容 |
|---|---|
| `server/` | ASP.NET Core (.NET 10) 服务端：HTTPS :17860（手机/局域网）、HTTP 127.0.0.1:17861（PC 本机工作台）、内嵌 React SPA、SQLite(WAL)、ClosedXML 报表、AI 代理、自签证书与指纹固定 |
| `web/` | React + TypeScript + Vite + AG Grid Community 的 PC 台账工作台（Ribbon、冻结列、工作表标签、详情抽屉、探针面板、报表、AI、审计、主数据、导入手机台账 zip、文本补录） |
| `mobile/` | Flutter Android 离线 APP：SQLite 本地记录、相机拍照/从相册选图、离线导出 zip（台账.xlsx 含线体ID/问题归属ID 列 + 照片 + 说明）、1080×1920 分享卡片、手动扫描/配对/上传/冲突处理、服务器 IP 变化自动找回（ServerRelocator）、版本更新提示 |
| `contracts/openapi.json` | 接口契约概要 |
| `scripts/smoke.ps1` | 接口冒烟测试（配对、照片幂等、版本冲突、字段校验、报表、软删除恢复、审计等） |
| `scripts/publish.ps1` | 单 exe 发布脚本（win-x64 自包含） |
| `scripts/local-run.ps1` | 本机使用验证：构建最新 Web+服务端并用现有数据目录启动验证实例（写 `.local-verify.json` 源码指纹） |
| `scripts/source-fingerprint.ps1` | 运行时代码源码指纹（忽略版本号变化），供本地使用验证与发版前校验共用 |
| `scripts/release.ps1` | 发布脚本：同步版本号 → 本地验证 → 提交 → 打 tag → 推送（git 失败回退 GitHub REST API）；打 tag 前校验本地使用验证与每日单版本约束，并列出上一版本以来的提交提醒 `-Notes` 覆盖全部改动 |
| `docs/BUILD_AND_RELEASE.md` | 打包 / 发布 / 分发 / 运行参数 / 踩坑清单（Agent 操作手册） |
| `docs/DEPLOYMENT.md` | 部署手册：首次部署、防火墙/网络、开机自启、数据目录、备份恢复、升级迁移、故障排查 |
| `docs/USER_GUIDE.md` | 使用说明：手机端（配对/记录/上传/冲突/本地导出/分享卡片）与 PC 工作台（台账/探针/报表/AI/主数据/审计） |
| `docs/TEST_REPORT.md` | 测试报告：当前版本 + 最近一次验证命令输出摘要（`release.ps1` 验证/发版时自动重写） |
| `docs/test-reports/` | 历史版本测试报告归档（`vX.Y.Z.md`，含 §14.2 验收用例对照） |
| `THIRD_PARTY_LICENSES.md` | 第三方依赖与许可证清单（NuGet / npm / pub） |
| `AGENTS.md` | 给后续 Agent 的仓库入口说明与必守约定 |
| `tests/ProblemLedger.Server.Tests` | 服务端单元测试（班次跨零点/边界、校验规则、时间换算、设置与管理员密码） |

## 快速开始（开发）

```powershell
# 1) 前端构建（产物写入 server/wwwroot，随服务端内嵌进 exe）
cd web
npm install
npm run build

# 2) 服务端运行
cd ../server
dotnet run -- --data-dir D:\data\ProblemLedger
# 浏览器打开 http://127.0.0.1:17861 完成首次启动（设置管理员密码）
# 手机访问 https://<本机IP>:17860（自签证书，配对时固定指纹）
```

Windows 防火墙需放行“专用网络”入站 TCP 17860。

## 单 exe 发布

```powershell
# 先确保 server/wwwroot/index.html 已由 web 构建生成
powershell -ExecutionPolicy Bypass -File scripts\publish.ps1
# 产物：publish\ProblemLedger.exe（自包含 win-x64 单文件）
```

## 版本发布与分发（GitHub Actions → Release）

```powershell
# 发版前先用最新代码在本机使用验证（构建并在现有数据目录启动本机实例）
powershell -ExecutionPolicy Bypass -File scripts\local-run.ps1

# 升版本 → 本地验证 → 提交 → 打 tag vX.Y.Z → 推送（CI 自动构建 APK + exe 并发布 GitHub Release）
# -Notes 写清本版本全部改动（含上一版本以来的累计改动），Release 说明即 APP/服务端更新提示内容
powershell -ExecutionPolicy Bypass -File scripts\release.ps1 -Version 2.0.7 -Push

# 仅本地验证（web 构建 + dotnet test + flutter analyze/test）
powershell -ExecutionPolicy Bypass -File scripts\release.ps1 -VerifyOnly
```

完整流程（CI 触发条件、产物命名、正式签名（已配置固定 keystore，见 §4.5）、网络受限时的 REST API 推送回退、运行参数、踩坑清单）见 [docs/BUILD_AND_RELEASE.md](docs/BUILD_AND_RELEASE.md)；Agent 入口说明见 [AGENTS.md](AGENTS.md)。

运行时数据在 exe 同目录 `data/`（数据库 `ledger.db`、`photos/`、`certs/`、`backups/`、`logs/`），服务日志写入 `data/logs/server.log`。
启动后不显示命令行窗口，收敛为 Windows 系统托盘图标：双击托盘图标或右键“打开本机工作台”打开工作台；右键“退出服务（关闭进程）”停止服务端（首次运行尚未设置管理员密码时会自动打开浏览器）。
可用 `--data-dir <目录>` 或环境变量 `PROBLEMLEDGER_DATA_DIR` 指定数据目录；`--no-open` 不自动打开浏览器；`--open` 强制启动时打开浏览器；`--no-tray` 不创建托盘图标（调试/无桌面环境用）。
忘记管理员密码：在托盘退出服务后执行 `ProblemLedger.exe --reset-password`（清除密码，下次启动进入首次启动向导）或 `ProblemLedger.exe --reset-password <新密码>`（至少 8 位），详见 [docs/DEPLOYMENT.md](docs/DEPLOYMENT.md) §3.3。

现场部署与日常使用请分别阅读 [docs/DEPLOYMENT.md](docs/DEPLOYMENT.md) 与 [docs/USER_GUIDE.md](docs/USER_GUIDE.md)；测试结果见 [docs/TEST_REPORT.md](docs/TEST_REPORT.md)。

## 测试

```powershell
# 服务端单元测试
dotnet test tests\ProblemLedger.Server.Tests

# 接口冒烟（服务端启动后，使用全新数据目录）
powershell -ExecutionPolicy Bypass -File scripts\smoke.ps1

# 手机分析/测试（需 Flutter SDK）
cd mobile
flutter pub get
flutter analyze
flutter test
flutter build apk --release
```

一键本地验证 `powershell -ExecutionPolicy Bypass -File scripts\release.ps1 -VerifyOnly` 跑完后会自动把「当前版本 + 最近一次命令输出摘要」（含服务端/手机端用例数）写入 [docs/TEST_REPORT.md](docs/TEST_REPORT.md)；历史版本测试报告归档在 [docs/test-reports/](docs/test-reports/)（`vX.Y.Z.md`，发版时自动归档上一版）。

## 关键约定

- 业务日期/班次只由服务端按 `occurred_start` 和班次规则计算；跨零点班次后半段归前一天；规则按生效日期版本匹配。
- 记录字段：“工位”“问题描述”“发生开始时间”必填；`问题归属`（`ownership_id`）在手机端/PC 端编辑时为必选项（当主数据已配置归属选项时）；历史记录原归属已被停用/删除或本身无归属时，编辑其他字段（如把状态改为已完成）不强制补选，原归属保留显示为“原归属（已停用/删除）”；线体、简单分析、处理过程、照片、发生结束时间均可选填。工位为自由文本输入（手机端/PC 端均为必填输入框），无需在主数据中预先维护；历史记录中的工位主数据 ID 会自动显示为工位名称。
- 发生开始/结束时间可任意修改，服务端不按“当前时间”拦截（仅在结束时间填写时校验不得早于开始时间）。
- 主数据包括线体、班次、问题归属选项（PC 端“主数据配置”维护）与班次规则；工位改为记录内自由填写，不再需要在主数据中预设（历史工位主数据仍保留以兼容旧记录）；`config_version` 变更后手机端 presence/上传时自动拉取最新主数据。
- 手机端配对信息（服务器地址、证书指纹、设备令牌）长期保存在本机，WiFi 断开重连或 APP 重启后无需重新输入配对码；若服务器 IP 变化，手机端会在点击上传/检查状态/找回服务器时按 `server_id` + 证书指纹在当前 WiFi 自动找回已配对服务器并更新地址。
- 照片先传（`PUT /api/v1/photos/{sha256}`，内容寻址幂等）、记录后提交（`POST /api/v1/records`，版本乐观锁 + Idempotency-Key）。
- 手机端任何联网动作由用户点击触发（查找服务器 / 检查服务器状态 / 上传待传记录），无后台扫描与自动同步。
- 手机端离线导出 zip 与分享卡片（1080×1920，单次最多 5 张）不依赖服务器、不联网，只含本机记录；新版导出的「问题明细」末尾附 `线体ID`、`问题归属ID` 列，便于 PC 导入时按主数据 ID 精确匹配。
- 手机导出台账导入（现场人员提前下班、无法当面用手机上传时）：管理员在 PC 工作台「导入手机台账」选择经微信/飞书传来的 zip（`POST /api/admin/import/phone-export`，请求体为 zip 字节流，先预览后确认；`commit=true` 才写库）——服务端直接读 `台账.xlsx`「问题明细」与 `照片/{记录ID}/` 照片，按记录ID判重（服务器已存在的跳过，含已软删除；重复导入不产生重复记录）、草稿跳过；业务日期/班次由服务端按发生开始时间重算；线体/问题归属按 `线体ID`/`问题归属ID` 或名称匹配主数据（未匹配按未指定导入并在结果中提示）；主数据已配置问题归属选项时，若导出包缺问题归属列（旧版手机端导出）或行内未填归属，仍会导入但归属为空，并在逐行结果提示需人工补填；导入记录来源标记 `phone_export_import`，逐条写 `record.create` 审计并另写一条 `import.phone_export` 汇总审计。
- 文本台账补录（服务端预设工作流）：管理员在 PC 工作台 Ribbon「文本补录」粘贴现场文本式故障简报（`POST /api/admin/workflows/text-ledger`，JSON 请求体，先解析预览；`commit=true` 才写库）。支持分组标题行（如 `后地板白班` / `主线夜班`，可带 `日期：yyyy-MM-dd`）、明细行（`RF170APC PX03检测故障 12:42-12:43`，工位为行首编号，问题保留原文）、括号备注（原因/分析类 → 简单分析，如 `板件变形`；处理/工艺类 → 处理与解决，如 `工艺减垫片`；也可显式写 `分析：`/`处理：`/`归属：`/`记录人：`）、时间写法 `HH:mm-HH:mm` 或 `1:10开始，记录5分钟`；业务日期默认昨天（可传 `business_date`），业务日期/班次由服务端按发生开始时间与班次规则重算（凌晨归前一业务日夜班）；按「同一线体 + 同一发生开始时间」判重（台账已有或文本内重复则跳过）；问题归属按关键词推断（板件/变形→板件原因、夹紧/风车/托盘等→机械故障、传感器/信号/检测等→电气故障），未识别时在结果中提示人工选择。解析优先使用已配置并启用的 AI 服务（`use_ai`/`provider_id`，OpenAI 兼容，提示词只解析文本、不编造缺失时间），未配置/失败/无结果时自动回退内置文本规则解析并在 `warnings` 提示；AI 调用记入 `ai_runs`（`task_type=text_ledger_extract`）。导入记录来源标记 `text_intake`，逐条写 `record.create` 审计（原因：补录 yyyy-MM-dd 现场故障信息（记录人）），并写一条 `import.text_ledger` 汇总审计。
- PC 端台账导出支持两种模板：标准报表（概览/线体汇总/问题明细/交接-未关闭/照片索引）与「故障记录汇报表」模板（`POST /api/admin/reports` 传 `template=fault`，固定按业务日期/班次/线体分页——每条线体当班单独一页、只含该线体故障，页底统计该线体的当日总生产时间/单班总产量/开动率；不同线体的故障信息不再混在同一页；备注列写该条记录的发生时间段 `HH:mm–HH:mm`，未填结束时间只写开始时间）。
- 名称与统计口径：记录返回当前主数据名称 `lineName`/`stationName`（主数据行已不存在时回退历史快照 `lineNameSnapshot`/`stationNameSnapshot`）；PC 台账、报表页、打印与 Excel 导出都显示当前名称，并按线体 ID 归并统计（线体改名后历史记录随新名称显示/统计，不再按旧快照名拆成两组）；标准报表导出为筛选条件下全量记录（不受台账单页 500 条、服务端单页 1000 条限制）；线体汇总“工位数”为本期记录涉及的不同工位名称数。
- 更新提示（GitHub Releases）：服务端启动时及每 6 小时访问 `api.github.com/repos/sljssboli/weld-problem-ledger/releases/latest` 并缓存（6 小时节流，离线/超时静默失败，可用 settings `update_enabled=0` 关闭、`update_repo` 改仓库）；PC 工作台顶部横幅/“检查更新”展示改动说明与 exe 下载；手机端经 `/api/v1/app-update?current_version=...` 查询服务端缓存（手机无需外网），启动时及每 6 小时自动提示、设置页可手动检查，下载 APK 走系统浏览器（同签名覆盖安装）。发版时用 `release.ps1 -Notes` 写清改动，`Release body` 即更新提示内容。
- AI 只在 PC 端人工确认后由服务端调用 OpenAI 兼容接口；Key 用 Windows DPAPI 加密，只写不读；分析结果带引用与校验，不自动写入台账；文本补录工作流调用 AI 只用于结构化解析，仍须预览确认后才写入，且未配置/失败时回退内置规则。
- 管理员单密码（PBKDF2 120k 次）+ HttpOnly/SameSite=Strict 会话 Cookie + CSRF 校验；`/api/admin/*` 仅允许本机回环来源（局域网访问返回 403）。
- Windows 防火墙：服务端启动时自动检测入站 TCP 17860，缺失时自动添加放行规则 `ProblemLedger LAN 17860`（TCP 入站允许、域/专用/公用网络；管理员进程直接执行 netsh，非管理员弹一次 UAC 授权，取消可在 PC 探针“检测端口 / 防火墙”中点“自动放行端口”重试）；探针“检测端口 / 防火墙”返回真实监听状态与防火墙是否放行（不是只测本机端口），未放行时探针面板显示黄色提示。
- 删除均为软删除并可恢复，修改/删除/重新归类/配对/主数据变更/AI 配置均写审计日志。

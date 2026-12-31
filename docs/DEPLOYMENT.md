# 部署手册（现场部署与运维）

面向现场部署与运维人员：首次安装、防火墙/网络、开机自启、数据目录、备份恢复、升级迁移与故障排查。
构建、打包、发版流程见 [BUILD_AND_RELEASE.md](BUILD_AND_RELEASE.md)；日常操作见 [USER_GUIDE.md](USER_GUIDE.md)。

当前版本：`v2.0.7`（本手册随版本发布同步更新）。

---

## 0. 交付物与校验

| 交付物 | 文件名 | 下载地址模板 |
|---|---|---|
| Windows 单 exe（win-x64 自包含） | `ProblemLedger-win-x64.exe` | `https://github.com/sljssboli/weld-problem-ledger/releases/download/v<X.Y.Z>/ProblemLedger-win-x64.exe` |
| Windows 校验值 | `SHA256SUMS-windows.txt` | `.../releases/download/v<X.Y.Z>/SHA256SUMS-windows.txt` |
| Android APK | `ProblemLedger-android-v<X.Y.Z>.apk` | `.../releases/download/v<X.Y.Z>/ProblemLedger-android-v<X.Y.Z>.apk` |
| Android 校验值 | `SHA256SUMS-android.txt` | `.../releases/download/v<X.Y.Z>/SHA256SUMS-android.txt` |

下载后核对 SHA-256：

```powershell
Get-FileHash .\ProblemLedger-win-x64.exe -Algorithm SHA256
Get-FileHash .\ProblemLedger-android-v2.0.7.apk -Algorithm SHA256
# 与 Release 页的 SHA256SUMS-*.txt 内容比对
```

---

## 1. 环境要求

| 项 | 要求 |
|---|---|
| 服务端操作系统 | Windows 10 / 11 x64（**不需要**预装 .NET 运行时，exe 自包含） |
| 服务端硬件 | 双核及以上、8 GB 内存、数据盘剩余 ≥ 5 GB（探针低于 5 GB 会告警） |
| 固定地址 | 建议在路由器/DHCP 为服务端电脑保留固定 IP，并关闭睡眠/休眠 |
| 端口 | 局域网 `TCP 17860`（HTTPS，手机端）、本机 `127.0.0.1:17861`（HTTP，PC 工作台）；被占用时启动失败（退出码 4），不会静默换端口 |
| 手机 | Android 8.0（API 26）及以上，安装 `ProblemLedger-android-v*.apk` |
| 网络 | 手机与服务器在同一局域网 / WiFi；AP 不得开启“客户端隔离”，不能是访客网络或跨 VLAN |
| 权限 | 首次放行防火墙需要管理员权限；日常运行普通用户即可 |

---

## 2. 首次部署（约 10 分钟）

### 2.1 放置并启动服务端

1. 把 `ProblemLedger-win-x64.exe` 放到固定目录（建议纯英文路径），例如 `D:\ProblemLedger\ProblemLedger.exe`。**不要放在桌面/下载目录/网络共享盘**。
2. 双击运行。程序为 `WinExe`，没有命令行窗口，启动后收敛为系统托盘图标。
3. 首次运行（尚未设置管理员密码）会自动打开浏览器 `http://127.0.0.1:17861`，进入**首次启动向导**：
   - 服务端名称（手机扫描列表与探针中显示）；
   - 管理员密码（至少 8 位）与确认密码；
   - 点“完成初始化并进入工作台”。
4. 初始化会自动完成：
   - 创建数据目录（默认 exe 同目录 `data\`，不可写时回退 `%LOCALAPPDATA%\ProblemLedger\data`）；
   - 建库并迁移到当前 schema（SQLite WAL，`data\ledger.db`）；
   - 生成自签 HTTPS 证书（`data\certs\server.pfx` 与指纹 `fingerprint.txt`）；
   - 写入默认主数据：4 条线体（机舱线 / 后地板线 / 下部线 / 主线）、班次（白班 08:00–20:00、夜班 20:00–次日 08:00）、班次规则「默认两班制」（2020-01-01 起生效）、问题归属 7 项（机械故障 / 电气故障 / 机器人故障 / 板件原因 / 人为故障 / 吃饭+休息 / 其他，取自《故障记录汇报表》模板的故障分类）；
   - 自动检测并尝试放行 Windows 防火墙入站 TCP 17860（规则 `ProblemLedger LAN 17860`，TCP 入站允许、域/专用/公用网络）：以管理员身份运行时直接添加；普通权限运行时会弹出一次 **UAC 授权**窗口，点“是”即可；取消不影响服务启动，可在探针面板“检测端口 / 防火墙”里自动放行（见 §2.2）。
5. 后续启动不再弹浏览器：双击托盘图标、左键单击托盘图标或右键“打开本机工作台”打开工作台；右键“退出服务（关闭进程）”停止服务端。

### 2.2 放行 Windows 防火墙

服务端启动时会**自动检测并尝试添加入站放行规则** `ProblemLedger LAN 17860`（TCP 入站允许，域/专用/公用网络）：以管理员身份运行时直接添加；普通权限启动时会弹出一次 UAC 授权，点“是”即可。启动日志 `data\logs\server.log` 会记录 `[防火墙] ...`；PC 工作台探针面板“检测端口 / 防火墙”会显示真实的**端口监听 + 防火墙放行**状态，未放行时可点“自动放行端口（需管理员授权）”。

自动放行未成功（取消了 UAC、被组策略或第三方防火墙接管）时，以管理员身份打开 PowerShell 手动放行：

```powershell
# 确认当前网络类别
Get-NetConnectionProfile

# 放行局域网 HTTPS 17860（与自动规则一致：域/专用/公用网络）
New-NetFirewallRule -DisplayName "ProblemLedger LAN 17860" -Direction Inbound -Protocol TCP -LocalPort 17860 -Action Allow -Profile Any

# 查看已建规则
Get-NetFirewallRule -DisplayName "ProblemLedger*" | Format-Table DisplayName,Enabled,Direction,Profile
```

- 只放行局域网 HTTPS 端口 `17860`；**不要**把 `17861` 放行到局域网：它只应监听 `127.0.0.1`。
- 如不希望公用网络也可访问，可把服务器网络设为“专用网络”，再把该规则 `Profile` 收窄为 `Private,Domain`（`Set-NetFirewallRule -DisplayName "ProblemLedger LAN 17860" -Profile Private,Domain`）。

### 2.3 确认服务地址

PC 工作台右侧**服务器探针**面板会显示：

- 服务状态 / 版本 / 服务名称 / 运行时长；
- 局域网 IP 列表与监听端口（`17860（HTTPS）/ 17861（本机）`）；
- 证书指纹短码（8 位十六进制）——手机配对时要核对；
- 数据目录剩余空间、记录总数、今日记录（按业务日期 = 今天，不含软删除）、最近设备通信时间（各设备最近一次认证通信）；
- 已配对设备列表与最近通信时间。

手机访问地址：`https://<探针面板显示的局域网 IP>:17860`（自签证书，不使用浏览器直接打开，由 APP 固定证书指纹）。

### 2.4 配对第一台手机

1. 手机连接厂内 WiFi，安装并打开 APP，进入底部“服务器”标签页。
2. 确认“当前网络”显示“是否 WiFi：是”，记下手机 IP / 前缀；扫描端口默认 `17860`。
3. 点“查找服务器”（只扫描本机所在 /24 网段、仅手动触发）。
4. PC 端生成配对码：台账页 Ribbon “生成配对码”，或探针面板“生成配对码”。配对码为 6 位数字，**5 分钟内有效、一次性**，最多允许 5 次尝试，超限即失效需重新生成。
5. 手机端在扫描结果里点选服务端，核对“证书指纹短码”与 PC 探针面板一致，填写“故障信息记录人员”和 6 位配对码，点“配对并缓存主数据”。
6. 扫描不到时可用“服务器地址（手动兜底）”直接输入 IP 和端口。

### 2.5 验收自检

- [ ] PC 探针“检测端口 / 防火墙”：局域网端口 17860 正在监听、Windows 防火墙已放行；
- [ ] 手机“服务器”页 → “检查服务器状态（手动）”：提示“服务器在线，主数据版本 vN，服务器时间 …”；
- [ ] PC 探针“已配对设备”出现该手机，状态为“近期通信”；
- [ ] 手机新增 1 条测试记录 → “提交上传” → “服务器”页“上传待传记录”成功；
- [ ] PC 台账出现该记录，业务日期/班次由服务端计算；打开照片可查看；
- [ ] 报表页筛选该记录并可“导出 Excel / 打印”；
- [ ] 删除测试记录（PC 软删除，可在“显示已删除”中恢复）；
- [ ] 按 §6 做一次备份并登记。

---

## 3. 运行参数与进程模型

| 参数 / 环境变量 | 说明 |
|---|---|
| `--data-dir <目录>` | 指定数据目录（优先级最高；此时界面“数据目录”不可修改） |
| 环境变量 `PROBLEMLEDGER_DATA_DIR` | 指定数据目录（次优先；此时界面不可修改） |
| 界面保存的配置 | `%LOCALAPPDATA%\ProblemLedger\data-dir.txt`（PC 工作台顶部标签“数据目录”里保存，见 §3.4） |
| 默认 | exe 同目录 `data\`；不可写时回退 `%LOCALAPPDATA%\ProblemLedger\data` |
| `--no-open` | 启动时不打开浏览器（已初始化过的数据目录默认就不打开） |
| `--open` | 强制启动时打开浏览器 |
| `--no-tray` | 不创建托盘图标（调试、无桌面环境或服务化运行用） |
| `--reset-password [新密码]` | 本机离线重置管理员密码，见 §3.3 |

- **单实例**：同一数据目录再次启动 exe 时不会再起第二个服务，只会打开工作台后退出；不同数据目录可各自运行，但默认端口相同，后者会因端口占用失败（退出码 4）。
- **日志**：`data\logs\server.log`（WinExe 的 `Console` 输出重定向至此，UTF-8；超过 5 MB 轮转为 `server.old.log`）。
- **退出码**（可用于脚本判断）：`0` 正常；`2` 数据目录初始化失败；`3` 数据库初始化失败；`4` 服务启动失败（如端口被占用）；`5` 执行 `--reset-password` 时服务仍在运行；`6` 新密码不足 8 位。
- **后台自动清理**：服务启动后每 24 小时清理 30 天前的同步请求日志（`sync_request_log`）与过期配对码/会话。

### 3.1 数据目录结构

| 路径 | 内容 | 是否必须备份 |
|---|---|---|
| `data\ledger.db`（及 `-wal` / `-shm`） | SQLite 数据库：记录、照片元数据、主数据、设备、会话、设置、审计、AI 运行记录 | 是 |
| `data\photos\` | 照片原文件（按 SHA-256 前两位分目录）+ `photos\thumbs\` 缩略图；内容寻址、幂等 | 是 |
| `data\certs\server.pfx`、`data\certs\fingerprint.txt` | 自签 HTTPS 证书与指纹；保留它，手机配对/固定指纹在重装后仍有效 | 是 |
| `data\backups\<yyyyMMdd-HHmmss>\` | `POST /api/admin/backup` 生成的手动备份（仅数据库 + `backup-info.txt`，不复制照片） | 可选 |
| `data\logs\` | `server.log` / `server.old.log` | 否 |

### 3.2 监听端口

| 端口 | 协议 | 绑定 | 用途 |
|---|---|---|---|
| 17860 | HTTPS（自签证书，手机端固定指纹） | `0.0.0.0` | 手机端 `/api/v1/*`：探针、配对、presence、bootstrap、照片/记录上传、软删除 |
| 17861 | HTTP | `127.0.0.1` | PC 本机工作台（内嵌 React SPA）与 `/api/admin/*` 管理接口 |

端口存在数据库 `settings` 表（`lan_port` / `local_port`），默认 17860 / 17861；如确需修改，先退出服务后用 SQLite 工具更新 `settings` 表。

### 3.3 忘记管理员密码（本机重置）

登录页不提供在线找回。先**退出托盘服务**（右键“退出服务（关闭进程）”，或 `Stop-Process -Id <PID> -Force`；确保没有 `ProblemLedger.exe` 进程），然后在本机执行：

```powershell
# 方式 A：清除管理员密码 → 下次启动自动进入“首次启动向导”重新设置（推荐）
$p = Start-Process -FilePath 'D:\ProblemLedger\ProblemLedger.exe' -ArgumentList '--data-dir','D:\ProblemLedger\data','--reset-password' -Wait -PassThru
$p.ExitCode          # 0 成功；5 服务仍在运行；6 新密码不足 8 位

# 方式 B：直接设为新密码（至少 8 位）
$p = Start-Process -FilePath 'D:\ProblemLedger\ProblemLedger.exe' -ArgumentList '--data-dir','D:\ProblemLedger\data','--reset-password','NewPass@2026' -Wait -PassThru

# 结果同时写入日志末尾
Get-Content 'D:\ProblemLedger\data\logs\server.log' -Tail 3 -Encoding UTF8
```

重置后重新启动服务端（方式 A 会自动打开浏览器向导；方式 B 用新密码登录）。已有登录会话只在重启前有效，重启后需重新登录。重置命令不会删除任何记录。

### 3.4 在界面里更改数据目录（存放位置）

入口：PC 工作台顶部标签 **数据目录**（服务器探针面板里也有“更改数据目录…”按钮）。步骤：

1. 在弹窗里填写新目录的**完整路径**（如 `D:\ProblemLedgerData`），或点“浏览…”在服务端电脑上弹出系统“选择文件夹”对话框。
2. 默认勾选 **迁移现有数据**：把 `ledger.db`（先做 WAL checkpoint，保证最新）、`photos\`、`certs\` 复制到新目录，原目录数据保留不动；证书一并复制，已配对手机无需重新配对。
   - 取消勾选则只改位置不复制：重启后新目录是全新空台账（原数据仍在旧目录）。
3. 点“保存数据目录”：写入 `%LOCALAPPDATA%\ProblemLedger\data-dir.txt`，并写审计 `data_dir.change`。
4. **重启服务端后生效**：托盘右键“退出服务（关闭进程）”→ 重新运行 `ProblemLedger.exe`。启动日志的“数据目录:”一行应为新路径。
5. 恢复默认：弹窗里点“取消已保存的更改”（清掉配置文件，下次启动回到默认位置）或“恢复默认数据目录”。

校验与限制：以 `--data-dir` 或 `PROBLEMLEDGER_DATA_DIR` 启动时界面禁用并提示；新目录不能与当前相同、不能是当前目录的子目录/上级目录、必须可写、且不能已含 `ledger.db`。`backups\` 与 `logs\` 不迁移，新目录首次启动时自动创建。

---

## 4. 网络与防火墙检查清单

逐项确认（排查“手机扫描不到/上传失败”时按顺序执行）：

1. **服务在运行且端口在听**：
   ```powershell
   Get-Process ProblemLedger | Select-Object Id,StartTime,Path
   Get-NetTCPConnection -State Listen | Where-Object { $_.LocalPort -in 17860,17861 } | Select-Object LocalAddress,LocalPort,OwningProcess
   ```
   期望：17860 监听 `0.0.0.0`/`::`，17861 只监听 `127.0.0.1`。
2. **网络类别是专用网络**：`Get-NetConnectionProfile` 的 `NetworkCategory` 应为 `Private`（公用网络请管理员改为专用：`Set-NetConnectionProfile -InterfaceAlias 'WLAN' -NetworkCategory Private`）。
3. **防火墙已放行**：工作台探针“检测端口 / 防火墙”应显示“已放行”（或 `Get-NetFirewallRule -DisplayName "ProblemLedger LAN 17860"` 规则存在且 `Enabled=True`，见 §2.2）；再用 `Test-NetConnection <服务器IP> -Port 17860` 在同一网段的另一台电脑上验证 TCP 可达性（`TcpTestSucceeded : True`）。
4. **手机与服务器同网段**：手机“服务器”页会显示手机 IP 与前缀；探针面板列出全部局域网 IP，选与手机同网段的那个。
5. **AP 未开启客户端隔离**、不是访客网络、未跨 VLAN；建议关闭手机 VPN（APP 检测到 VPN 会提示）。
6. **服务器不休眠、IP 不漂移**：电源选项“从不睡眠”，路由器做 DHCP 保留。
7. **手机与电脑时间尽量一致**：发生时间影响班次/业务日期预览；服务端业务时区固定为 UTC+8（中国标准时间），与 Windows 系统时区设置无关。

---

## 5. 开机自启

托盘程序需要交互桌面会话，推荐**登录后自启**（任一方式即可）。

### 5.1 任务计划（推荐）

```powershell
$exe = 'D:\ProblemLedger\ProblemLedger.exe'
$action  = New-ScheduledTaskAction -Execute $exe -Argument '--no-open' -WorkingDirectory 'D:\ProblemLedger'
$trigger = New-ScheduledTaskTrigger -AtLogOn -User "$env:USERDOMAIN\$env:USERNAME"
$trigger.Delay = 'PT20S'
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
  -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1) -ExecutionTimeLimit ([TimeSpan]::Zero)
Register-ScheduledTask -TaskName 'ProblemLedger' -Action $action -Trigger $trigger -Settings $settings `
  -Description '焊装现场问题台账服务端' -Force
```

### 5.2 启动文件夹（最简单）

`Win+R` 输入 `shell:startup`，在打开的文件夹中为 `ProblemLedger.exe` 创建快捷方式，并在“属性 → 快捷方式 → 目标”末尾加上 ` --no-open`。

### 5.3 无人登录 / 服务化运行

不需要托盘图标时，用 `--no-tray --no-open` 配合计划任务“不管用户是否登录都要运行”（或 NSSM 等工具）。此时退出服务用 `Stop-Process -Id <PID> -Force` 或任务管理器结束进程；工作台仍在 `http://127.0.0.1:17861` 可用。

> 服务化运行时请使用与日常登录**相同的用户账户**：AI API Key 用 DPAPI「当前用户」加密，以 SYSTEM 等其他账户运行会读不到已保存的 Key（需重新填写）。现场建议仍用登录后自启（带托盘）。

---

## 6. 备份与恢复

### 6.1 备份内容

必须备份三样：`data\ledger.db`（停止服务后连 `-wal`/`-shm` 一并拷）、`data\photos\`、`data\certs\`。
`certs\` 决定手机是否仍信任该服务端：保留证书与指纹 → 恢复后手机无需重新配对；丢失 → 启动时自动重新生成证书，所有手机必须重新输入配对码。

### 6.2 方式 A：服务内备份 API（仅数据库）

管理员登录工作台后调用（写审计 `backup.create`）：

```powershell
# 仅示意：需要已登录会话的 Cookie 与 X-CSRF-Token
# POST /api/admin/backup → data\backups\<yyyyMMdd-HHmmss>\ledger.db + backup-info.txt
# GET  /api/admin/backup → 列出已有备份目录
```

注意：此方式**不复制照片**（`backup-info.txt` 只统计照片文件数），照片需要另按 §6.3 复制。

### 6.3 方式 B：文件级完整备份（推荐每日）

先退出托盘服务，再执行（或安排在低峰期）：

```powershell
$src = 'D:\ProblemLedger\data'
$dst = "E:\ProblemLedgerBackup\$(Get-Date -Format yyyyMMdd-HHmmss)"
New-Item -ItemType Directory -Force $dst | Out-Null
robocopy $src $dst ledger.db ledger.db-wal ledger.db-shm /R:2 /W:2 /NP | Out-Null
robocopy "$src\photos" "$dst\photos" /E /R:2 /W:2 /NP | Out-Null
robocopy "$src\certs"  "$dst\certs"  /E /R:2 /W:2 /NP | Out-Null
# 保留最近 14 天
Get-ChildItem 'E:\ProblemLedgerBackup' -Directory |
  Where-Object { $_.Name -lt (Get-Date).AddDays(-14).ToString('yyyyMMdd') } |
  Remove-Item -Recurse -Force
```

备份完成后重新启动服务端。不要在服务运行中只复制 `ledger.db` 而漏掉 `-wal`（服务端会每 5 分钟及退出时把 WAL 合并回主库，但运行中的最后几笔写入仍可能只在 `-wal` 里，所以仍建议按 §6.3 连 `-wal`/`-shm` 一并拷，或优先使用 §6.2 备份 API）。

### 6.4 恢复步骤（并定期演练）

1. 退出托盘服务，确认 `Get-Process ProblemLedger` 为空；
2. 把现有 `data` 目录改名留存（如 `data.broken-20261225`），不要直接覆盖；
3. 将备份中的 `ledger.db`、`photos\`、`certs\` 复制回数据目录（目录须与启动参数 `--data-dir` 一致）；若手工改过库，删除残留的 `ledger.db-wal` / `-shm`；
4. 启动服务端 → 工作台登录 → 检查：记录总数/最近记录、照片可打开、报表可导出、探针显示设备与版本；
5. 手机端点击“检查服务器状态（手动）/上传待传记录”验证上传链路；
6. 演练结论登记到部署记录（§15.4 要求至少完整演练一次）。

> 若 `ledger.db` 损坏无法打开：以最近一次备份替换即可，`photos\` 为内容寻址文件，可直接复用未被删除的照片文件。

---

## 7. 升级与迁移

### 7.1 升级服务端 exe

1. 通知交班人员先把手机端“待上传”清空（设置页底部也可查看待上传条数）；
2. 退出托盘服务 → 按 §6.3 备份；
3. 用新 `ProblemLedger-win-x64.exe` 覆盖旧 exe（数据目录不动）；
4. 启动 → 打开工作台 → 探针确认版本号；
5. 抽查台账、照片、报表；数据库会在启动时按 `PRAGMA user_version` 自动迁移（当前 schema 版本 2），无需手工执行 SQL。

> 数据库迁移只向前不向后：升级后的数据目录不要再用旧版本 exe 打开。

### 7.2 升级手机 APK

- **v1.0.17 起仓库已配置固定正式签名**（`ANDROID_KEYSTORE_*` 4 条 Secrets，证书 `CN=ProblemLedger`，SHA-256 指纹 `67:E7:0A:35:EE:66:83:CA:50:4C:D7:16:F4:09:CA:16:99:52:E1:AF:1F:DA:62:1E:95:35:2E:81:88:22:93:E1`）：**v2.0.0 起新版本可直接覆盖升级**，无需卸载（版本号低于已装版本时除外，例如重置版本号那一版）。
- 只有一种情况仍需先卸载旧版：手机装的是 **debug 签名版（≤ v1.0.16）** 或签名证书发生变更的那一版——证书不一致时系统会提示“解析包错误/签名不一致”。卸载会清除本机未上传记录：先“上传待传记录”或“导出本机台账（zip）”留存。
- 若安装时提示“解析失败：安装包没有签名文件”：在一加 15T / ColorOS 17.0.2 上实测，这是**覆盖安装签名不同的 APK** 时的误导性文案（新旧包证书不一致，并非真的没有签名）；卸载旧版再装即可（实测 v1.0.16 卸载旧版后安装成功）。
- 未配置正式签名 Secrets 的仓库（每次 CI 用不同 debug 证书）则每次升级都必须先卸载旧版；配置方式见 [BUILD_AND_RELEASE.md](BUILD_AND_RELEASE.md) §4.5。**keystore 与密码务必离线备份，丢失后无法再覆盖升级。**
- 手机需 Android 8.0 及以上（minSdk 26）。

### 7.3 更换服务器电脑 / 迁移数据目录

1. 新电脑安装同版本 exe，先不要启动；
2. 复制整个 `data` 目录（含 `certs\`）到新电脑同一路径或通过 `--data-dir` 指定；
3. 新电脑放行防火墙 TCP 17860，设为专用网络，建议沿用原 IP（DHCP 保留）；
4. 启动服务端；手机端：同一 WiFi 下 IP 未变可直接“检查服务器状态”；IP 变化时 APP 在启动、下拉刷新、“检查服务器状态”、上传待传记录或自动检查更新发现原地址连不上时，会按 `server_id` + 证书指纹在当前 WiFi 自动找回已配对服务器；也可重新“查找服务器”直接连接已配对服务端（无需新配对码）；
5. 旧电脑停止使用并删除 exe 与 data（或按公司规定归档）。

---

## 8. 容量与数据保留

| 项目 | 默认 / 规则 |
|---|---|
| 单张照片大小上限 | 20 MB（`max_photo_mb`，手机端与 PC 端补传均校验；超限返回 `PHOTO_TOO_LARGE`） |
| 手机拍照压缩 | 默认“高清（最长边 ≤2560px，JPEG 85）”，可在手机“设置”切换为“原图上传” |
| 每条记录照片数 | 最多 4 张（选填） |
| 照片体积估算 | 高清约 0.5–1.5 MB/张；100 条/天 × 2 张 ≈ 100–300 MB/天 ≈ 3–9 GB/月，按年规划磁盘 |
| 磁盘告警 | 探针面板数据目录所在盘剩余 < 5 GB 时显示告警（`disk_warn`） |
| 日志 | `server.log` 超 5 MB 轮转为 `server.old.log`（各保留 1 份） |
| 同步请求日志 | 启动后每 24 小时自动删除 30 天前记录 |
| 数据库落盘（SQLite WAL） | 每次提交即同步落盘（`synchronous=FULL`）；WAL 超过 100 页（约 400 KB）自动合并回主库；另每 5 分钟及正常退出（托盘退出/进程退出）时执行 `wal_checkpoint(TRUNCATE)`，主库 `ledger.db` 始终为最新，`-wal` 文件保持很小 |
| 备份保留 | 由运维控制，建议 14 天（见 §6.3） |
| 手机本地存储 | “设置 → 本地存储”显示照片张数/占用/待上传数，可“清理已同步照片”（需确认服务端已有副本） |

---

## 9. 安全加固清单

- 管理端只监听 `127.0.0.1:17861`；局域网只暴露 `17860`（HTTPS 自签证书 + 手机端指纹固定）。服务端对 `/api/admin/*` 强制校验来源 IP，非回环来源（含经 `17860` 访问）一律返回 `403 FORBIDDEN`。
- Windows 防火墙只放行入站 TCP `17860`（自动规则 `ProblemLedger LAN 17860`）；不要放行 17861。
- 管理员密码 ≥ 8 位，PBKDF2-SHA256 120,000 次迭代存储；登录后为 HttpOnly + SameSite=Strict 会话 Cookie，写操作校验 `X-CSRF-Token` 与 `Origin`；不提供在线找回（仅 §3.3 本机重置）。
- 手机端设备令牌保存在系统安全存储（`flutter_secure_storage`）；丢失手机请在 PC 探针/设备列表“撤销”，该令牌立即失效（写审计）。
- 手机端证书固定：探针响应声明的指纹必须与 TLS 握手实际证书一致才会被列为候选；配对请求与后续全部接口都固定到该指纹，指纹不一致直接拒绝连接（`CERT_CHANGED`）。配对界面显示的指纹短码应与 PC 探针面板核对。
- AI API Key 用 Windows DPAPI（当前用户）加密，接口只写不读，界面只显示掩码；换 Windows 用户或重装系统后需要重新填写。AI 默认不配置、不启用，未配置不影响其他功能。
- 所有删除为软删除并写审计；修改/重新归类/主数据变更/配对/撤销/备份/AI 配置均写审计，可在工作台“审计记录”查询。
- 不要把 exe / 数据目录放在共享目录或公网映射盘；可对 `data` 目录做 NTFS 权限收紧（只允许服务账号与管理员）。
- 手机本地导出 zip 与分享卡片包含问题文本与照片，属敏感数据：由用户自行选择保存位置与传递对象；APP 不自动发送、不记录分享目标。
- 建议：给 exe 做内部代码签名以减少 SmartScreen/杀软误报；安装包只从 Release 页下载并核对 SHA-256。

---

## 10. 常见问题排查

| 现象 | 可能原因与处理 |
|---|---|
| 双击 exe 后没有窗口 | 正常：`WinExe` 收敛为托盘图标。查看通知区图标；首次运行会自动打开浏览器向导；日志在 `data\logs\server.log` |
| 浏览器打不开 `127.0.0.1:17861` | 服务未启动或已退出：看 `Get-Process ProblemLedger` 与日志；端口被占时退出码 4，释放 17860/17861 |
| 启动后立即退出 | 查看 `data\logs\server.log` 末尾；退出码 2/3/4 分别对应数据目录/数据库/端口问题 |
| `publish\data` 下无数据 / 数据写到别处 | exe 同目录不可写（如放在 `Program Files`）会回退到 `%LOCALAPPDATA%\ProblemLedger\data`；用 `--data-dir` 固定位置 |
| 手机扫描不到服务端 | 按 §4 逐项检查：防火墙 17860、专用网络、同网段、AP 客户端隔离、服务是否在运行；先看探针面板是否提示“Windows 防火墙尚未放行入站 TCP 17860”或点“检测端口 / 防火墙”看真实状态并“自动放行端口”；手机端“扫描完成”对话框会列出扫描范围与耗时；用“手动兜底”输入 IP 应急 |
| 探针提示“Windows 防火墙尚未放行入站 TCP 17860” / 端口检测 `ok=false` | 启动时自动放行被取消或规则被删除/禁用：在弹窗点“自动放行端口（需管理员授权）”并在本机 UAC 点“是”；或按 §2.2 手动放行。若复查仍无效，多为组策略/第三方防火墙接管，需联系 IT；`is_admin=false` 表示当前进程非管理员，自动放行一定会弹 UAC |
| 配对码无效 / 过期 / 尝试过多 | 配对码 6 位、5 分钟有效、一次性、最多 5 次尝试；在 PC 端重新“生成配对码” |
| 手机提示证书变化 / 连接被拒 | `data\certs` 被删或更换机器后重新生成了证书：重新“查找服务器”并输入新配对码。迁移时连同 `certs\` 一起复制可避免 |
| 上传提示版本冲突 | 手机和 PC 从同一版本分别修改：手机端“查看差异 / 处理冲突”选择“保留手机版本/采用服务端版本/稍后处理”（不会静默覆盖） |
| 上传失败后重试 | 幂等：照片 `PUT /api/v1/photos/{sha256}` 内容寻址，记录 `POST /api/v1/records` 带 `Idempotency-Key` 与 `expected_version`，重试不会重复创建 |
| 手机 IP 变了导致上传失败 | 点“检查服务器状态 / 上传待传记录”会按 `server_id` + 证书指纹在当前 WiFi 自动找回；或“查找服务器”直接连接已配对服务器 |
| PC 台账看不到某条记录 | 检查筛选条件（日期/班次/线体/工位/状态/关键词）；被删除记录需勾选 Ribbon“显示已删除”后恢复 |
| 报表记录数与表格不一致 | 报表按“业务日期 + 班次”归属，软删除默认不计入；报表弹窗可先“预览记录数”；两处筛选条件需一致 |
| 主数据改了手机没更新 | 主数据保存后 `config_version` 递增；手机端 presence / 下次上传时自动重新 `bootstrap`。可让手机点“检查服务器状态（手动）”触发 |
| 夜班记录归到了错误日期 | 业务日期/班次由服务端按 `occurred_start` + 班次规则计算，跨零点后半段归班次开始日；如规则有误请管理员在“主数据配置 → 班次规则”修正后用“重新归类”更正历史记录（写审计） |
| 忘记管理员密码 | 见 §3.3（退出服务后 `--reset-password`） |
| 托盘图标不见了 | 资源管理器通知区折叠；或服务以 `--no-tray` 启动。直接打开 `http://127.0.0.1:17861` |
| 探针显示磁盘告警 | 清理磁盘或扩容；把 `data` 迁移到更大的盘（§7.3） |
| 杀软/SmartScreen 拦截 exe | 将 exe 目录加入信任；或对 exe 做内部代码签名 |
| 手机本地导出 zip 打不开 | 确认使用系统“保存到文件”选择的位置；zip 内含 `台账.xlsx`、`照片/{记录ID}/`、`导出说明.txt`，未上传记录的班次为手机预览值 |
| 分享卡片超过 5 张 | 单次最多 5 张；缩小筛选或分批导出（APP 会提示） |

---

## 11. 部署检查表（可打印）

- [ ] exe 放在固定目录，首次运行完成“首次启动向导”，记录管理员密码保管方式；
- [ ] 防火墙放行 Inbound TCP 17860（专用网络），网络类别为 Private；
- [ ] 服务器固定 IP、关闭睡眠/休眠；
- [ ] 至少 1 台手机配对成功并可上传；PC 台账、照片、报表验证通过；
- [ ] 已配置开机自启并重启验证一次；
- [ ] 已完成一次备份 + 恢复演练并登记；
- [ ] 已按 §9 完成安全加固（密码强度、撤销丢失设备流程、备份保管）；
- [ ] 已阅读 [USER_GUIDE.md](USER_GUIDE.md) 并向现场记录人员培训：离线记录、交班上传、冲突处理、本地导出、分享卡片。

# 打包、发布与分发工作流（Agent 操作手册）

本文档记录本仓库当前真实的构建、打包、发布、分发流程，供后续 Agent 直接照做。
所有命令均以仓库根目录为工作目录（Windows PowerShell）。

- 仓库：`https://github.com/sljssboli/weld-problem-ledger`（Public）
- 当前版本：`v2.0.7`（v1.0.17 之后版本号重置为 2.0.0 作为固定正式签名新基线，Android versionCode 从 10017 → 20000；此后按 2.0.x 递增）
- 一键辅助脚本：[scripts/local-run.ps1](../scripts/local-run.ps1)、[scripts/release.ps1](../scripts/release.ps1)、[scripts/publish.ps1](../scripts/publish.ps1)、[scripts/smoke.ps1](../scripts/smoke.ps1)、[scripts/source-fingerprint.ps1](../scripts/source-fingerprint.ps1)
- 相关文档：[部署与运维手册](DEPLOYMENT.md)、[使用说明](USER_GUIDE.md)、[测试报告](TEST_REPORT.md)（当前版本 + 最近一次命令输出摘要，`release.ps1` 自动重写；历史版本归档在 `docs/test-reports/vX.Y.Z.md`）、[第三方许可证清单](../THIRD_PARTY_LICENSES.md)

---

## 0. 速查（最常用）

```powershell
# 本地验证（改动后必跑，CI 会跑同样的检查）
powershell -ExecutionPolicy Bypass -File scripts\release.ps1 -VerifyOnly

# 最新改动先在本机使用验证（Web+Release 构建 → 停旧实例 → 现有数据目录 publish\data 启动 → 写 .local-verify.json）
powershell -ExecutionPolicy Bypass -File scripts\local-run.ps1

# 完整发布：本地使用验证校验/每日单版本校验 → 升版本 → 验证 → 提交 → 打 tag → 推送（触发 GitHub Actions 构建 APK + exe 并发布 Release）
# 发版必须用 -Message 写摘要、-Notes 写清楚本次改动清单（会写入提交正文，并在 Release 生成后写入 Release 说明，供 PC 工作台与手机端更新提示展示）
powershell -ExecutionPolicy Bypass -File scripts\release.ps1 -Version 2.0.3 -Push `
  -Message "feat: 一句话摘要" `
  -Notes "- 新增：xxx`n- 修复：yyy`n- 验证：dotnet test / web build / flutter test"

# 只发布本地 Windows 单 exe（不升版本、不推送）
powershell -ExecutionPolicy Bypass -File scripts\publish.ps1

# 看 CI 结果（本机无 gh CLI，用 REST）
$cred = "protocol=https`nhost=github.com`npath=sljssboli/weld-problem-ledger.git`n`n" | git credential fill
$tok  = ($cred | Select-String '^password=(.+)$').Matches[0].Groups[1].Value
$h    = @{ Authorization = "Bearer $tok"; 'User-Agent' = 'ps' }
Invoke-RestMethod -Uri 'https://api.github.com/repos/sljssboli/weld-problem-ledger/actions/runs?per_page=5' -Headers $h |
  Select-Object -ExpandProperty workflow_runs | Select-Object id, head_branch, status, conclusion, created_at
```

---

## 1. 组成与工具链

| 目录 | 产物 | 由谁构建 |
|---|---|---|
| `server/` | `ProblemLedger.exe`（win-x64 自包含单文件，WinExe + WinForms 托盘，无命令行窗口；内嵌 `server/wwwroot` 的 React SPA） | 本地 `dotnet publish` 或 CI `windows` job |
| `web/` | Vite 构建输出到 `server/wwwroot/`（`index.html` 入库跟踪，`assets/` 被 `.gitignore` 忽略，由 CI 重建） | 本地 `npm run build` 或 CI |
| `mobile/` | `ProblemLedger-android-v<版本>.apk`（Android 离线 APP） | **只能由 CI `android` job 构建**（本机无 Android SDK） |
| `tests/ProblemLedger.Server.Tests` | 服务端单元测试（xUnit，目标框架 `net10.0-windows`） | 本地 / CI |
| `scripts/` | `local-run.ps1`（最新代码本机使用验证实例）、`release.ps1`（发布）、`source-fingerprint.ps1`（源码指纹）、`publish.ps1`（单 exe）、`smoke.ps1`（接口冒烟） | — |

版本要求：

- .NET SDK 10（当前 10.0.400），服务端 `TargetFramework=net10.0-windows`、`OutputType=WinExe`、`UseWindowsForms=true`
- Node.js 22（当前 22.12.0），Web 为 React 19 + TypeScript + Vite + AG Grid Community
- Flutter 3.50.4 / Dart 3.14.4；CI 使用 Java 17 (temurin)
- CI 结果发布用 `softprops/action-gh-release@v2`

### 本机（D:\6666）工具路径约定

本机没有把 flutter/node 加入系统 PATH，Agent 直接使用以下绝对路径或先设置环境变量：

```powershell
$flutter = 'D:\6666\.tools\flutter\flutter\bin\flutter.bat'
$env:PUB_CACHE = 'D:\6666\.tools\pub-cache'
$node    = 'D:\6666\.tools\node\node-v22.12.0-win-x64\node.exe'
$npmcli  = 'D:\6666\.tools\node\node-v22.12.0-win-x64\node_modules\npm\bin\npm-cli.js'
# PowerShell 执行策略禁止 npm.ps1，因此用 node.exe 直接调 npm-cli.js：
$env:Path = 'D:\6666\.tools\node\node-v22.12.0-win-x64;' + $env:Path
& $node $npmcli run build      # 在 web/ 下执行
```

`scripts/release.ps1` 会自动探测 `flutter` / `dotnet` / `node`（PATH 优先，其次上面这些默认位置），无需手工设置。

---

## 2. 版本号规则（四处必须同步）

| 文件 | 内容 | 说明 |
|---|---|---|
| `mobile/pubspec.yaml` | `version: X.Y.Z+N` | `+N` 为本地构建号，每次发布 +1（CI 会用 tag 重算，见下） |
| `mobile/lib/globals.dart` | `const String appVersion = 'X.Y.Z';` | 手机端显示/上报版本 |
| `server/ProblemLedger.Server.csproj` | `<Version>X.Y.Z</Version>` | 经 `server/Domain/AppInfo.cs` 输出到 `/api/v1/probe`、`/api/admin/probe`、启动日志 |
| `web/package.json` | `"version": "X.Y.Z"` | PC 工作台版本号（与 `package-lock.json` 根条目保持一致） |

CI 的 Android job 用 tag 名（或 `workflow_dispatch` 输入）推导：

- `versionName = 去掉 v 的 tag，例如 2.0.1`
- `versionCode = major*10000 + minor*100 + patch`（如 `2.0.1 → 20001`）
- 通过 `flutter build apk --release --build-name=... --build-number=...` 覆盖

> 推荐用 `scripts\release.ps1 -Version 2.0.1` 自动同步这四处，避免漏改。

---

## 3. 本地构建

### 3.1 Web（必须在服务端发布之前）

```powershell
cd web
npm ci            # 或 npm install
npm run build     # 产物：server/wwwroot/index.html + assets/index-<hash>.js|css
```

- `server/wwwroot/index.html` **已入库**（每次构建会变 hash，需要提交）；`server/wwwroot/assets/` 在 `.gitignore` 中，CI 的 windows job 会先 `npm run build` 再 publish，本地发布则使用本机已生成的 assets。
- 只改了服务端代码时可以不重建 Web，但 `server/wwwroot/index.html` 引用旧 hash 时本地 exe 仍可用（前提是 assets 目录仍在）。

### 3.2 服务端单元测试

```powershell
dotnet test tests\ProblemLedger.Server.Tests -v q --nologo
```

`docs/TEST_REPORT.md` 不需要手工维护：`scripts\release.ps1 -VerifyOnly`（或发版时的验证步骤）跑完 web 构建 + `dotnet test` + `flutter analyze/test` 后会自动重写它，只保留「当前版本 + 最近一次命令输出摘要」，其中服务端/手机端用例数取自实际命令输出。版本变化时脚本会先把上一版报告归档为 `docs/test-reports/vX.Y.Z.md`（已存在则保留，不覆盖既有的详细归档）。

### 3.3 Windows 单 exe 发布

```powershell
# 如果改过 csproj / 版本号 / TFM，先 restore（否则报 NETSDK1047: 资产文件没有 net10.0-windows/win-x64 的目标）
dotnet restore server\ProblemLedger.Server.csproj -r win-x64 -v q

# 方式 A：脚本
powershell -ExecutionPolicy Bypass -File scripts\publish.ps1

# 方式 B：等价命令
dotnet publish server/ProblemLedger.Server.csproj -c Release -r win-x64 `
  --self-contained true -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
  -p:PublishTrimmed=false -o publish
```

产物：`publish\ProblemLedger.exe`（约 70MB）。`publish/` 整体被 git 忽略。

### 3.4 手机端分析/测试

```powershell
cd mobile
& $flutter pub get
& $flutter analyze     # 必须 "No issues found!"：warning/info 也会让 CI 退出码 1
& $flutter test
```

本地不构建 APK（无 Android SDK）；APK 一律交给 GitHub Actions。

### 3.5 接口冒烟（可选，改动服务端接口后建议跑）

`scripts\smoke.ps1` 会调用 `/api/admin/setup`，**只能对全新数据目录的实例跑**：

```powershell
# 1) 停掉正在占端口的服务，用临时数据目录 + 无托盘方式启动
Stop-Process -Id <旧PID> -Force -ErrorAction SilentlyContinue
Remove-Item D:\6666\tmp-smoke-data -Recurse -Force -ErrorAction SilentlyContinue
$p = Start-Process -FilePath 'D:\6666\ProblemLedger\publish\ProblemLedger.exe' `
  -ArgumentList '--no-open','--no-tray','--data-dir','D:\6666\tmp-smoke-data' `
  -WorkingDirectory 'D:\6666\ProblemLedger\publish' -PassThru
Start-Sleep -Seconds 5

# 2) 跑冒烟
powershell -ExecutionPolicy Bypass -File scripts\smoke.ps1    # 期望最后输出 FAILURES: 0

# 3) 清理并重启正式实例（见 §5.2）
Stop-Process -Id $p.Id -Force
Remove-Item D:\6666\tmp-smoke-data -Recurse -Force
```

### 3.6 本地使用验证（最新改动先在本机跑起来，再决定是否发分发版）

发布分发版（打 tag → CI 出 APK + exe + GitHub Release）代价高，**最新改动必须先在本地用真实数据使用验证**，确认无问题后再发版（约束见 `D:\6666\版本发布约束口径.md`）：

```powershell
# 1) 构建最新 Web + Release 服务端，自动停掉本仓库旧实例，用现有数据目录 publish\data 启动最新构建
powershell -ExecutionPolicy Bypass -File scripts\local-run.ps1

# 可选参数：
#   -DataDir <目录>   指定数据目录（默认仓库根 publish\data；必须已存在）
#   -NoWebBuild       跳过前端构建（只改了服务端代码时）
#   -NoTray           以 --no-tray 启动（无托盘图标）
#   -LocalPort 17861  健康检查用本机端口（默认 17861，需与数据目录 settings.local_port 一致）
#   -BuildOnly        只构建，不重启、不写验证标记

# 2) 打开 http://127.0.0.1:17861 用真实数据使用验证本次改动
# 3) 验证通过后再发布分发版（release.ps1 会校验本地验证标记与每日单版本约束）
powershell -ExecutionPolicy Bypass -File scripts\release.ps1 -Version X.Y.Z -Push -Message "..." -Notes "..."
```

行为说明：

- 启动的产物是 `server\bin\Release\net10.0-windows\ProblemLedger.exe`（不覆盖 `publish\ProblemLedger.exe`，不改版本号，不提交代码、不推送）。
- 启动成功后写入仓库根 `.local-verify.json`（已在 `.gitignore` 中，不入库）：记录当前“运行时代码”的源码指纹（忽略四处版本号差异）、验证时间、PID、数据目录。**本地验证后只要再改运行时代码，指纹就会变化，必须重新运行 `local-run.ps1` 才能发版。**
- `release.ps1` 在不加 `-NoTag`（即准备创建发布 tag）时会检查：`.local-verify.json` 存在且指纹与当前源码一致，否则拒绝；并且当天已有其他版本 tag 时拒绝（每天只发布一个版本号；`release.ps1` 打 tag 时会写仓库根 `.release-tags.json` 本地发布记录，配合当天 git tag 创建时间判断，该文件同样不入库）。紧急情况才用 `-SkipLocalVerify` / `-SkipDailyLimit` 显式跳过（不建议）。
- CI 侧只在推送 `v*` tag 时创建 GitHub Release；`workflow_dispatch` 只构建 artifact、不发 Release，可用于验证 CI 而不产生分发版。

---

## 4. 发布（GitHub Actions → GitHub Release）

### 4.1 CI 工作流 `.github/workflows/build.yml`

触发：

- `push` tag `v*` → 构建两个 job 并创建/更新 GitHub Release
- `workflow_dispatch`（可填 `version` 输入，留空为 `0.0.0-ci`）→ 只构建 artifact，不建 Release

Job：

| job | runner | 步骤 | 产物（artifact） |
|---|---|---|---|
| `android` | ubuntu-latest | Java 17 + Flutter 3.50.4 → 解析版本 → 可选写入 keystore → `flutter pub get/analyze/test` → `flutter build apk --release` → 重命名 + sha256 | `android-apk`: `ProblemLedger-android-v<ver>.apk`、`SHA256SUMS-android.txt` |
| `windows` | windows-latest | Node 22 → `npm ci && npm run build` → .NET 10 → `dotnet test` → `dotnet publish` 单文件 → 重命名 + sha256 | `windows-exe`: `ProblemLedger-win-x64.exe`、`SHA256SUMS-windows.txt` |
| `release` | ubuntu-latest | 仅 `refs/tags/v*`；下载两个 artifact → `softprops/action-gh-release@v2`（先按 GitHub 自动生成的 Release Notes 发布） | GitHub Release 4 个资产 |

> 更新提示内容来自 Release 正文：`release.ps1 -Notes "..."` 会在推 tag 后轮询等待 CI 创建 Release，并把正文改写为 `## 本次改动` + `-Notes` 内容（末尾带 `<!-- pl-release-notes -->` 标记），PC 工作台与手机端更新弹窗直接展示该正文。不传 `-Notes` 时 Release 正文保持 GitHub 自动生成内容。

### 4.2 标准发布步骤（推荐用脚本）

```powershell
# 0) 先在本机用最新构建使用验证（§3.6），确认无问题后再发版
powershell -ExecutionPolicy Bypass -File scripts\local-run.ps1

# 1) 确认工作区与本地验证标记（发版脚本会自动校验）
git status --short

# 2) 升版本 + 本地验证 + 提交 + 打 tag + 推送（会校验本地使用验证与每日单版本约束）
powershell -ExecutionPolicy Bypass -File scripts\release.ps1 -Version 2.0.1 -Push

# 3) 等待 CI（约 5~8 分钟）并确认 Release 资产（脚本会打印链接）
#    Actions:  https://github.com/sljssboli/weld-problem-ledger/actions
#    Release:  https://github.com/sljssboli/weld-problem-ledger/releases/tag/v2.0.1
```

脚本行为：校验 `.local-verify.json` 本地使用验证指纹与「每天只发布一个版本号」→ 改四处版本号（`pubspec.yaml`、`globals.dart`、`csproj`、`package.json`，并同步 `package-lock.json` 根条目）→ 把上一版 `docs/TEST_REPORT.md` 归档为 `docs/test-reports/vX.Y.Z.md`（已存在则保留）→ 重建 Web（更新 `wwwroot/index.html`）→ `dotnet test` → `flutter pub get/analyze/test` → 重写 `docs/TEST_REPORT.md`（当前版本 + 最近一次命令输出摘要，用例数取自实际输出）→ `git add -A` 提交（含 Co-authored-by 尾注）→ `git tag vX.Y.Z` → `git push origin main` + `git push origin vX.Y.Z` → 传了 `-Notes` 时等待 CI 创建 Release 并把改动说明写入 Release 正文（约 3~8 分钟）。
`git push` 因网络失败时，脚本会自动回退到 GitHub REST API 推送（见 §4.4）。

常用开关：

| 开关 | 作用 |
|---|---|
| `-Version 2.0.1` | 指定版本（可带/不带 `v`）；省略时按 `-Bump patch|minor|major` 自动递增 |
| `-Push` | 提交、打 tag 后推送到 GitHub（不加 `-Push` 时只做本地提交与打 tag，不推送） |
| `-Message "..."` | 自定义提交说明（默认 `chore(release): vX.Y.Z`） |
| `-Notes "..."` | 本次改动清单：写入提交正文，并在 Release 生成后写入 Release 正文（更新提示直接展示） |
| `-VerifyOnly` | 只做本地验证并重写 `docs/TEST_REPORT.md`（当前版本 + 最近一次命令输出摘要；不改版本号、不提交） |
| `-SkipVerify` | 跳过 web/dotnet/flutter 验证（仅改版本时用；`docs/TEST_REPORT.md` 保持原样不更新） |
| `-SkipWebBuild` | 跳过 `npm run build` |
| `-NoTag` | 不创建 tag（不触发 CI 发布；只更新远端 main 用） |
| `-ForceTag` | 同名 tag 已存在时强制重建（会触发 CI 重跑） |
| `-SkipLocalVerify` | 跳过 `.local-verify.json` 本地使用验证指纹校验（仅在本地验证不可用时应急，不建议） |
| `-SkipDailyLimit` | 跳过“每天只发布一个版本号”校验（默认当天已有其他版本 tag 时拒绝） |
| `-DryRun` | 只打印将要执行的动作（含本地验证/每日约束检查结果、将归档/将重写测试报告），不写文件/不提交 |

### 4.3 手动发布（脚本不可用时）

```powershell
# 1) 改 4 处版本号：mobile/pubspec.yaml(X.Y.Z+N)、mobile/lib/globals.dart、server/ProblemLedger.Server.csproj、web/package.json
# 2) 重建 Web 使 server/wwwroot/index.html 与代码一致，并跑验证（§3）
# 3) 提交
git add -A
git commit -m "chore(release): v2.0.1" -m "Co-authored-by: Copilot <223556219+Copilot@users.noreply.github.com>"
# 4) 打 tag 并推送（推送 tag 才会触发 CI 与 Release）
git tag v2.0.1
git push origin main
git push origin v2.0.1
```

等待并校验：

```powershell
# 轮询 run 状态（替换 <runId>；可通过 actions/runs 列表按 head_branch=v2.0.1 找到）
# 完成后确认 Release 4 个资产
$rel = Invoke-RestMethod -Uri 'https://api.github.com/repos/sljssboli/weld-problem-ledger/releases/tags/v2.0.1' -Headers $h
$rel.assets | ForEach-Object { $_.name + '  ' + [math]::Round($_.size/1MB,1) + 'MB' }
```

期望 4 个资产：`ProblemLedger-android-v2.0.1.apk`（约 61MB）、`ProblemLedger-win-x64.exe`（约 70MB）、`SHA256SUMS-android.txt`、`SHA256SUMS-windows.txt`。

### 4.4 网络受限时的回退（github.com:443 不通但 api.github.com 可用）

本机历史常见现象：`git push` 报 `Failed to connect to github.com:443 after ...`，但 `api.github.com` 可访问。
此时用 REST API 以「单个提交」方式推送本地 HEAD 改动，并创建/更新 tag（`scripts/release.ps1` 已内置此回退）：

```powershell
$cred = "protocol=https`nhost=github.com`npath=sljssboli/weld-problem-ledger.git`n`n" | git credential fill
$tok  = ($cred | Select-String '^password=(.+)$').Matches[0].Groups[1].Value
$h    = @{ Authorization = "Bearer $tok"; 'User-Agent' = 'ps' }
$repo = 'sljssboli/weld-problem-ledger'

# 1) 逐个文件上传 blob（内容取本地工作区）
$files = git show --name-only --pretty=format: HEAD | Where-Object { $_ }
$entries = @()
foreach ($f in $files) {
  $b = [Convert]::ToBase64String([IO.File]::ReadAllBytes((Join-Path $PWD $f)))
  $blob = Invoke-RestMethod -Uri "https://api.github.com/repos/$repo/git/blobs" -Method Post -Headers $h `
            -ContentType 'application/json' -Body (@{ content = $b; encoding = 'base64' } | ConvertTo-Json)
  $entries += @{ path = $f; mode = '100644'; type = 'blob'; sha = $blob.sha }
}

# 2) 以远端 main 为父提交创建 tree / commit
$parent   = Invoke-RestMethod -Uri "https://api.github.com/repos/$repo/commits/main" -Headers $h
$tree     = Invoke-RestMethod -Uri "https://api.github.com/repos/$repo/git/trees" -Method Post -Headers $h `
              -ContentType 'application/json' -Body (@{ base_tree = $parent.commit.tree.sha; tree = $entries } | ConvertTo-Json -Depth 5)
$msg      = (git log -1 --pretty=%B)
$commit   = Invoke-RestMethod -Uri "https://api.github.com/repos/$repo/git/commits" -Method Post -Headers $h `
              -ContentType 'application/json' -Body (@{ message = $msg; tree = $tree.sha; parents = @($parent.sha) } | ConvertTo-Json)
Invoke-RestMethod -Uri "https://api.github.com/repos/$repo/git/refs/heads/main" -Method Patch -Headers $h `
  -ContentType 'application/json' -Body (@{ sha = $commit.sha; force = $false } | ConvertTo-Json) | Out-Null

# 3) 创建 tag ref（v2.0.1 不存在时）
$tagObj = Invoke-RestMethod -Uri "https://api.github.com/repos/$repo/git/tags" -Method Post -Headers $h `
            -ContentType 'application/json' -Body (@{ tag = 'v2.0.1'; message = 'v2.0.1'; object = $commit.sha; type = 'commit' } | ConvertTo-Json)
Invoke-RestMethod -Uri "https://api.github.com/repos/$repo/git/refs" -Method Post -Headers $h `
  -ContentType 'application/json' -Body (@{ ref = 'refs/tags/v2.0.1'; sha = $tagObj.sha } | ConvertTo-Json) | Out-Null
```

注意：

- API 推送产生的提交 SHA 与本机不同（内容一致）。推送后本地执行 `git fetch origin` 再 `git reset --hard origin/main`（或保留本地并后续强制对齐）以保持同步；本地再 `git tag -f v2.0.1` 可选。
- 若本地 `main` 落后于远端（多个未推送提交），此法只推送「HEAD 提交改动的文件」，适用于「单次提交即发布」的场景；多提交时请先 `git fetch origin && git rebase origin/main` 后再发布。
- **重跑 CI**：没有 `actions:write` 权限时不能点 Re-run，可新建同名 tag 对象并强制更新 ref：
  ```powershell
  $tagObj = Invoke-RestMethod -Uri "https://api.github.com/repos/$repo/git/tags" -Method Post -Headers $h `
              -ContentType 'application/json' -Body (@{ tag = 'v2.0.1'; message = 'v2.0.1'; object = $commitSha; type = 'commit' } | ConvertTo-Json)
  Invoke-RestMethod -Uri "https://api.github.com/repos/$repo/git/refs/tags/v2.0.1" -Method Patch -Headers $h `
    -ContentType 'application/json' -Body (@{ sha = $tagObj.sha; force = $true } | ConvertTo-Json) | Out-Null
  ```

### 4.5 正式签名（固定签名，支持覆盖升级）

**本仓库现状（2026-12-25 起）**：已配置下面 4 条 Secrets，CI 一律用固定正式证书 `CN=ProblemLedger`（SHA-256 指纹 `67:E7:0A:35:EE:66:83:CA:50:4C:D7:16:F4:09:CA:16:99:52:E1:AF:1F:DA:62:1E:95:35:2E:81:88:22:93:E1`）签名 → **v2.0.0 起可直接覆盖升级**。keystore 与密码务必离线备份（丢失后无法再覆盖升级）。

未配置 Secrets 时 CI 回退 **debug 签名**（每次构建随机证书，签名不同）→ 那种情况下**安装新 APK 前必须先卸载旧版**。

| Secret | 说明 |
|---|---|
| `ANDROID_KEYSTORE_BASE64` | keystore（jks/p12）文件的 base64 |
| `ANDROID_KEYSTORE_PASSWORD` | storePassword |
| `ANDROID_KEY_PASSWORD` | keyPassword |
| `ANDROID_KEY_ALIAS` | keyAlias |

CI 会写入 `mobile/android/app/keystore.jks` 与 `mobile/android/key.properties`，`mobile/android/app/build.gradle.kts` 检测到后者（且 keystore 文件确实存在）即启用 `signingConfigs.release`；`storeFile` 相对 `mobile/android` 或 `mobile/android/app` 都能解析（CI 写的是后者）。本地构建时也可自行放置同名未入库文件（`*.jks`、`*.p12`、`key.properties` 已在 `.gitignore`）。

`key.properties` 字段：`storeFile` / `storePassword` / `keyPassword` / `keyAlias`，可选 `storeType`（默认 `PKCS12`，keytool 17 的默认格式；放 JKS 时写 `storeType=JKS`）。生成 keystore 的模板命令：

```bash
keytool -genkeypair -v -keystore keystore.jks -storetype PKCS12 -alias problemledger \
  -keyalg RSA -keysize 2048 -sigalg SHA256withRSA -validity 10950 \
  -dname "CN=ProblemLedger, O=ProblemLedger, C=CN" \
  -storepass '<storePassword>' -keypass '<同一个密码>'
base64 -w0 keystore.jks > keystore.b64   # 填到 ANDROID_KEYSTORE_BASE64
```

> 从 debug 签名版（≤ v1.0.16）升级到正式签名版（≥ v1.0.17）那一版，证书会变 → **仍需先卸载旧版一次**；之后同证书各版本可直接覆盖升级。

**签名方案**：`build.gradle.kts` 的 release 构建强制同时启用 **v1（JAR：`META-INF/*.RSA`/`*.SF`）+ v2 + v3** 签名。
`minSdk 26` 时 AGP 默认只写 v2，v1.0.16 起三种签名齐全（`X-Android-APK-Signed: 2, 3`），兼容只认 v1 的旧安装器。
校验方法：解压 APK 看是否有 `META-INF/CERT.SF`、`META-INF/CERT.RSA`，或 `apksigner verify --print-certs --verbose <apk>` 应同时列出 v1/v2/v3。

**实测结论（2026-12-25 一加 15T / ColorOS 17.0.2）**：国产 ROM 在**覆盖安装签名不同的 APK** 时会报 **“解析失败：安装包没有签名文件”**——文案有误导性，实为证书不一致（不是真没签名）。卸载旧版再装即成功。用 debug 签名构建时每次证书都不同，**每次升级前都要卸载旧版**（卸载会清本机未上传记录，先“上传待传记录”/“导出本机台账”）；已配固定签名则无此问题。

---

## 5. 分发与运行

### 5.1 分发链接（GitHub Release）

```
https://github.com/sljssboli/weld-problem-ledger/releases/tag/v<X.Y.Z>
https://github.com/sljssboli/weld-problem-ledger/releases/download/v<X.Y.Z>/ProblemLedger-android-v<X.Y.Z>.apk
https://github.com/sljssboli/weld-problem-ledger/releases/download/v<X.Y.Z>/ProblemLedger-win-x64.exe
```

- 手机：安装 APK（本仓库为固定正式签名，直接覆盖升级；只有 debug 签名版或装过 ≤ v1.0.16 的手机才需先卸载旧版）→ “服务器”页扫描局域网服务端 → 输入 PC 端生成的 6 位配对码 → 自动缓存主数据；之后离线记录，手动上传（上传/检查状态时按 `server_id` + 证书指纹自动找回 IP 变化的已配对服务器）。
- PC：运行 `ProblemLedger-win-x64.exe`，无命令行窗口，收敛为系统托盘图标；双击托盘图标/右键“打开本机工作台”打开 `http://127.0.0.1:17861`；右键“退出服务（关闭进程）”停止服务。首次运行（未设置管理员密码）会自动打开浏览器引导设置密码。**不要把管理员密码写进仓库或文档。**
- 手机接入需在 Windows 防火墙放行入站 TCP **17860**：服务端启动时自动检测并尝试添加规则 `ProblemLedger LAN 17860`（管理员进程直接 `netsh advfirewall firewall add rule name="ProblemLedger LAN 17860" dir=in action=allow protocol=TCP localport=17860 profile=any enable=yes`；非管理员弹一次 UAC 授权）；未成功时在 PC 探针“检测端口 / 防火墙”点“自动放行端口”，或手动执行：
  ```powershell
  New-NetFirewallRule -DisplayName "ProblemLedger LAN 17860" -Direction Inbound -Protocol TCP -LocalPort 17860 -Action Allow -Profile Any
  ```

### 5.2 服务端运行参数

| 参数 / 环境变量 | 作用 |
|---|---|
| `--data-dir <目录>` / `PROBLEMLEDGER_DATA_DIR` | 指定数据目录；默认 exe 同目录 `data/`（不可写时回退 `%LOCALAPPDATA%\ProblemLedger\data`） |
| `--no-open` | 启动时不打开浏览器（已初始化过的数据目录默认不打开） |
| `--open` | 强制启动时打开浏览器 |
| `--no-tray` | 不创建托盘图标（调试 / 无桌面 / 自动化测试用） |
| `--reset-password [新密码]` | 本机离线重置管理员密码（需先在托盘退出服务；无参数=清除密码进入首次启动向导，带参数=直接设为新密码 ≥8 位；退出码 0/5/6，结果写 `data/logs/server.log`） |

- 监听：`https://0.0.0.0:17860`（手机/局域网，自签证书 + 指纹固定）+ `http://127.0.0.1:17861`（本机工作台，内嵌 SPA）。
- 运行数据：`data/ledger.db`（SQLite WAL）、`data/photos/`、`data/certs/`、`data/backups/`、日志 `data/logs/server.log`（超 5MB 轮转为 `server.old.log`）。
- 单实例互斥（按数据目录）：重复启动 exe 会打开工作台后退出；重启前先 `Stop-Process -Id <PID> -Force`。
- 后台/无人值守启动：`Start-Process ... -ArgumentList '--no-open' -PassThru`（托盘版无窗口）；测试用 `--no-tray --no-open --data-dir <临时目录>`。

---

## 6. 常见问题（踩坑备忘）

| 现象 | 原因与处理 |
|---|---|
| `NETSDK1047: 资产文件没有 net10.0-windows/win-x64 的目标` | 改过 csproj/版本后未 restore：`dotnet restore server\ProblemLedger.Server.csproj -r win-x64` 再 publish |
| `npm.ps1 因为在此系统上禁止运行脚本` | 执行策略限制：用 `node.exe <npm-cli.js> run build`，或 `powershell -ExecutionPolicy Bypass -File ...` |
| CI 的 `flutter analyze` 失败（exit 1） | 仓库分析要求 0 issues（warning/info 也算），本地先跑 `flutter analyze` 清零 |
| 新 APK 装不上（解析包错误/签名不一致） | 只出现在未配正式签名（每次 CI 用新 debug 证书）或换过 keystore 时：先卸载旧版再装。本仓库已配固定正式签名（§4.5），正常可直接覆盖升级 |
| 安装提示“安装包没有签名文件” | 一加/OPPO ColorOS 17 实测：**覆盖安装签名不同的包**会报这条（文案误导，实为签名不一致）。本仓库 v1.0.17 起为固定正式签名，装过 ≤ v1.0.16（debug 证书）的手机需先卸载一次。另：v1.0.15 及更早只有 v2 签名，v1.0.16 起为 v1+v2+v3；手机需 Android ≥ 8.0（minSdk 26） |
| 改 Web 后本地 exe 页面没变 | 没重新 `npm run build` 或没把 `server/wwwroot/index.html` 一起提交 |
| 手机扫描不到服务端 | 先看探针面板是否提示“Windows 防火墙尚未放行入站 TCP 17860”（或点“检测端口 / 防火墙”看真实状态并“自动放行端口”，见 §5.1）；再确认同一局域网/热点、专用网络、AP 未开客户端隔离 |
| 手机提示配对码无效 | 6 位配对码一次性、5 分钟有效；在 PC 端“生成配对码”重新生成 |
| `scripts/smoke.ps1` 报 SETUP_COMPLETED | 数据目录已初始化：冒烟必须使用全新临时数据目录（§3.5） |
| 服务端日志在哪 | WinExe 无控制台，`Console` 输出重定向到 `data/logs/server.log` |
| 列表/卡片里出现 `line-cabin` 之类 ID | 前端/手机端应通过主数据名称映射显示（缓存来自 `/api/v1/bootstrap`） |
| 主数据保存 500 | 前端 payload 必须 snake_case（后端 `JsonOpts` 为 SnakeCaseLower）；Dapper 匿名对象参数名必须与 SQL 占位符大小写完全一致 |
| `**/data/` 误忽略手机源码 | `.gitignore` 只能写 `/data/`、`/server/data/`、`/publish/data/`（不要用 `**/data/`） |
| 服务端被旧进程占用端口 / 文件锁 | 先 `Stop-Process -Id <PID> -Force`；`publish\data\ledger.db-wal` 在进程退出后自动合并 |

---

## 7. 发布检查清单

- [ ] 已运行 `scripts\local-run.ps1` 并用最新构建在本地（真实数据目录）完成使用验证，`.local-verify.json` 指纹与当前代码一致
- [ ] 今天尚未发布过其他版本 tag（每天只发布一个版本号；发版脚本会校验）
- [ ] 版本号四处一致（`mobile/pubspec.yaml`、`mobile/lib/globals.dart`、`server/ProblemLedger.Server.csproj`、`web/package.json`）
- [ ] `npm run build` 已执行，`server/wwwroot/index.html` 已更新
- [ ] `dotnet test` 通过；`flutter analyze` 无 issues；`flutter test` 通过
- [ ] `docs/TEST_REPORT.md` 已由 `release.ps1` 重写（当前版本 + 最近一次命令输出摘要，用例数取自实际输出）；上一版已归档到 `docs/test-reports/vX.Y.Z.md`
- [ ] 改过接口时：全新数据目录跑 `scripts/smoke.ps1` 得 `FAILURES: 0`
- [ ] 本地 `publish\ProblemLedger.exe` 启动验证：探针 `/api/v1/probe` 版本号正确，工作台可打开
- [ ] 提交 + tag `vX.Y.Z` 已推送；CI 两个 job 均 success；Release 有 4 个资产
- [ ] 需要时在 Release 页/文档里给出 APK / exe 下载链接，并提醒：装过 ≤ v1.0.16（debug 证书）或签名证书变更时需先卸载旧版

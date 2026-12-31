<#
.SYNOPSIS
  发布辅助脚本：同步四处版本号 -> 本地验证 -> 提交 -> 打 tag -> 推送到 GitHub（git push 失败时回退 GitHub REST API）。

.DESCRIPTION
  - 版本号四处：mobile/pubspec.yaml (X.Y.Z+N)、mobile/lib/globals.dart (appVersion)、server/ProblemLedger.Server.csproj (<Version>)、web/package.json (version，并同步 package-lock.json 根条目)
  - 推送 tag vX.Y.Z 会触发 .github/workflows/build.yml 构建 Android APK + Windows 单 exe 并发布 GitHub Release
  - 验证/发版时自动重写 docs/TEST_REPORT.md（只留当前版本 + 最近一次命令输出摘要，用例数取自实际命令输出）；版本变化时把上一版报告归档到 docs/test-reports/vX.Y.Z.md（已存在则保留）
  - 详见 docs/BUILD_AND_RELEASE.md

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\release.ps1 -VerifyOnly
  powershell -ExecutionPolicy Bypass -File scripts\release.ps1 -Version 2.0.1
  powershell -ExecutionPolicy Bypass -File scripts\release.ps1 -Version 2.0.1 -Push
  powershell -ExecutionPolicy Bypass -File scripts\release.ps1 -Version 2.0.3 -Push -Message "feat: ..." -Notes "- 新增 xxx`n- 修复 yyy"
  powershell -ExecutionPolicy Bypass -File scripts\release.ps1 -Bump patch -Push
  发版要求：-Notes 写清楚本次改动（会写入提交正文并在 CI 生成 Release 后写入 Release 说明，供 APP/服务端更新提示展示）。
  发版前必须先本地使用验证：运行 scripts\local-run.ps1 用最新构建 + 现有数据目录启动本机实例使用验证；
  release.ps1 打 tag（分发版发布）前会校验 .local-verify.json 的源码指纹，并限制每天只发布一个版本号。
#>
param(
  [string]$Version,
  [ValidateSet('patch', 'minor', 'major')][string]$Bump = 'patch',
  [string]$Message,
  [string]$Notes,
  [switch]$Push,
  [switch]$SkipVerify,
  [switch]$SkipWebBuild,
  [switch]$NoTag,
  [switch]$VerifyOnly,
  [switch]$DryRun,
  [switch]$ForceTag,
  [switch]$SkipLocalVerify,
  [switch]$SkipDailyLimit
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'source-fingerprint.ps1')
$repoSlug = 'sljssboli/weld-problem-ledger'
$coAuthor = 'Co-authored-by: Copilot <223556219+Copilot@users.noreply.github.com>'
$testReportPath = Join-Path $root 'docs\TEST_REPORT.md'
$testReportArchiveDir = Join-Path $root 'docs\test-reports'
$script:ApiHeaders = $null
$script:VerifySteps = @()

function Invoke-Native {
  param([string]$Exe, [string[]]$Arguments, [string]$WorkDir = $root)
  $prev = $ErrorActionPreference
  $ErrorActionPreference = 'Continue'
  Push-Location $WorkDir
  try {
    $output = & $Exe @Arguments 2>&1 | ForEach-Object { "$_" }
    $code = $LASTEXITCODE
  } finally {
    Pop-Location
    $ErrorActionPreference = $prev
  }
  return @{ ExitCode = $code; Output = ($output -join "`n") }
}

function Read-FileText([string]$Path) {
  $bytes = [IO.File]::ReadAllBytes($Path)
  $hasBom = ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF)
  $text = if ($hasBom) { [Text.Encoding]::UTF8.GetString($bytes, 3, $bytes.Length - 3) } else { [Text.Encoding]::UTF8.GetString($bytes) }
  return @{ Text = $text; HasBom = $hasBom }
}

function Write-FileText([string]$Path, [string]$Text, [bool]$HasBom) {
  [IO.File]::WriteAllText($Path, $Text, (New-Object System.Text.UTF8Encoding($HasBom)))
}

function Find-Tool {
  param([string[]]$Candidates, [string]$Name)
  foreach ($c in $Candidates) {
    if ([string]::IsNullOrWhiteSpace($c)) { continue }
    if (Test-Path $c) { return (Resolve-Path $c).Path }
  }
  $cmd = Get-Command $Name -ErrorAction SilentlyContinue
  if ($cmd) { return $cmd.Source }
  return $null
}

function Invoke-WebBuild {
  $envNode = ''
  if ($env:PROBLEMLEDGER_NODE_DIR) { $envNode = Join-Path $env:PROBLEMLEDGER_NODE_DIR 'node.exe' }
  $nodeExe = Find-Tool -Candidates @($envNode, 'D:\6666\.tools\node\node-v22.12.0-win-x64\node.exe') -Name 'node.exe'
  if (-not $nodeExe -or -not (Test-Path $nodeExe)) {
    throw '未找到 Node.js：请安装 Node 22，或在 web 目录自行 npm run build 后加 -SkipWebBuild。'
  }
  $nodeDir = Split-Path -Parent $nodeExe
  $npmCli = Join-Path $nodeDir 'node_modules\npm\bin\npm-cli.js'
  $env:Path = $nodeDir + ';' + $env:Path
  $webDir = Join-Path $root 'web'
  if (Test-Path $npmCli) {
    Write-Host '==> web: node npm-cli.js run build'
    $r = Invoke-Native -Exe $nodeExe -Arguments @($npmCli, 'run', 'build') -WorkDir $webDir
  } else {
    $npmCmd = Join-Path $nodeDir 'npm.cmd'
    if (-not (Test-Path $npmCmd)) { throw '未找到 npm（node 目录下缺少 npm-cli.js / npm.cmd）。' }
    Write-Host '==> web: npm run build'
    $r = Invoke-Native -Exe $npmCmd -Arguments @('run', 'build') -WorkDir $webDir
  }
  Write-Host $r.Output
  if ($r.ExitCode -ne 0) { throw "Web 构建失败（exit $($r.ExitCode)）。" }
  return $r.Output
}

function New-VerifyStep {
  param([string]$Name, [string]$Command, [string]$Status, [string]$Summary, [string[]]$Excerpt = @())
  return @{ Name = $Name; Command = $Command; Status = $Status; Summary = $Summary; Excerpt = @($Excerpt) }
}

# 去掉命令输出里的 ANSI 颜色转义（vite/dotnet 等工具会把 ✓ 等符号着色，写进 Markdown 会变成乱码）
function Remove-Ansi([string]$Text) {
  if (-not $Text) { return '' }
  return [regex]::Replace($Text, '\x1b\[[0-9;?]*[ -/]*[@-~]', '')
}

function Select-OutputLines {
  param([string]$Output, [string]$Pattern, [int]$Max = 12)
  $hits = @()
  foreach ($line in ((Remove-Ansi $Output) -split "`r?`n")) {
    $t = $line.Trim()
    if (-not $t) { continue }
    if ($t -match $Pattern) {
      $hits += $t
      if ($hits.Count -ge $Max) { break }
    }
  }
  return @($hits)
}

function Get-WebBuildSummary([string]$Output) {
  $lines = @((Remove-Ansi $Output) -split "`r?`n" | ForEach-Object { $_.Trim() })
  $parts = @()
  $built = $lines | Where-Object { $_ -match 'built in\s+[\d.]+' } | Select-Object -Last 1
  if ($built) {
    $m = [regex]::Match($built, 'built in\s+[\d.]+[a-z]*')
    if ($m.Success) { $parts += $m.Value }
  }
  foreach ($kind in @('js', 'css')) {
    $assetLine = $lines | Where-Object { $_ -match "assets/.*\.$kind\s" } | Select-Object -Last 1
    if (-not $assetLine) { continue }
    $m = [regex]::Match($assetLine, '([\d.,]+)\s*kB\s*│\s*gzip:\s*([\d.,]+)\s*kB')
    if ($m.Success) { $parts += ("{0} {1} kB / gzip {2} kB" -f $kind.ToUpper(), $m.Groups[1].Value, $m.Groups[2].Value) }
  }
  if ($parts.Count -eq 0) { return '通过' }
  return ($parts -join '；')
}

function Get-DotnetTestCounts([string]$Output) {
  $line = @((Remove-Ansi $Output) -split "`r?`n") | Where-Object { $_ -match '(?:总计|Total)\s*[:：]' -and $_ -match '(?:通过|失败|Passed|Failed)\s*[:：]' } | Select-Object -Last 1
  if (-not $line) { return $null }
  $passed = [regex]::Match($line, '(?:通过|Passed)\s*[:：]\s*(\d+)')
  $failed = [regex]::Match($line, '(?:失败|Failed)\s*[:：]\s*(\d+)')
  $skipped = [regex]::Match($line, '(?:已跳过|跳过|Skipped)\s*[:：]\s*(\d+)')
  $total = [regex]::Match($line, '(?:总计|Total)\s*[:：]\s*(\d+)')
  if (-not $passed.Success -or -not $failed.Success) { return $null }
  return @{
    Passed  = [int]$passed.Groups[1].Value
    Failed  = [int]$failed.Groups[1].Value
    Skipped = if ($skipped.Success) { [int]$skipped.Groups[1].Value } else { 0 }
    Total   = if ($total.Success) { [int]$total.Groups[1].Value } else { -1 }
    Line    = $line.Trim()
  }
}

function Get-FlutterTestCounts([string]$Output) {
  $line = @((Remove-Ansi $Output) -split "`r?`n") | Where-Object { $_ -match '\+\d+' -and $_ -match 'All tests passed!|Some tests failed\.' } | Select-Object -Last 1
  if (-not $line) { return $null }
  $passed = [regex]::Match($line, '\+(\d+)')
  if (-not $passed.Success) { return $null }
  $failed = [regex]::Match($line, '-(\d+)')
  $skipped = [regex]::Match($line, '~(\d+)')
  return @{
    Passed  = [int]$passed.Groups[1].Value
    Failed  = if ($failed.Success) { [int]$failed.Groups[1].Value } else { 0 }
    Skipped = if ($skipped.Success) { [int]$skipped.Groups[1].Value } else { 0 }
    Line    = $line.Trim()
  }
}

# 把上一版 docs/TEST_REPORT.md 归档到 docs/test-reports/vX.Y.Z.md；已存在则保留（不覆盖既有详细归档）
function Archive-TestReport([string]$VersionText) {
  if (-not (Test-Path $testReportPath)) { return }
  $target = Join-Path $testReportArchiveDir "v$VersionText.md"
  if ($DryRun) { Write-Host "==> DryRun：将归档上一版测试报告到 docs\test-reports\v$VersionText.md" ; return }
  if (Test-Path $target) {
    Write-Host "==> 测试报告归档已存在，保留：docs\test-reports\v$VersionText.md"
    return
  }
  if (-not (Test-Path $testReportArchiveDir)) { New-Item -ItemType Directory -Path $testReportArchiveDir | Out-Null }
  Copy-Item -LiteralPath $testReportPath -Destination $target
  Write-Host "==> 已归档上一版测试报告：docs\test-reports\v$VersionText.md"
}

# 重写 docs/TEST_REPORT.md：只留“当前版本 + 最近一次命令输出摘要”（用例数取自本次验证输出）
function Update-TestReport {
  param([string]$VersionText, [string]$Command)

  $steps = @($script:VerifySteps)
  $total = $steps.Count
  $okCount = @($steps | Where-Object { $_.Status -eq '通过' }).Count
  $skipCount = @($steps | Where-Object { $_.Status -eq '跳过' }).Count
  $now = Get-Date
  $os = [System.Environment]::OSVersion.VersionString

  $lines = New-Object System.Collections.Generic.List[string]
  $lines.Add('# 测试报告（当前版本）')
  $lines.Add('')
  $lines.Add('- **项目**：焊装现场问题台账系统')
  $lines.Add('- **当前版本**：`v' + $VersionText + '`')
  $lines.Add('- **最近一次验证**：' + $now.ToString('yyyy-MM-dd HH:mm') + '（' + $env:COMPUTERNAME + ' · ' + $os + ' · `powershell -ExecutionPolicy Bypass -File ' + $Command + '`）')
  $lines.Add('- **历史版本归档**：[docs/test-reports/](test-reports/)（按版本存为 `vX.Y.Z.md`，发版时自动归档上一版）')
  $lines.Add('')
  $lines.Add('> 本文件由 `scripts/release.ps1` 在验证/发版时自动重写，只保留「当前版本 + 最近一次命令输出摘要」，用例数取自实际命令输出；请勿手工追加历史记录。历史版本文档（含 §14.2 验收用例对照、已知限制）见 [docs/test-reports/](test-reports/)。')
  $lines.Add('')
  $lines.Add('## 最近一次命令输出摘要')
  $lines.Add('')
  $lines.Add('| 步骤 | 命令 | 结果 |')
  $lines.Add('|---|---|---|')
  foreach ($s in $steps) {
    $lines.Add('| ' + $s.Name + ' | `' + $s.Command + '` | ' + $s.Status + '：' + $s.Summary + ' |')
  }
  $lines.Add('')
  $summary = '**汇总**：' + $okCount + '/' + $total + ' 项通过'
  if ($skipCount -gt 0) { $summary += '（' + $skipCount + ' 项跳过）' }
  $lines.Add($summary)

  $excerpt = @()
  foreach ($s in $steps) { foreach ($e in $s.Excerpt) { if ($e) { $excerpt += $e } } }
  if ($excerpt.Count -gt 0) {
    $lines.Add('')
    $lines.Add('### 原始输出摘录')
    $lines.Add('')
    $lines.Add('```text')
    foreach ($e in $excerpt) { $lines.Add($e) }
    $lines.Add('```')
  }

  Write-FileText $testReportPath (($lines -join "`r`n") + "`r`n") $false
  Write-Host "==> 已重写测试报告：docs\TEST_REPORT.md（v$VersionText，$okCount/$total 项通过）"
}

function Invoke-Verify {
  $script:VerifySteps = @()

  if (-not $SkipWebBuild) {
    $webOut = Invoke-WebBuild
    $script:VerifySteps += New-VerifyStep -Name 'Web 构建' -Command 'npm run build（tsc -b && vite build）' -Status '通过' -Summary (Get-WebBuildSummary $webOut) -Excerpt (Select-OutputLines -Output $webOut -Pattern 'wwwroot/|built in|modules transformed' -Max 6)
  } else {
    Write-Host '==> web 构建已跳过（-SkipWebBuild）'
    $script:VerifySteps += New-VerifyStep -Name 'Web 构建' -Command 'npm run build（tsc -b && vite build）' -Status '跳过' -Summary '（-SkipWebBuild）'
  }

  Write-Host '==> dotnet test tests\ProblemLedger.Server.Tests'
  $r = Invoke-Native -Exe 'dotnet' -Arguments @('test', 'tests\ProblemLedger.Server.Tests', '-v', 'q', '--nologo')
  Write-Host $r.Output
  if ($r.ExitCode -ne 0) { throw '服务端单元测试失败。' }
  $dt = Get-DotnetTestCounts $r.Output
  if ($dt) {
    $dtSummary = '**' + $dt.Passed + ' 通过 / ' + $dt.Failed + ' 失败 / ' + $dt.Skipped + ' 跳过**'
    if ($dt.Total -ge 0) { $dtSummary += '（总计 ' + $dt.Total + '）' }
    $script:VerifySteps += New-VerifyStep -Name '服务端单元测试' -Command 'dotnet test tests\ProblemLedger.Server.Tests' -Status '通过' -Summary $dtSummary -Excerpt @($dt.Line)
  } else {
    $script:VerifySteps += New-VerifyStep -Name '服务端单元测试' -Command 'dotnet test tests\ProblemLedger.Server.Tests' -Status '通过' -Summary '通过（未解析到用例数）'
  }

  $flutter = Find-Tool -Candidates @($env:FLUTTER_BAT, 'D:\6666\.tools\flutter\flutter\bin\flutter.bat') -Name 'flutter.bat'
  if (-not $flutter) {
    Write-Host '==> 未找到 Flutter，跳过 flutter analyze/test（CI 仍会执行）'
    $script:VerifySteps += New-VerifyStep -Name '手机端静态检查' -Command 'flutter analyze' -Status '跳过' -Summary '（未找到 Flutter）'
    $script:VerifySteps += New-VerifyStep -Name '手机端单元测试' -Command 'flutter test' -Status '跳过' -Summary '（未找到 Flutter）'
    return
  }
  if (-not $env:PUB_CACHE -and (Test-Path 'D:\6666\.tools\pub-cache')) { $env:PUB_CACHE = 'D:\6666\.tools\pub-cache' }
  $mobileDir = Join-Path $root 'mobile'
  $steps = @(
    @('pub', 'get'),
    @('analyze'),
    @('test')
  )
  foreach ($step in $steps) {
    Write-Host ('==> flutter ' + ($step -join ' '))
    $fr = Invoke-Native -Exe $flutter -Arguments $step -WorkDir $mobileDir
    Write-Host $fr.Output
    if ($fr.ExitCode -ne 0) { throw ('flutter ' + ($step -join ' ') + ' 失败。') }
    if ($step[0] -eq 'analyze') {
      $analyzeLine = @((Remove-Ansi $fr.Output) -split "`r?`n") | Where-Object { $_ -match 'No issues found!|\d+ issues? found' } | Select-Object -Last 1
      $analyzeSummary = if ($analyzeLine) { $analyzeLine.Trim() } else { '通过' }
      $script:VerifySteps += New-VerifyStep -Name '手机端静态检查' -Command 'flutter analyze' -Status '通过' -Summary $analyzeSummary -Excerpt @($analyzeSummary)
    }
    if ($step[0] -eq 'test') {
      $ft = Get-FlutterTestCounts $fr.Output
      if ($ft) {
        $ftSummary = '**' + $ft.Passed + ' 通过 / ' + $ft.Failed + ' 失败'
        if ($ft.Skipped -gt 0) { $ftSummary += ' / ' + $ft.Skipped + ' 跳过' }
        $ftSummary += '**'
        $script:VerifySteps += New-VerifyStep -Name '手机端单元测试' -Command 'flutter test' -Status '通过' -Summary $ftSummary -Excerpt @($ft.Line)
      } else {
        $script:VerifySteps += New-VerifyStep -Name '手机端单元测试' -Command 'flutter test' -Status '通过' -Summary '通过（未解析到用例数）'
      }
    }
  }
}

function Get-CurrentVersion {
  $pub = Read-FileText (Join-Path $root 'mobile\pubspec.yaml')
  $m = [regex]::Match($pub.Text, '(?m)^version:\s*(\d+)\.(\d+)\.(\d+)\+(\d+)\s*$')
  if (-not $m.Success) { throw '无法从 mobile/pubspec.yaml 解析 version: X.Y.Z+N' }
  return @{ Major = [int]$m.Groups[1].Value; Minor = [int]$m.Groups[2].Value; Patch = [int]$m.Groups[3].Value; Build = [int]$m.Groups[4].Value }
}

function Resolve-TargetVersion([hashtable]$Current) {
  if ($Version) {
    $v = $Version.Trim()
    if ($v.StartsWith('v') -or $v.StartsWith('V')) { $v = $v.Substring(1) }
    if ($v -notmatch '^\d+\.\d+\.\d+$') { throw "版本号格式不正确：$Version（应为 X.Y.Z，例如 2.0.1）" }
    return $v
  }
  if ($Bump -eq 'major') { return "$($Current.Major + 1).0.0" }
  if ($Bump -eq 'minor') { return "$($Current.Major).$($Current.Minor + 1).0" }
  return "$($Current.Major).$($Current.Minor).$($Current.Patch + 1)"
}

function Set-Versions([string]$NewVersion, [int]$NewBuild) {
  $changed = @()
  $edits = @(
    @{ Path = 'mobile\pubspec.yaml'; Pattern = '(?m)^version:\s*\d+\.\d+\.\d+\+\d+\s*$'; Replace = "version: $NewVersion+$NewBuild" },
    @{ Path = 'mobile\lib\globals.dart'; Pattern = "const String appVersion = '\d+\.\d+\.\d+';"; Replace = "const String appVersion = '$NewVersion';" },
    @{ Path = 'server\ProblemLedger.Server.csproj'; Pattern = '<Version>\d+\.\d+\.\d+</Version>'; Replace = "<Version>$NewVersion</Version>" },
    @{ Path = 'web\package.json'; Pattern = '"version":\s*"\d+\.\d+\.\d+"'; Replace = '"version": "' + $NewVersion + '"' },
    @{ Path = 'web\package-lock.json'; Pattern = '("name": "problem-ledger-web",\s*\r?\n\s*"version": ")\d+\.\d+\.\d+(")'; Replace = '${1}' + $NewVersion + '${2}' }
  )
  foreach ($e in $edits) {
    $full = Join-Path $root $e.Path
    if (-not (Test-Path $full)) { continue }
    $file = Read-FileText $full
    if ($file.Text -notmatch $e.Pattern) { continue }
    $next = [regex]::Replace($file.Text, $e.Pattern, $e.Replace)
    if ($next -ne $file.Text) {
      if (-not $DryRun) { Write-FileText $full $next $file.HasBom }
      $changed += $e.Path
    }
  }
  return $changed
}

function Get-GitHubToken([string]$Slug) {
  $credInput = "protocol=https`nhost=github.com`npath=$Slug.git`n`n"
  $prev = $ErrorActionPreference
  $ErrorActionPreference = 'Continue'
  try { $cred = $credInput | git credential fill 2>$null } finally { $ErrorActionPreference = $prev }
  $line = ($cred | Select-String -Pattern '^password=(.+)$' | Select-Object -First 1)
  if (-not $line) { throw '无法从 git credential 获取 GitHub 令牌。' }
  return $line.Matches[0].Groups[1].Value
}

function Invoke-Api {
  param([string]$Method, [string]$Uri, $Body = $null)
  $params = @{ Method = $Method; Uri = $Uri; Headers = $script:ApiHeaders; TimeoutSec = 60 }
  if ($null -ne $Body) {
    # 必须显式发送 UTF-8 字节：PowerShell 5.1 用 -Body <string> 时按 ANSI 编码，中文提交说明会变成问号
    $params['ContentType'] = 'application/json; charset=utf-8'
    $params['Body'] = [Text.Encoding]::UTF8.GetBytes(($Body | ConvertTo-Json -Depth 8 -Compress))
  }
  return Invoke-RestMethod @params
}

# git push 失败（github.com:443 不通）时，用 REST API 把本地 HEAD 提交的改动推到远端 main，并创建/更新 tag。
function Push-ViaGitHubApi([string]$TagName) {
  $token = Get-GitHubToken $repoSlug
  $script:ApiHeaders = @{ Authorization = "Bearer $token"; 'User-Agent' = 'problemledger-release' }
  $api = "https://api.github.com/repos/$repoSlug"

  $localSha = (Invoke-Native -Exe 'git' -Arguments @('rev-parse', 'HEAD')).Output.Trim()
  $remoteMain = Invoke-Api 'GET' "$api/commits/main"
  $baseSha = $remoteMain.sha
  $targetSha = $baseSha

  if ($localSha -ne $baseSha) {
    $hasBase = (Invoke-Native -Exe 'git' -Arguments @('cat-file', '-e', "$baseSha^{commit}")).ExitCode -eq 0
    if ($hasBase) {
      $diff = Invoke-Native -Exe 'git' -Arguments @('diff', '--name-status', $baseSha, 'HEAD')
    } else {
      Write-Host "==> 远端 main ($($baseSha.Substring(0, 7))) 不在本地历史中：按 HEAD 单次提交的改动推送"
      $diff = Invoke-Native -Exe 'git' -Arguments @('show', '--name-status', '--pretty=format:', 'HEAD')
    }
    if ($diff.ExitCode -ne 0) { throw "计算待推送文件失败：$($diff.Output)" }

    $entries = @()
    foreach ($line in ($diff.Output -split "`n")) {
      $t = $line.Trim()
      if (-not $t) { continue }
      $parts = $t -split "`t"
      if ($parts.Count -lt 2) { continue }
      $status = $parts[0].Substring(0, 1)
      $path = $parts[$parts.Count - 1]
      $full = Join-Path $root ($path -replace '/', '\')
      if ($status -eq 'D' -or -not (Test-Path $full)) {
        $entries += @{ path = $path; mode = '100644'; type = 'blob'; sha = $null }
        continue
      }
      $b64 = [Convert]::ToBase64String([IO.File]::ReadAllBytes($full))
      $blob = Invoke-Api 'POST' "$api/git/blobs" @{ content = $b64; encoding = 'base64' }
      $entries += @{ path = $path; mode = '100644'; type = 'blob'; sha = $blob.sha }
      Write-Host "    blob $path"
    }
    if ($entries.Count -eq 0) { throw '待推送文件列表为空。' }

    $tree = Invoke-Api 'POST' "$api/git/trees" @{ base_tree = $remoteMain.commit.tree.sha; tree = $entries }
    $commitMsg = (Invoke-Native -Exe 'git' -Arguments @('log', '-1', '--pretty=%B')).Output.Trim()
    $commit = Invoke-Api 'POST' "$api/git/commits" @{ message = $commitMsg; tree = $tree.sha; parents = @($baseSha) }
    Invoke-Api 'PATCH' "$api/git/refs/heads/main" @{ sha = $commit.sha; force = $false } | Out-Null
    $targetSha = $commit.sha
    Write-Host "==> 已通过 API 推送到远端 main：$($targetSha.Substring(0, 7))（本地 main 与远端 SHA 不同，稍后可 git fetch origin 对齐）"
  } else {
    Write-Host '==> 远端 main 已指向本地 HEAD，无需推送提交'
  }

  if ([string]::IsNullOrWhiteSpace($TagName)) { return }
  $tagRefExists = $true
  try { Invoke-Api 'GET' "$api/git/ref/tags/$TagName" | Out-Null } catch { $tagRefExists = $false }
  $tagObj = Invoke-Api 'POST' "$api/git/tags" @{ tag = $TagName; message = $TagName; object = $targetSha; type = 'commit' }
  if ($tagRefExists) {
    Invoke-Api 'PATCH' "$api/git/refs/tags/$TagName" @{ sha = $tagObj.sha; force = $true } | Out-Null
    Write-Host "==> tag $TagName 已更新（force）到 $($targetSha.Substring(0, 7))"
  } else {
    Invoke-Api 'POST' "$api/git/refs" @{ ref = "refs/tags/$TagName"; sha = $tagObj.sha } | Out-Null
    Write-Host "==> tag $TagName 已创建并指向 $($targetSha.Substring(0, 7))"
  }
}

# 发版后等待 CI 创建 GitHub Release，并把“本次改动说明”写入 Release 正文（更新提示弹窗直接展示该说明）。
function Set-GitHubReleaseNotes([string]$TagName, [string]$Notes) {
  if ([string]::IsNullOrWhiteSpace($Notes)) { return }
  $token = Get-GitHubToken $repoSlug
  $headers = @{ Authorization = "Bearer $token"; 'User-Agent' = 'problemledger-release' }
  $api = "https://api.github.com/repos/$repoSlug"
  $marker = '<!-- pl-release-notes -->'
  for ($i = 0; $i -lt 60; $i++) {
    try {
      $rel = Invoke-RestMethod -Method Get -Uri "$api/releases/tags/$TagName" -Headers $headers -TimeoutSec 30
      if ($rel -and $rel.id) {
        $body = "## 本次改动`n`n$($Notes.Trim())`n`n$marker"
        $json = (@{ body = $body } | ConvertTo-Json -Depth 4)
        $bytes = [Text.Encoding]::UTF8.GetBytes($json)
        Invoke-RestMethod -Method Patch -Uri "$api/releases/$($rel.id)" -Headers $headers -ContentType 'application/json; charset=utf-8' -Body $bytes -TimeoutSec 60 | Out-Null
        Write-Host "==> 已将改动说明写入 GitHub Release（$TagName）"
        return
      }
    } catch {
      # Release 尚未生成或网络抖动，继续等待
    }
    Start-Sleep -Seconds 10
  }
  Write-Host "==> 未在等待时间内检测到 GitHub Release；请稍后在 Release 页面补充说明：`n$Notes"
}

function Test-LocalUsageVerified {
  $fp = Get-ProblemLedgerSourceFingerprint -Root $root
  $stampPath = Join-Path $root '.local-verify.json'
  if (-not (Test-Path $stampPath)) {
    return @{ Ok = $false; Fingerprint = $fp.Fingerprint; Reason = '未找到 .local-verify.json（尚未在本机用最新构建进行使用验证）' }
  }
  try {
    $obj = (Read-FileText $stampPath).Text | ConvertFrom-Json
  } catch {
    return @{ Ok = $false; Fingerprint = $fp.Fingerprint; Reason = '本地验证记录 .local-verify.json 无法解析' }
  }
  if (-not $obj.fingerprint) {
    return @{ Ok = $false; Fingerprint = $fp.Fingerprint; Reason = '本地验证记录缺少源码指纹' }
  }
  if ($obj.fingerprint -ne $fp.Fingerprint) {
    $stampShort = ([string]$obj.fingerprint).Substring(0, [Math]::Min(12, ([string]$obj.fingerprint).Length))
    return @{ Ok = $false; Fingerprint = $fp.Fingerprint; Reason = "本地验证后代码又有改动（验证记录指纹 $stampShort…，当前源码指纹 $($fp.Fingerprint.Substring(0, 12))…）" }
  }
  return @{ Ok = $true; Fingerprint = $fp.Fingerprint; VerifiedAt = $obj.verified_at; Pid = $obj.pid }
}

function Get-TodaysReleaseTags([string]$ExcludeTag) {
  $today = (Get-Date).ToString('yyyy-MM-dd')
  $found = New-Object System.Collections.Generic.List[string]

  # 本机 release.ps1 打 tag 时写入的发布记录（轻量 tag 没有独立的创建时间，git creatordate 实际是提交时间，不能只靠 git 判断）
  $historyPath = Join-Path $root '.release-tags.json'
  if (Test-Path $historyPath) {
    try {
      $hist = (Read-FileText $historyPath).Text | ConvertFrom-Json
      foreach ($h in @($hist)) {
        if (-not $h.tag -or -not $h.at) { continue }
        if (-not ([string]$h.at).StartsWith($today)) { continue }
        if ($ExcludeTag -and $h.tag -eq $ExcludeTag) { continue }
        if (-not $found.Contains([string]$h.tag)) { $found.Add([string]$h.tag) }
      }
    } catch { /* 记录损坏时按无记录处理，仍会检查 git tag */ }
  }

  $r = Invoke-Native -Exe 'git' -Arguments @('for-each-ref', '--format=%(refname:short)|%(creatordate:short)', 'refs/tags')
  if ($r.ExitCode -eq 0) {
    foreach ($line in ($r.Output -split "`n")) {
      $t = $line.Trim()
      if (-not $t) { continue }
      $parts = $t -split '\|'
      if ($parts.Count -lt 2) { continue }
      if ($parts[1] -ne $today) { continue }
      if ($ExcludeTag -and $parts[0] -eq $ExcludeTag) { continue }
      if (-not $found.Contains($parts[0])) { $found.Add($parts[0]) }
    }
  }
  return @($found)
}

function Add-ReleaseHistoryEntry([string]$Tag) {
  $historyPath = Join-Path $root '.release-tags.json'
  $list = New-Object System.Collections.Generic.List[object]
  if (Test-Path $historyPath) {
    try {
      $hist = (Read-FileText $historyPath).Text | ConvertFrom-Json
      foreach ($h in @($hist)) {
        if ($h.tag) { $list.Add([ordered]@{ tag = [string]$h.tag; at = [string]$h.at }) }
      }
    } catch { /* 忽略损坏记录并重建 */ }
  }
  $now = (Get-Date).ToString('yyyy-MM-ddTHH:mm:ssK')
  $existing = $list | Where-Object { $_['tag'] -eq $Tag } | Select-Object -First 1
  if ($existing) { $existing['at'] = $now } else { $list.Add([ordered]@{ tag = $Tag; at = $now }) }
  # PowerShell 5.1 的 ConvertTo-Json 绑定泛型 List 会报“参数类型不匹配”，先转成数组
  $arr = $list.ToArray()
  $json = if ($arr.Count -eq 0) { '[]' } else { ConvertTo-Json -InputObject $arr -Depth 4 }
  [IO.File]::WriteAllText($historyPath, $json, (New-Object Text.UTF8Encoding($false)))
}

# 打 tag 前列出上一发布 tag 以来将进入本版本的全部提交，并标记 -Notes 可能未提及的提交（仅提醒，不阻断）。
function Show-ReleaseNotesCoverage([string]$TagName, [string]$Notes) {
  $prevTag = ''
  $tags = Invoke-Native -Exe 'git' -Arguments @('tag', '--list', 'v*', '--sort=-creatordate')
  if ($tags.ExitCode -eq 0) {
    foreach ($t in ($tags.Output -split "`n")) {
      $t = $t.Trim()
      if (-not $t -or $t -eq $TagName) { continue }
      $prevTag = $t
      break
    }
  }
  $range = if ($prevTag) { "$prevTag..HEAD" } else { 'HEAD' }
  $log = Invoke-Native -Exe 'git' -Arguments @('log', '--format=%h|%ad|%s', '--date=format:%m-%d %H:%M', $range)
  $commits = @()
  if ($log.ExitCode -eq 0) {
    foreach ($line in ($log.Output -split "`n")) {
      $t = $line.Trim()
      if (-not $t) { continue }
      $parts = $t -split '\|', 3
      if ($parts.Count -lt 3) { continue }
      $commits += @{ Hash = $parts[0]; At = $parts[1]; Subject = $parts[2] }
    }
  }
  if ($commits.Count -eq 0) { return }

  $since = if ($prevTag) { "自 $prevTag 以来" } else { '全部历史' }
  Write-Host "==> 将进入 $TagName 的提交（$since，共 $($commits.Count) 个）："
  $notesFilled = -not [string]::IsNullOrWhiteSpace($Notes)
  $needCheck = @()
  $normNotes = if ($notesFilled) { ($Notes -replace '\s+', '') } else { '' }
  foreach ($cm in $commits) {
    $mark = ''
    if ($notesFilled) {
      $title = $cm.Subject
      if ($title -match '^[A-Za-z]+(\([^)]*\))?:\s*(.+)$') { $title = $matches[2] }
      $tokens = @([regex]::Matches($title, '[\u4e00-\u9fa5]{2,}|[A-Za-z0-9_]{3,}') | ForEach-Object { $_.Value })
      $hit = $false
      foreach ($tk in $tokens) { if ($normNotes.Contains($tk)) { $hit = $true; break } }
      $mark = if ($hit) { '[已提及]' } else { '[未提及]'; $needCheck += $cm }
    }
    Write-Host ("      {0} {1} {2} {3}" -f $mark, $cm.Hash, $cm.At, $cm.Subject)
  }
  if (-not $notesFilled) {
    Write-Host '==> 提醒：未提供 -Notes，Release 说明为空；请用 -Notes 概括以上全部提交的改动。'
  } elseif ($needCheck.Count -gt 0) {
    Write-Host "==> 提醒：以上标记 [未提及] 的 $($needCheck.Count) 个提交标题关键词未出现在 -Notes 中，请确认是否需要在 -Notes 里补充（Release 说明应覆盖本版本全部改动，不只是最后一个提交）。"
  } else {
    Write-Host '==> 已确认：-Notes 提及了以上各提交的关键词。'
  }
}

# ---------------- 主流程 ----------------

if ($VerifyOnly) {
  $ver = Get-CurrentVersion
  $verText = "$($ver.Major).$($ver.Minor).$($ver.Patch)"
  Invoke-Verify
  Update-TestReport -VersionText $verText -Command 'scripts\release.ps1 -VerifyOnly'
  Write-Host '==> 验证通过。'
  exit 0
}

$current = Get-CurrentVersion
$currentText = "$($current.Major).$($current.Minor).$($current.Patch)"
$newVersion = Resolve-TargetVersion $current
$newBuild = $current.Build + 1
$tagName = "v$newVersion"

if (-not $NoTag) {
  if ($SkipLocalVerify) {
    Write-Host '==> 已跳过本地使用验证检查（-SkipLocalVerify）'
  } else {
    $lv = Test-LocalUsageVerified
    if (-not $lv.Ok) {
      if ($DryRun) {
        Write-Host "==> DryRun：本地使用验证未通过：$($lv.Reason)（正式执行会拒绝发布，请先运行 scripts\local-run.ps1）"
      } else {
        throw "发布分发版前必须先用最新代码在本地完成使用验证：$($lv.Reason)。请先运行 scripts\local-run.ps1 并在本机工作台使用验证，确认无问题后再发版；确需跳过请加 -SkipLocalVerify。"
      }
    } else {
      Write-Host "==> 本地使用验证记录匹配：$($lv.VerifiedAt)（pid $($lv.Pid)）"
    }
  }
  if (-not $SkipDailyLimit) {
    $todayTags = @(Get-TodaysReleaseTags -ExcludeTag $tagName)
    if ($todayTags.Count -gt 0) {
      if ($DryRun) {
        Write-Host "==> DryRun：今天已发布过版本 tag（$($todayTags -join '、')），正式执行会被每日单版本约束拦截（《版本发布约束口径》）"
      } else {
        throw "今天已发布过版本 tag（$($todayTags -join '、')）。按《版本发布约束口径》每天只发布一个版本号，避免不必要的资源浪费；确需再发请加 -SkipDailyLimit。"
      }
    }
  }
}

if ($newVersion -ne $currentText) {
  Write-Host "==> 版本：$currentText+$($current.Build) -> $newVersion+$newBuild"
  $changed = Set-Versions -NewVersion $newVersion -NewBuild $newBuild
  if ($DryRun) { Write-Host ('==> 将更新版本文件（DryRun 未写入）：' + ($changed -join ', ')) } else { Write-Host ('==> 已更新版本文件：' + ($changed -join ', ')) }
  Archive-TestReport -VersionText $currentText
} else {
  Write-Host "==> 版本未变化（$currentText），跳过版本文件修改"
}

if (-not $SkipVerify) {
  Invoke-Verify
  if ($DryRun) { Write-Host '==> DryRun：将重写 docs\TEST_REPORT.md（未写入）' } else { Update-TestReport -VersionText $newVersion -Command 'scripts\release.ps1' }
} else {
  Write-Host '==> 本地验证已跳过（-SkipVerify），docs\TEST_REPORT.md 保持原样'
}

if (-not $NoTag) { Show-ReleaseNotesCoverage -TagName $tagName -Notes $Notes }

if ($DryRun) {
  $pushMode = if ($Push) { '将通过 git/API 推送' } else { '仅保留在本地（未加 -Push）' }
  $tagMode = if ($NoTag) { '不创建 tag（-NoTag）' } else { "将打 tag $tagName（并以此触发 CI 发布）" }
  Write-Host "==> DryRun：将提交改动、$tagMode，$pushMode"
  exit 0
}

$status = Invoke-Native -Exe 'git' -Arguments @('status', '--porcelain')
if ($status.Output.Trim()) {
  $add = Invoke-Native -Exe 'git' -Arguments @('add', '-A')
  if ($add.ExitCode -ne 0) { throw "git add 失败：$($add.Output)" }
  if (-not $Message) { $Message = "chore(release): v$newVersion" }
  if (-not [string]::IsNullOrWhiteSpace($Notes)) {
    $c = Invoke-Native -Exe 'git' -Arguments @('commit', '-m', $Message, '-m', $Notes, '-m', $coAuthor)
  } else {
    $c = Invoke-Native -Exe 'git' -Arguments @('commit', '-m', $Message, '-m', $coAuthor)
  }
  if ($c.ExitCode -ne 0) { throw "git commit 失败：$($c.Output)" }
  Write-Host "==> 已提交：$Message"
} else {
  Write-Host '==> 工作区无改动，跳过提交'
}

if (-not $NoTag) {
  $exists = (Invoke-Native -Exe 'git' -Arguments @('rev-parse', '-q', '--verify', "refs/tags/$tagName")).ExitCode -eq 0
  if ($exists) {
    if ($ForceTag) {
      Invoke-Native -Exe 'git' -Arguments @('tag', '-f', $tagName) | Out-Null
      Write-Host "==> tag $tagName 已强制重建"
      Add-ReleaseHistoryEntry -Tag $tagName
    } else {
      Write-Host "==> 错误：tag $tagName 已存在。如需重建请加 -ForceTag，或换一个新版本号。"
      exit 1
    }
  } else {
    $t = Invoke-Native -Exe 'git' -Arguments @('tag', $tagName)
    if ($t.ExitCode -ne 0) { throw "git tag 失败：$($t.Output)" }
    Write-Host "==> 已打 tag：$tagName"
    Add-ReleaseHistoryEntry -Tag $tagName
  }
}

if (-not $Push) {
  Write-Host ''
  Write-Host '未推送。推送后才会触发 CI 发布 Release：'
  Write-Host "  git push origin main; git push origin $tagName"
  Write-Host "或重新运行：powershell -ExecutionPolicy Bypass -File scripts\release.ps1 -Version $newVersion -Push"
  exit 0
}

$pushed = $true
$pushMain = Invoke-Native -Exe 'git' -Arguments @('push', 'origin', 'HEAD:main')
if ($pushMain.ExitCode -ne 0) {
  $pushed = $false
  Write-Host $pushMain.Output
  if ($pushMain.Output -match 'rejected|non-fast-forward|fetch first') {
    throw 'git push 被拒绝（远端有新提交）：请先 git fetch origin 并 rebase/merge 到 origin/main 后再发布。'
  }
}
if (-not $NoTag) {
  $pushTag = Invoke-Native -Exe 'git' -Arguments @('push', 'origin', "refs/tags/$tagName")
  if ($pushTag.ExitCode -ne 0) { $pushed = $false; Write-Host $pushTag.Output }
}

if (-not $pushed) {
  Write-Host '==> git push 失败，改用 GitHub REST API 推送…'
  if ($NoTag) { Push-ViaGitHubApi -TagName '' } else { Push-ViaGitHubApi -TagName $tagName }
  Write-Host '==> 已通过 REST API 推送。本地与远端 SHA 可能不同，建议稍后执行：git fetch origin'
} elseif ($NoTag) {
  Write-Host '==> 已通过 git push 推送 main。'
} else {
  Write-Host '==> 已通过 git push 推送 main 与 tag。'
}

if (-not $NoTag -and -not [string]::IsNullOrWhiteSpace($Notes)) {
  Write-Host '==> 等待 CI 创建 Release 并写入改动说明（约 3~8 分钟）…'
  Set-GitHubReleaseNotes -TagName $tagName -Notes $Notes
}

Write-Host ''
Write-Host 'CI 与发布产物：'
Write-Host "  Actions:  https://github.com/$repoSlug/actions"
if (-not $NoTag) {
  Write-Host "  Release:  https://github.com/$repoSlug/releases/tag/$tagName"
  Write-Host "  APK:      https://github.com/$repoSlug/releases/download/$tagName/ProblemLedger-android-$tagName.apk"
  Write-Host "  EXE:      https://github.com/$repoSlug/releases/download/$tagName/ProblemLedger-win-x64.exe"
  Write-Host '  等待约 5~8 分钟构建；APK 签名规则见 docs/BUILD_AND_RELEASE.md §4.5（未配正式签名时每次用新 debug 证书，装新包前需先卸载旧版）。'
}

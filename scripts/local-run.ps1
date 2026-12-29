<#
.SYNOPSIS
  本机使用验证实例：构建最新 Web + Release 服务端，停掉旧实例，用现有数据目录启动最新构建，并写入本地验证标记。

.DESCRIPTION
  改动完成后、发布分发版（打 tag 触发 CI）之前先运行本脚本，在本机用真实数据目录使用验证最新改动。
  - 构建 web（npm run build，产物写入 server/wwwroot）
  - dotnet build server/ProblemLedger.Server.csproj -c Release
  - 停止本仓库之前启动的 ProblemLedger 实例（publish\ProblemLedger.exe 或 server\bin\...\ProblemLedger.exe）
  - 用 Release 构建的 exe + --data-dir 现有数据目录启动（默认 publish\data）
  - 启动成功后写入仓库根目录 .local-verify.json（含当前源码指纹，已被 .gitignore 忽略）
  release.ps1 打 tag 发布前会校验该指纹是否与当前源码一致，避免未验证就发版浪费 CI 资源。

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\local-run.ps1
  powershell -ExecutionPolicy Bypass -File scripts\local-run.ps1 -DataDir D:\6666\ProblemLedger\publish\data
  powershell -ExecutionPolicy Bypass -File scripts\local-run.ps1 -NoWebBuild -NoTray
#>
param(
  [string]$DataDir = '',
  [switch]$NoWebBuild,
  [switch]$NoTray,
  [int]$LocalPort = 17861,
  [switch]$BuildOnly
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'source-fingerprint.ps1')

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
  if (-not $nodeExe) { throw '未找到 Node.js：请安装 Node 22，或在 web 目录自行 npm run build 后加 -NoWebBuild。' }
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
}

if (-not $DataDir) { $DataDir = Join-Path $root 'publish\data' }
$DataDir = (Resolve-Path $DataDir -ErrorAction Stop).Path

if (-not $NoWebBuild) {
  Invoke-WebBuild
} else {
  Write-Host '==> web 构建已跳过（-NoWebBuild）'
}

# 必须先停旧实例再构建：Release 构建会覆盖 server\bin\Release\...\ProblemLedger.exe，正在运行的进程会锁文件
$running = @(Get-Process -Name ProblemLedger -ErrorAction SilentlyContinue | Where-Object {
  $_.Path -and $_.Path.StartsWith($root, [StringComparison]::OrdinalIgnoreCase)
})
foreach ($p in $running) {
  Write-Host "==> 停止旧实例：PID $($p.Id)（$($p.Path)）"
  Stop-Process -Id $p.Id -Force
}
if ($running.Count -gt 0) { Start-Sleep -Seconds 2 }

Write-Host '==> dotnet build server\ProblemLedger.Server.csproj -c Release'
$b = Invoke-Native -Exe 'dotnet' -Arguments @('build', 'server\ProblemLedger.Server.csproj', '-c', 'Release', '--nologo', '-v', 'q')
Write-Host $b.Output
if ($b.ExitCode -ne 0) { throw "服务端 Release 构建失败（exit $($b.ExitCode)）。" }

if ($BuildOnly) {
  Write-Host '==> 仅构建（-BuildOnly），未启动实例、未写入本地验证标记。'
  exit 0
}

$exe = Join-Path $root 'server\bin\Release\net10.0-windows\ProblemLedger.exe'
if (-not (Test-Path $exe)) { throw "未找到发布构建产物：$exe" }

$argList = @('--data-dir', $DataDir)
if ($NoTray) { $argList += '--no-tray' }
$proc = Start-Process -FilePath $exe -ArgumentList $argList -WorkingDirectory (Split-Path -Parent $exe) -PassThru
Write-Host "==> 已启动最新构建：PID $($proc.Id)（数据目录 $DataDir）"

$url = "http://127.0.0.1:$LocalPort"
$ready = $false
for ($i = 0; $i -lt 20; $i++) {
  Start-Sleep -Seconds 1
  if ($proc.HasExited) { break }
  try {
    $resp = Invoke-WebRequest -UseBasicParsing -Uri "$url/" -TimeoutSec 2
    if ($resp.StatusCode -eq 200) { $ready = $true; break }
  } catch { /* 继续等待 */ }
}
if (-not $ready) {
  $log = Join-Path $DataDir 'logs\server.log'
  if (Test-Path $log) { Write-Host '--- 最近日志 ---'; Get-Content $log -Tail 20 | ForEach-Object { Write-Host $_ } }
  throw "本机工作台未就绪（$url，PID $($proc.Id)）。请检查端口/数据目录设置或日志。"
}

$fp = Get-ProblemLedgerSourceFingerprint -Root $root
$stamp = [ordered]@{
  fingerprint = $fp.Fingerprint
  source_files = $fp.FileCount
  verified_at = (Get-Date).ToString('yyyy-MM-ddTHH:mm:ssK')
  pid = $proc.Id
  exe = $exe
  data_dir = $DataDir
  local_url = $url
}
$stampPath = Join-Path $root '.local-verify.json'
[IO.File]::WriteAllText($stampPath, ($stamp | ConvertTo-Json -Depth 4), (New-Object Text.UTF8Encoding($false)))

Write-Host ''
Write-Host "==> 本机使用验证实例已就绪：$url（PID $($proc.Id)）"
Write-Host "==> 数据目录：$DataDir（现有数据，不做变更）"
Write-Host "==> 已写入本地验证标记：.local-verify.json（源码指纹 $($fp.Fingerprint.Substring(0, 12))…，共 $($fp.FileCount) 个文件）"
Write-Host '==> 请在本机工作台使用验证本次改动；确认无问题后再发布分发版（release.ps1 会校验该标记）：'
Write-Host '    powershell -ExecutionPolicy Bypass -File scripts\release.ps1 -Version <X.Y.Z> -Push -Message "..." -Notes "..."'

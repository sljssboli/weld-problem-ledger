param(
  [string]$Configuration = "Release",
  [string]$Runtime = "win-x64"
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

Write-Host "==> 1/3 Build web (optional if already built into server/wwwroot)"
if (-not (Test-Path "server/wwwroot/index.html")) {
  throw "server/wwwroot/index.html 不存在：请先在 web/ 下执行 npm install && npm run build"
}

Write-Host "==> 2/3 dotnet publish self-contained single file"
dotnet publish server/ProblemLedger.Server.csproj -c $Configuration -r $Runtime `
  --self-contained true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true `
  -p:PublishTrimmed=false `
  -o publish

$exe = Join-Path $root "publish/ProblemLedger.exe"
if (Test-Path $exe) {
  $hash = (Get-FileHash $exe -Algorithm SHA256).Hash.ToLower()
  Write-Host "==> 3/3 Build done: $exe"
  Write-Host "SHA-256: $hash"
} else {
  throw "未找到 publish/ProblemLedger.exe"
}

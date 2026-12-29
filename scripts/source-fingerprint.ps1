# 计算“运行时代码”指纹（忽略仅版本号变化），供本地使用验证标记与发版前校验共用。
function Get-ProblemLedgerSourceFingerprint {
  param([Parameter(Mandatory = $true)][string]$Root)

  $rootFull = (Resolve-Path $Root).Path.TrimEnd('\')

  function Normalize-VersionMarkers([string]$RelativePath, [string]$Text) {
    $rel = $RelativePath -replace '\\', '/'
    switch -Regex ($rel) {
      '^server/ProblemLedger\.Server\.csproj$' { return [regex]::Replace($Text, '<Version>[^<]*</Version>', '<Version>X</Version>') }
      '^web/package\.json$' { return [regex]::Replace($Text, '"version":\s*"[^"]*"', '"version": "X"') }
      '^mobile/pubspec\.yaml$' { return [regex]::Replace($Text, '(?m)^version:\s*\S+', 'version: X') }
      '^mobile/lib/globals\.dart$' { return [regex]::Replace($Text, "const String appVersion = '[^']*';", "const String appVersion = 'X';") }
      default { return $Text }
    }
  }

  $textExts = @('.cs', '.csproj', '.json', '.ts', '.tsx', '.css', '.html', '.dart', '.yaml', '.yml', '.ps1')
  $skipPrefixes = @('server/bin/', 'server/obj/', 'server/wwwroot/', 'server/data/')

  $items = @()
  $includeFiles = @('server\ProblemLedger.Server.csproj', 'web\package.json', 'mobile\pubspec.yaml')
  foreach ($f in $includeFiles) {
    $full = Join-Path $rootFull $f
    if (Test-Path $full) { $items += (Get-Item -LiteralPath $full) }
  }
  foreach ($d in @('server', 'web\src', 'mobile\lib')) {
    $full = Join-Path $rootFull $d
    if (-not (Test-Path $full)) { continue }
    $items += (Get-ChildItem -LiteralPath $full -Recurse -File -Force)
  }

  $sha = [System.Security.Cryptography.SHA256]::Create()
  $entries = New-Object System.Collections.Generic.List[string]
  try {
    foreach ($file in ($items | Sort-Object -Property FullName -Unique)) {
      $rel = $file.FullName.Substring($rootFull.Length).TrimStart('\').Replace('\', '/')
      $skip = $false
      foreach ($p in $skipPrefixes) { if ($rel.StartsWith($p, [StringComparison]::OrdinalIgnoreCase)) { $skip = $true; break } }
      if ($skip) { continue }
      if ($rel.EndsWith('.db') -or $rel.EndsWith('.db-wal') -or $rel.EndsWith('.db-shm')) { continue }

      $ext = $file.Extension.ToLowerInvariant()
      if ($textExts -contains $ext) {
        $text = [IO.File]::ReadAllText($file.FullName, [Text.Encoding]::UTF8)
        $text = Normalize-VersionMarkers -RelativePath $rel -Text $text
        $hash = ($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($text)) | ForEach-Object { $_.ToString('x2') }) -join ''
      } else {
        $bytes = [IO.File]::ReadAllBytes($file.FullName)
        $hash = ($sha.ComputeHash($bytes) | ForEach-Object { $_.ToString('x2') }) -join ''
      }
      $entries.Add($rel.ToLowerInvariant() + ':' + $hash)
    }
  } finally {
    $sha.Dispose()
  }

  $sorted = $entries | Sort-Object
  $material = ($sorted -join "`n")
  $materialSha = [System.Security.Cryptography.SHA256]::Create()
  try {
    $fp = ($materialSha.ComputeHash([Text.Encoding]::UTF8.GetBytes($material)) | ForEach-Object { $_.ToString('x2') }) -join ''
  } finally {
    $materialSha.Dispose()
  }
  return @{ Fingerprint = $fp; FileCount = $sorted.Count }
}

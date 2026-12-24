param(
  [string]$Base = "http://127.0.0.1:17861"
)
$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
Add-Type -AssemblyName System.Net.Http

function To-JsonBytes($body) {
  if ($body -is [byte[]]) { return ,$body }
  if ($body -is [string]) { return ,([System.Text.Encoding]::UTF8.GetBytes($body)) }
  return ,([System.Text.Encoding]::UTF8.GetBytes(($body | ConvertTo-Json -Depth 12 -Compress)))
}

function Call-Api($method, $path, $body = $null, $headers = @{}, $contentType = "application/json") {
  $params = @{ Method = $method; Uri = "$Base$path"; Headers = $headers; UseBasicParsing = $true; TimeoutSec = 30; WebSession = $script:WebSession }
  if ($null -ne $body) {
    $params['Body'] = [byte[]](To-JsonBytes $body)
    $params['ContentType'] = $contentType
  }
  return Invoke-WebRequest @params
}

function Call-ApiRaw($method, $path, $body = $null, $headers = @{}, $contentType = "application/json") {
  $params = @{ Method = $method; Uri = "$Base$path"; Headers = $headers; UseBasicParsing = $true; TimeoutSec = 30; WebSession = $script:WebSession }
  if ($null -ne $body) {
    $params['Body'] = [byte[]](To-JsonBytes $body)
    $params['ContentType'] = $contentType
  }
  try {
    return Invoke-WebRequest @params
  } catch {
    $resp = $_.Exception.Response
    $code = [int]$resp.StatusCode
    $stream = $resp.GetResponseStream()
    $reader = New-Object System.IO.StreamReader($stream)
    $text = $reader.ReadToEnd()
    return [pscustomobject]@{ StatusCode = $code; Content = $text }
  }
}

function Assert($cond, $msg) {
  if (-not $cond) { Write-Host "FAIL: $msg" -ForegroundColor Red; $script:Failures++ } else { Write-Host "ok: $msg" }
}

$script:Failures = 0
$session = New-Object Microsoft.PowerShell.Commands.WebRequestSession
$script:WebSession = $session

# Setup admin
$r = Invoke-WebRequest -Method POST -Uri "$Base/api/admin/setup" -Body ([System.Text.Encoding]::UTF8.GetBytes((@{ admin_password = "Admin@12345"; server_name = "测试服务端" } | ConvertTo-Json))) -ContentType "application/json" -WebSession $session -UseBasicParsing
Write-Host "setup: $($r.StatusCode)"

# login
$r = Invoke-WebRequest -Method POST -Uri "$Base/api/admin/login" -Body ([System.Text.Encoding]::UTF8.GetBytes((@{ password = "Admin@12345" } | ConvertTo-Json))) -ContentType "application/json" -WebSession $session -UseBasicParsing
$csrf = ($r.Content | ConvertFrom-Json).csrf_token
Assert ($r.StatusCode -eq 200) "admin login"
$adminHeaders = @{ "X-CSRF-Token" = $csrf }

# records empty
$r = Invoke-WebRequest -Uri "$Base/api/admin/records" -WebSession $session -UseBasicParsing
Assert (($r.Content | ConvertFrom-Json).total -eq 0) "records initially empty"

# master data
$r = Invoke-WebRequest -Uri "$Base/api/admin/master-data" -WebSession $session -UseBasicParsing
$md = $r.Content | ConvertFrom-Json
Assert ($md.lines.Count -eq 4) "default 4 lines"
Assert ($md.shifts.Count -eq 2) "default 2 shifts"

# mobile: HTTPS API
$pairCodeRes = Invoke-WebRequest -Method POST -Uri "$Base/api/admin/pairing-codes" -Headers $adminHeaders -WebSession $session -UseBasicParsing
$pairCode = ($pairCodeRes.Content | ConvertFrom-Json).code
Assert ($pairCode -match '^\d{6}$') "pairing code 6 digits: $pairCode"

Add-Type -AssemblyName System.Net.Http
$handler = New-Object System.Net.Http.HttpClientHandler
$handler.ServerCertificateCustomValidationCallback = [System.Net.Http.HttpClientHandler]::DangerousAcceptAnyServerCertificateValidator
$client = New-Object System.Net.Http.HttpClient($handler)
$client.BaseAddress = New-Object System.Uri("https://127.0.0.1:17860")
$pairResp = $client.PostAsync("/api/v1/pair", (New-Object System.Net.Http.StringContent((@{ pairing_code = $pairCode; device_name = "测试手机01"; platform = "android"; app_version = "1.0.0" } | ConvertTo-Json), [System.Text.Encoding]::UTF8, "application/json"))).Result
$pairBody = $pairResp.Content.ReadAsStringAsync().Result
Write-Host "pair: $($pairResp.StatusCode) $pairBody"
$pairJson = $pairBody | ConvertFrom-Json
$token = $pairJson.device_token
Assert ($pairResp.IsSuccessStatusCode -and $token) "pair device"

# reused code should fail
$pairResp2 = $client.PostAsync("/api/v1/pair", [System.Net.Http.StringContent]::new((@{ pairing_code = $pairCode; device_name = "测试手机02"; platform = "android"; app_version = "1.0.0" } | ConvertTo-Json), [System.Text.Encoding]::UTF8, "application/json")).Result
Assert ([int]$pairResp2.StatusCode -eq 400) "pair code one-time use"
Write-Host "pair reuse: $($pairResp2.StatusCode) $($pairResp2.Content.ReadAsStringAsync().Result)"

$client.DefaultRequestHeaders.Authorization = [System.Net.Http.Headers.AuthenticationHeaderValue]::new("Bearer", $token)

$boot = $client.GetStringAsync("/api/v1/bootstrap").Result
$bootJson = $boot | ConvertFrom-Json
Assert ($bootJson.lines.Count -eq 4 -and $bootJson.config_version -ge 1) "bootstrap"

$presence = $client.PostAsync("/api/v1/presence", $null).Result
Assert ($presence.IsSuccessStatusCode) "presence"
Write-Host "presence: $($presence.Content.ReadAsStringAsync().Result)"

# create a 1x1 PNG photo
$pngBase64 = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=="
$photoBytes = [Convert]::FromBase64String($pngBase64)
$sha = (( [System.Security.Cryptography.SHA256]::Create().ComputeHash($photoBytes) ) | ForEach-Object { $_.ToString("x2") }) -join ''
Write-Host "photo sha: $sha"
$photoContent = [System.Net.Http.ByteArrayContent]::new($photoBytes)
$photoContent.Headers.ContentType = [System.Net.Http.Headers.MediaTypeHeaderValue]::new("application/octet-stream")
$photoResp = $client.PutAsync("/api/v1/photos/$sha", $photoContent).Result
$photoBody = $photoResp.Content.ReadAsStringAsync().Result
Write-Host "photo upload: $($photoResp.StatusCode) $photoBody"
Assert ($photoResp.IsSuccessStatusCode) "photo upload"
# idempotent re-upload
$photoContent2 = [System.Net.Http.ByteArrayContent]::new($photoBytes)
$photoResp2 = $client.PutAsync("/api/v1/photos/$sha", $photoContent2).Result
Assert ($photoResp2.IsSuccessStatusCode) "photo upload idempotent"

# bad hash
$fakeSha = ('a' * 64)
$photoContent3 = [System.Net.Http.ByteArrayContent]::new($photoBytes)
$photoResp3 = $client.PutAsync("/api/v1/photos/$fakeSha", $photoContent3).Result
Assert ([int]$photoResp3.StatusCode -eq 400) "photo hash mismatch"

# record create
$recordId = [guid]::NewGuid().ToString()
$photoId = [guid]::NewGuid().ToString()
$start = [DateTimeOffset]::Now.AddMinutes(-30).ToString("yyyy-MM-ddTHH:mm:sszzz")
$end = [DateTimeOffset]::Now.AddMinutes(-10).ToString("yyyy-MM-ddTHH:mm:sszzz")
$recordBody = @{
  id = $recordId; expected_version = 0; line_id = "line-main"; station_id = "station-main-03";
  problem = "夹具定位销异常`n工件偏位"; analysis = "定位销磨损"; resolution = "更换定位销";
  occurred_start = $start; occurred_end = $end; status = "closed"; operator_label = "测试手机01";
  photos = @(@{ photo_id = $photoId; sha256 = $sha; captured_at = $start; source = "camera" })
} | ConvertTo-Json -Depth 8
$msg = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::Post, "/api/v1/records")
$msg.Content = [System.Net.Http.StringContent]::new($recordBody, [System.Text.Encoding]::UTF8, "application/json")
$msg.Headers.Add("Idempotency-Key", "test-$recordId-v1")
$recResp = $client.SendAsync($msg).Result
$recBody = $recResp.Content.ReadAsStringAsync().Result
Write-Host "record create: $($recResp.StatusCode) $recBody"
Assert ($recResp.IsSuccessStatusCode) "record create"
$recJson = $recBody | ConvertFrom-Json
Assert ($recJson.version -eq 1) "record version 1"

# idempotent replay
$msg2 = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::Post, "/api/v1/records")
$msg2.Content = [System.Net.Http.StringContent]::new($recordBody, [System.Text.Encoding]::UTF8, "application/json")
$msg2.Headers.Add("Idempotency-Key", "test-$recordId-v1")
$recResp2 = $client.SendAsync($msg2).Result
Assert ($recResp2.IsSuccessStatusCode -and (($recResp2.Content.ReadAsStringAsync().Result | ConvertFrom-Json).version -eq 1)) "record idempotent replay"

# validation: closed without analysis
$badBody = @{ id = [guid]::NewGuid().ToString(); expected_version = 0; line_id = "line-main"; station_id = "station-main-03"; problem = "x"; occurred_start = $start; status = "closed"; photos = @(@{ photo_id = [guid]::NewGuid().ToString(); sha256 = $sha }) } | ConvertTo-Json -Depth 5
$badMsg = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::Post, "/api/v1/records")
$badMsg.Content = [System.Net.Http.StringContent]::new($badBody, [System.Text.Encoding]::UTF8, "application/json")
$badResp = $client.SendAsync($badMsg).Result
Assert ([int]$badResp.StatusCode -eq 400) "validation closed requires analysis"
Write-Host "bad: $($badResp.Content.ReadAsStringAsync().Result)"

# version conflict: update using other session (admin) then device stale
$adminGet = (Invoke-WebRequest -Uri "$Base/api/admin/records/$recordId" -WebSession $session -UseBasicParsing).Content | ConvertFrom-Json
Assert ($adminGet.version -eq 1 -and $adminGet.problem -like "*定位销*") "admin get record"
$updBody = @{ id = $recordId; expected_version = 1; line_id = "line-main"; station_id = "station-main-03"; problem = "PC 修改的问题"; analysis = "a"; resolution = "r"; occurred_start = $start; occurred_end = $end; status = "closed"; photos = @(@{ photo_id = $photoId; sha256 = $sha }) } | ConvertTo-Json -Depth 6
$updRes = Call-ApiRaw PUT "/api/admin/records/$recordId" $updBody $adminHeaders
Assert ([int]$updRes.StatusCode -eq 200) "admin update record (got $($updRes.StatusCode) $($updRes.Content))"

# device submits with old expected_version -> conflict
$conflictBody = @{ id = $recordId; expected_version = 1; line_id = "line-main"; station_id = "station-main-03"; problem = "手机旧版本"; analysis = "a"; resolution = "r"; occurred_start = $start; occurred_end = $end; status = "closed"; photos = @(@{ photo_id = $photoId; sha256 = $sha }) } | ConvertTo-Json -Depth 6
$cm = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::Post, "/api/v1/records")
$cm.Content = [System.Net.Http.StringContent]::new($conflictBody, [System.Text.Encoding]::UTF8, "application/json")
$cm.Headers.Add("Idempotency-Key", "test-$recordId-conflict")
$conflictResp = $client.SendAsync($cm).Result
Write-Host "conflict: $([int]$conflictResp.StatusCode) $($conflictResp.Content.ReadAsStringAsync().Result.Substring(0, [Math]::Min(200, ($conflictResp.Content.ReadAsStringAsync().Result).Length)))"
Assert ([int]$conflictResp.StatusCode -eq 409) "version conflict"

# clock skew: occurred_start in future 10 min
$future = [DateTimeOffset]::Now.AddMinutes(10).ToString("yyyy-MM-ddTHH:mm:sszzz")
$skewBody = @{ id = [guid]::NewGuid().ToString(); expected_version = 0; line_id = "line-main"; station_id = "station-main-03"; problem = "未来时间"; occurred_start = $future; status = "open"; photos = @(@{ photo_id = [guid]::NewGuid().ToString(); sha256 = $sha }) } | ConvertTo-Json -Depth 5
$sm = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::Post, "/api/v1/records")
$sm.Content = [System.Net.Http.StringContent]::new($skewBody, [System.Text.Encoding]::UTF8, "application/json")
$skewResp = $client.SendAsync($sm).Result
Write-Host "skew: $([int]$skewResp.StatusCode) $($skewResp.Content.ReadAsStringAsync().Result)"
Assert ([int]$skewResp.StatusCode -eq 400 -and ($skewResp.Content.ReadAsStringAsync().Result -like "*CLOCK_SKEW*")) "clock skew"

# admin record list / report / audit / probe / devices
$listRes = (Invoke-WebRequest -Uri "$Base/api/admin/records?page=1&page_size=50" -WebSession $session -UseBasicParsing).Content | ConvertFrom-Json
Assert ($listRes.total -eq 1) "admin list total 1"
$probeRes = (Invoke-WebRequest -Uri "$Base/api/admin/probe" -WebSession $session -UseBasicParsing).Content | ConvertFrom-Json
Assert ($probeRes.total_records -eq 1) "probe total 1"
$devicesRes = (Invoke-WebRequest -Uri "$Base/api/admin/devices" -WebSession $session -UseBasicParsing).Content | ConvertFrom-Json
Assert ($devicesRes.Count -eq 1) "devices count 1"
$auditRes = (Invoke-WebRequest -Uri "$Base/api/admin/audit" -WebSession $session -UseBasicParsing).Content | ConvertFrom-Json
Assert ($auditRes.total -gt 0) "audit logs exist"

# report xlsx
$reportBody = @{ filter = @{ date_from = $null; date_to = $null }; report_type = "日报" } | ConvertTo-Json -Depth 5
$reportRes = Invoke-WebRequest -Method POST -Uri "$Base/api/admin/reports" -Headers $adminHeaders -WebSession $session -Body ([System.Text.Encoding]::UTF8.GetBytes($reportBody)) -ContentType "application/json" -UseBasicParsing
Assert ($reportRes.StatusCode -eq 200 -and $reportRes.RawContentLength -gt 2000) "report xlsx bytes $($reportRes.RawContentLength)"
[System.IO.File]::WriteAllBytes("D:\6666\test-report.xlsx", $reportRes.Content)

# soft delete + restore
$delRes = Call-ApiRaw DELETE "/api/admin/records/$recordId" @{ reason = "测试删除" } $adminHeaders; Write-Host "DEL: $($delRes.StatusCode) $($delRes.Content)"
Assert ([int]$delRes.StatusCode -eq 200) "soft delete ($($delRes.StatusCode) $($delRes.Content))"
$restoreRes = Call-ApiRaw POST "/api/admin/records/$recordId/restore" @{ reason = "恢复" } $adminHeaders
Assert ([int]$restoreRes.StatusCode -eq 200) "restore"

Write-Host "FAILURES: $script:Failures"

param([string]$Targets = "")

# ============================================================================
# Cập nhật Api (ASP.NET, Windows Service) và Frontend (Next.js standalone, NSSM) từ file zip
# đã SCP lên C:\BinanceBot. Có backup _prev + tự rollback + chờ /health/ready. Theo mẫu Ecosystem.
# Yêu cầu server: ASP.NET Core Runtime 10 (cho Api); Node.js + NSSM trong PATH (cho Frontend).
# ============================================================================
$ErrorActionPreference = 'Continue'
$script:Failed = $false
$Root = 'C:\BinanceBot'
# KHÔNG đụng tới khi backup/rollback: secrets (appsettings.Production.json), log, zip, dữ liệu đệm.
$ExcludeFiles = @('*.zip')
$ExcludeDirNames = @('Logs', 'logs', 'data')
$KeepFiles = @('appsettings.Production.json')

function Get-HealthCode {
    param([int]$Port, [string]$Path = '/health/ready')
    $resp = $null
    try {
        $req = [System.Net.HttpWebRequest]::Create("http://127.0.0.1:$Port$Path")
        $req.Method = 'GET'; $req.Timeout = 3000; $req.ReadWriteTimeout = 3000
        $req.AllowAutoRedirect = $false; $req.Proxy = $null
        $resp = $req.GetResponse(); return [int]$resp.StatusCode
    } catch {
        $ex = $_.Exception
        while ($ex -and -not ($ex -is [System.Net.WebException])) { $ex = $ex.InnerException }
        if ($ex -and $ex.Response) { return [int]$ex.Response.StatusCode }
        return 0
    } finally { if ($resp) { $resp.Close() } }
}

function Wait-Ready {
    param([string]$ServiceName, [int]$Port, [string]$Path = '/health/ready', [int]$TimeoutSeconds = 90)
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        $svc = Get-Service $ServiceName -ErrorAction SilentlyContinue
        if ($svc -and $svc.Status -eq 'Running' -and (Get-HealthCode -Port $Port -Path $Path) -eq 200) {
            Start-Sleep -Seconds 5
            $svc = Get-Service $ServiceName -ErrorAction SilentlyContinue
            if ($svc -and $svc.Status -eq 'Running' -and (Get-HealthCode -Port $Port -Path $Path) -eq 200) { return $true }
        }
        Start-Sleep -Seconds 2
    }
    return $false
}

function Invoke-Robocopy {
    param([string]$Source, [string]$Dest)
    $rc = @($Source, $Dest, '/MIR', '/R:2', '/W:2', '/NP', '/NFL', '/NDL', '/NJH', '/NJS')
    if ($ExcludeDirNames.Count -gt 0) { $rc += '/XD'; $rc += $ExcludeDirNames }
    $xf = @() + $ExcludeFiles + $KeepFiles
    if ($xf.Count -gt 0) { $rc += '/XF'; $rc += $xf }
    & robocopy.exe @rc | Out-Null
    if ($LASTEXITCODE -ge 8) { Write-Host "[LOI] robocopy $Source -> $Dest (code $LASTEXITCODE)"; return $false }
    return $true
}

function Test-AspNet10 {
    $dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($dotnet -and (& $dotnet.Source --list-runtimes 2>$null | Where-Object { $_ -match '^Microsoft\.AspNetCore\.App 10\.' })) { return $true }
    $shared = Join-Path $env:ProgramFiles 'dotnet\shared\Microsoft.AspNetCore.App'
    return [bool](Get-ChildItem $shared -Directory -Filter '10.*' -ErrorAction SilentlyContinue)
}

# ------------------------------------------------------------ Api (Windows Service)
function Update-Api {
    $svc = 'BinanceBotApiService'; $proc = 'BinanceBot.Api'; $dir = "$Root\api"; $zip = "$Root\api.zip"; $port = 5085
    if (-not (Test-Path $zip)) { return }
    if (-not (Test-AspNet10)) { Write-Host "[LOI] Server thieu ASP.NET Core Runtime 10. HUY cap nhat Api."; $script:Failed = $true; return }
    Write-Host "-> Cap nhat $svc"
    $backup = "${dir}_prev"; $exe = Join-Path $dir "$proc.exe"

    $hasBackup = $false
    if (Test-Path (Join-Path $dir '*.exe')) {
        if (-not (Invoke-Robocopy -Source $dir -Dest $backup)) { Write-Host "[LOI] Backup Api that bai, HUY."; $script:Failed = $true; return }
        $hasBackup = $true
    }
    $oldBin = (Get-CimInstance Win32_Service -Filter "Name='$svc'" -ErrorAction SilentlyContinue).PathName

    Stop-Service $svc -ErrorAction SilentlyContinue
    $w = 0; while ((Get-Process -Name $proc -ErrorAction SilentlyContinue) -and $w -lt 30) { Start-Sleep 1; $w++ }
    if (Get-Process -Name $proc -ErrorAction SilentlyContinue) { Stop-Process -Name $proc -Force -ErrorAction SilentlyContinue }

    if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    try { Expand-Archive -Path $zip -DestinationPath $dir -Force; Remove-Item $zip -Force -ErrorAction SilentlyContinue }
    catch { Write-Host "[LOI] Giai nen api.zip that bai: $($_.Exception.Message)"; $script:Failed = $true; return }

    if (-not (Get-Service $svc -ErrorAction SilentlyContinue)) {
        sc.exe create $svc binPath= $exe start= auto DisplayName= $svc | Out-Null
    } else { sc.exe config $svc binPath= $exe | Out-Null }
    Start-Service $svc -ErrorAction SilentlyContinue

    if (Wait-Ready -ServiceName $svc -Port $port) { Write-Host "[OK] Api san sang (/health/ready) port $port."; return }

    $script:Failed = $true
    Write-Host "[LOI] Api KHONG san sang sau 90s (port $port). Xem log $dir\Logs."
    if ($hasBackup) {
        Write-Host "[ROLLBACK] Khoi phuc Api tu $backup ..."
        Stop-Service $svc -ErrorAction SilentlyContinue; Start-Sleep 2
        if ((Invoke-Robocopy -Source $backup -Dest $dir)) {
            if ($oldBin) { sc.exe config $svc binPath= $oldBin | Out-Null }
            Start-Service $svc -ErrorAction SilentlyContinue
            if (Wait-Ready -ServiceName $svc -Port $port) { Write-Host "[ROLLBACK] Api ban truoc dang chay. Ban moi KHONG duoc deploy."; return }
        }
        Write-Host "[LOI] Rollback Api cung that bai. Can xu ly thu cong!"
    } else { Write-Host "[LOI] Khong co backup de rollback Api."; Start-Service $svc -ErrorAction SilentlyContinue }
}

# ------------------------------------------------------------ Frontend (Next.js, NSSM)
function Update-Fe {
    $svc = 'BinanceBotFrontEndService'; $dir = "$Root\fe"; $zip = "$Root\fe.zip"
    if (-not (Test-Path $zip)) { return }
    if (-not (Get-Command node -ErrorAction SilentlyContinue)) { Write-Host "[LOI] Thieu node trong PATH. HUY FE."; $script:Failed = $true; return }
    if (-not (Get-Command nssm -ErrorAction SilentlyContinue)) { Write-Host "[LOI] Thieu nssm trong PATH. HUY FE."; $script:Failed = $true; return }
    Write-Host "-> Cap nhat $svc (Next.js)"
    $backup = "${dir}_prev"; $staging = "${dir}_staging"
    $port = 3000; if (Test-Path "$Root\fe_port.txt") { $p = (Get-Content "$Root\fe_port.txt" -Raw).Trim(); if ($p -match '^\d+$') { $port = [int]$p } }
    $adminToken = ''; if (Test-Path "$Root\admin_token.txt") { $adminToken = (Get-Content "$Root\admin_token.txt" -Raw).Trim() }

    if (Test-Path $staging) { Remove-Item $staging -Recurse -Force -ErrorAction SilentlyContinue }
    New-Item -ItemType Directory -Path $staging -Force | Out-Null
    try { Expand-Archive -Path $zip -DestinationPath $staging -Force }
    catch { Write-Host "[LOI] Giai nen fe.zip that bai: $($_.Exception.Message)"; $script:Failed = $true; return }
    if (-not (Test-Path (Join-Path $staging 'server.js'))) { Write-Host "[LOI] Ban FE khong co server.js. HUY."; $script:Failed = $true; return }
    Remove-Item $zip -Force -ErrorAction SilentlyContinue

    $hasBackup = $false
    if (Test-Path (Join-Path $dir 'server.js')) {
        if (-not (Invoke-Robocopy -Source $dir -Dest $backup)) { Write-Host "[LOI] Backup FE that bai. HUY."; Remove-Item $staging -Recurse -Force; $script:Failed = $true; return }
        $hasBackup = $true
    }

    Stop-Service $svc -ErrorAction SilentlyContinue; & nssm stop $svc 2>$null | Out-Null; Start-Sleep 2
    if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    $ok = Invoke-Robocopy -Source $staging -Dest $dir
    Remove-Item $staging -Recurse -Force -ErrorAction SilentlyContinue
    if (-not $ok) { Write-Host "[LOI] Copy FE that bai."; $script:Failed = $true; return }

    $node = (Get-Command node).Source
    $logDir = Join-Path $dir 'Logs'; if (-not (Test-Path $logDir)) { New-Item -ItemType Directory -Path $logDir -Force | Out-Null }
    if (-not (Get-Service $svc -ErrorAction SilentlyContinue)) { & nssm install $svc $node 'server.js' | Out-Null }
    & nssm set $svc Application $node | Out-Null
    & nssm set $svc AppParameters 'server.js' | Out-Null
    & nssm set $svc AppDirectory $dir | Out-Null
    & nssm set $svc Start SERVICE_AUTO_START | Out-Null
    & nssm set $svc AppStdout (Join-Path $logDir 'out.log') | Out-Null
    & nssm set $svc AppStderr (Join-Path $logDir 'err.log') | Out-Null
    & nssm set $svc AppEnvironmentExtra 'NODE_ENV=production' "PORT=$port" 'HOSTNAME=0.0.0.0' 'BACKEND_URL=http://127.0.0.1:5085' "ADMIN_TOKEN=$adminToken" | Out-Null
    Start-Service $svc -ErrorAction SilentlyContinue

    if (Wait-Ready -ServiceName $svc -Port $port -Path '/') { Write-Host "[OK] Frontend san sang (GET / = 200) port $port."; return }

    $script:Failed = $true
    Write-Host "[LOI] Frontend KHONG san sang sau 90s (port $port). Xem $dir\Logs."
    if ($hasBackup) {
        Write-Host "[ROLLBACK] Khoi phuc FE tu $backup ..."
        Stop-Service $svc -ErrorAction SilentlyContinue; & nssm stop $svc 2>$null | Out-Null; Start-Sleep 2
        if ((Invoke-Robocopy -Source $backup -Dest $dir)) { Start-Service $svc -ErrorAction SilentlyContinue; if (Wait-Ready -ServiceName $svc -Port $port -Path '/') { Write-Host "[ROLLBACK] FE ban truoc dang chay."; return } }
        Write-Host "[LOI] Rollback FE cung that bai. Can xu ly thu cong!"
    }
}

$list = $Targets -split ','
if ($list -contains 'api') { Update-Api }
if ($list -contains 'fe')  { Update-Fe }
if ($script:Failed) { exit 1 }
exit 0

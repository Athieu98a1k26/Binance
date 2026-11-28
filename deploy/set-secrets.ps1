# ============================================================================
# CHAY TREN SERVER (console/RDP). Ghi secrets + (tuy chon) TAO DATABASE cho bot.
#   - C:\BinanceBot\api\appsettings.Production.json  (Kestrel 5085, DB, Admin token, Telegram)
#   - C:\BinanceBot\admin_token.txt                  (cho Frontend NSSM)
#   - C:\BinanceBot\fe_port.txt                      (cong Frontend, mac dinh 3200)
# File appsettings.Production.json duoc loai tru khoi backup/rollback nen khong bi ghi de khi deploy.
# Luu y: file nay thuan ASCII (khong dau) de Windows PowerShell 5.1 khong loi encoding.
# ============================================================================
$Root = 'C:\BinanceBot'
$ApiDir = Join-Path $Root 'api'
New-Item -ItemType Directory -Force $ApiDir | Out-Null

Write-Host '--- Ket noi Postgres cho BOT (DB rieng, KHONG trung DB Ecosystem) ---'
$dbHost = Read-Host 'Postgres host (vd localhost)'
if (-not $dbHost) { $dbHost = 'localhost' }
$dbPort = Read-Host 'Postgres port (ENTER = 5432)'
if (-not $dbPort) { $dbPort = '5432' }
$dbName = Read-Host 'Postgres database cho bot (ENTER = binancebot)'
if (-not $dbName) { $dbName = 'binancebot' }
$dbUser = Read-Host 'Postgres user (ENTER = postgres)'
if (-not $dbUser) { $dbUser = 'postgres' }
$dbPassSecure = Read-Host 'Postgres password' -AsSecureString
$dbPass = [Runtime.InteropServices.Marshal]::PtrToStringAuto([Runtime.InteropServices.Marshal]::SecureStringToBSTR($dbPassSecure))

$apiPort = Read-Host 'Cong Api (ENTER = 5085)'
if (-not $apiPort) { $apiPort = '5085' }
$fePort = Read-Host 'Cong Frontend (ENTER = 3200)'
if (-not $fePort) { $fePort = '3200' }
$adminToken = Read-Host 'Admin token (ENTER = tu sinh)'
if (-not $adminToken) {
    $raw = [Convert]::ToBase64String([Guid]::NewGuid().ToByteArray()) + [Convert]::ToBase64String([Guid]::NewGuid().ToByteArray())
    $adminToken = $raw -replace '[^A-Za-z0-9]', ''
}
$tgToken = Read-Host 'Telegram BotToken (ENTER = bo trong)'
$tgChat = Read-Host 'Telegram ChatId (ENTER = bo trong)'

# ---- Tuy chon: tao database neu chua co (can quyen tao DB) ----
$create = Read-Host "Tao database '$dbName' neu chua co? (y/N)"
if ($create -match '^(y|Y)') {
    $psql = Get-ChildItem 'C:\Program Files\PostgreSQL\*\bin\psql.exe' -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $psql) { $psql = Get-Command psql -ErrorAction SilentlyContinue }
    if (-not $psql) {
        Write-Host '[CANH BAO] Khong tim thay psql - bo qua tao DB, hay tao thu cong.'
    }
    else {
        $env:PGPASSWORD = $dbPass
        $exists = & $psql.FullName -h $dbHost -p $dbPort -U $dbUser -d postgres -tAc "SELECT 1 FROM pg_database WHERE datname='$dbName'" 2>$null
        if ("$exists".Trim() -eq '1') {
            Write-Host "[OK] Database '$dbName' da ton tai."
        }
        else {
            & $psql.FullName -h $dbHost -p $dbPort -U $dbUser -d postgres -c "CREATE DATABASE ""$dbName""" 2>&1 | Write-Host
            Write-Host "[OK] Da tao database '$dbName'."
        }
        Remove-Item Env:\PGPASSWORD -ErrorAction SilentlyContinue
    }
}

$conn = "Host=$dbHost;Port=$dbPort;Database=$dbName;Username=$dbUser;Password=$dbPass"
$cfg = [ordered]@{
    Kestrel           = @{ Endpoints = @{ Http = @{ Url = "http://127.0.0.1:$apiPort" } } }
    ConnectionStrings = @{ Postgres = $conn }
    Admin             = @{ Token = $adminToken }
    Telegram          = @{ Enabled = [bool]$tgToken; BotToken = $tgToken; ChatId = $tgChat }
}
$cfg | ConvertTo-Json -Depth 6 | Set-Content -Path (Join-Path $ApiDir 'appsettings.Production.json') -Encoding UTF8
Set-Content -Path (Join-Path $Root 'admin_token.txt') -Value $adminToken -Encoding ASCII
Set-Content -Path (Join-Path $Root 'fe_port.txt') -Value $fePort -Encoding ASCII

Write-Host ''
Write-Host '[OK] Da ghi secrets vao C:\BinanceBot'
Write-Host ('Admin token: ' + $adminToken)
Write-Host 'Gio bao lai de chay deploy.'

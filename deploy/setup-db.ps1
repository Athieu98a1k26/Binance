# ============================================================================
# CHAY TREN SERVER (qua SSH). Tai su dung connection Postgres cua DBE (Ecosystem),
# chi DOI ten database thanh 'binancebot', tao DB do, va ghi config cho bot.
# KHONG in password ra man hinh. Thuan ASCII.
# ============================================================================
$ErrorActionPreference = 'Continue'
$Root = 'C:\BinanceBot'
$ApiDir = Join-Path $Root 'api'
New-Item -ItemType Directory -Force $ApiDir | Out-Null

# 1) Lay connection nguon: uu tien env override cua service, roi den appsettings cua DBE.
$src = [Environment]::GetEnvironmentVariable('ConnectionStrings__DefaultConnection', 'Machine')
$usedSource = 'env:Machine ConnectionStrings__DefaultConnection'
if (-not $src) {
    $f = 'C:\ThieuLx\DBE\appsettings.json'
    if (Test-Path $f) {
        $j = Get-Content $f -Raw | ConvertFrom-Json
        if ($j.ConnectionStrings -and $j.ConnectionStrings.DefaultConnection) { $src = $j.ConnectionStrings.DefaultConnection; $usedSource = 'C:\ThieuLx\DBE\appsettings.json' }
    }
}
if (-not $src) { Write-Host '[LOI] Khong tim thay connection DBE (env lan file).'; exit 1 }

# 2) Parse CHUAN bang DbConnectionStringBuilder (xu ly dung dau ; va quote trong password)
$b = New-Object System.Data.Common.DbConnectionStringBuilder
$b.set_ConnectionString($src)
function Get-Key($b, [string[]]$names) { foreach ($n in $names) { if ($b.ContainsKey($n)) { return [string]$b[$n] } }; return $null }
$dbPort = Get-Key $b @('Port'); if (-not $dbPort) { $dbPort = '5432' }
$dbUser = Get-Key $b @('Username', 'User ID', 'UserId', 'User'); if (-not $dbUser) { $dbUser = 'postgres' }
$dbPass = Get-Key $b @('Password', 'Pwd')
if ($null -eq $dbPass) { $dbPass = '' }
$dbName = 'binancebot'
$dbHost = '127.0.0.1'   # IPv4 (localhost co the ra ::1)
Write-Host ("Nguon connection: $usedSource")
Write-Host ("Host=$dbHost Port=$dbPort User=$dbUser Database(moi)=$dbName  passLen=" + $dbPass.Length)

# 3) psql + xac dinh cach xac thuc
$psql = Get-ChildItem 'C:\Program Files\PostgreSQL\*\bin\psql.exe' -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $psql) { $psql = Get-Command psql -ErrorAction SilentlyContinue }
if (-not $psql) { Write-Host '[LOI] Khong tim thay psql de tao DB.'; exit 1 }

function Test-Auth($pw) {
    if ($null -eq $pw) { Remove-Item Env:\PGPASSWORD -ErrorAction SilentlyContinue } else { $env:PGPASSWORD = $pw }
    & $psql.FullName -w -h $dbHost -p $dbPort -U $dbUser -d postgres -tAc 'SELECT 1' *> $null
    $ok = ($LASTEXITCODE -eq 0)
    Remove-Item Env:\PGPASSWORD -ErrorAction SilentlyContinue
    return $ok
}

$authMode = $null
if (Test-Auth $dbPass) { $authMode = 'password' }
elseif (Test-Auth $null) { $authMode = 'trust'; $dbPass = '' }
else { Write-Host "[LOI] Khong xac thuc duoc postgres tren ${dbHost}:${dbPort} (ca password lan trust)."; exit 1 }
Write-Host "Xac thuc psql: $authMode"

if ($authMode -eq 'password') { $env:PGPASSWORD = $dbPass }
try {
    $exists = & $psql.FullName -w -h $dbHost -p $dbPort -U $dbUser -d postgres -tAc "SELECT 1 FROM pg_database WHERE datname='$dbName'" 2>$null
    if ("$exists".Trim() -eq '1') { Write-Host "[OK] Database '$dbName' da ton tai." }
    else {
        $out = & $psql.FullName -w -h $dbHost -p $dbPort -U $dbUser -d postgres -c "CREATE DATABASE ""$dbName""" 2>&1
        if ($LASTEXITCODE -ne 0) { Write-Host "[LOI] Tao DB that bai: $out"; Remove-Item Env:\PGPASSWORD -ErrorAction SilentlyContinue; exit 1 }
        Write-Host "[OK] Da tao database '$dbName'."
    }
} finally { Remove-Item Env:\PGPASSWORD -ErrorAction SilentlyContinue }

# 4) Ghi config bot
$conn = "Host=$dbHost;Port=$dbPort;Database=$dbName;Username=$dbUser;Password=$dbPass"
$adminToken = (([Convert]::ToBase64String([Guid]::NewGuid().ToByteArray()) + [Convert]::ToBase64String([Guid]::NewGuid().ToByteArray())) -replace '[^A-Za-z0-9]', '')
$cfg = [ordered]@{
    Kestrel           = @{ Endpoints = @{ Http = @{ Url = 'http://127.0.0.1:5085' } } }
    ConnectionStrings = @{ Postgres = $conn }
    Admin             = @{ Token = $adminToken }
    Telegram          = @{ Enabled = $false; BotToken = ''; ChatId = '' }
}
$cfg | ConvertTo-Json -Depth 6 | Set-Content -Path (Join-Path $ApiDir 'appsettings.Production.json') -Encoding UTF8
Set-Content -Path (Join-Path $Root 'admin_token.txt') -Value $adminToken -Encoding ASCII
Set-Content -Path (Join-Path $Root 'fe_port.txt') -Value '3200' -Encoding ASCII

Write-Host '[OK] Da ghi C:\BinanceBot\api\appsettings.Production.json, admin_token.txt, fe_port.txt'
Write-Host ('ADMIN_TOKEN=' + $adminToken)

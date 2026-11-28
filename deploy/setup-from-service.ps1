# ============================================================================
# CHAY TREN SERVER. Quet environment cua cac Windows Service (registry) de tim connection
# Postgres DANG DUNG (co mat khau dung), tai su dung no (doi Database -> binancebot),
# tao DB va ghi config cho bot. KHONG in password. Thuan ASCII.
# ============================================================================
$ErrorActionPreference = 'Continue'
$Root = 'C:\BinanceBot'; $ApiDir = Join-Path $Root 'api'
New-Item -ItemType Directory -Force $ApiDir | Out-Null

$psql = (Get-ChildItem 'C:\Program Files\PostgreSQL\*\bin\psql.exe' -ErrorAction SilentlyContinue | Select-Object -First 1)
if (-not $psql) { Write-Host '[LOI] khong co psql'; exit 1 }

function Parse-Conn($s) {
    try { $b = New-Object System.Data.Common.DbConnectionStringBuilder; $b.set_ConnectionString($s); return $b } catch { return $null }
}
function GK($b, $names) { foreach ($n in $names) { if ($b.ContainsKey($n)) { return [string]$b[$n] } }; return $null }
function Test-Login($h, $po, $u, $db, $pw) {
    $env:PGPASSWORD = $pw
    & $psql.FullName -w -h $h -p $po -U $u -d $db -tAc 'SELECT 1' *> $null
    $ok = ($LASTEXITCODE -eq 0); Remove-Item Env:\PGPASSWORD -ErrorAction SilentlyContinue; return $ok
}

# 1) Thu thap cac chuoi connection tu Environment cua moi service
$candidates = New-Object System.Collections.Generic.List[string]
Get-ChildItem 'HKLM:\SYSTEM\CurrentControlSet\Services' -ErrorAction SilentlyContinue | ForEach-Object {
    $envVal = (Get-ItemProperty $_.PSPath -Name Environment -ErrorAction SilentlyContinue).Environment
    if ($envVal) {
        foreach ($line in @($envVal)) {
            if ($line -match '^(ConnectionStrings__[^=]*)=(.+)$') {
                $v = $Matches[2]
                if ($v -match '(?i)Host=.*Password=') { $candidates.Add($v) | Out-Null }
            }
        }
    }
}
# Them Machine env lam fallback
$m = [Environment]::GetEnvironmentVariable('ConnectionStrings__DefaultConnection', 'Machine')
if ($m) { $candidates.Add($m) | Out-Null }

Write-Host ("Tim thay $($candidates.Count) chuoi connection ung vien tu service/env.")

# 2) Chon cai dau tien dang nhap duoc (vao chinh database cua no)
$work = $null
foreach ($c in $candidates) {
    $b = Parse-Conn $c; if (-not $b) { continue }
    $h = GK $b @('Host'); if (-not $h) { continue }
    $po = GK $b @('Port'); if (-not $po) { $po = '5432' }
    $u = GK $b @('Username', 'User ID', 'User'); if (-not $u) { $u = 'postgres' }
    $db = GK $b @('Database'); if (-not $db) { $db = 'postgres' }
    $pw = GK $b @('Password', 'Pwd'); if ($null -eq $pw) { $pw = '' }
    # localhost -> thu 127.0.0.1 truoc
    foreach ($th in @($h, '127.0.0.1')) {
        if (-not $th) { continue }
        if (Test-Login $th $po $u $db $pw) {
            $work = @{ Host = $th; Port = $po; User = $u; Db = $db; Pw = $pw }
            Write-Host ("[OK] Dang nhap duoc: Host=$th Port=$po User=$u Db=$db (passLen=" + $pw.Length + ')')
            break
        }
    }
    if ($work) { break }
}
if (-not $work) { Write-Host '[LOI] Khong co connection ung vien nao dang nhap duoc. Can mat khau thu cong.'; exit 1 }

# 3) Tao database binancebot (ket noi vao db dang nhap duoc)
$env:PGPASSWORD = $work.Pw
try {
    $exists = & $psql.FullName -w -h $work.Host -p $work.Port -U $work.User -d $work.Db -tAc "SELECT 1 FROM pg_database WHERE datname='binancebot'" 2>$null
    if ("$exists".Trim() -eq '1') { Write-Host "[OK] Database 'binancebot' da ton tai." }
    else {
        $out = & $psql.FullName -w -h $work.Host -p $work.Port -U $work.User -d $work.Db -c "CREATE DATABASE ""binancebot""" 2>&1
        if ($LASTEXITCODE -ne 0) { Write-Host "[LOI] Tao DB that bai: $out"; exit 1 }
        Write-Host "[OK] Da tao database 'binancebot'."
    }
} finally { Remove-Item Env:\PGPASSWORD -ErrorAction SilentlyContinue }

# 4) Ghi config bot
$conn = "Host=$($work.Host);Port=$($work.Port);Database=binancebot;Username=$($work.User);Password=$($work.Pw)"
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
Write-Host '[OK] Da ghi appsettings.Production.json, admin_token.txt, fe_port.txt'
Write-Host ('ADMIN_TOKEN=' + $adminToken)

# Chan doan ket noi Postgres cua DBE (CHI DOC, password luon duoc che).
$ErrorActionPreference = 'Continue'
$src = [Environment]::GetEnvironmentVariable('ConnectionStrings__DefaultConnection', 'Machine')
if (-not $src) {
    $f = 'C:\ThieuLx\DBE\appsettings.json'
    if (Test-Path $f) { $src = (Get-Content $f -Raw | ConvertFrom-Json).ConnectionStrings.DefaultConnection }
}
if (-not $src) { Write-Host 'KHONG CO connection'; exit 1 }

$b = New-Object System.Data.Common.DbConnectionStringBuilder
$b.set_ConnectionString($src)
function GK($names) { foreach ($n in $names) { if ($b.ContainsKey($n)) { return [string]$b[$n] } }; return $null }
$h = GK @('Host'); $po = GK @('Port'); if (-not $po) { $po = '5432' }
$u = GK @('Username', 'User ID', 'User'); if (-not $u) { $u = 'postgres' }
$db = GK @('Database'); $pw = GK @('Password'); if ($null -eq $pw) { $pw = '' }

# In connection da che password
$masked = $src -replace '(?i)(Password|Pwd)=[^;]*', '$1=***'
Write-Host "CONN(masked): $masked"
Write-Host ("Parsed -> Host=$h Port=$po User=$u Database=$db passLen=" + $pw.Length)

$psql = (Get-ChildItem 'C:\Program Files\PostgreSQL\*\bin\psql.exe' -ErrorAction SilentlyContinue | Select-Object -First 1)
if (-not $psql) { Write-Host 'khong co psql'; exit 1 }
$pgdata = Split-Path (Split-Path $psql.FullName) -Parent
$pgdata = Join-Path $pgdata 'data'

function TryConn($thost, $tdb, $pw) {
    if ($null -eq $pw) { Remove-Item Env:\PGPASSWORD -ErrorAction SilentlyContinue } else { $env:PGPASSWORD = $pw }
    $out = & $psql.FullName -w -h $thost -p $po -U $u -d $tdb -tAc 'SELECT 1' 2>&1
    $ok = ($LASTEXITCODE -eq 0)
    Remove-Item Env:\PGPASSWORD -ErrorAction SilentlyContinue
    $err = ''
    if (-not $ok) { $err = ("$out" -replace '\s+', ' '); if ($err.Length -gt 90) { $err = $err.Substring(0, 90) } }
    return "$(if($ok){'OK'}else{'FAIL'}) $err"
}

foreach ($th in @($h, '127.0.0.1', '::1')) {
    if (-not $th) { continue }
    Write-Host ("[$th] db=$db  pass : " + (TryConn $th $db $pw))
    Write-Host ("[$th] db=postgres pass: " + (TryConn $th 'postgres' $pw))
    Write-Host ("[$th] db=postgres trust: " + (TryConn $th 'postgres' $null))
}

Write-Host '--- pg_hba.conf (dong khong comment) ---'
$hba = Join-Path $pgdata 'pg_hba.conf'
if (Test-Path $hba) { Get-Content $hba | Where-Object { $_ -match '\S' -and $_ -notmatch '^\s*#' } | ForEach-Object { Write-Host "  $_" } }
else { Write-Host "  khong thay $hba" }
Write-Host '--- postgres listen port (netstat) ---'
(netstat -ano | Select-String ':5432\s' | Select-Object -First 3) | ForEach-Object { Write-Host "  $_" }

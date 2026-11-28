# ============================================================================
# CHAY TU MAY BAN. Tu lay IP cong khai hien tai cua may va cap nhat firewall tren server
# de cho phep IP do truy cap dashboard (cong 3200). Chay lai moi khi IP ISP thay doi.
#   deploy\allow-my-ip.ps1                 -> chi IP hien tai
#   deploy\allow-my-ip.ps1 -Keep 1.2.3.4   -> IP hien tai + giu them IP co dinh
# ============================================================================
param([string[]]$Keep = @())

$key = "$env:USERPROFILE\.ssh\ecosystem_deploy"
$server = 'Administrator@171.244.49.31'

try { $ip = (Invoke-RestMethod -Uri 'https://api.ipify.org' -TimeoutSec 10).ToString().Trim() }
catch { Write-Host "[LOI] Khong lay duoc IP cong khai: $($_.Exception.Message)"; exit 1 }
if ($ip -notmatch '^\d{1,3}(\.\d{1,3}){3}$') { Write-Host "[LOI] IP khong hop le: $ip"; exit 1 }

$addrs = @($ip) + $Keep | Select-Object -Unique
$list = $addrs -join ','
Write-Host "IP hien tai: $ip"
Write-Host "Cap nhat firewall cong 3200 cho: $list"

ssh -i $key $server "powershell -NoProfile -Command Set-NetFirewallRule -DisplayName 'BinanceBot FE 3200' -RemoteAddress $list"
if ($LASTEXITCODE -eq 0) { Write-Host "[OK] Xong. Mo http://171.244.49.31:3200" }
else { Write-Host "[LOI] SSH that bai (ma $LASTEXITCODE). Kiem tra key/server." }

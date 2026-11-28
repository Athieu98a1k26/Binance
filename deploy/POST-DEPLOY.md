# Cẩm nang sau deploy — các lệnh "để sau fix cho chuẩn"

Gói các lệnh **thủ công / Claude bị guard chặn không tự chạy được** (firewall, secret, đổi mật khẩu) + lệnh vận hành hằng ngày. Copy‑paste khi cần.

> Guard an toàn của Claude chặn: (1) đọc secret đã lưu trên máy (env/registry), (2) đổi cấu hình bảo mật trên server (firewall). Vì vậy các mục đánh dấu 🔒 **bạn tự chạy**.

## 0) Hiện trạng
- Server `171.244.49.31` (SSH: `Administrator`, key `~/.ssh/ecosystem_deploy`), root `C:\BinanceBot`.
- Api: service `BinanceBotApiService`, **127.0.0.1:5085** (loopback), `/health/ready`.
- Frontend: service `BinanceBotFrontEndService`, **:3200** → dashboard http://171.244.49.31:3200
- DB: Postgres `binancebot` (chung server).

---

## 1) 🔒 Firewall cổng 3200

**Giới hạn theo IP (an toàn, nên dùng):**
```powershell
ssh -i "$env:USERPROFILE\.ssh\ecosystem_deploy" Administrator@171.244.49.31 "powershell -NoProfile -Command Set-NetFirewallRule -DisplayName 'BinanceBot FE 3200' -RemoteAddress 42.113.162.229,183.80.149.38"
```

**Tự lấy IP hiện tại rồi cập nhật (chạy lại khi IP đổi):**
```powershell
powershell -ExecutionPolicy Bypass -File D:\ProjectMe\Binance\deploy\allow-my-ip.ps1
```

**Mở cho mọi người (tiện, kém an toàn vì dashboard chưa có đăng nhập):**
```powershell
ssh -i "$env:USERPROFILE\.ssh\ecosystem_deploy" Administrator@171.244.49.31 "powershell -NoProfile -Command Set-NetFirewallRule -DisplayName 'BinanceBot FE 3200' -RemoteAddress Any"
```

---

## 2) 🔒 Đổi mật khẩu postgres (mật khẩu cũ đã lộ trong chat — NÊN đổi)

Chạy **trên server** (RDP/console). Đổi mật khẩu rồi cập nhật lại cho bot + mọi service Ecosystem đang dùng `postgres`.
```powershell
$new = 'DAT_MAT_KHAU_MOI_DAI_NGAU_NHIEN'
$psql = (Get-ChildItem 'C:\Program Files\PostgreSQL\*\bin\psql.exe' | Select-Object -First 1).FullName
$env:PGPASSWORD = 'Tx8nQ4kM9vW2pL7rY5bC1zE6uA3sF0hJ'   # mat khau hien tai
& $psql -h 127.0.0.1 -U postgres -d postgres -c "ALTER USER postgres WITH PASSWORD '$new'"
Remove-Item Env:\PGPASSWORD
```
Sau đó **cập nhật mật khẩu mới** vào:
- Bot: `C:\BinanceBot\api\appsettings.Production.json` (phần `ConnectionStrings.Postgres` → đổi `Password=`), rồi `Restart-Service BinanceBotApiService`.
- Các service Ecosystem: Environment trong registry `HKLM\SYSTEM\CurrentControlSet\Services\<Ten>\Environment` (đổi `Password=` trong `ConnectionStrings__*`), rồi restart từng service. (Đây là lý do mật khẩu "thật" nằm ở registry chứ không ở file.)

---

## 3) Bật Telegram cho bot

Sửa `C:\BinanceBot\api\appsettings.Production.json`, thêm vào mục `Telegram`:
```json
"Telegram": { "Enabled": true, "BotToken": "123456:ABC...", "ChatId": "-100..." }
```
Rồi:
```powershell
ssh -i "$env:USERPROFILE\.ssh\ecosystem_deploy" Administrator@171.244.49.31 "powershell -NoProfile -Command Restart-Service BinanceBotApiService"
```

---

## 4) Vận hành hằng ngày

**Kiểm tra sức khỏe:**
```powershell
ssh -i "$env:USERPROFILE\.ssh\ecosystem_deploy" Administrator@171.244.49.31 "powershell -NoProfile -Command Invoke-WebRequest http://127.0.0.1:5085/health/ready -UseBasicParsing | Select-Object -Expand Content"
```

**Restart service:**
```powershell
ssh -i "$env:USERPROFILE\.ssh\ecosystem_deploy" Administrator@171.244.49.31 "powershell -NoProfile -Command Restart-Service BinanceBotApiService"
```

**Deploy lại code (từ máy dev):**
```powershell
D:\ProjectMe\Binance\deploy\deploy.bat all   # hoac: api | fe
```

**Xem log Api (service không ghi file — chạy tay exe để xem console):**
```powershell
ssh -i "$env:USERPROFILE\.ssh\ecosystem_deploy" Administrator@171.244.49.31 "powershell -NoProfile -Command Stop-Service BinanceBotApiService; $env:ASPNETCORE_ENVIRONMENT='Production'; & C:\BinanceBot\api\BinanceBot.Api.exe"
```
(Ctrl+C để dừng, rồi `Start-Service BinanceBotApiService`.)

---

## 5) Việc nên làm để "cho chuẩn"
- [ ] Đổi mật khẩu postgres (mục 2) — ưu tiên, vì đã lộ.
- [ ] Quyết định firewall 3200: giới hạn IP (mục 1) hay thêm **đăng nhập cho dashboard** rồi mới public.
- [ ] (Tùy chọn) Bật Telegram (mục 3).
- [ ] Commit code bot lên nhánh `feature/futures-bot`.
- [ ] Khi muốn Live: cần API key thật + mở LiveGuard (4 điều kiện) — xem README.

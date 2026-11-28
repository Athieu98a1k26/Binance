# Deploy (theo mẫu Ecosystem)

Build cục bộ → nén zip → SCP lên server → `remote-update.ps1` cập nhật dịch vụ, có backup `_prev` và
tự rollback khi bản mới không `/health/ready`.

- **Api** → Windows Service `BinanceBotApiService`, thư mục `C:\BinanceBot\api`, cổng `5080`, health `/health/ready`.
- **Frontend** → Next.js standalone chạy bằng **NSSM** service `BinanceBotFrontEndService`, thư mục `C:\BinanceBot\fe`, health `GET /`.

## Chuẩn bị server (một lần)

1. Cài **ASP.NET Core Runtime 10 (Hosting Bundle)** — cho Api.
2. Cài **Node.js 22** và **NSSM**, đảm bảo cả hai trong `PATH` — cho Frontend.
3. Cài **PostgreSQL**, tạo DB/user cho bot.
4. Mở console server, chạy `set-secrets.ps1` để ghi DB/Admin token/Telegram:
   ```powershell
   powershell -ExecutionPolicy Bypass -File set-secrets.ps1
   ```
   (Tạo `C:\BinanceBot\api\appsettings.Production.json`, `admin_token.txt`, `fe_port.txt`.)

## Chuẩn bị máy deploy (một lần)

- Có `ssh`/`scp` (OpenSSH) và khóa SSH tới server.
- Sửa đầu `deploy.bat`: `SERVER_IP`, `SERVER_USER`, `SSH_KEY`.

## Deploy

```bat
deploy.bat all    :: cả Api + Frontend
deploy.bat api    :: chỉ Api
deploy.bat fe     :: chỉ Frontend
```

`appsettings.Production.json`, thư mục `Logs`, `data` và `*.zip` được **loại trừ** khi backup/rollback
nên secrets và log không bị đụng tới.

## Khẩn cấp

- Rollback tự động chạy khi bản mới không sẵn sàng (xem log `[ROLLBACK]`).
- Thủ công: bản trước nằm ở `C:\BinanceBot\api_prev` và `C:\BinanceBot\fe_prev`.

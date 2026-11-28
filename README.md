# Bot Binance USDⓈ-M Futures — Paper (nến thật, mô phỏng)

Bot giao dịch **mô phỏng trên nến THẬT** của Binance Futures. Mặc định chạy **Paper**:
kéo nến/giá/funding thật từ API **công khai** của Binance (không cần API key, không kết nối tài khoản),
rồi **mô phỏng** toàn bộ: khớp lệnh, stop-loss, funding hai chiều, thanh lý theo mark price, phí & trượt giá.

> Demo/Live bị **khóa ở backend** (`LiveGuard`) và cần API key — để dành cho sau. Phạm vi hiện tại
> không gửi lệnh ra sàn, không nhập credentials.

## Thành phần

| Thành phần | Vai trò |
|---|---|
| `backend/src/BinanceBot.Core` | Domain, chỉ báo, chiến lược (MaCross/Breakout/Flat), quản trị rủi ro, backtest engine, quy trình nghiên cứu (walk-forward + holdout), thực thi lệnh an toàn + sàn mô phỏng |
| `backend/src/BinanceBot.Infrastructure` | Client dữ liệu công khai Binance, EF Core (Postgres) + stores, vòng lặp Paper, `TelegramNotifier`, `BotHealth` |
| `backend/src/BinanceBot.Api` | API dashboard/điều khiển + `/health/ready`, **host vòng lặp Paper** |
| `backend/src/BinanceBot.Worker` | Chạy vòng lặp headless + health listener 127.0.0.1 (thay thế cho Api nếu muốn chạy không web) |
| `backend/src/BinanceBot.Research` | CLI tải nến thật + backtest/nghiên cứu trên dữ liệu nến |
| `frontend/` | Next.js 16 (standalone) — dashboard tiếng Việt: trạng thái, điều khiển, backtest, sự kiện. Proxy server-side giữ admin token |

Dữ liệu lưu PostgreSQL (nhật ký lệnh, điều khiển, ảnh chụp, sự kiện, báo cáo, trạng thái Paper, sổ holdout).

## Chạy nhanh bằng Docker

```bash
cp .env.example .env
# Mở .env, đặt ADMIN_TOKEN (chuỗi ngẫu nhiên dài), POSTGRES_PASSWORD; Telegram tùy chọn
docker compose up -d --build
```

- Dashboard: http://localhost:3000
- API (nội bộ): http://127.0.0.1:5080/health/ready

Vòng lặp Paper tự chạy, tự tạo schema (EF migrations), kéo nến thật và mô phỏng theo chu kỳ `LOOP_SECONDS`.

## Chạy local (không Docker)

Cần: .NET SDK 10.0.300, Node 22, PostgreSQL.

```bash
# 1) Postgres: tạo DB/user khớp ConnectionStrings:Postgres trong backend/src/BinanceBot.Api/appsettings.json
# 2) Backend (Api, có sẵn vòng lặp Paper + dashboard + health)
cd backend && dotnet run --project src/BinanceBot.Api
# 3) Frontend
cd frontend && cp .env.example .env   # đặt ADMIN_TOKEN trùng Admin:Token của backend
npm install && npm run dev            # http://localhost:3000
```

## Backtest / Nghiên cứu trên nến thật (CLI)

```bash
cd backend
# Tải nến thật về đệm
dotnet run --project src/BinanceBot.Research -- download --from 2019-09-01 --to 2025-11-01

# Một backtest nhanh
dotnet run --project src/BinanceBot.Research -- backtest --from 2024-01-01 --to 2025-01-01 --family Breakout --short

# Nghiên cứu đầy đủ (walk-forward + holdout khóa một lần, kết luận đạt/chưa đủ bằng chứng)
dotnet run --project src/BinanceBot.Research -- research --from 2019-09-01 --to 2025-11-01
```

Dashboard cũng có trang **Kiểm thử lịch sử** gọi `/api/backtest` (cần admin token, proxy server-side).

## Kiểm thử

```bash
cd backend && dotnet test
```

Bao phủ: Long/Short, stop xác minh, funding hai chiều, thanh lý theo mark price, stop thất bại → khóa + đóng,
đóng khớp một phần, chống gửi trùng sau timeout, reduceOnly không đảo chiều, `LiveGuard`, quản trị rủi ro,
backtest tái lập, và các store EF (SQLite in-memory).

## Điều khiển (cần admin token)

API `/api/control/{pause|resume|reset-stop-lock|reset-drawdown-lock}` yêu cầu header `X-Admin-Token`
trùng `Admin:Token` của backend. Frontend **không** cầm token ở trình duyệt: các route handler Next
(`app/api/*`) chèn token từ biến môi trường server. Khi chưa đặt `Admin:Token`, chỉ cho phép gọi từ localhost.

## Telegram (tùy chọn)

Đặt `Telegram:BotToken` + `Telegram:ChatId` (hoặc `TELEGRAM_BOT_TOKEN`/`TELEGRAM_CHAT_ID` trong `.env`).
Tin gửi thẳng nội dung (không tiền tố), có chống spam (gộp tin trùng + giãn cách). Để trống thì chỉ ghi
log + lưu DB (dashboard vẫn thấy sự kiện).

## Deploy (theo mẫu Ecosystem)

Xem [deploy/README.md](deploy/README.md): `deploy.bat` build → zip → scp → `remote-update.ps1`
(Api = Windows Service `/health/ready`, Frontend = Next standalone qua NSSM), backup `_prev` + tự rollback.
`set-secrets.ps1` chạy trên server ghi `appsettings.Production.json` (DB, admin token, Telegram) — được
loại trừ khỏi rollback nên không bị ghi đè khi deploy.

## Bảo mật

- Lịch sử git cũ (trước `9dda629`, thư mục `MLTrain/Logs/TelegramBot.cs`) có chứa **token Telegram thật** →
  nên **thu hồi qua @BotFather**.
- Không commit `.env`, `appsettings.Production.json`, `admin_token.txt`.

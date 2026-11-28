# Tiến độ xây dựng bot (ghi chú bàn giao giữa các phiên)

Cập nhật: 2026-11-28. Phạm vi CHỐT với người dùng: **chỉ Paper** — kéo **nến THẬT** (API công khai Binance,
không cần key, không kết nối tài khoản) rồi **mô phỏng/trace** trên dữ liệu nến. **Có Telegram** (gửi thẳng
nội dung, KHÔNG tiền tố [PAPER]/[DEMO]/[LIVE], có chống spam). Demo/Live giữ trong code nhưng **không setup**
(LiveGuard khóa, cần key — để sau). Deploy đồng bộ Ecosystem (SDK 10.0.300, Next 16 standalone, Windows Service,
`_prev`+rollback, /health/ready, NSSM cho FE).

## ĐÃ XONG — TẤT CẢ (build + 24/24 test pass; đã verify tải 361 nến thật + backtest ra kết quả)

### Core (giữ nguyên từ phiên trước, build OK)
Domain, chỉ báo, chiến lược (MaCross/Breakout/Flat), rủi ro (sizing, liquidation, RiskGuard), backtest engine,
nghiên cứu (walk-forward + holdout chống mở 2 lần), thực thi an toàn (OrderExecutor/Reconciler/TradingEngine),
SimulatedExchange, LiveGuard.

### Mục 2 — Persistence (EF Core + Postgres)
`Infrastructure/Persistence`: `BotDbContext` (9 bảng), entities (Snapshot/Event/Report/PaperState/HoldoutLedger),
stores (`EfOrderJournal`, `EfBotStateStore` + đọc snapshot/events, `PaperStateStore`, `ReportStore`,
`DemoVerificationStore`, `LiveApprovalStore`, `DbHoldoutLedger`), design-time factory, **migration InitialCreate** đã sinh.

### Mục 3 — Notifier
`Runtime/TelegramNotifier` : INotifier — gửi Telegram (sendMessage), **không tiền tố**, chống spam (dedupe +
giãn cách), luôn ghi log + lưu DB event. Thiếu token → tự degrade (chỉ log + DB).

### Mục 4 — Api + Worker + Runtime
`Runtime`: `BotHealth`, `PaperTradingLoop` (nến thật → sim, lưu trạng thái Paper, migrate-retry 15 lần),
`AddBinanceBot(config, runLoop)` (DI đầy đủ, market data công khai).
`Api`: `/health/ready|live`, `/api/dashboard|events|settings|reports`, `/api/control/*` (admin token, chống timing),
`/api/backtest` (tải nến thật + chạy). Host luôn vòng lặp Paper.
`Worker`: headless loop + `HealthListenerService` (HttpListener 127.0.0.1) — chạy thay cho Api nếu muốn không web.

### Mục 5 — Frontend Next.js 16 (standalone, tiếng Việt) — build OK
`frontend/`: dashboard (vị thế/vốn/PnL/rủi ro + nút pause/resume/reset khóa), backtest, sự kiện. Route handler
`app/api/*` proxy server-side, chèn `X-Admin-Token` từ env (token không lộ xuống trình duyệt). Đồng bộ version
Ecosystem: next ^16.4.6, react ^19.3, typescript ~6.0.2, output standalone.

### Mục 6 — Tests (24/24 pass)
Long/Short + stop xác minh, funding hai chiều, thanh lý mark price, stop fail → khóa + đóng, đóng khớp một phần,
chống gửi trùng sau timeout, reduceOnly không đảo chiều, LiveGuard, PositionSizer/RiskGuard, backtest tái lập,
store EF (SQLite in-memory).

### Mục 7 — Đóng gói & deploy
`docker-compose.yml` (Postgres + Api + Frontend), `backend/Dockerfile`, `frontend/Dockerfile`, `.env.example`,
`README.md` + `deploy/README.md` (tiếng Việt). `deploy/deploy.bat` + `remote-update.ps1` (Api Windows Service +
FE NSSM, `_prev`+rollback, /health/ready) + `set-secrets.ps1`. `Research` CLI: download/backtest/research trên nến thật.
Đã verify thực tế: `research backtest 2025-11-01..16` tải 361 nến + 45 mốc funding, ra PnL/DD/thanh lý.

## CÒN LẠI / GHI CHÚ
- Chạy **research đầy đủ nhiều năm** là tác vụ dài (tải nhiều năm 1h + 1m intrabar) — để người dùng chạy bằng
  lệnh `research --from 2019-09-01 --to <nay>` khi cần; chưa chạy trong phiên.
- Demo/Live: cần API key + mở LiveGuard — chưa làm theo yêu cầu.
- BẢO MẬT: lịch sử git cũ (`MLTrain/Logs/TelegramBot.cs` trước `9dda629`) có token Telegram thật → thu hồi @BotFather.

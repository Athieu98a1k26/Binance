# Tiến độ xây dựng bot (ghi chú bàn giao giữa các phiên)

Cập nhật: 2026-11-28. Yêu cầu gốc: bot Binance USDⓈ-M Futures (Next.js + ASP.NET Core + Worker + PostgreSQL + Telegram), mặc định Paper, Live bị khóa ở backend.
Deploy phải đồng bộ với `D:\ProjectMe\Ecosystem` (SDK 10.0.300, Next 16 standalone, deploy.bat + remote-update.ps1, Windows Service, /health/ready, backup `_prev` + rollback). Không mở port/chạy server khi chưa hỏi người dùng.

## ĐÃ XONG (build OK: `dotnet build backend/src/BinanceBot.Core`)
- `backend/` solution `BinanceBot.slnx`, `global.json`, `Directory.Build.props`, projects: Core, Infrastructure, Api, Worker, Research (console), Tests (xUnit).
- Core/Domain: Candle, FundingEvent, MaintenanceTier (bậc mặc định BTCUSDT), SymbolFilters, CostModel, RiskSettings, TradingSettings, StrategySpec.
- Core/Indicators: EMA/SMA/ATR/Donchian (O(n)) + IndicatorCache.
- Core/Strategies: MaCross, Breakout (L/S + LongOnly), Flat; lưới tham số walk-forward.
- Core/Risk: công thức giá thanh lý isolated, PositionSizer (rủi ro theo stop, trần đòn bẩy/notional, rủi ro gap), RiskGuard (lỗ ngày, drawdown, pause, stop-fail lock).
- Core/Backtest: engine (khớp ở open nến sau, phí/spread/trượt giá, funding theo chiều vị thế, thanh lý mark price, nến mơ hồ → 1m hoặc giả định bất lợi).
- Core/Research: walk-forward, chốt PreRegistration + HoldoutLedger (chống mở holdout 2 lần), tiêu chí đạt, độ nhạy chi phí, so với Flat & LongOnly, verdict "Chưa đủ bằng chứng để giao dịch Live".
- Core/Execution: IExchangeClient/IMarketDataClient, OrderExecutor (clientOrderId + đối soát sau timeout, stop STOP_MARKET reduceOnly qua algoOrder + xác minh, stop fail → khóa + đóng, đóng reduceOnly lặp khi khớp một phần), Reconciler, TradingEngine (vòng lặp, kiểm tra One-way/Isolated/leverage, tổng kết ngày, cảnh báo mất kết nối), LiveGuard, SimulatedExchange (Paper + chèn lỗi cho test).

- Infrastructure/Binance (build OK): `BinanceHttp` (ký HMAC, đồng bộ giờ, map lỗi 4xx→Rejected, 5xx/timeout→Timeout, 429/không kết nối→Unavailable), `BinanceFuturesClient` (Demo/Live: positionSide/dual, symbolConfig, marginType, leverage, v2/balance, v3/positionRisk, order MARKET, algoOrder STOP_MARKET reduceOnly, openAlgoOrders, income, leverageBracket), `ExchangeClientFactory` (Live chỉ tạo khi LiveGuard.Allowed), `BinanceMarketDataClient`, `HistoricalDataStore` (CSV cache), `BinanceIntrabarProvider` (1m cho giờ mơ hồ). Đã thêm InternalsVisibleTo cho tests; đã xóa UnitTest1.cs mẫu.
- Chưa xác minh trên Demo: mã lỗi "không tồn tại" của algoOrder và đường dẫn `/fapi/v1/openAlgoOrders`.

## CÒN LẠI (đang làm bước 6: test client Binance bằng HttpMessageHandler giả)
1. (đã xong — xem trên)
2. EF Core BotDbContext (Npgsql) + migrations; stores: journal, control, snapshot, events, reports, demo verification, live approval, paper state.
3. TelegramNotifier (tiền tố [PAPER]/[DEMO]/[LIVE], chống spam).
4. Worker (vòng lặp, health endpoint 127.0.0.1, lệnh `--verify-demo`), Api (dashboard, pause/resume, reset lock, chạy backtest, phê duyệt Live cần admin token, /health/ready).
5. Frontend Next.js 16 tiếng Việt (dashboard, backtest, sự kiện) — proxy server-side giữ admin token.
6. Tests: Long/Short, funding hai chiều, thanh lý mark price, lỗi đặt stop, đóng khớp một phần, chống gửi trùng sau timeout, reduceOnly không đảo chiều, live guard.
7. Chạy research thật trên dữ liệu BTCUSDT 1h, docker-compose.yml, .env.example, README tiếng Việt, thư mục deploy/ theo Ecosystem.

## LƯU Ý BẢO MẬT
Lịch sử git (commit trước `9dda629`) chứa Telegram bot token thật trong `MLTrain/Logs/TelegramBot.cs` → cần thu hồi qua @BotFather.

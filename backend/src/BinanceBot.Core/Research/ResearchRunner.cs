using System.Collections.Concurrent;
using BinanceBot.Core.Backtest;
using BinanceBot.Core.Domain;
using BinanceBot.Core.Strategies;

namespace BinanceBot.Core.Research;

/// <summary>
/// Quy trình nghiên cứu:
/// 1) Chia dữ liệu theo thời gian: tập phát triển (đầu) và holdout (cuối, khóa).
/// 2) Walk-forward trên tập phát triển: tối ưu trên cửa sổ train, đánh giá ngoài mẫu trên cửa sổ test kế tiếp.
/// 3) Chốt tham số (chọn trên cửa sổ train cuối cùng trước holdout) + tiêu chí đạt → ghi PreRegistration vào sổ.
/// 4) Mở holdout MỘT lần với tham số đã chốt, chạy độ nhạy chi phí, so với đứng ngoài và chỉ Long.
/// </summary>
public sealed class ResearchRunner(ResearchConfig cfg, IHoldoutLedger ledger, IIntrabarProvider? intrabar = null)
{
    public event Action<string>? Progress;

    private BacktestConfig Bt(StrategySpec spec, decimal equity, decimal costMult = 1m) =>
        new(spec, cfg.Costs.Scale(costMult), cfg.Risk, cfg.Filters, cfg.Tiers, equity);

    public ResearchReport Run(MarketSeries data)
    {
        var c = data.Candles;
        if (c.Count < cfg.TrainBars + cfg.TestBars * 2)
            throw new InvalidOperationException($"Không đủ dữ liệu: {c.Count} nến, cần ít nhất {cfg.TrainBars + cfg.TestBars * 2}.");

        int holdoutStart = (int)(c.Count * (1m - cfg.HoldoutFraction));
        Progress?.Invoke($"Dữ liệu {c.Count} nến; holdout từ {c[holdoutStart].OpenTime:yyyy-MM-dd} (khóa cho tới khi chốt tham số).");

        var candidates = new List<(string Name, string Family, bool AllowShort)>();
        foreach (var f in cfg.Families)
        {
            candidates.Add(($"{f} Long/Short", f, true));
            candidates.Add(($"{f} chỉ Long (đối chứng)", f, false));
        }

        // ---------- Giai đoạn phát triển: walk-forward (không chạm holdout) ----------
        var dev = new Dictionary<string, (List<WalkForwardWindow> W, decimal Net, decimal Ret, decimal Dd, int Trades, StrategySpec Frozen)>();
        foreach (var (name, family, allowShort) in candidates)
        {
            Progress?.Invoke($"Walk-forward: {name}");
            var grid = StrategyFactory.Grid(family, allowShort).ToList();
            var windows = new List<WalkForwardWindow>();
            decimal equity = cfg.InitialEquity, peak = equity, maxDd = 0;
            int trades = 0;
            for (int trainStart = 0; trainStart + cfg.TrainBars + cfg.TestBars <= holdoutStart; trainStart += cfg.TestBars)
            {
                int trainEnd = trainStart + cfg.TrainBars;
                int testEnd = Math.Min(trainEnd + cfg.TestBars, holdoutStart);
                var (best, score) = SelectBest(data, grid, trainStart, trainEnd);
                var oos = BacktestEngine.Run(data, trainEnd, testEnd, Bt(best, equity), intrabar);
                foreach (var p in oos.EquityCurve)
                {
                    if (p.Equity > peak) peak = p.Equity;
                    var dd = peak > 0 ? (peak - p.Equity) / peak * 100m : 0;
                    if (dd > maxDd) maxDd = dd;
                }
                equity = oos.FinalEquity;
                trades += oos.Trades;
                windows.Add(new WalkForwardWindow(c[trainStart].OpenTime, c[trainEnd - 1].CloseTime, c[trainEnd].OpenTime,
                    c[testEnd - 1].CloseTime, best, score, BacktestSummary.Of(oos)));
            }
            // Chốt tham số: tối ưu trên cửa sổ train ngay trước holdout
            var (frozen, _) = SelectBest(data, grid, Math.Max(0, holdoutStart - cfg.TrainBars), holdoutStart);
            var net = equity - cfg.InitialEquity;
            dev[name] = (windows, net, net / cfg.InitialEquity * 100m, Math.Round(maxDd, 4), trades, frozen);
        }

        // ---------- Chốt trước khi mở holdout ----------
        var prereg = new PreRegistration(cfg.Symbol, cfg.Interval, c[holdoutStart].OpenTime, c[^1].CloseTime, Fingerprint(c),
            dev.Values.Select(v => v.Frozen).ToList(), cfg.Criteria, cfg.Costs, cfg.Risk, DateTime.UtcNow);
        var hash = prereg.Hash();
        var key = $"{cfg.Symbol}|{cfg.Interval}|{prereg.HoldoutFrom:O}|{prereg.HoldoutTo:O}";
        var existing = ledger.Find(key);
        if (existing is not null && existing.PreRegistrationHash != hash)
            throw new HoldoutAlreadyOpenedException(
                $"Holdout {key} đã được mở ngày {existing.OpenedAt:yyyy-MM-dd HH:mm} với bộ chốt {existing.PreRegistrationHash}. " +
                "Không được đánh giá lại holdout này với tham số/tiêu chí khác. Hãy chờ thêm dữ liệu mới để có holdout mới.");
        if (existing is null)
            ledger.Record(new HoldoutLedgerEntry(key, hash, DateTime.UtcNow, string.Join("; ", prereg.FrozenSpecs.Select(s => s.Describe()))));
        Progress?.Invoke($"Đã chốt tham số + tiêu chí (hash {hash}). Mở holdout.");

        // ---------- Mở holdout ----------
        var reports = new List<CandidateReport>();
        var holdouts = new Dictionary<string, BacktestResult>();
        foreach (var (name, family, allowShort) in candidates)
        {
            var d = dev[name];
            var h = BacktestEngine.Run(data, holdoutStart, c.Count, Bt(d.Frozen, cfg.InitialEquity), intrabar);
            holdouts[name] = h;
            var sens = cfg.SensitivityMultipliers.Distinct().Append(cfg.Criteria.StressCostMultiplier).Distinct().OrderBy(x => x)
                .Select(k =>
                {
                    var r = k == 1m ? h : BacktestEngine.Run(data, holdoutStart, c.Count, Bt(d.Frozen, cfg.InitialEquity, k), intrabar);
                    return new SensitivityPoint(k, r.NetPnl, r.NetReturnPct, r.MaxDrawdownPct, r.Liquidations);
                }).ToList();
            reports.Add(new CandidateReport(name, family, allowShort, d.W, d.Net, d.Ret, d.Dd, d.Trades, d.Frozen, h, sens,
                Array.Empty<CriterionCheck>(), IsBaseline: !allowShort, Passed: false));
        }

        // Đối chứng đứng ngoài
        var flatSpec = new StrategySpec("Flat", false, new Dictionary<string, decimal>());
        var flat = BacktestEngine.Run(data, holdoutStart, c.Count, Bt(flatSpec, cfg.InitialEquity), intrabar);
        reports.Add(new CandidateReport("Đứng ngoài (đối chứng)", "Flat", false, Array.Empty<WalkForwardWindow>(), 0, 0, 0, 0, flatSpec, flat,
            new[] { new SensitivityPoint(1m, 0, 0, 0, 0) }, Array.Empty<CriterionCheck>(), true, false));

        // ---------- Đánh giá tiêu chí ----------
        var crit = cfg.Criteria;
        for (int i = 0; i < reports.Count; i++)
        {
            var r = reports[i];
            if (r.IsBaseline || r.Holdout is null) continue;
            var h = r.Holdout;
            var stress = r.Sensitivity.First(s => s.CostMultiplier == crit.StressCostMultiplier);
            var longOnlyName = $"{r.Family} chỉ Long (đối chứng)";
            var lo = holdouts.GetValueOrDefault(longOnlyName);
            var checks = new List<CriterionCheck>
            {
                new("Lợi nhuận ròng holdout", h.NetReturnPct > crit.MinHoldoutNetReturnPct, $"{h.NetReturnPct:0.##}% (cần > {crit.MinHoldoutNetReturnPct}%)"),
                new("Profit factor holdout", h.ProfitFactor >= crit.MinHoldoutProfitFactor, $"{h.ProfitFactor:0.##} (cần ≥ {crit.MinHoldoutProfitFactor})"),
                new("Drawdown tối đa holdout", h.MaxDrawdownPct <= crit.MaxHoldoutDrawdownPct, $"{h.MaxDrawdownPct:0.##}% (cần ≤ {crit.MaxHoldoutDrawdownPct}%)"),
                new("Số giao dịch holdout", h.Trades >= crit.MinHoldoutTrades, $"{h.Trades} (cần ≥ {crit.MinHoldoutTrades})"),
                new("Thanh lý", h.Liquidations <= crit.MaxLiquidations, $"{h.Liquidations} (tối đa {crit.MaxLiquidations})"),
                new($"Còn lãi khi chi phí x{crit.StressCostMultiplier}", stress.NetPnl > 0, $"{stress.NetReturnPct:0.##}%"),
                new("Tốt hơn đứng ngoài", h.NetPnl > flat.NetPnl, $"{h.NetPnl:0.##} so với {flat.NetPnl:0.##} USDT"),
            };
            if (crit.RequireWalkForwardProfit)
                checks.Add(new("Walk-forward ngoài mẫu có lãi", r.WalkForwardNetPnl > 0, $"{r.WalkForwardReturnPct:0.##}% qua {r.Windows.Count} cửa sổ"));
            if (crit.RequireBeatLongOnly && lo is not null)
                checks.Add(new("Tốt hơn phiên bản chỉ Long", h.NetPnl > lo.NetPnl, $"{h.NetPnl:0.##} so với {lo.NetPnl:0.##} USDT"));
            reports[i] = r with { Checks = checks, Passed = checks.All(x => x.Passed) };
        }

        var passed = reports.Where(r => r.Passed).OrderByDescending(r => r.Holdout!.NetReturnPct).FirstOrDefault();
        var verdict = passed is null
            ? new ResearchVerdict(false, Verdicts.NotEnoughEvidence, null)
            : new ResearchVerdict(true, $"{passed.Name} đạt toàn bộ tiêu chí ngoài mẫu. Vẫn cần xác minh Demo + phê duyệt trước khi Live.", passed.FrozenSpec);

        return new ResearchReport
        {
            GeneratedAt = DateTime.UtcNow,
            Symbol = cfg.Symbol,
            Interval = cfg.Interval,
            DataFrom = c[0].OpenTime,
            DataTo = c[^1].CloseTime,
            Bars = c.Count,
            HoldoutFrom = prereg.HoldoutFrom,
            HoldoutTo = prereg.HoldoutTo,
            PreRegistrationHash = hash,
            PreRegistration = prereg,
            Candidates = reports,
            Verdict = verdict,
            Assumptions = Assumptions(data),
            MachineLearningNote =
                "Không huấn luyện mô hình ML trong vòng này: chưa có giả thuyết rõ ràng (đặc trưng nào, vì sao có lợi thế sau chi phí). " +
                "Nếu có giả thuyết, mô hình phải được đánh giá trên CÙNG các cửa sổ walk-forward và holdout ở trên và chỉ giữ lại khi " +
                "lợi nhuận sau chi phí tốt hơn chiến lược đơn giản trong cùng giới hạn rủi ro.",
        };
    }

    private (StrategySpec Best, decimal Score) SelectBest(MarketSeries data, List<StrategySpec> grid, int from, int to)
    {
        var results = new ConcurrentBag<(StrategySpec Spec, decimal Score)>();
        Parallel.ForEach(grid, spec =>
        {
            var r = BacktestEngine.Run(data, from, to, Bt(spec, cfg.InitialEquity), intrabar);
            results.Add((spec, Score(r)));
        });
        // Thứ tự ổn định để tái lập: điểm cao nhất, hòa thì theo mô tả
        var best = results.OrderByDescending(x => x.Score).ThenBy(x => x.Spec.Describe(), StringComparer.Ordinal).First();
        return best;
    }

    /// <summary>Hàm mục tiêu: lợi nhuận ròng / max(drawdown, 2%), phạt khi quá ít giao dịch hoặc có thanh lý.</summary>
    private decimal Score(BacktestResult r)
    {
        if (r.Trades < cfg.MinTrainTrades) return -1_000m + r.Trades;
        if (r.Liquidations > 0) return -500m;
        return Math.Round(r.NetReturnPct / Math.Max(r.MaxDrawdownPct, 2m), 6);
    }

    private static string Fingerprint(IReadOnlyList<Candle> c)
    {
        decimal sum = 0;
        foreach (var x in c) sum += x.Close;
        return $"{c.Count}:{c[0].OpenTime:yyyyMMddHH}-{c[^1].OpenTime:yyyyMMddHH}:{sum:0.##}";
    }

    private List<string> Assumptions(MarketSeries data) => new()
    {
        "Chỉ dùng nến đã đóng; tín hiệu tại đóng nến i được khớp tại giá mở nến i+1.",
        $"Phí taker {cfg.Costs.TakerFee:P3}/lần khớp; nửa spread {cfg.Costs.HalfSpreadBps} bps; trượt giá {cfg.Costs.SlippageBps} bps (+{cfg.Costs.StopExtraSlippageBps} bps cho stop).",
        "Funding: áp dụng tại mỗi mốc thanh toán khi vị thế mở trước mốc đó; Long trả khi funding rate > 0, Short nhận và ngược lại; tính trên mark price.",
        data.HasMarkData ? "Thanh lý mô phỏng bằng mark price klines và ký quỹ duy trì theo bậc (isolated)." : "THIẾU mark price: dùng giá hợp đồng thay mark price để kiểm tra thanh lý.",
        "Khi thanh lý: mất toàn bộ ký quỹ isolated (giả định bất lợi).",
        "Nến 1h chạm cả stop và take-profit/thanh lý: phân định bằng nến 1m nếu có, nếu không giả định kết cục bất lợi trước.",
        "Gap qua stop: khớp tại giá mở nến (xấu hơn giá stop) cộng trượt giá stop.",
        $"Quy mô: rủi ro {cfg.Risk.RiskPerTradePct}% vốn/lệnh, đòn bẩy {cfg.Risk.Leverage}x (trần {cfg.Risk.MaxLeverage}x), trần vị thế {cfg.Risk.MaxNotionalUsdt} USDT.",
        $"Holdout = {cfg.HoldoutFraction:P0} cuối dữ liệu; walk-forward train {cfg.TrainBars} nến / test {cfg.TestBars} nến.",
    };
}

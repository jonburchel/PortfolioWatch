using System;
using System.Collections.Generic;
using System.Linq;

namespace PortfolioWatch.Helpers
{
    public enum ChartEventKind
    {
        MacdBullishCross,
        MacdBearishCross,
        RsiEnterOversold,
        RsiExitOversold,
        RsiEnterOverbought,
        RsiExitOverbought,
    }

    /// <summary>
    /// How much weight a signal deserves, judged by whether the OTHER indicator agrees.
    /// A MACD cross on its own fires often and misleads often.
    ///
    /// MACD buy cross, scored on three things (sell crosses are the mirror image):
    ///   1. Was the stock washed out going in? Lowest RSI over the previous ten bars:
    ///      oversold = 2 points, within the approach band of it = 1, within twice the band = 0.5.
    ///      (MACD lags: by the time it crosses, RSI has usually recovered, so the dip a few
    ///      days earlier is the evidence, not the RSI on the day.)
    ///   2. Has the move already run? RSI on the day: still low (within twice the band of
    ///      oversold) = +1, under 50 = +0.5, above 60 = -1 (late).
    ///   3. Is it a turn out of a decline? MACD line below zero at the cross = +0.5.
    ///   2.5 points or more is Strong, 1.5 or more Moderate, otherwise Weak.
    /// So Strong means: genuinely oversold in the last two weeks AND not already run away.
    /// A cross beside an RSI that never left neutral is Weak however it is counted.
    ///
    /// RSI trigger (leaving a zone): Strong when MACD already confirms (on the right side
    /// of its signal line, or crossed within five bars), otherwise Moderate.
    /// RSI entering a zone is a heads-up, not a signal: always Weak.
    /// </summary>
    public enum SignalStrength { Weak = 1, Moderate = 2, Strong = 3 }

    /// <summary>Something an indicator did on a past daily bar: where, when, and at what price.</summary>
    public sealed class ChartEvent
    {
        public int Index { get; init; }
        public DateTime Date { get; init; }
        public double Price { get; init; }
        public ChartEventKind Kind { get; init; }
        public MomentumSide Side { get; init; }
        /// <summary>True for the textbook trigger (a crossover, or RSI leaving a zone); false for RSI merely entering a zone.</summary>
        public bool IsTrigger { get; init; }
        public string Title { get; init; } = string.Empty;
        public string Detail { get; init; } = string.Empty;
        public SignalStrength Strength { get; init; } = SignalStrength.Moderate;
        /// <summary>Why it got that rating, in plain words.</summary>
        public string StrengthNote { get; init; } = string.Empty;
        public bool IsMacd => Kind == ChartEventKind.MacdBullishCross || Kind == ChartEventKind.MacdBearishCross;
    }

    /// <summary>
    /// A price at which an indicator WOULD give a signal on the bar now forming (or the next
    /// one when the market is shut). Worked out exactly, not estimated: the EMAs behind MACD
    /// and Wilder's averages behind RSI are linear in the coming close, so the close that puts
    /// MACD on its signal line, or RSI on a threshold, has a closed form.
    /// </summary>
    public sealed class SignalLevel
    {
        public string Key { get; init; } = string.Empty;       // "macd", "rsi-low", "rsi-high"
        public double Price { get; init; }
        public MomentumSide Side { get; init; }
        /// <summary>True: the signal fires when the close is at or above <see cref="Price"/>. False: at or below.</summary>
        public bool Above { get; init; }
        /// <summary>The price is already on the firing side (the signal is live right now).</summary>
        public bool Active { get; init; }
        /// <summary>Close enough to matter: drawn on the chart and listed first.</summary>
        public bool IsNear { get; init; }
        /// <summary>Signed distance from the last price, as a fraction (0.016 = 1.6% above).</summary>
        public double Distance { get; init; }
        public SignalStrength Strength { get; init; } = SignalStrength.Moderate;
        public string StrengthNote { get; init; } = string.Empty;
        public string Title { get; init; } = string.Empty;      // "MACD buy cross"
        public string Rule { get; init; } = string.Empty;       // "if today's close is above $96.10"
        public string Detail { get; init; } = string.Empty;
    }

    /// <summary>
    /// Everything the technical chart draws for one stock: the daily series, the indicator
    /// series aligned with it, every past signal with its date and price, and the prices at
    /// which the next signals would fire.
    /// </summary>
    public sealed class ChartAnalysis
    {
        public IReadOnlyList<DateTime> Dates { get; private set; } = Array.Empty<DateTime>();
        public double[] Closes { get; private set; } = Array.Empty<double>();
        public double[] EmaFast { get; private set; } = Array.Empty<double>();
        public double[] EmaSlow { get; private set; } = Array.Empty<double>();
        public double[] Macd { get; private set; } = Array.Empty<double>();
        public double[] Signal { get; private set; } = Array.Empty<double>();
        public double[] Hist { get; private set; } = Array.Empty<double>();
        public double[] Rsi { get; private set; } = Array.Empty<double>();
        public List<ChartEvent> Events { get; } = new();
        public List<SignalLevel> Levels { get; } = new();
        public MomentumConfig Config { get; private set; } = new MomentumConfig();
        /// <summary>The last bar is today's, still moving with the live price.</summary>
        public bool LastBarIsToday { get; private set; }
        public int Count => Closes.Length;
        public double LastPrice => Closes.Length > 0 ? Closes[Closes.Length - 1] : 0;

        /// <summary>How far away (as a fraction of price) a level may be and still count as "near".</summary>
        public const double NearFraction = 0.06;

        public static ChartAnalysis? Build(IReadOnlyList<double> closes, IReadOnlyList<DateTime> dates, MomentumConfig cfg, bool lastBarIsToday)
        {
            if (closes == null || dates == null || closes.Count != dates.Count || closes.Count < 35) return null;
            var a = new ChartAnalysis
            {
                Dates = dates.ToArray(),
                Closes = closes.ToArray(),
                Config = cfg.Clone(),
                LastBarIsToday = lastBarIsToday,
            };
            a.EmaFast = TechnicalIndicators.Ema(a.Closes, cfg.MacdFast);
            a.EmaSlow = TechnicalIndicators.Ema(a.Closes, cfg.MacdSlow);
            (a.Macd, a.Signal, a.Hist) = TechnicalIndicators.Macd(a.Closes, cfg.MacdFast, cfg.MacdSlow, cfg.MacdSignal);
            a.Rsi = TechnicalIndicators.Rsi(a.Closes, cfg.RsiPeriod);
            a.FindEvents();
            a.FindLevels();
            return a;
        }

        private void FindEvents()
        {
            var cfg = Config;
            double os = cfg.RsiOversold, ob = cfg.RsiOverbought;
            for (int i = 1; i < Closes.Length; i++)
            {
                double h0 = Hist[i - 1], h1 = Hist[i];
                if (!double.IsNaN(h0) && !double.IsNaN(h1))
                {
                    if (h0 <= 0 && h1 > 0)
                        Add(i, ChartEventKind.MacdBullishCross, MomentumSide.Buy, true, "MACD bullish cross",
                            Macd[i] < 0
                                ? "The MACD line crossed above its signal line while below zero: momentum turning up out of a decline. The textbook MACD buy signal."
                                : "The MACD line crossed above its signal line above zero: momentum picking up again inside an uptrend.");
                    else if (h0 >= 0 && h1 < 0)
                        Add(i, ChartEventKind.MacdBearishCross, MomentumSide.Sell, true, "MACD bearish cross",
                            Macd[i] > 0
                                ? "The MACD line crossed below its signal line while above zero: momentum fading inside an uptrend. The textbook MACD sell signal."
                                : "The MACD line crossed below its signal line below zero: downside momentum picking up again.");
                }

                double r0 = Rsi[i - 1], r1 = Rsi[i];
                if (!double.IsNaN(r0) && !double.IsNaN(r1))
                {
                    if (r0 > os && r1 <= os)
                        Add(i, ChartEventKind.RsiEnterOversold, MomentumSide.Buy, false, $"RSI oversold ({r1:0})",
                            $"RSI fell through {os:0}: stretched to the downside. The buy trigger is RSI turning back up through {os:0}.");
                    else if (r0 <= os && r1 > os)
                        Add(i, ChartEventKind.RsiExitOversold, MomentumSide.Buy, true, $"RSI back above {os:0}",
                            $"RSI climbed back above {os:0} after being oversold. The classic RSI buy trigger.");

                    if (r0 < ob && r1 >= ob)
                        Add(i, ChartEventKind.RsiEnterOverbought, MomentumSide.Sell, false, $"RSI overbought ({r1:0})",
                            $"RSI rose through {ob:0}: stretched to the upside. The sell trigger is RSI turning back down through {ob:0}.");
                    else if (r0 >= ob && r1 < ob)
                        Add(i, ChartEventKind.RsiExitOverbought, MomentumSide.Sell, true, $"RSI back below {ob:0}",
                            $"RSI dropped back below {ob:0} after being overbought. The classic RSI sell trigger.");
                }
            }
        }

        private void Add(int i, ChartEventKind kind, MomentumSide side, bool trigger, string title, string detail)
        {
            bool macd = kind == ChartEventKind.MacdBullishCross || kind == ChartEventKind.MacdBearishCross;
            var (strength, note) = macd ? RateMacdCross(side, i, false) : trigger ? RateRsiTrigger(side, i) : (SignalStrength.Weak, "a heads-up, not a signal: the trigger is RSI turning back");
            Events.Add(new ChartEvent { Index = i, Date = Dates[i], Price = Closes[i], Kind = kind, Side = side, IsTrigger = trigger, Title = title, Detail = detail, Strength = strength, StrengthNote = note });
        }

        /// <summary>Bars of RSI history a MACD cross is judged against (two trading weeks).</summary>
        public const int RsiLookback = 10;

        /// <summary>Lowest and highest RSI over the lookback ending at bar <paramref name="i"/> (NaN when unavailable).</summary>
        public (double low, int lowAt, double high, int highAt) RsiRange(int i)
        {
            double low = double.NaN, high = double.NaN; int lowAt = -1, highAt = -1;
            for (int j = Math.Max(0, i - RsiLookback); j <= i && j < Rsi.Length; j++)
            {
                double r = Rsi[j];
                if (double.IsNaN(r)) continue;
                if (double.IsNaN(low) || r < low) { low = r; lowAt = j; }
                if (double.IsNaN(high) || r > high) { high = r; highAt = j; }
            }
            return (low, lowAt, high, highAt);
        }

        /// <summary>
        /// A MACD cross at bar <paramref name="i"/>, scored as described on <see cref="SignalStrength"/>.
        /// <paramref name="now"/> rates the setup as it stands today (a cross from a day or
        /// three ago, or one about to happen) and only changes the tense of the explanation.
        /// </summary>
        public (SignalStrength strength, string note) RateMacdCross(MomentumSide side, int i, bool now)
        {
            double os = Config.RsiOversold, ob = Config.RsiOverbought, band = Math.Max(1, Config.RsiApproachBand);
            double r = i >= 0 && i < Rsi.Length ? Rsi[i] : double.NaN;
            var (low, lowAt, high, highAt) = RsiRange(i);
            if (double.IsNaN(r) || double.IsNaN(low)) return (SignalStrength.Moderate, "RSI is not available that far back");

            bool buy = side == MomentumSide.Buy;
            double extreme = buy ? low : high;
            int ago = i - (buy ? lowAt : highAt);
            string when = ago == 0 ? (now ? "today" : "that day") : ago == 1 ? (now ? "yesterday" : "the day before") : $"{ago} trading days {(now ? "ago" : "earlier")}";
            string isWas = now ? "is" : "was";
            string then = now ? "now" : "at the cross";
            double macd = i < Macd.Length ? Macd[i] : double.NaN;

            double points = 0;
            var why = new List<string>();

            // 1. washed out (or stretched) going in
            double depth = buy ? extreme - os : ob - extreme;      // 0 or less = reached the zone
            string zone = buy ? "oversold" : "overbought";
            if (depth <= 0) { points += 2; why.Add($"RSI was {zone} ({extreme:0}) {when}"); }
            else if (depth <= band) { points += 1; why.Add($"RSI got close to {zone} ({extreme:0}) {when}"); }
            else if (depth <= 2 * band) { points += 0.5; why.Add($"RSI only {(buy ? "dipped" : "rose")} to {extreme:0} {when}"); }
            else why.Add($"RSI stayed neutral for two weeks (no {(buy ? "lower" : "higher")} than {extreme:0})");

            // 2. has the move already run
            double room = buy ? r - os : ob - r;                   // how far RSI has travelled back from the zone
            double mid = buy ? r - 50 : 50 - r;                    // > 0: past the midline
            double late = buy ? r - 60 : 40 - r;                   // > 0: extended the other way
            if (ago > 0)
            {
                if (room <= 2 * band) { points += 1; why.Add($"and {isWas} still {(buy ? "low" : "high")} {then} ({r:0})"); }
                else if (mid <= 0) { points += 0.5; why.Add($"it {isWas} {r:0} {then}"); }
                else if (late > 0) { points -= 1; why.Add($"but it {isWas} already {(buy ? "up" : "down")} at {r:0} {then}, so much of the move is gone"); }
                else why.Add($"it {isWas} {r:0} {then}");
            }
            else
            {
                // the extreme is this very bar: point 1 already says where RSI stands
                if (room <= 2 * band) points += 1;
                else if (mid <= 0) points += 0.5;
                else if (late > 0) points -= 1;
            }

            // 3. a turn out of a decline (or off a rise), not a wiggle inside a trend
            if (!double.IsNaN(macd) && (buy ? macd < 0 : macd > 0)) { points += 0.5; why.Add(buy ? "MACD is turning up from below zero" : "MACD is turning down from above zero"); }

            var strength = points >= 2.5 ? SignalStrength.Strong : points >= 1.5 ? SignalStrength.Moderate : SignalStrength.Weak;
            string note = string.Join("; ", why);
            if (strength == SignalStrength.Weak) note += ": little more than MACD on its own, which misfires often";
            return (strength, note);
        }

        /// <summary>RSI leaving a zone at bar <paramref name="i"/>, rated by whether MACD already agrees.</summary>
        private (SignalStrength, string) RateRsiTrigger(MomentumSide side, int i)
        {
            bool buy = side == MomentumSide.Buy;
            double h = i < Hist.Length ? Hist[i] : double.NaN;
            bool confirmed = !double.IsNaN(h) && (buy ? h > 0 : h < 0);
            bool crossed = false;
            for (int k = Math.Max(1, i - 5); k <= i && k < Hist.Length && !crossed; k++)
            {
                double a = Hist[k - 1], b = Hist[k];
                if (double.IsNaN(a) || double.IsNaN(b)) continue;
                crossed = buy ? (a <= 0 && b > 0) : (a >= 0 && b < 0);
            }
            if (confirmed || crossed)
                return (SignalStrength.Strong, buy ? "MACD is already above its signal line: both indicators agree" : "MACD is already below its signal line: both indicators agree");
            return (SignalStrength.Moderate, buy ? "MACD has not turned up yet: RSI on its own" : "MACD has not turned down yet: RSI on its own");
        }

        // ---------- the prices at which the next signals fire ----------

        private void FindLevels()
        {
            var cfg = Config;
            int n = Closes.Length;
            // "Before" = the last bar that is final. The level is about the close that comes after it.
            int prior = LastBarIsToday ? n - 2 : n - 1;
            if (prior < 1) return;
            double last = LastPrice;
            string when = LastBarIsToday ? "today's close" : "the next close";
            if (last <= 0) return;

            // MACD: hist' = (1 - kg) * (M' - S), so the lines meet when M' = S.
            //   M' = Ef(1-kf) + kf*P - Es(1-ks) - ks*P   =>   P* = (S - Ef(1-kf) + Es(1-ks)) / (kf - ks)
            double ef = EmaFast[prior], es = EmaSlow[prior], sg = Signal[prior], h = Hist[prior];
            double kf = 2.0 / (cfg.MacdFast + 1), ks = 2.0 / (cfg.MacdSlow + 1);
            if (!double.IsNaN(ef) && !double.IsNaN(es) && !double.IsNaN(sg) && !double.IsNaN(h) && h != 0 && kf > ks)
            {
                double p = (sg - ef * (1 - kf) + es * (1 - ks)) / (kf - ks);
                if (p > 0 && !double.IsInfinity(p))
                {
                    bool bullish = h < 0;                       // MACD is under its signal line: a cross would be upward
                    bool active = bullish ? last >= p : last <= p;
                    double dist = (p - last) / last;
                    var outlook = TechnicalIndicators.CrossOutlook(Hist, n);
                    bool near = active || Math.Abs(dist) <= NearFraction || outlook.Converging;
                    var (macdStrength, macdNote) = RateMacdCross(bullish ? MomentumSide.Buy : MomentumSide.Sell, n - 1, true);
                    Levels.Add(new SignalLevel
                    {
                        Strength = macdStrength,
                        StrengthNote = macdNote,
                        Key = "macd",
                        Price = p,
                        Side = bullish ? MomentumSide.Buy : MomentumSide.Sell,
                        Above = bullish,
                        Active = active,
                        IsNear = near,
                        Distance = dist,
                        Title = bullish ? "MACD buy cross" : "MACD sell cross",
                        Rule = active
                            ? $"happening now: holds if {when} stays {(bullish ? "above" : "below")} {p:C2}"
                            : $"if {when} is {(bullish ? "above" : "below")} {p:C2}",
                        Detail = bullish
                            ? $"The MACD line is below its signal line. A close above {p:C2} lifts it across: the MACD buy signal."
                            : $"The MACD line is above its signal line. A close below {p:C2} drops it across: the MACD sell signal.",
                    });
                }
            }

            // RSI: Wilder's averages before the coming bar, then solve RSI(P) = threshold.
            if (TryWilderAverages(prior, out double g, out double l))
            {
                double c = Closes[prior];
                double rPrior = Rsi[prior];
                if (!double.IsNaN(rPrior))
                {
                    AddRsiLevel("rsi-low", cfg.RsiOversold, c, g, l, rPrior, last, when);
                    AddRsiLevel("rsi-high", cfg.RsiOverbought, c, g, l, rPrior, last, when);
                }
            }

            Levels.Sort((x, y) => Math.Abs(x.Distance).CompareTo(Math.Abs(y.Distance)));
        }

        /// <summary>Wilder average gain and loss as of bar <paramref name="index"/> (inclusive).</summary>
        private bool TryWilderAverages(int index, out double avgGain, out double avgLoss)
        {
            int period = Config.RsiPeriod;
            avgGain = avgLoss = 0;
            if (period <= 0 || index < period) return false;
            for (int i = 1; i <= period; i++)
            {
                double d = Closes[i] - Closes[i - 1];
                if (d >= 0) avgGain += d; else avgLoss -= d;
            }
            avgGain /= period;
            avgLoss /= period;
            for (int i = period + 1; i <= index; i++)
            {
                double d = Closes[i] - Closes[i - 1];
                avgGain = (avgGain * (period - 1) + (d > 0 ? d : 0)) / period;
                avgLoss = (avgLoss * (period - 1) + (d < 0 ? -d : 0)) / period;
            }
            return true;
        }

        /// <summary>
        /// The close at which RSI equals <paramref name="threshold"/>. With r = T/(100-T):
        /// an up move d satisfies G(n-1) + d = r*L(n-1); a down move satisfies G(n-1) = r*(L(n-1) - d).
        /// </summary>
        private void AddRsiLevel(string key, double threshold, double priorClose, double g, double l, double rsiPrior, double last, string when)
        {
            int n = Config.RsiPeriod;
            if (threshold <= 0 || threshold >= 100) return;
            double r = threshold / (100 - threshold);
            double up = (n - 1) * (r * l - g);
            double d = up >= 0 ? up : (n - 1) * (l - g / r);
            double p = priorClose + d;
            if (p <= 0 || double.IsNaN(p) || double.IsInfinity(p)) return;

            bool low = key == "rsi-low";
            double rsiNow = Rsi[Rsi.Length - 1];
            double band = Config.RsiApproachBand;
            double dist = (p - last) / last;
            MomentumSide side = low ? MomentumSide.Buy : MomentumSide.Sell;
            string title, rule, detail;
            bool above, active;
            // Entering a zone is a heads-up; leaving it is the trigger, rated by MACD's agreement.
            bool isTrigger = low ? rsiPrior <= threshold : rsiPrior >= threshold;
            var (strength, note) = isTrigger ? RateRsiTrigger(side, Closes.Length - 1) : (SignalStrength.Weak, "a heads-up, not a signal: the trigger is RSI turning back");

            if (low)
            {
                if (rsiPrior > threshold)
                {
                    // Not oversold yet: falling to p puts RSI in the buy zone.
                    above = false; active = last <= p;
                    title = $"RSI oversold ({threshold:0})";
                    rule = active ? $"in the buy zone now: below {p:C2}" : $"if {when} is below {p:C2}";
                    detail = $"A close at or below {p:C2} takes RSI down to {threshold:0}, the oversold (buy-zone) line. The buy trigger is RSI turning back up through it.";
                }
                else
                {
                    above = true; active = last >= p;
                    title = $"RSI buy trigger (back above {threshold:0})";
                    rule = active ? $"happening now: holds if {when} stays above {p:C2}" : $"if {when} is above {p:C2}";
                    detail = $"RSI is oversold. A close above {p:C2} lifts it back through {threshold:0}: the classic RSI buy trigger.";
                }
            }
            else
            {
                if (rsiPrior < threshold)
                {
                    above = true; active = last >= p;
                    title = $"RSI overbought ({threshold:0})";
                    rule = active ? $"in the sell zone now: above {p:C2}" : $"if {when} is above {p:C2}";
                    detail = $"A close at or above {p:C2} takes RSI up to {threshold:0}, the overbought (sell-zone) line. The sell trigger is RSI turning back down through it.";
                }
                else
                {
                    above = false; active = last <= p;
                    title = $"RSI sell trigger (back below {threshold:0})";
                    rule = active ? $"happening now: holds if {when} stays below {p:C2}" : $"if {when} is below {p:C2}";
                    detail = $"RSI is overbought. A close below {p:C2} drops it back through {threshold:0}: the classic RSI sell trigger.";
                }
            }

            bool approaching = !double.IsNaN(rsiNow) && Math.Abs(rsiNow - threshold) <= band;
            Levels.Add(new SignalLevel
            {
                Key = key, Price = p, Side = side, Above = above, Active = active, Strength = strength, StrengthNote = note,
                IsNear = active || approaching || Math.Abs(dist) <= NearFraction,
                Distance = dist, Title = title, Rule = rule, Detail = detail,
            });
        }
    }
}

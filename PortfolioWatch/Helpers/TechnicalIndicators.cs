using System;
using System.Collections.Generic;

namespace PortfolioWatch.Helpers
{
    /// <summary>
    /// User-tunable parameters for the momentum indicators. The periods are the
    /// textbook defaults (Wilder RSI-14, MACD 12/26/9). The thresholds are what
    /// the flags and notifications key off.
    /// </summary>
    public class MomentumConfig
    {
        public int RsiPeriod { get; set; } = 14;
        public double RsiOversold { get; set; } = 30;
        public double RsiOverbought { get; set; } = 70;
        /// <summary>How close (in RSI points) to a threshold counts as "approaching".</summary>
        public double RsiApproachBand { get; set; } = 5;
        public int MacdFast { get; set; } = 12;
        public int MacdSlow { get; set; } = 26;
        public int MacdSignal { get; set; } = 9;

        public MomentumConfig Clone() => (MomentumConfig)MemberwiseClone();
    }

    public enum MomentumEventKind
    {
        RsiApproachingOversold,
        RsiOversold,
        RsiOversoldRecovery,
        RsiApproachingOverbought,
        RsiOverbought,
        RsiOverboughtRollover,
        MacdBullishCross,
        MacdBearishCross,
        MacdConvergingBullish,
        MacdConvergingBearish,
        MacdZeroCrossUp,
        MacdZeroCrossDown
    }

    public enum MomentumSide { Buy, Sell }

    public record MomentumEvent(MomentumEventKind Kind, MomentumSide Side, bool IsHeadsUp, string Title, string Detail);

    /// <summary>
    /// How the MACD / signal gap is evolving. Velocity is the average per-bar shrink of
    /// |histogram| over the last 2–3 bars (positive = the lines are converging, negative =
    /// diverging). EtaBars is |histogram| / velocity when the latest bar shrank: the implied
    /// number of trading days until the lines cross at the current pace (null if the gap is
    /// widening or flat). Converging is the "a crossover is close" flag used for heads-up alerts.
    /// </summary>
    public readonly record struct MacdCrossOutlook(double Velocity, double? EtaBars, bool Converging);

    public static class TechnicalIndicators
    {
        /// <summary>
        /// Crossover outlook for the histogram bars up to <paramref name="end"/> (exclusive).
        /// Converging = three straight shrinking bars that are now small (≤15%) versus the
        /// 60-bar range, OR two straight shrinking bars with an ETA of five trading days or
        /// less. A sign change inside the last three bars (a fresh cross) yields no outlook;
        /// the caller reports the cross itself instead.
        /// </summary>
        public static MacdCrossOutlook CrossOutlook(double[] hist, int end)
        {
            if (hist == null || end < 3 || end > hist.Length) return new MacdCrossOutlook(0, null, false);
            double h1 = hist[end - 1], h2 = hist[end - 2], h3 = hist[end - 3];
            if (double.IsNaN(h1) || double.IsNaN(h2) || double.IsNaN(h3) || h1 == 0) return new MacdCrossOutlook(0, null, false);
            if (Math.Sign(h1) != Math.Sign(h2) || Math.Sign(h2) != Math.Sign(h3)) return new MacdCrossOutlook(0, null, false);

            double a1 = Math.Abs(h1), a2 = Math.Abs(h2), a3 = Math.Abs(h3);
            double d1 = a2 - a1, d2 = a3 - a2;
            bool have4 = end >= 4 && !double.IsNaN(hist[end - 4]) && Math.Sign(hist[end - 4]) == Math.Sign(h1);
            double a4 = have4 ? Math.Abs(hist[end - 4]) : double.NaN;
            double velocity = have4 ? (d1 + d2 + (a4 - a3)) / 3.0 : (d1 + d2) / 2.0;
            double? eta = (d1 > 0 && velocity > 0) ? a1 / velocity : (double?)null;

            double scale = 0;
            for (int i = Math.Max(0, end - 60); i < end; i++) if (!double.IsNaN(hist[i])) scale = Math.Max(scale, Math.Abs(hist[i]));
            bool shrinking3 = a1 < a2 && a2 < a3;
            bool shrinking4 = shrinking3 && have4 && a3 < a4;
            bool small = scale > 0 && a1 <= 0.15 * scale;
            bool converging = (shrinking4 && small) || (shrinking3 && eta.HasValue && eta.Value <= 5);
            return new MacdCrossOutlook(velocity, eta, converging);
        }

        /// <summary>Whole trading days implied by an ETA, never less than one.</summary>
        public static int EtaDays(double eta) => Math.Max(1, (int)Math.Ceiling(eta));

        /// <summary>
        /// Wilder's RSI. Returns a series aligned with <paramref name="closes"/>;
        /// entries before the first full period are NaN.
        /// </summary>
        public static double[] Rsi(IReadOnlyList<double> closes, int period = 14)
        {
            var result = new double[closes.Count];
            for (int i = 0; i < result.Length; i++) result[i] = double.NaN;
            if (closes.Count <= period || period <= 0) return result;

            double avgGain = 0, avgLoss = 0;
            for (int i = 1; i <= period; i++)
            {
                double d = closes[i] - closes[i - 1];
                if (d >= 0) avgGain += d; else avgLoss -= d;
            }
            avgGain /= period;
            avgLoss /= period;
            result[period] = ToRsi(avgGain, avgLoss);

            for (int i = period + 1; i < closes.Count; i++)
            {
                double d = closes[i] - closes[i - 1];
                double gain = d > 0 ? d : 0;
                double loss = d < 0 ? -d : 0;
                avgGain = (avgGain * (period - 1) + gain) / period;
                avgLoss = (avgLoss * (period - 1) + loss) / period;
                result[i] = ToRsi(avgGain, avgLoss);
            }
            return result;
        }

        private static double ToRsi(double avgGain, double avgLoss)
        {
            if (avgLoss <= 0) return avgGain <= 0 ? 50 : 100;
            double rs = avgGain / avgLoss;
            return 100 - (100 / (1 + rs));
        }

        /// <summary>
        /// Exponential moving average seeded with the SMA of the first <paramref name="period"/>
        /// values (the convention used by most charting packages). NaN before warm-up.
        /// </summary>
        public static double[] Ema(IReadOnlyList<double> values, int period)
        {
            var result = new double[values.Count];
            for (int i = 0; i < result.Length; i++) result[i] = double.NaN;
            if (values.Count < period || period <= 0) return result;

            // Find the first run of `period` non-NaN values to seed from.
            int start = 0;
            while (start < values.Count && double.IsNaN(values[start])) start++;
            if (values.Count - start < period) return result;

            double sum = 0;
            for (int i = start; i < start + period; i++) sum += values[i];
            double ema = sum / period;
            result[start + period - 1] = ema;

            double k = 2.0 / (period + 1);
            for (int i = start + period; i < values.Count; i++)
            {
                ema = (values[i] - ema) * k + ema;
                result[i] = ema;
            }
            return result;
        }

        /// <summary>MACD line, signal line and histogram, all aligned with <paramref name="closes"/>.</summary>
        public static (double[] Macd, double[] Signal, double[] Histogram) Macd(IReadOnlyList<double> closes, int fast = 12, int slow = 26, int signal = 9)
        {
            var emaFast = Ema(closes, fast);
            var emaSlow = Ema(closes, slow);
            var macd = new double[closes.Count];
            for (int i = 0; i < macd.Length; i++)
            {
                macd[i] = (double.IsNaN(emaFast[i]) || double.IsNaN(emaSlow[i])) ? double.NaN : emaFast[i] - emaSlow[i];
            }
            var sig = Ema(macd, signal);
            var hist = new double[closes.Count];
            for (int i = 0; i < hist.Length; i++)
            {
                hist[i] = (double.IsNaN(macd[i]) || double.IsNaN(sig[i])) ? double.NaN : macd[i] - sig[i];
            }
            return (macd, sig, hist);
        }

        /// <summary>
        /// Compares the indicator state at the last completed bar (index n-2) with the
        /// current bar (index n-1) and reports every threshold crossing or crossover that
        /// happened between them. The caller de-duplicates per trading day.
        /// </summary>
        public static List<MomentumEvent> DetectEvents(double[] rsi, double[] macd, double[] signal, double[] hist, MomentumConfig cfg)
        {
            var events = new List<MomentumEvent>();
            int n = rsi.Length;
            if (n < 2) return events;
            int cur = n - 1, prev = n - 2;

            // ---- RSI ----
            double r0 = rsi[prev], r1 = rsi[cur];
            if (!double.IsNaN(r0) && !double.IsNaN(r1))
            {
                double os = cfg.RsiOversold, ob = cfg.RsiOverbought, band = cfg.RsiApproachBand;

                if (r0 > os && r1 <= os)
                    events.Add(new MomentumEvent(MomentumEventKind.RsiOversold, MomentumSide.Buy, false,
                        $"RSI oversold ({r1:0})", $"RSI dropped through {os:0}. This is the buy-zone threshold: the stock is stretched to the downside. Watch for RSI to turn back up above {os:0} as the entry trigger."));
                else if (r0 > os + band && r1 <= os + band && r1 > os)
                    events.Add(new MomentumEvent(MomentumEventKind.RsiApproachingOversold, MomentumSide.Buy, true,
                        $"RSI approaching oversold ({r1:0})", $"RSI is within {band:0} points of the {os:0} buy threshold."));

                if (r0 <= os && r1 > os)
                    events.Add(new MomentumEvent(MomentumEventKind.RsiOversoldRecovery, MomentumSide.Buy, false,
                        $"RSI recovering from oversold ({r1:0})", $"RSI crossed back above {os:0} after being oversold. This is the classic RSI buy trigger."));

                if (r0 < ob && r1 >= ob)
                    events.Add(new MomentumEvent(MomentumEventKind.RsiOverbought, MomentumSide.Sell, false,
                        $"RSI overbought ({r1:0})", $"RSI rose through {ob:0}. This is the sell-zone threshold: the stock is stretched to the upside. Watch for RSI to turn back down below {ob:0} as the exit trigger."));
                else if (r0 < ob - band && r1 >= ob - band && r1 < ob)
                    events.Add(new MomentumEvent(MomentumEventKind.RsiApproachingOverbought, MomentumSide.Sell, true,
                        $"RSI approaching overbought ({r1:0})", $"RSI is within {band:0} points of the {ob:0} sell threshold."));

                if (r0 >= ob && r1 < ob)
                    events.Add(new MomentumEvent(MomentumEventKind.RsiOverboughtRollover, MomentumSide.Sell, false,
                        $"RSI rolling over from overbought ({r1:0})", $"RSI crossed back below {ob:0} after being overbought. This is the classic RSI sell trigger."));
            }

            // ---- MACD ----
            double h0 = hist[prev], h1 = hist[cur];
            double m0 = macd[prev], m1 = macd[cur];
            if (!double.IsNaN(h0) && !double.IsNaN(h1) && !double.IsNaN(m0) && !double.IsNaN(m1))
            {
                if (h0 <= 0 && h1 > 0)
                    events.Add(new MomentumEvent(MomentumEventKind.MacdBullishCross, MomentumSide.Buy, false,
                        "MACD bullish crossover", m1 < 0
                            ? "MACD line crossed above its signal line while still below zero. Early-stage buy signal: momentum turning up from a downtrend."
                            : "MACD line crossed above its signal line above zero. Momentum re-accelerating within an uptrend."));
                if (h0 >= 0 && h1 < 0)
                    events.Add(new MomentumEvent(MomentumEventKind.MacdBearishCross, MomentumSide.Sell, false,
                        "MACD bearish crossover", m1 > 0
                            ? "MACD line crossed below its signal line while still above zero. Early-stage sell signal: momentum fading within an uptrend."
                            : "MACD line crossed below its signal line below zero. Downside momentum re-accelerating."));

                if (m0 <= 0 && m1 > 0)
                    events.Add(new MomentumEvent(MomentumEventKind.MacdZeroCrossUp, MomentumSide.Buy, false,
                        "MACD crossed above zero", "The 12-day EMA moved above the 26-day EMA. The intermediate trend has turned positive."));
                if (m0 >= 0 && m1 < 0)
                    events.Add(new MomentumEvent(MomentumEventKind.MacdZeroCrossDown, MomentumSide.Sell, false,
                        "MACD crossed below zero", "The 12-day EMA moved below the 26-day EMA. The intermediate trend has turned negative."));

                // Converging: a crossover is close (see CrossOutlook). Fires on the bar the
                // condition first becomes true, with the implied days-to-cross when known.
                var co1 = CrossOutlook(hist, n);
                var co0 = CrossOutlook(hist, n - 1);
                if (co1.Converging && !co0.Converging)
                {
                    string pace = co1.EtaBars.HasValue
                        ? $" At the current pace the lines cross in about {EtaDays(co1.EtaBars.Value)} trading day(s)."
                        : string.Empty;
                    if (h1 < 0)
                        events.Add(new MomentumEvent(MomentumEventKind.MacdConvergingBullish, MomentumSide.Buy, true,
                            co1.EtaBars.HasValue ? $"MACD bullish cross in ~{EtaDays(co1.EtaBars.Value)}d" : "MACD converging toward a bullish cross",
                            "The MACD histogram is shrinking toward zero from below. A bullish crossover looks imminent." + pace));
                    else
                        events.Add(new MomentumEvent(MomentumEventKind.MacdConvergingBearish, MomentumSide.Sell, true,
                            co1.EtaBars.HasValue ? $"MACD bearish cross in ~{EtaDays(co1.EtaBars.Value)}d" : "MACD converging toward a bearish cross",
                            "The MACD histogram is shrinking toward zero from above. A bearish crossover looks imminent." + pace));
                }
            }

            return events;
        }
    }
}

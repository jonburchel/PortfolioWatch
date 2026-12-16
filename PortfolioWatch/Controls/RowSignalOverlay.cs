using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using PortfolioWatch.Helpers;

namespace PortfolioWatch.Controls
{
    /// <summary>
    /// The MACD / RSI layer drawn ON a stock row's graph, over the price line, in real pixels
    /// (the price line itself is a stretched Path; this element reproduces its mapping so
    /// everything lands on it). Kept deliberately faint and small: the row graph is a
    /// sparkline first.
    ///
    ///   - the MACD line and its red signal line, as two hairlines sharing the graph's time
    ///     axis (daily values, so only on ranges that span enough days), with a dot where
    ///     they cross;
    ///   - a small marker on the price line at every past signal: a triangle for a MACD cross,
    ///     a diamond for an RSI signal, green below the line for the buy side, red above it
    ///     for the sell side;
    ///   - a dashed line at each price where the next signal would fire, with its price; when
    ///     that price is off the top or bottom of the graph it is named at that edge instead.
    ///
    /// Nothing is drawn unless the feature is on and the graph is wide enough to read. It
    /// takes no mouse input itself: the window asks <see cref="EventAt"/> / <see cref="LevelAt"/>
    /// what is under the pointer and shows the details in the graph tooltip.
    /// </summary>
    public class RowSignalOverlay : FrameworkElement
    {
        private static DependencyProperty Reg<T>(string name, T fallback) => DependencyProperty.Register(
            name, typeof(T), typeof(RowSignalOverlay), new FrameworkPropertyMetadata(fallback, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty HistoryProperty = Reg<List<double>?>(nameof(History), null);
        public static readonly DependencyProperty TimestampsProperty = Reg<List<DateTime>?>(nameof(Timestamps), null);
        public static readonly DependencyProperty DayProgressProperty = Reg(nameof(DayProgress), 1.0);
        public static readonly DependencyProperty PreviousCloseProperty = Reg(nameof(PreviousClose), 0.0);
        public static readonly DependencyProperty SelectedRangeProperty = Reg<string?>(nameof(SelectedRange), "1d");
        public static readonly DependencyProperty SignalsProperty = Reg<ChartAnalysis?>(nameof(Signals), null);
        public static readonly DependencyProperty ShowSignalsProperty = Reg(nameof(ShowSignals), false);

        public List<double>? History { get => (List<double>?)GetValue(HistoryProperty); set => SetValue(HistoryProperty, value); }
        public List<DateTime>? Timestamps { get => (List<DateTime>?)GetValue(TimestampsProperty); set => SetValue(TimestampsProperty, value); }
        public double DayProgress { get => (double)GetValue(DayProgressProperty); set => SetValue(DayProgressProperty, value); }
        public double PreviousClose { get => (double)GetValue(PreviousCloseProperty); set => SetValue(PreviousCloseProperty, value); }
        public string? SelectedRange { get => (string?)GetValue(SelectedRangeProperty); set => SetValue(SelectedRangeProperty, value); }
        public ChartAnalysis? Signals { get => (ChartAnalysis?)GetValue(SignalsProperty); set => SetValue(SignalsProperty, value); }
        public bool ShowSignals { get => (bool)GetValue(ShowSignalsProperty); set => SetValue(ShowSignalsProperty, value); }

        /// <summary>Narrower than this and the graph stays a plain sparkline.</summary>
        public const double MinWidthForMarkers = 100;
        /// <summary>Room enough for the MACD hairlines as well.</summary>
        public const double MinWidthForLines = 130;
        /// <summary>Room enough to print the trigger prices.</summary>
        public const double MinWidthForLabels = 250;

        /// <summary>
        /// What the hairlines on the last render were: "daily" (the MACD the signals come from),
        /// "bars" (MACD of the graph's own intraday bars, on the 1D and 5D ranges, where a daily
        /// MACD would be a single point), or empty when none were drawn.
        /// </summary>
        public string LinesKind { get; private set; } = string.Empty;

        private static readonly Typeface Semi = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        private static readonly Color SignalLineColor = Color.FromRgb(0xE5, 0x39, 0x35);

        private readonly List<(Point at, ChartEvent ev)> _eventSpots = new();
        private readonly List<(double y, Rect label, SignalLevel level)> _levelSpots = new();

        public RowSignalOverlay()
        {
            IsHitTestVisible = false;
            SnapsToDevicePixels = true;
        }

        /// <summary>The signal whose marker is under (or nearest within reach of) this point, if any.</summary>
        public ChartEvent? EventAt(Point p, double reach = 7)
        {
            ChartEvent? best = null; double bestD = double.MaxValue;
            foreach (var (at, ev) in _eventSpots)
            {
                double d = (at - p).Length;
                if (d <= reach && d < bestD) { best = ev; bestD = d; }
            }
            return best;
        }

        /// <summary>The trigger-price line (or its label) under this point, if any.</summary>
        public SignalLevel? LevelAt(Point p, double reach = 3.5)
        {
            foreach (var (y, label, level) in _levelSpots)
            {
                if (!label.IsEmpty && label.Contains(p)) return level;
                if (!double.IsNaN(y) && Math.Abs(p.Y - y) <= reach && p.X >= Math.Max(ActualWidth * 0.60, ActualWidth - 220)) return level;
            }
            return null;
        }

        private static Brush Alpha(Color c, double opacity) { var b = new SolidColorBrush(Color.FromArgb((byte)Math.Round(255 * opacity), c.R, c.G, c.B)); b.Freeze(); return b; }
        private static Pen MakePen(Brush b, double t, double[]? dash = null)
        {
            var p = new Pen(b, t) { LineJoin = PenLineJoin.Round };
            if (dash != null) p.DashStyle = new DashStyle(dash, 0);
            p.Freeze();
            return p;
        }
        private Color ResColor(string key, Color fallback) => (TryFindResource(key) as SolidColorBrush)?.Color ?? fallback;

        protected override void OnRender(DrawingContext dc)
        {
            _eventSpots.Clear();
            _levelSpots.Clear();
            LinesKind = string.Empty;

            var history = History;
            var signals = Signals;
            double w = ActualWidth, h = ActualHeight;
            if (!ShowSignals || signals == null || history == null || history.Count < 2 || w < MinWidthForMarkers || h < 12) return;

            var stamps = Timestamps;
            string range = SelectedRange ?? "1d";
            bool oneDay = range == "1d" || stamps == null || stamps.Count != history.Count;

            Color buy = ResColor("PositiveColorBrush", Color.FromRgb(0x00, 0xCC, 0x6A));
            Color sell = ResColor("NegativeColorBrush", Color.FromRgb(0xFF, 0x4D, 0x4D));
            Color fg = ResColor("PrimaryForegroundBrush", Colors.White);
            Color bg = ResColor("ControlBackgroundBrush", Color.FromRgb(0x25, 0x25, 0x25));
            Color Side(MomentumSide s) => s == MomentumSide.Buy ? buy : sell;

            // The same mapping the sparkline converters use.
            double previousClose = PreviousClose;
            double min = history.Min(), max = history.Max();
            if (previousClose > 0) { min = Math.Min(min, previousClose); max = Math.Max(max, previousClose); }
            double span = max - min; if (span == 0) span = 1;
            double plotW = oneDay ? w * Math.Clamp(DayProgress, 0, 1) : w;
            double step = plotW / (history.Count - 1);
            double X(int i) => i * step;
            double Y(double v) => h - (v - min) / span * h;

            // ---------- MACD and signal hairlines ----------
            if (!oneDay && w >= MinWidthForLines)
            {
                // One point per trading day: the last bar of each date carries that day's (daily) value.
                var pts = new List<(double x, double macd, double signal, int k)>();
                for (int j = 0; j < history.Count; j++)
                {
                    if (j + 1 < history.Count && stamps![j + 1].Date == stamps[j].Date) continue;
                    int k = DailyIndex(signals, stamps![j].Date);
                    if (k < 0 || double.IsNaN(signals.Macd[k]) || double.IsNaN(signals.Signal[k])) continue;
                    if (pts.Count > 0 && pts[^1].k == k) continue; // weekly or monthly bars past the daily history
                    pts.Add((X(j), signals.Macd[k], signals.Signal[k], k));
                }
                // Enough days to be a line, and covering most of the graph (not a stub at the right edge of a 5-year view).
                if (pts.Count >= 12 && pts[0].x <= w * 0.35)
                {
                    LinesKind = "daily";
                    double lo = pts.Min(p => Math.Min(p.macd, p.signal)), hi = pts.Max(p => Math.Max(p.macd, p.signal));
                    double s = hi - lo; if (s <= 0) s = 1;
                    double Ym(double v) => 2 + (hi - v) / s * (h - 4);

                    DrawLine(dc, pts.Select(p => new Point(p.x, Ym(p.signal))), MakePen(Alpha(SignalLineColor, 0.70), 0.9));
                    DrawLine(dc, pts.Select(p => new Point(p.x, Ym(p.macd))), MakePen(Alpha(fg, 0.55), 0.9));

                    // a dot where the two lines cross
                    for (int i = 1; i < pts.Count; i++)
                    {
                        double g0 = pts[i - 1].macd - pts[i - 1].signal, g1 = pts[i].macd - pts[i].signal;
                        if (!((g0 <= 0 && g1 > 0) || (g0 >= 0 && g1 < 0))) continue;
                        double t = Math.Abs(g1 - g0) < 1e-12 ? 1 : Math.Clamp(-g0 / (g1 - g0), 0, 1);
                        var at = new Point(pts[i - 1].x + t * (pts[i].x - pts[i - 1].x), Ym(pts[i - 1].macd + t * (pts[i].macd - pts[i - 1].macd)));
                        Color c = g1 > 0 ? buy : sell;
                        dc.DrawEllipse(Alpha(c, 0.95), MakePen(Alpha(bg, 1), 0.6), at, 1.9, 1.9);
                        var ev = signals.Events.LastOrDefault(e => e.IsMacd && e.Index > pts[i - 1].k && e.Index <= pts[i].k);
                        if (ev != null) _eventSpots.Add((at, ev));
                    }
                }
            }

            // On a one-day or five-day graph a daily MACD is one point (or five). There the
            // hairlines are the MACD of the graph's own bars: the same arithmetic on 5- or
            // 15-minute prices, showing momentum within the day. Fainter, and without cross
            // dots, because the buy / sell signals are the DAILY ones.
            if (LinesKind.Length == 0 && w >= MinWidthForLines && (oneDay || range == "5d") && history.Count >= 24)
            {
                var cfg = signals.Config;
                double kf = 2.0 / (cfg.MacdFast + 1), ks = 2.0 / (cfg.MacdSlow + 1), kg = 2.0 / (cfg.MacdSignal + 1);
                double ef = history[0], es = history[0], sg = 0;
                var own = new List<(double x, double macd, double signal)>();
                for (int i = 1; i < history.Count; i++)
                {
                    ef += (history[i] - ef) * kf;
                    es += (history[i] - es) * ks;
                    double m = ef - es;
                    sg += (m - sg) * kg;
                    if (i >= cfg.MacdFast) own.Add((X(i), m, sg)); // the first few bars only reflect where the averages were started
                }
                if (own.Count >= 8)
                {
                    LinesKind = "bars";
                    double lo = own.Min(p => Math.Min(p.macd, p.signal)), hi = own.Max(p => Math.Max(p.macd, p.signal));
                    double s = hi - lo; if (s <= 0) s = 1;
                    double Ym(double v) => 2 + (hi - v) / s * (h - 4);
                    DrawLine(dc, own.Select(p => new Point(p.x, Ym(p.signal))), MakePen(Alpha(SignalLineColor, 0.55), 0.8));
                    DrawLine(dc, own.Select(p => new Point(p.x, Ym(p.macd))), MakePen(Alpha(fg, 0.45), 0.8));
                }
            }

            // ---------- trigger-price lines ----------
            bool labels = w >= MinWidthForLabels;
            double topLabelRight = w - 2, bottomLabelRight = w - 2;
            var pending = new List<(FormattedText text, Rect box)>();   // drawn last so nothing sits on top of a price
            double lineFrom = Math.Max(w * 0.60, w - 220);
            foreach (var level in signals.Levels.Where(l => l.IsNear))
            {
                Color c = Side(level.Side);
                bool strongLevel = level.Strength == SignalStrength.Strong, weakLevel = level.Strength == SignalStrength.Weak;
                if (weakLevel) c = Color.FromArgb(255, (byte)((c.R + bg.R * 2) / 3), (byte)((c.G + bg.G * 2) / 3 + 20), (byte)((c.B + bg.B * 2) / 3)); // recede
                string word = (strongLevel ? "★ " : string.Empty) + (level.Side == MomentumSide.Buy ? "BUY" : "SELL");
                if (level.Price >= min && level.Price <= max)
                {
                    double y = Math.Round(Y(level.Price)) + 0.5;
                    dc.DrawLine(MakePen(Alpha(c, level.Active || strongLevel ? 0.95 : 0.75), strongLevel ? 1.5 : 0.9, level.Active ? new double[] { 6, 2 } : new double[] { 3, 3 }), new Point(strongLevel ? Math.Min(lineFrom, w * 0.35) : lineFrom, y), new Point(w, y));
                    Rect labelRect = Rect.Empty;
                    if (labels)
                    {
                        var ft = Label($"{word} {level.Price:0.00}", c);
                        double ly = y - ft.Height - 1 < 0 ? y + 1 : y - ft.Height - 1;
                        labelRect = new Rect(w - ft.Width - 5, ly, ft.Width + 4, ft.Height);
                        // Two prices close together: the second label steps to the left of the first.
                        while (pending.Any(q => q.box.IntersectsWith(labelRect)) && labelRect.X > w * 0.45)
                            labelRect.X -= labelRect.Width + 6;
                        pending.Add((ft, labelRect));
                    }
                    _levelSpots.Add((y, labelRect, level));
                }
                else if (labels)
                {
                    // Off the graph's price range: say so at the edge it lies beyond.
                    bool above = level.Price > max;
                    var ft = Label($"{word} {level.Price:0.00} {(above ? "↑" : "↓")}", c);
                    double right = above ? topLabelRight : bottomLabelRight;
                    var labelRect = new Rect(right - ft.Width - 4, above ? 0 : h - ft.Height, ft.Width + 4, ft.Height);
                    if (labelRect.X < w * 0.5) continue;
                    pending.Add((ft, labelRect));
                    if (above) topLabelRight = labelRect.X - 4; else bottomLabelRight = labelRect.X - 4;
                    _levelSpots.Add((double.NaN, labelRect, level));
                }
            }

            // ---------- a marker on the price line at every past signal ----------
            var outline = MakePen(Alpha(bg, 1), 0.8);
            DateTime first = oneDay ? DateTime.MinValue : stamps![0].Date;
            // Only the signals themselves here (a cross, or RSI leaving a zone). RSI merely
            // entering a zone is left to the full chart: on a strip this small it is clutter.
            foreach (var ev in signals.Events.Where(e => e.IsTrigger))
            {
                int j;
                if (oneDay)
                {
                    // A one-day graph can only show what happened today: at the latest point.
                    if (!signals.LastBarIsToday || ev.Index != signals.Count - 1) continue;
                    j = history.Count - 1;
                }
                else
                {
                    if (ev.Date.Date < first) continue;
                    j = stamps!.FindLastIndex(t => t.Date <= ev.Date.Date);
                    if (j < 0) continue;
                }

                bool isBuy = ev.Side == MomentumSide.Buy;
                double x = X(j), py = Y(history[j]);
                const double off = 6.5;
                double y = isBuy ? py + off : py - off;          // buy under the line, sell over it
                if (y > h - 3) y = py - off;                      // no room: go to the other side
                if (y < 3) y = py + off;
                y = Math.Clamp(y, 3, h - 3);
                var at = new Point(x, y);
                // Strength decides how loud the marker is: a strong signal is larger with a
                // ring round it, a weak one is small and faint.
                bool strong = ev.Strength == SignalStrength.Strong, weak = ev.Strength == SignalStrength.Weak;
                Brush fill = Alpha(Side(ev.Side), weak ? 0.45 : 1);
                if (strong)
                {
                    dc.DrawEllipse(Alpha(Side(ev.Side), 0.20), MakePen(Alpha(Side(ev.Side), 0.85), 0.9), at, 6.2, 6.2);
                    if (ev.IsMacd) dc.DrawGeometry(fill, outline, Triangle(at, 4.3, isBuy)); else dc.DrawGeometry(fill, outline, Diamond(at, 3.6));
                }
                else if (ev.IsMacd) dc.DrawGeometry(fill, weak ? null : outline, Triangle(at, weak ? 2.4 : 3.2, isBuy));
                else dc.DrawGeometry(fill, weak ? null : outline, Diamond(at, weak ? 2.0 : 2.6));
                _eventSpots.Add((at, ev));
            }

            foreach (var (text, box) in pending)
            {
                dc.DrawRoundedRectangle(Alpha(bg, 0.92), null, box, 2, 2);
                dc.DrawText(text, new Point(box.X + 2, box.Y));
            }
        }

        private FormattedText Label(string s, Color c) =>
            new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Semi, 8.5, Alpha(c, 1), VisualTreeHelper.GetDpi(this).PixelsPerDip);

        /// <summary>Index of the last daily bar on or before <paramref name="date"/>, or -1 when the date is outside the daily history.</summary>
        private static int DailyIndex(ChartAnalysis a, DateTime date)
        {
            var dates = a.Dates;
            if (dates.Count == 0 || date < dates[0].Date) return -1;
            int lo = 0, hi = dates.Count - 1;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (dates[mid].Date <= date) lo = mid; else hi = mid - 1;
            }
            return lo;
        }

        private static void DrawLine(DrawingContext dc, IEnumerable<Point> points, Pen pen)
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                bool open = false;
                foreach (var p in points)
                {
                    if (!open) { ctx.BeginFigure(p, false, false); open = true; }
                    else ctx.LineTo(p, true, true);
                }
            }
            g.Freeze();
            dc.DrawGeometry(null, pen, g);
        }

        private static Geometry Triangle(Point c, double r, bool up)
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                double s = up ? -1 : 1;
                ctx.BeginFigure(new Point(c.X, c.Y + s * r), true, true);
                ctx.LineTo(new Point(c.X - r, c.Y - s * r * 0.8), true, true);
                ctx.LineTo(new Point(c.X + r, c.Y - s * r * 0.8), true, true);
            }
            g.Freeze();
            return g;
        }

        private static Geometry Diamond(Point c, double r)
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(new Point(c.X, c.Y - r), true, true);
                ctx.LineTo(new Point(c.X + r, c.Y), true, true);
                ctx.LineTo(new Point(c.X, c.Y + r), true, true);
                ctx.LineTo(new Point(c.X - r, c.Y), true, true);
            }
            g.Freeze();
            return g;
        }
    }
}

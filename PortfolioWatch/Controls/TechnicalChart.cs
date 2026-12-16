using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using PortfolioWatch.Helpers;

namespace PortfolioWatch.Controls
{
    /// <summary>
    /// The "fancy graph": daily price with the MACD and RSI panels under it, drawn in one
    /// pass so the three share a time axis and a crosshair.
    ///
    ///   Price  : close line, the two EMAs MACD is built from, a marker on every past signal
    ///            (triangle = MACD cross, diamond = RSI), and a dashed, coloured line at each
    ///            price where the NEXT signal would fire (green = buy side, red = sell side).
    ///   MACD   : MACD line and signal line with the gap as bars; a dot where they cross.
    ///   RSI    : the line against its oversold / overbought bands.
    ///
    /// Hovering reads out the bar under the cursor in each panel's title; hovering a marker
    /// or a signal-price line opens a card with the date, the price and what it means.
    /// Everything is computed by <see cref="ChartAnalysis"/>; this class only draws.
    /// </summary>
    public class TechnicalChart : FrameworkElement
    {
        public static readonly DependencyProperty AnalysisProperty = DependencyProperty.Register(
            nameof(Analysis), typeof(ChartAnalysis), typeof(TechnicalChart), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty VisibleBarsProperty = DependencyProperty.Register(
            nameof(VisibleBars), typeof(int), typeof(TechnicalChart), new FrameworkPropertyMetadata(126, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty ShowAveragesProperty = DependencyProperty.Register(
            nameof(ShowAverages), typeof(bool), typeof(TechnicalChart), new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty SymbolProperty = DependencyProperty.Register(
            nameof(Symbol), typeof(string), typeof(TechnicalChart), new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

        public ChartAnalysis? Analysis { get => (ChartAnalysis?)GetValue(AnalysisProperty); set => SetValue(AnalysisProperty, value); }
        /// <summary>How many daily bars to show (63 = 3 months, 126 = 6 months, 252 = a year).</summary>
        public int VisibleBars { get => (int)GetValue(VisibleBarsProperty); set => SetValue(VisibleBarsProperty, value); }
        /// <summary>Draw the fast and slow EMAs on the price panel.</summary>
        public bool ShowAverages { get => (bool)GetValue(ShowAveragesProperty); set => SetValue(ShowAveragesProperty, value); }
        public string Symbol { get => (string)GetValue(SymbolProperty); set => SetValue(SymbolProperty, value); }

        /// <summary>Where the pointer is, in this control's coordinates. Settable so a render can be staged.</summary>
        public Point? HoverPoint
        {
            get => _hover;
            set { _hover = value; InvalidateVisual(); }
        }

        private Point? _hover;

        private static readonly Typeface Regular = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        private static readonly Typeface Semi = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

        private const double PadL = 10, PadT = 4, Gutter = 86, AxisH = 20, Gap = 12, TitleH = 18;

        // theme
        private Brush _fg = Brushes.White, _fg2 = Brushes.Gray, _fg3 = Brushes.DimGray, _panel = Brushes.Transparent, _border = Brushes.DimGray, _card = Brushes.Black, _accent = Brushes.DodgerBlue;
        private Color _buy = Color.FromRgb(0x00, 0xCC, 0x6A), _sell = Color.FromRgb(0xFF, 0x4D, 0x4D), _bg = Color.FromRgb(0x1E, 0x1E, 0x1E);
        private static readonly Color SignalLineColor = Color.FromRgb(0xE5, 0x39, 0x35);
        private static readonly Color FastColor = Color.FromRgb(0x5D, 0xAD, 0xE2), SlowColor = Color.FromRgb(0xF5, 0xB0, 0x41);

        private sealed class HotSpot
        {
            public Point Center;
            public double Radius;
            public Rect? Band;          // for level lines: a horizontal strip
            public ChartEvent? Event;
            public SignalLevel? Level;
        }

        public TechnicalChart()
        {
            Focusable = false;
            SnapsToDevicePixels = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            _hover = e.GetPosition(this);
            InvalidateVisual();
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            _hover = null;
            InvalidateVisual();
        }

        private Brush Res(string key, Brush fallback) => TryFindResource(key) as Brush ?? fallback;
        private static Brush Alpha(Color c, double opacity) { var b = new SolidColorBrush(Color.FromArgb((byte)Math.Round(255 * opacity), c.R, c.G, c.B)); b.Freeze(); return b; }
        private static Brush Solid(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
        private static Pen MakePen(Brush b, double t, double[]? dash = null)
        {
            var p = new Pen(b, t) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            if (dash != null) { p.DashStyle = new DashStyle(dash, 0); p.StartLineCap = p.EndLineCap = PenLineCap.Flat; }
            p.Freeze();
            return p;
        }

        private FormattedText Text(string s, double size, Brush brush, bool bold = false, double maxWidth = 0)
        {
            var ft = new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, bold ? Semi : Regular, size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            if (maxWidth > 0) { ft.MaxTextWidth = maxWidth; ft.Trimming = TextTrimming.None; }
            return ft;
        }

        private static string Money(double v) => v >= 1000 ? v.ToString("#,0.00") : v.ToString("0.00");
        private static string Signed(double v) => v.ToString("+0.00;-0.00;0.00");
        private static string Pct(double f) => (f * 100).ToString("+0.0;-0.0;0.0") + "%";

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h)); // the whole surface takes the mouse

            _fg = Res("PrimaryForegroundBrush", Brushes.White);
            _fg2 = Res("SecondaryForegroundBrush", Brushes.Gray);
            _fg3 = Res("TertiaryForegroundBrush", Brushes.DimGray);
            _panel = Res("ControlBackgroundBrush", Brushes.Transparent);
            _border = Res("ControlBorderBrush", Brushes.DimGray);
            _accent = Res("AccentColorBrush", Brushes.DodgerBlue);
            if (Res("PositiveColorBrush", Brushes.Green) is SolidColorBrush pos) _buy = pos.Color;
            if (Res("NegativeColorBrush", Brushes.Red) is SolidColorBrush neg) _sell = neg.Color;
            if (Res("WindowBackgroundBrush", Brushes.Black) is SolidColorBrush wb) _bg = wb.Color;
            _card = Solid(_bg);

            var a = Analysis;
            if (a == null || a.Count < 35 || w < 260 || h < 220)
            {
                var msg = Text(a == null ? "Loading a year of daily prices…" : "Not enough room to draw the chart.", 12, _fg2);
                dc.DrawText(msg, new Point(Math.Max(0, (w - msg.Width) / 2), Math.Max(0, (h - msg.Height) / 2)));
                return;
            }

            // ---------- geometry ----------
            int n = a.Count;
            int count = Math.Max(20, Math.Min(VisibleBars, n));
            int i0 = n - count;
            double plotW = w - PadL - Gutter;
            double barW = plotW / (count + 2.5);                     // a little air on the right for "what comes next"
            double X(int i) => PadL + (i - i0 + 0.5) * barW;

            double avail = h - PadT - AxisH - 2 * Gap;
            var price = new Rect(PadL, PadT, plotW, Math.Round(avail * 0.54));
            var macd = new Rect(PadL, price.Bottom + Gap, plotW, Math.Round(avail * 0.25));
            var rsi = new Rect(PadL, macd.Bottom + Gap, plotW, avail - price.Height - macd.Height);

            // price scale: the closes, the averages, and any signal price close enough to matter
            double lo = double.MaxValue, hi = double.MinValue;
            for (int i = i0; i < n; i++)
            {
                lo = Math.Min(lo, a.Closes[i]); hi = Math.Max(hi, a.Closes[i]);
                if (ShowAverages)
                {
                    if (!double.IsNaN(a.EmaFast[i])) { lo = Math.Min(lo, a.EmaFast[i]); hi = Math.Max(hi, a.EmaFast[i]); }
                    if (!double.IsNaN(a.EmaSlow[i])) { lo = Math.Min(lo, a.EmaSlow[i]); hi = Math.Max(hi, a.EmaSlow[i]); }
                }
            }
            var shown = a.Levels.Where(l => l.IsNear && Math.Abs(l.Distance) <= 0.15).ToList();
            foreach (var l in shown) { lo = Math.Min(lo, l.Price); hi = Math.Max(hi, l.Price); }
            double span = hi - lo; if (span <= 0) span = Math.Max(1, hi * 0.02);
            lo -= span * 0.08; hi += span * 0.08;
            double priceTop = price.Top + TitleH, priceH = price.Height - TitleH - 4;
            double Yp(double v) => priceTop + (hi - v) / (hi - lo) * priceH;

            // MACD scale: symmetric enough to keep zero visible
            double mLo = 0, mHi = 0;
            for (int i = i0; i < n; i++)
            {
                foreach (double v in new[] { a.Macd[i], a.Signal[i], a.Hist[i] })
                    if (!double.IsNaN(v)) { mLo = Math.Min(mLo, v); mHi = Math.Max(mHi, v); }
            }
            double mSpan = mHi - mLo; if (mSpan <= 0) mSpan = 1;
            mLo -= mSpan * 0.10; mHi += mSpan * 0.10;
            double macdTop = macd.Top + TitleH, macdH = macd.Height - TitleH - 4;
            double Ym(double v) => macdTop + (mHi - v) / (mHi - mLo) * macdH;

            // RSI scale: 0..100 trimmed to what is in use, always keeping both bands in view
            double rLo = Math.Min(a.Config.RsiOversold - 12, 100), rHi = Math.Max(a.Config.RsiOverbought + 12, 0);
            for (int i = i0; i < n; i++) if (!double.IsNaN(a.Rsi[i])) { rLo = Math.Min(rLo, a.Rsi[i] - 4); rHi = Math.Max(rHi, a.Rsi[i] + 4); }
            rLo = Math.Max(0, rLo); rHi = Math.Min(100, rHi);
            double rsiTop = rsi.Top + TitleH, rsiH = rsi.Height - TitleH - 4;
            double Yr(double v) => rsiTop + (rHi - v) / (rHi - rLo) * rsiH;

            var hot = new List<HotSpot>();
            Brush buyBrush = Solid(_buy), sellBrush = Solid(_sell);
            Brush SideBrush(MomentumSide s) => s == MomentumSide.Buy ? buyBrush : sellBrush;
            Color SideColor(MomentumSide s) => s == MomentumSide.Buy ? _buy : _sell;

            // ---------- panels ----------
            var panelPen = MakePen(_border, 1);
            foreach (var r in new[] { price, macd, rsi }) dc.DrawRoundedRectangle(_panel, panelPen, new Rect(r.X - 4, r.Y, r.Width + 8, r.Height), 6, 6);

            var gridPen = MakePen(Alpha(((SolidColorBrush)_fg2).Color, 0.16), 1);

            // price grid + axis labels
            foreach (double tick in NiceTicks(lo, hi, 5))
            {
                double y = Math.Round(Yp(tick)) + 0.5;
                if (y < priceTop || y > priceTop + priceH) continue;
                dc.DrawLine(gridPen, new Point(price.Left, y), new Point(price.Right, y));
                var t = Text(Money(tick), 10, _fg3);
                dc.DrawText(t, new Point(price.Right + 10, y - t.Height / 2));
            }

            // month boundaries: light vertical rules and the labels along the bottom
            int lastLabelRight = int.MinValue;
            for (int i = i0; i < n; i++)
            {
                bool first = i == i0 || a.Dates[i].Month != a.Dates[i - 1].Month;
                if (!first) continue;
                double x = Math.Round(X(i) - barW / 2) + 0.5;
                if (i != i0) foreach (var r in new[] { price, macd, rsi }) dc.DrawLine(gridPen, new Point(x, r.Top + TitleH), new Point(x, r.Bottom - 4));
                string label = a.Dates[i].Month == 1 || i == i0 ? a.Dates[i].ToString("MMM \\'yy") : a.Dates[i].ToString("MMM");
                var t = Text(label, 10, _fg3);
                if (x + 2 > lastLabelRight && x + 2 + t.Width < price.Right + 30)
                {
                    dc.DrawText(t, new Point(x + 2, rsi.Bottom + 3));
                    lastLabelRight = (int)(x + 2 + t.Width + 8);
                }
            }

            // a faint thread through all three panels at every MACD cross ties the marker to the lines that made it
            foreach (var ev in a.Events.Where(e => e.IsMacd && e.Index >= i0))
            {
                double x = Math.Round(X(ev.Index)) + 0.5;
                dc.DrawLine(MakePen(Alpha(SideColor(ev.Side), 0.22), 1, new double[] { 2, 3 }), new Point(x, priceTop), new Point(x, rsi.Bottom - 4));
            }

            // ---------- price ----------
            dc.PushClip(new RectangleGeometry(new Rect(price.Left - 4, price.Top, price.Width + 8, price.Height)));
            var linePts = new List<Point>();
            for (int i = i0; i < n; i++) linePts.Add(new Point(X(i), Yp(a.Closes[i])));
            if (linePts.Count > 1)
            {
                var area = new StreamGeometry();
                using (var g = area.Open())
                {
                    g.BeginFigure(new Point(linePts[0].X, priceTop + priceH), true, true);
                    foreach (var p in linePts) g.LineTo(p, true, false);
                    g.LineTo(new Point(linePts[^1].X, priceTop + priceH), true, false);
                }
                area.Freeze();
                var accent = (_accent as SolidColorBrush)?.Color ?? Colors.DodgerBlue;
                var fill = new LinearGradientBrush(Color.FromArgb(0x38, accent.R, accent.G, accent.B), Color.FromArgb(0x00, accent.R, accent.G, accent.B), 90);
                fill.Freeze();
                dc.DrawGeometry(fill, null, area);
            }
            if (ShowAverages)
            {
                DrawSeries(dc, a.EmaSlow, i0, n, X, Yp, MakePen(Alpha(SlowColor, 0.75), 1));
                DrawSeries(dc, a.EmaFast, i0, n, X, Yp, MakePen(Alpha(FastColor, 0.75), 1));
            }
            DrawSeries(dc, a.Closes, i0, n, X, Yp, MakePen(_fg, 1.6));
            dc.Pop();

            // signal-price lines: where the next signal fires
            var tags = new List<(double y, string text, Brush fill, Brush fore, SignalLevel? level)>();
            foreach (var l in shown)
            {
                double y = Math.Round(Yp(l.Price)) + 0.5;
                var color = SideColor(l.Side);
                bool strongLevel = l.Strength == SignalStrength.Strong, weakLevel = l.Strength == SignalStrength.Weak;
                double lineAlpha = weakLevel ? 0.45 : 0.95, lineWidth = strongLevel ? 2.0 : weakLevel ? 1.0 : 1.3;
                var pen = l.Active ? MakePen(Alpha(color, lineAlpha), lineWidth + 0.3) : MakePen(Alpha(color, lineAlpha), lineWidth, new double[] { 5, 3 });
                dc.DrawLine(pen, new Point(price.Left, y), new Point(price.Right + 4, y));
                // a soft band on the firing side makes "above this" / "below this" visible at a glance
                double edge = l.Above ? Math.Max(priceTop, y - 14) : Math.Min(priceTop + priceH, y + 14);
                var band = new LinearGradientBrush(Color.FromArgb((byte)(strongLevel ? 0x48 : weakLevel ? 0x14 : 0x30), color.R, color.G, color.B), Color.FromArgb(0x00, color.R, color.G, color.B), l.Above ? 270 : 90);
                band.Freeze();
                dc.DrawRectangle(band, null, new Rect(new Point(price.Left, Math.Min(y, edge)), new Point(price.Right, Math.Max(y, edge))));
                tags.Add((y, (strongLevel ? "★ " : string.Empty) + (l.Side == MomentumSide.Buy ? "BUY " : "SELL ") + Money(l.Price), weakLevel ? Alpha(color, 0.45) : Solid(color), Brushes.White, l));
                hot.Add(new HotSpot { Level = l, Center = new Point(price.Right, y), Radius = 0, Band = new Rect(price.Left, y - 7, price.Width + Gutter, 14) });
            }

            // last price
            double lastY = Math.Round(Yp(a.LastPrice)) + 0.5;
            dc.DrawLine(MakePen(Alpha(((SolidColorBrush)_fg2).Color, 0.55), 1, new double[] { 1, 3 }), new Point(price.Left, lastY), new Point(price.Right + 4, lastY));
            tags.Add((lastY, Money(a.LastPrice), _fg, Solid(_bg), null));

            // ---------- MACD ----------
            double zeroY = Math.Round(Ym(0)) + 0.5;
            double barHalf = Math.Max(0.6, barW * 0.32);
            Brush histUp = Alpha(_buy, 0.50), histDown = Alpha(_sell, 0.50);
            for (int i = i0; i < n; i++)
            {
                double v = a.Hist[i];
                if (double.IsNaN(v)) continue;
                double y = Ym(v);
                dc.DrawRectangle(v >= 0 ? histUp : histDown, null, new Rect(new Point(X(i) - barHalf, Math.Min(y, zeroY)), new Point(X(i) + barHalf, Math.Max(y, zeroY))));
            }
            dc.DrawLine(MakePen(Alpha(((SolidColorBrush)_fg2).Color, 0.45), 1), new Point(macd.Left, zeroY), new Point(macd.Right, zeroY));
            var zt = Text("0", 10, _fg3);
            dc.DrawText(zt, new Point(macd.Right + 10, zeroY - zt.Height / 2));
            DrawSeries(dc, a.Signal, i0, n, X, Ym, MakePen(Solid(SignalLineColor), 1.3));
            DrawSeries(dc, a.Macd, i0, n, X, Ym, MakePen(_fg, 1.5));

            // ---------- RSI ----------
            double obY = Math.Round(Yr(a.Config.RsiOverbought)) + 0.5, osY = Math.Round(Yr(a.Config.RsiOversold)) + 0.5;
            dc.DrawRectangle(Alpha(_sell, 0.10), null, new Rect(new Point(rsi.Left, rsiTop), new Point(rsi.Right, obY)));
            dc.DrawRectangle(Alpha(_buy, 0.10), null, new Rect(new Point(rsi.Left, osY), new Point(rsi.Right, rsiTop + rsiH)));
            dc.DrawLine(MakePen(Alpha(_sell, 0.8), 1, new double[] { 4, 3 }), new Point(rsi.Left, obY), new Point(rsi.Right, obY));
            dc.DrawLine(MakePen(Alpha(_buy, 0.8), 1, new double[] { 4, 3 }), new Point(rsi.Left, osY), new Point(rsi.Right, osY));
            var obT = Text(a.Config.RsiOverbought.ToString("0"), 10, Solid(_sell)); dc.DrawText(obT, new Point(rsi.Right + 10, obY - obT.Height / 2));
            var osT = Text(a.Config.RsiOversold.ToString("0"), 10, Solid(_buy)); dc.DrawText(osT, new Point(rsi.Right + 10, osY - osT.Height / 2));
            DrawSeries(dc, a.Rsi, i0, n, X, Yr, MakePen(_fg, 1.5));

            // ---------- event markers ----------
            var outline = MakePen(Solid(_bg), 1.2);
            foreach (var ev in a.Events.Where(e => e.Index >= i0))
            {
                double x = X(ev.Index);
                bool buy = ev.Side == MomentumSide.Buy;
                Brush fill = SideBrush(ev.Side);
                double py = Yp(ev.Price);

                bool strong = ev.Strength == SignalStrength.Strong, weak = ev.Strength == SignalStrength.Weak;
                if (weak) fill = Alpha(SideColor(ev.Side), 0.45);

                if (ev.IsMacd)
                {
                    // on the price line: a triangle pointing the way the signal points.
                    // Strong ones are larger, ringed and named; weak ones are small and faint.
                    double size = strong ? 9 : weak ? 4.5 : 6.5;
                    var c = new Point(x, buy ? py + size + 6 : py - size - 6);
                    if (strong)
                    {
                        dc.DrawEllipse(Alpha(SideColor(ev.Side), 0.16), null, c, 17, 17);
                        dc.DrawEllipse(Alpha(SideColor(ev.Side), 0.24), MakePen(Alpha(SideColor(ev.Side), 0.7), 1), c, 12.5, 12.5);
                    }
                    dc.DrawGeometry(fill, outline, Triangle(c, size, buy));
                    if (strong)
                    {
                        var word = Text(buy ? "BUY" : "SELL", 9.5, Brushes.White, true);
                        var pill = new Rect(c.X - word.Width / 2 - 4, buy ? c.Y + 15 : c.Y - 15 - word.Height - 1, word.Width + 8, word.Height + 1);
                        dc.DrawRoundedRectangle(SideBrush(ev.Side), null, pill, 3, 3);
                        dc.DrawText(word, new Point(pill.X + 4, pill.Y));
                    }
                    hot.Add(new HotSpot { Event = ev, Center = c, Radius = strong ? 13 : 10 });

                    // in the MACD panel: a dot where the two lines actually meet (between the two bars)
                    double h0 = a.Hist[ev.Index - 1], h1 = a.Hist[ev.Index];
                    double t = Math.Abs(h1 - h0) < 1e-12 ? 1 : Math.Clamp(-h0 / (h1 - h0), 0, 1);
                    double cx = X(ev.Index - 1) + t * (X(ev.Index) - X(ev.Index - 1));
                    double m0 = a.Macd[ev.Index - 1], m1 = a.Macd[ev.Index];
                    var cp = new Point(cx, Ym(m0 + t * (m1 - m0)));
                    if (ev.Index - 1 >= i0)
                    {
                        dc.DrawEllipse(fill, outline, cp, 4.2, 4.2);
                        hot.Add(new HotSpot { Event = ev, Center = cp, Radius = 9 });
                    }
                }
                else
                {
                    // RSI events: a diamond on the price line (solid for a trigger, hollow for entering a zone) and a dot on the RSI line
                    var c = new Point(x, buy ? py + 11 : py - 11);
                    var d = Diamond(c, strong ? 6.5 : 4.6);
                    if (strong) dc.DrawEllipse(Alpha(SideColor(ev.Side), 0.22), MakePen(Alpha(SideColor(ev.Side), 0.6), 1), c, 10, 10);
                    if (ev.IsTrigger) dc.DrawGeometry(fill, outline, d);
                    else dc.DrawGeometry(Solid(_bg), MakePen(fill, 1.4), d);
                    hot.Add(new HotSpot { Event = ev, Center = c, Radius = 9 });

                    var rp = new Point(x, Yr(a.Rsi[ev.Index]));
                    if (ev.IsTrigger) dc.DrawEllipse(fill, outline, rp, 3.6, 3.6);
                    else dc.DrawEllipse(Solid(_bg), MakePen(fill, 1.4), rp, 3.2, 3.2);
                    hot.Add(new HotSpot { Event = ev, Center = rp, Radius = 8 });
                }
            }

            // ---------- right-hand tags (spread so they never overlap) ----------
            DrawTags(dc, tags, price.Right + 6, priceTop, priceTop + priceH);

            // ---------- hover ----------
            int hi2 = n - 1;
            bool hovering = _hover.HasValue && _hover.Value.X >= price.Left - 4 && _hover.Value.X <= w && _hover.Value.Y >= price.Top && _hover.Value.Y <= rsi.Bottom;
            if (hovering)
            {
                hi2 = Math.Clamp(i0 + (int)Math.Floor((_hover!.Value.X - PadL) / barW), i0, n - 1);
                double x = Math.Round(X(hi2)) + 0.5;
                var cross = MakePen(Alpha(((SolidColorBrush)_fg).Color, 0.35), 1);
                foreach (var r in new[] { price, macd, rsi }) dc.DrawLine(cross, new Point(x, r.Top + TitleH), new Point(x, r.Bottom - 4));
                dc.DrawEllipse(_fg, outline, new Point(X(hi2), Yp(a.Closes[hi2])), 3.4, 3.4);
                if (!double.IsNaN(a.Macd[hi2])) dc.DrawEllipse(_fg, outline, new Point(X(hi2), Ym(a.Macd[hi2])), 3, 3);
                if (!double.IsNaN(a.Signal[hi2])) dc.DrawEllipse(Solid(SignalLineColor), outline, new Point(X(hi2), Ym(a.Signal[hi2])), 3, 3);
                if (!double.IsNaN(a.Rsi[hi2])) dc.DrawEllipse(_fg, outline, new Point(X(hi2), Yr(a.Rsi[hi2])), 3, 3);
            }

            // ---------- panel titles double as the readout ----------
            string when = hovering ? a.Dates[hi2].ToString("ddd, MMM d yyyy") : (a.LastBarIsToday ? "now" : a.Dates[hi2].ToString("MMM d"));
            double tx = price.Left + 4;
            tx = Draw(dc, Symbol, 12, _fg, true, tx, price.Top + 2) + 8;
            tx = Draw(dc, when, 11, _fg2, false, tx, price.Top + 3) + 10;
            tx = Draw(dc, "$" + Money(a.Closes[hi2]), 12, _fg, true, tx, price.Top + 2) + 12;
            if (ShowAverages)
            {
                tx = Draw(dc, $"━ {a.Config.MacdFast}-day avg", 10, Solid(FastColor), false, tx, price.Top + 4) + 8;
                tx = Draw(dc, $"━ {a.Config.MacdSlow}-day avg", 10, Solid(SlowColor), false, tx, price.Top + 4) + 8;
            }

            tx = macd.Left + 4;
            tx = Draw(dc, $"MACD ({a.Config.MacdFast}, {a.Config.MacdSlow}, {a.Config.MacdSignal})", 11, _fg2, true, tx, macd.Top + 2) + 10;
            if (!double.IsNaN(a.Macd[hi2]) && !double.IsNaN(a.Signal[hi2]))
            {
                tx = Draw(dc, "━ MACD " + Signed(a.Macd[hi2]), 10.5, _fg, false, tx, macd.Top + 3) + 8;
                tx = Draw(dc, "━ Signal " + Signed(a.Signal[hi2]), 10.5, Solid(SignalLineColor), false, tx, macd.Top + 3) + 8;
                double gap = a.Hist[hi2];
                tx = Draw(dc, "▮ Gap " + Signed(gap), 10.5, gap >= 0 ? buyBrush : sellBrush, false, tx, macd.Top + 3) + 8;
            }

            tx = rsi.Left + 4;
            tx = Draw(dc, $"RSI ({a.Config.RsiPeriod})", 11, _fg2, true, tx, rsi.Top + 2) + 10;
            if (!double.IsNaN(a.Rsi[hi2]))
            {
                double r = a.Rsi[hi2];
                Brush rb = r <= a.Config.RsiOversold ? buyBrush : r >= a.Config.RsiOverbought ? sellBrush : _fg;
                string zone = r <= a.Config.RsiOversold ? "  oversold (buy zone)" : r >= a.Config.RsiOverbought ? "  overbought (sell zone)" : string.Empty;
                Draw(dc, r.ToString("0.0") + zone, 10.5, rb, true, tx, rsi.Top + 3);
            }

            // ---------- the card for whatever is under the pointer ----------
            if (_hover.HasValue)
            {
                var p = _hover.Value;
                HotSpot? best = null; double bestD = double.MaxValue;
                foreach (var s in hot.Where(s => s.Event != null))
                {
                    double d = (s.Center - p).Length;
                    if (d <= s.Radius && d < bestD) { best = s; bestD = d; }
                }
                if (best == null) best = hot.Where(s => s.Level != null && s.Band.HasValue && s.Band.Value.Contains(p)).OrderBy(s => Math.Abs(s.Center.Y - p.Y)).FirstOrDefault();
                if (best?.Event != null) DrawEventCard(dc, best.Event, a, p, w, h);
                else if (best?.Level != null) DrawLevelCard(dc, best.Level, a, p, w, h);
            }
        }

        private double Draw(DrawingContext dc, string s, double size, Brush b, bool bold, double x, double y)
        {
            if (string.IsNullOrEmpty(s)) return x;
            var t = Text(s, size, b, bold);
            dc.DrawText(t, new Point(x, y));
            return x + t.WidthIncludingTrailingWhitespace;
        }

        private static void DrawSeries(DrawingContext dc, double[] series, int i0, int n, Func<int, double> x, Func<double, double> y, Pen pen)
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                bool open = false;
                for (int i = i0; i < n; i++)
                {
                    if (double.IsNaN(series[i])) { open = false; continue; }
                    var p = new Point(x(i), y(series[i]));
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
                double s = up ? -1 : 1; // up: the tip is above the centre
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

        private static IEnumerable<double> NiceTicks(double lo, double hi, int target)
        {
            double span = hi - lo;
            if (span <= 0) yield break;
            double raw = span / target;
            double mag = Math.Pow(10, Math.Floor(Math.Log10(raw)));
            double norm = raw / mag;
            double step = (norm < 1.5 ? 1 : norm < 3.5 ? 2 : norm < 7.5 ? 5 : 10) * mag;
            for (double v = Math.Ceiling(lo / step) * step; v <= hi; v += step) yield return v;
        }

        /// <summary>Pills in the right gutter. Sorted by height and nudged apart so two close prices both stay readable.</summary>
        private void DrawTags(DrawingContext dc, List<(double y, string text, Brush fill, Brush fore, SignalLevel? level)> tags, double x, double top, double bottom)
        {
            const double tagH = 16;
            var ordered = tags.OrderBy(t => t.y).ToList();
            var ys = ordered.Select(t => Math.Clamp(t.y, top + tagH / 2, bottom - tagH / 2)).ToArray();
            for (int pass = 0; pass < 4; pass++)
            {
                for (int i = 1; i < ys.Length; i++) if (ys[i] - ys[i - 1] < tagH + 1) ys[i] = ys[i - 1] + tagH + 1;
                for (int i = ys.Length - 1; i >= 0; i--)
                {
                    if (ys[i] > bottom - tagH / 2 + 12) ys[i] = bottom - tagH / 2 + 12;
                    if (i > 0 && ys[i] - ys[i - 1] < tagH + 1) ys[i - 1] = ys[i] - tagH - 1;
                }
            }
            for (int i = 0; i < ordered.Count; i++)
            {
                var t = ordered[i];
                var ft = Text(t.text, 10.5, t.fore, true);
                var rect = new Rect(x, ys[i] - tagH / 2, Math.Min(Gutter - 8, ft.Width + 10), tagH);
                dc.DrawRoundedRectangle(t.fill, null, rect, 3, 3);
                dc.DrawText(ft, new Point(rect.X + 5, rect.Y + (tagH - ft.Height) / 2));
            }
        }

        // ---------- cards ----------

        private void DrawEventCard(DrawingContext dc, ChartEvent ev, ChartAnalysis a, Point at, double w, double h)
        {
            bool buy = ev.Side == MomentumSide.Buy;
            Brush side = Solid(buy ? _buy : _sell);
            double change = ev.Price > 0 ? (a.LastPrice - ev.Price) / ev.Price : 0;
            var lines = new List<FormattedText>
            {
                Text((buy ? "▲ " : "▼ ") + ev.Title + (ev.IsTrigger ? (buy ? "  ·  buy signal" : "  ·  sell signal") : (buy ? "  ·  buy zone" : "  ·  sell zone")), 12, side, true, 300),
                Text($"{ev.Date:ddd, MMM d yyyy}  ·  closed at ${Money(ev.Price)}", 11.5, _fg, false, 300),
                Text($"Since then: {Pct(change)}  (now ${Money(a.LastPrice)})", 11, _fg2, false, 300),
                StrengthLine(ev.Strength, ev.StrengthNote, side),
                Text(ev.Detail, 10.5, _fg2, false, 300),
            };
            DrawCard(dc, lines, side, at, w, h);
        }

        private void DrawLevelCard(DrawingContext dc, SignalLevel l, ChartAnalysis a, Point at, double w, double h)
        {
            bool buy = l.Side == MomentumSide.Buy;
            Brush side = Solid(buy ? _buy : _sell);
            string direction = Math.Abs(l.Distance) < 0.0005 ? "at the current price" : $"{Pct(l.Distance)} from the current ${Money(a.LastPrice)}";
            var lines = new List<FormattedText>
            {
                Text((buy ? "▲ " : "▼ ") + l.Title + "  ·  $" + Money(l.Price), 12, side, true, 300),
                Text(char.ToUpper(l.Rule[0]) + l.Rule.Substring(1) + "  (" + direction + ")", 11.5, _fg, false, 300),
                StrengthLine(l.Strength, l.StrengthNote, side),
                Text(l.Detail, 10.5, _fg2, false, 300),
            };
            DrawCard(dc, lines, side, at, w, h);
        }

        private FormattedText StrengthLine(SignalStrength strength, string note, Brush side)
        {
            string word = strength == SignalStrength.Strong ? "STRONG" : strength == SignalStrength.Weak ? "Weak" : "Moderate";
            return Text($"{word}: {note}.", 11, strength == SignalStrength.Strong ? side : strength == SignalStrength.Weak ? _fg3 : _fg2, strength == SignalStrength.Strong, 300);
        }

        private void DrawCard(DrawingContext dc, List<FormattedText> lines, Brush edge, Point at, double w, double h)
        {
            const double pad = 10, gap = 3;
            double cw = lines.Max(l => l.Width) + pad * 2 + 4;
            double ch = lines.Sum(l => l.Height) + gap * (lines.Count - 1) + pad * 2;
            double x = at.X + 16, y = at.Y + 14;
            if (x + cw > w - 4) x = at.X - cw - 14;
            if (y + ch > h - 4) y = at.Y - ch - 12;
            x = Math.Max(4, x); y = Math.Max(4, y);
            var rect = new Rect(x, y, cw, ch);
            dc.DrawRoundedRectangle(Brushes.Transparent, MakePen(Alpha(Colors.Black, 0.25), 5), rect, 7, 7);   // soft shadow
            dc.DrawRoundedRectangle(_card, MakePen(_border, 1), rect, 6, 6);
            dc.DrawRoundedRectangle(edge, null, new Rect(x, y + 6, 3, ch - 12), 1.5, 1.5);
            double ty = y + pad;
            foreach (var l in lines)
            {
                dc.DrawText(l, new Point(x + pad + 4, ty));
                ty += l.Height + gap;
            }
        }
    }
}

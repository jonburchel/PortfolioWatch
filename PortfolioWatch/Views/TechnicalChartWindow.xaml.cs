using System;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using PortfolioWatch.Helpers;
using PortfolioWatch.Models;

namespace PortfolioWatch.Views
{
    /// <summary>One line of the "prices that would trigger the next signal" list.</summary>
    public sealed class SignalLevelRow
    {
        public string SideText { get; init; } = string.Empty;
        public Brush SideBrush { get; init; } = Brushes.Gray;
        public string PriceText { get; init; } = string.Empty;
        public string Title { get; init; } = string.Empty;
        public string Rule { get; init; } = string.Empty;
        public string DistanceText { get; init; } = string.Empty;
        public string Detail { get; init; } = string.Empty;
        public double RowOpacity { get; init; } = 1;
    }

    /// <summary>
    /// The technical chart for one stock: price, MACD and RSI on a shared time axis, with
    /// every past signal marked and the price of the next one drawn in. It follows the live
    /// price (the stock object keeps updating underneath); nothing here fetches data.
    /// </summary>
    public partial class TechnicalChartWindow : Window
    {
        private readonly Stock _stock;
        private readonly DispatcherTimer _refresh = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private bool _dirty;

        public Stock Stock => _stock;

        public TechnicalChartWindow(Stock stock)
        {
            InitializeComponent();
            _stock = stock;
            Chart.Symbol = stock.Symbol;
            Title = $"{stock.Symbol} · MACD & RSI";
            SetRange(126);
            Rebuild();

            stock.PropertyChanged += Stock_PropertyChanged;
            _refresh.Tick += (_, _) => { if (_dirty) Rebuild(); };
            _refresh.Start();
            Closed += (_, _) =>
            {
                _refresh.Stop();
                stock.PropertyChanged -= Stock_PropertyChanged;
            };
        }

        // Prices tick on whatever thread fetched them: only note that something changed and
        // let the timer redraw on the UI thread, at most once a second.
        private void Stock_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(Stock.Price) || e.PropertyName == nameof(Stock.Rsi) || e.PropertyName == nameof(Stock.MacdHistogram) || e.PropertyName == nameof(Stock.ChangePercent))
                _dirty = true;
        }

        private void Rebuild()
        {
            _dirty = false;
            var analysis = _stock.BuildChartAnalysis();
            Chart.Analysis = analysis;

            SymbolText.Text = _stock.Symbol;
            NameText.Text = _stock.Name;
            PriceText.Text = _stock.Price > 0 ? _stock.Price.ToString("C2") : string.Empty;
            ChangeText.Text = _stock.ChangePercent.ToString("+0.00;-0.00;0.00") + "% today";
            ChangeText.SetResourceReference(TextBlock.ForegroundProperty, _stock.ChangePercent >= 0 ? "PositiveColorBrush" : "NegativeColorBrush");
            SummaryText.Text = analysis == null ? "Waiting for a year of daily prices…" : Summarize(analysis);

            if (analysis == null)
            {
                LevelList.ItemsSource = null;
                NoLevelsText.Visibility = Visibility.Visible;
                return;
            }

            Brush buy = TryFindResource("PositiveColorBrush") as Brush ?? Brushes.SeaGreen;
            Brush sell = TryFindResource("NegativeColorBrush") as Brush ?? Brushes.IndianRed;
            var rows = analysis.Levels
                .OrderByDescending(l => l.IsNear)
                .ThenBy(l => Math.Abs(l.Distance))
                .Select(l => new SignalLevelRow
                {
                    SideText = l.Side == MomentumSide.Buy ? "BUY" : "SELL",
                    SideBrush = l.Side == MomentumSide.Buy ? buy : sell,
                    PriceText = l.Price.ToString("C2"),
                    Title = (l.Strength == SignalStrength.Strong ? "★ STRONG · " : l.Strength == SignalStrength.Weak ? "weak · " : string.Empty) + l.Title + "  ",
                    Rule = l.Rule + "  (" + l.StrengthNote + ")",
                    DistanceText = l.Active ? "now" : (l.Distance * 100).ToString("+0.0;-0.0;0.0") + "% away",
                    Detail = l.Detail,
                    RowOpacity = !l.IsNear ? 0.5 : l.Strength == SignalStrength.Weak ? 0.7 : 1,
                })
                .ToList();
            LevelList.ItemsSource = rows;
            NoLevelsText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>The one-line read: where the indicators stand, and the nearest thing to watch.</summary>
        private static string Summarize(ChartAnalysis a)
        {
            int n = a.Count;
            var parts = new System.Collections.Generic.List<string>();

            double h = a.Hist[n - 1];
            var lastCross = a.Events.LastOrDefault(e => e.IsMacd);
            if (!double.IsNaN(h))
            {
                string state = h >= 0 ? "MACD is above its signal line (momentum up)" : "MACD is below its signal line (momentum down)";
                if (lastCross != null)
                {
                    int bars = n - 1 - lastCross.Index;
                    state += bars == 0 ? ", crossed today" : $", last crossed {lastCross.Date:MMM d} at {lastCross.Price:C2}";
                }
                parts.Add(state);
            }

            double r = a.Rsi[n - 1];
            if (!double.IsNaN(r))
            {
                string zone = r <= a.Config.RsiOversold ? "oversold" : r >= a.Config.RsiOverbought ? "overbought" : "neutral";
                parts.Add($"RSI {r:0} ({zone})");
            }

            var next = a.Levels.Where(l => l.IsNear && !l.Active).OrderBy(l => Math.Abs(l.Distance)).FirstOrDefault();
            if (next != null) parts.Add($"nearest signal: {next.Title} at {next.Price:C2} ({next.Distance * 100:+0.0;-0.0}%, {next.Strength.ToString().ToLowerInvariant()})");

            return string.Join(" · ", parts) + ".";
        }

        private void SetRange(int bars)
        {
            Chart.VisibleBars = bars;
            foreach (var b in new[] { Range3M, Range6M, Range1Y })
            {
                bool on = b.Tag is string tag && int.TryParse(tag, out int v) && v == bars;
                if (on)
                {
                    b.SetResourceReference(BackgroundProperty, "AccentColorBrush");
                    b.Foreground = Brushes.White;
                }
                else
                {
                    b.Background = Brushes.Transparent;
                    b.SetResourceReference(ForegroundProperty, "SecondaryForegroundBrush");
                }
            }
        }

        private void Range_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button b && b.Tag is string tag && int.TryParse(tag, out int bars)) SetRange(bars);
        }

        private void Averages_Changed(object sender, RoutedEventArgs e)
        {
            if (Chart != null) Chart.ShowAverages = AveragesBox.IsChecked == true;
        }

        /// <summary>For staging a render: which range, and where the pointer is over the chart.</summary>
        public void Stage(int bars, Point? hover)
        {
            SetRange(bars);
            Chart.HoverPoint = hover;
        }

        public FrameworkElement RenderRoot => Root;
        public FrameworkElement ChartElement => Chart;
    }
}

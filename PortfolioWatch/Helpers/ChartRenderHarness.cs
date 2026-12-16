using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PortfolioWatch.Models;
using PortfolioWatch.Views;

namespace PortfolioWatch.Helpers
{
    /// <summary>
    /// Development aid: draws the technical chart window for one symbol straight to a PNG and
    /// exits, without starting the rest of the app (so it can run beside the real one).
    ///
    ///   PortfolioWatch.exe --render-chart SYMBOL out.png [bars] [hoverX,hoverY | -] [light]
    ///
    /// The hover point is in the chart control's own coordinates, which lets a render show
    /// the crosshair and the cards exactly as a pointer at that spot would.
    /// </summary>
    internal static class ChartRenderHarness
    {
        public static void Run(App app, string[] args)
        {
            string path = args.Length > 2 ? args[2] : "chart.png";
            try
            {
                string symbol = args[1].ToUpperInvariant();
                int bars = args.Length > 3 && int.TryParse(args[3], out int b) ? b : 126;
                Point? hover = null;
                if (args.Length > 4 && args[4].Contains(','))
                {
                    var xy = args[4].Split(',');
                    if (double.TryParse(xy[0], out double hx) && double.TryParse(xy[1], out double hy)) hover = new Point(hx, hy);
                }
                if (args.Contains("light")) app.ApplyTheme(AppTheme.Light);

                var (closes, dates) = Fetch(symbol);
                var stock = new Stock { Symbol = symbol, Name = symbol + " (render)", DailyCloses = closes, DailyCloseDates = dates };
                stock.Price = (decimal)closes[closes.Count - 1];

                var window = new TechnicalChartWindow(stock)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -4000,
                    Top = 0,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                };
                window.ContentRendered += (_, _) =>
                {
                    window.Stage(bars, hover);
                    window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
                    {
                        try
                        {
                            Save(window.RenderRoot, path);
                            SaveRowGraph(stock, path + ".row.png");
                            var a = stock.BuildChartAnalysis();
                            if (a != null)
                            {
                                var lines = new List<string> { $"{symbol} bars={a.Count} last={a.LastPrice:0.00} lastBarIsToday={a.LastBarIsToday}" };
                                stock.RecalculateMomentum();
                                lines.Add($"ROW {stock.RsiDisplay} | {stock.MacdChipText} | {stock.MacdStrengthText}");
                                lines.AddRange(a.Levels.Select(l => $"LEVEL {l.Key} {l.Side} {l.Price:0.00} dist={l.Distance:P2} near={l.IsNear} active={l.Active} | {l.Title} {l.Rule} | {l.Strength}: {l.StrengthNote}"));
                                lines.AddRange(a.Events.Skip(Math.Max(0, a.Events.Count - 14)).Select(ev => $"EVENT {ev.Date:yyyy-MM-dd} {ev.Kind} {ev.Price:0.00} | {ev.Strength}: {ev.StrengthNote}"));
                                File.WriteAllLines(path + ".txt", lines);
                            }
                        }
                        catch (Exception ex) { File.WriteAllText(path + ".error.txt", ex.ToString()); }
                        app.Shutdown();
                    }));
                };
                window.Show();
            }
            catch (Exception ex)
            {
                try { File.WriteAllText(path + ".error.txt", ex.ToString()); } catch { }
                app.Shutdown();
            }
        }

        private static (List<double> closes, List<DateTime> dates) Fetch(string symbol)
        {
            using var http = new HttpClient();
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0");
            string json = System.Threading.Tasks.Task.Run(() => http.GetStringAsync($"https://query1.finance.yahoo.com/v8/finance/chart/{Uri.EscapeDataString(symbol)}?interval=1d&range=2y")).GetAwaiter().GetResult();
            using var doc = JsonDocument.Parse(json);
            var result = doc.RootElement.GetProperty("chart").GetProperty("result")[0];
            var stamps = result.GetProperty("timestamp").EnumerateArray().ToList();
            var close = result.GetProperty("indicators").GetProperty("quote")[0].GetProperty("close").EnumerateArray().ToList();
            var et = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
            var closes = new List<double>();
            var dates = new List<DateTime>();
            for (int i = 0; i < Math.Min(stamps.Count, close.Count); i++)
            {
                if (close[i].ValueKind != JsonValueKind.Number) continue;
                var date = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(stamps[i].GetInt64()), et).Date;
                if (dates.Count > 0 && dates[dates.Count - 1] == date) { closes[closes.Count - 1] = close[i].GetDouble(); continue; }
                closes.Add(close[i].GetDouble());
                dates.Add(date);
            }
            return (closes, dates);
        }

        /// <summary>
        /// The row graph as the main window draws it: the price line from the sparkline
        /// converters with the real <see cref="Controls.RowSignalOverlay"/> on top, at a
        /// realistic size and enlarged 3x. One strip per range (daily bars for each), to
        /// check that markers and lines land on the price line they belong to.
        /// </summary>
        private static void SaveRowGraph(Stock stock, string path)
        {
            var analysis = stock.BuildChartAnalysis();
            if (analysis == null) return;
            var stack = new System.Windows.Controls.StackPanel { Background = (Brush)Application.Current.Resources["WindowBackgroundBrush"] };
            var culture = System.Globalization.CultureInfo.CurrentCulture;
            foreach (var (label, take, width) in new[] { ("3mo", 63, 600.0), ("6mo", 126, 600.0), ("1y", 252, 600.0), ("6mo", 126, 300.0), ("6mo", 126, 150.0), ("1d", 78, 300.0), ("1d", 78, 150.0) })
            {
                int count = Math.Min(take, analysis.Count);
                var history = analysis.Closes.Skip(analysis.Count - count).ToList();
                var stamps = analysis.Dates.Skip(analysis.Count - count).ToList();
                double previousClose = history[0];
                double progress = label == "1d" ? 0.8 : 1.0;
                object[] lineValues = { history, progress, previousClose, stamps, label };

                var grid = new System.Windows.Controls.Grid { Width = width, Height = 20, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(8, 6, 8, 6), Background = (Brush)Application.Current.Resources["ControlBackgroundBrush"] };
                void Layer(object data, string brushKey)
                {
                    if (data is not Geometry geometry) return;
                    grid.Children.Add(new System.Windows.Shapes.Path { Data = geometry, Stretch = Stretch.Fill, StrokeThickness = 1.5, Opacity = 0.6, Stroke = (Brush)Application.Current.Resources[brushKey] });
                }
                Layer(new Converters.SparklinePositiveConverter().Convert(lineValues, typeof(Geometry), null!, culture), "PositiveColorBrush");
                Layer(new Converters.SparklineNegativeConverter().Convert(lineValues, typeof(Geometry), null!, culture), "NegativeColorBrush");
                grid.Children.Add(new Controls.RowSignalOverlay { History = history, Timestamps = stamps, DayProgress = progress, PreviousClose = previousClose, SelectedRange = label, Signals = analysis, ShowSignals = true });
                stack.Children.Add(grid);
            }
            stack.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            stack.Arrange(new Rect(stack.DesiredSize));
            stack.UpdateLayout();
            Save(stack, path, 3);
        }

        private static void Save(FrameworkElement element, string path, int scale = 1)
        {
            int w = (int)Math.Ceiling(element.ActualWidth) * scale, h = (int)Math.Ceiling(element.ActualHeight) * scale;
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(new VisualBrush(element) { Stretch = scale == 1 ? Stretch.None : Stretch.Fill }, null, new Rect(0, 0, w, h));
            }
            var bitmap = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(path);
            encoder.Save(file);
        }
    }
}

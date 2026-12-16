using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PortfolioWatch.Models;
using PortfolioWatch.Views;

namespace PortfolioWatch.ViewModels
{
    /// <summary>
    /// The "fancy graphs": a full MACD / RSI chart window per stock (click a row's graph),
    /// and the optional signal overlay on the small row graphs.
    /// </summary>
    public partial class MainViewModel
    {
        /// <summary>
        /// Draw past signals (ticks) and the next signals' trigger prices (dashed lines) on
        /// the row graphs, and list them in the graph tooltip.
        /// </summary>
        [ObservableProperty]
        private bool _showChartSignals = true;

        partial void OnShowChartSignalsChanged(bool value) { if (!_isLoading) SaveStocks(); }

        private readonly Dictionary<string, TechnicalChartWindow> _chartWindows = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Opens the technical chart for a stock, or brings its window forward if it is already open.</summary>
        [RelayCommand]
        private void OpenTechnicalChart(Stock? stock)
        {
            if (stock == null || string.IsNullOrWhiteSpace(stock.Symbol)) return;
            if (_chartWindows.TryGetValue(stock.Symbol, out var open))
            {
                if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
                BringForward(open);
                return;
            }

            var window = new TechnicalChartWindow(stock);
            _chartWindows[stock.Symbol] = window;
            window.Closed += (_, _) => _chartWindows.Remove(stock.Symbol);
            bool beside = PlaceBesideMainWindow(window);
            window.Show();
            // The main window is always-on-top. Where the chart cannot sit beside it, the chart
            // has to be always-on-top as well or it would open underneath.
            if (!beside) window.Topmost = true;
            BringForward(window);
        }

        /// <summary>
        /// Raise a window above whatever has the foreground (a browser, usually). Windows will
        /// not let a background app simply activate itself, so the window is made topmost for
        /// an instant, which does move it to the front, and then released.
        /// </summary>
        private static void BringForward(Window window)
        {
            bool keep = window.Topmost;
            window.Topmost = true;
            window.Activate();
            window.Topmost = keep;
            window.Focus();
        }

        /// <summary>Puts the chart next to the main window when the screen has room. False when it does not.</summary>
        private static bool PlaceBesideMainWindow(Window chart)
        {
            var main = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.GetType().Name == "MainWindow");
            if (main == null || !main.IsVisible || main.WindowState == WindowState.Minimized) return true; // nothing to hide behind
            var area = SystemParameters.WorkArea;
            double roomLeft = main.Left - area.Left, roomRight = area.Right - (main.Left + main.ActualWidth);
            double room = Math.Max(roomLeft, roomRight);
            if (room < chart.MinWidth + 16) return false;
            chart.WindowStartupLocation = WindowStartupLocation.Manual;
            chart.Width = Math.Min(chart.Width, room - 16);
            chart.Height = Math.Min(chart.Height, area.Height - 16);
            chart.Left = roomRight >= roomLeft ? main.Left + main.ActualWidth + 8 : main.Left - chart.Width - 8;
            chart.Top = Math.Max(area.Top + 8, Math.Min(main.Top, area.Bottom - chart.Height - 8));
            return true;
        }
    }
}

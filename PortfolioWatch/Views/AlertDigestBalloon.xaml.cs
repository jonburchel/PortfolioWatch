using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PortfolioWatch.Models;

namespace PortfolioWatch.Views
{
    /// <summary>
    /// Tray balloon that lists every momentum alert queued since the last
    /// digest (see MainViewModel.QueueAlertToast). Hosted by the TaskbarIcon
    /// as a custom balloon, so it is not bound by the 255-char system toast.
    /// </summary>
    public partial class AlertDigestBalloon : UserControl
    {
        private readonly Action? _onOpen;

        public AlertDigestBalloon(IReadOnlyList<MomentumAlert> alerts, string header, string sub, Action? onOpen)
        {
            InitializeComponent();
            _onOpen = onOpen;
            HeaderText.Text = header;
            SubText.Text = sub;
            Items.ItemsSource = alerts;
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            App.CurrentApp.CloseBalloon();
        }

        private void Open_Click(object sender, MouseButtonEventArgs e)
        {
            App.CurrentApp.CloseBalloon();
            _onOpen?.Invoke();
        }
    }
}

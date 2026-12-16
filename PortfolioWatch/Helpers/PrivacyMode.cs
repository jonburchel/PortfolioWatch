using System;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Data;

namespace PortfolioWatch.Helpers
{
    /// <summary>
    /// Private mode: hide share counts and dollar amounts everywhere (screenshots, showing
    /// the app to a visitor) while percentages, allocation pies and signals stay visible.
    /// A static singleton so ToolTips and Popups, which sit outside the window's visual
    /// tree, can bind to it too. The view model mirrors its IsPrivateMode setting here.
    /// </summary>
    public sealed class PrivacyMode : INotifyPropertyChanged
    {
        public static PrivacyMode Instance { get; } = new PrivacyMode();
        public const string Mask = "•••••";

        private bool _isPrivate;
        public bool IsPrivate
        {
            get => _isPrivate;
            set
            {
                if (_isPrivate == value) return;
                _isPrivate = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsPrivate)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }
}

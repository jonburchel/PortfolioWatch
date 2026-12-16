using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace PortfolioWatch.Views
{
    /// <summary>First-time Labyrinth Park set-up: map each local tab to a site account (or watchlist-only).</summary>
    public partial class SyncSetupWindow : Window
    {
        public sealed class Option
        {
            public string? Code { get; set; }
            public string Label { get; set; } = string.Empty;
        }

        public sealed class Row
        {
            public Guid TabId { get; set; }
            public string TabName { get; set; } = string.Empty;
            public List<Option> Options { get; set; } = new();
            public string? Selected { get; set; }
        }

        private readonly List<Row> _rows = new();

        /// <summary>Tab id → account code (null = watchlist only). Valid after DialogResult == true.</summary>
        public Dictionary<Guid, string?> Mapping { get; } = new();

        public SyncSetupWindow(List<(Guid id, string name, string? current)> tabs, List<(string code, string name)> accounts)
        {
            InitializeComponent();
            var options = new List<Option> { new Option { Code = null, Label = "Watchlist only (no holdings)" } };
            foreach (var a in accounts.Where(a => !string.IsNullOrEmpty(a.code))) options.Add(new Option { Code = a.code, Label = $"{a.name} ({a.code})" });

            foreach (var t in tabs)
            {
                _rows.Add(new Row { TabId = t.id, TabName = t.name, Options = options, Selected = t.current ?? Guess(t.name, accounts) });
            }
            Rows.ItemsSource = _rows;
        }

        private static string? Guess(string tabName, List<(string code, string name)> accounts)
        {
            string n = tabName.ToLowerInvariant();
            bool Has(string code) => accounts.Any(a => a.code == code);
            if (n.Contains("roth") && Has("roth")) return "roth";
            if ((n.Contains("brokerage") || n.Contains("blink")) && Has("blink")) return "blink";
            if ((n.Contains("401") || n.Contains("ms ")) && Has("401k-primary")) return "401k-primary";
            foreach (var a in accounts) if (!string.IsNullOrEmpty(a.name) && n.Contains(a.name.ToLowerInvariant())) return a.code;
            return null;
        }

        private void Connect_Click(object sender, RoutedEventArgs e)
        {
            Mapping.Clear();
            foreach (var r in _rows) Mapping[r.TabId] = string.IsNullOrEmpty(r.Selected) ? null : r.Selected;
            DialogResult = true;
            Close();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}

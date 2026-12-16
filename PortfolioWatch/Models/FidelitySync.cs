using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PortfolioWatch.Helpers;
using PortfolioWatch.Services;

namespace PortfolioWatch.Models
{
    /// <summary>One order from Fidelity's Activity &amp; Orders page, as labyrinthpark.org classified it.</summary>
    public partial class FidelityOrderRow : ObservableObject
    {
        public string ExternalId { get; set; } = string.Empty;
        public string Date { get; set; } = string.Empty;           // yyyy-MM-dd
        public string Action { get; set; } = string.Empty;         // BUY / SELL
        public string Symbol { get; set; } = string.Empty;
        public double Shares { get; set; }
        public double Price { get; set; }
        public double Amount { get; set; }
        public string Description { get; set; } = string.Empty;
        public string AccountLabel { get; set; } = string.Empty;   // "ROTH IRA"
        public string AccountSuffix { get; set; } = string.Empty;  // last four digits
        public string Account { get; set; } = string.Empty;        // book account code
        public string AccountName { get; set; } = string.Empty;
        public string StatusText { get; set; } = string.Empty;
        public string Warning { get; set; } = string.Empty;

        private string _state = "new";                              // new / recorded / unmapped / unfilled
        public string State
        {
            get => _state;
            set { if (SetProperty(ref _state, value)) { OnPropertyChanged(nameof(IsNew)); OnPropertyChanged(nameof(Chip)); } }
        }

        [ObservableProperty]
        private bool _isSelected;

        public bool IsNew => State == "new";
        public bool IsSell => Action.Equals("SELL", StringComparison.OrdinalIgnoreCase);
        public string ActionColor => IsSell ? "#e74c3c" : "#2ecc71";
        public string DateDisplay => DateTime.TryParse(Date, out var d) ? d.ToString("MMM d") : Date;
        public string Chip => State switch
        {
            "new" => "New",
            "recorded" => "Already recorded",
            "unfilled" => string.IsNullOrEmpty(StatusText) ? "Not filled" : StatusText,
            _ => "Account not tracked",
        };
        public string Detail
        {
            get
            {
                bool priv = PrivacyMode.Instance.IsPrivate;
                string shares = priv ? PrivacyMode.Mask : Shares.ToString("#,0.######");
                if (Price <= 0) return $"{shares} {Symbol}";
                string amount = priv ? PrivacyMode.Mask : Amount.ToString("C2");
                return $"{shares} {Symbol} @ {Price.ToString("C4").TrimEnd('0').TrimEnd('.')}  ·  {amount}";
            }
        }
        public string Where
        {
            get
            {
                string from = string.IsNullOrEmpty(AccountLabel) ? "Account not shown" : AccountLabel + (string.IsNullOrEmpty(AccountSuffix) ? "" : " …" + AccountSuffix);
                string to = string.IsNullOrEmpty(Account) ? "not tracked in Portfolio Watch" : AccountName;
                return $"{from}  →  {to}";
            }
        }
    }

    /// <summary>An account whose cash differs between the book and Fidelity (dividends, interest, fees, transfers).</summary>
    public partial class FidelityCashRow : ObservableObject
    {
        public string Account { get; set; } = string.Empty;
        public string AccountName { get; set; } = string.Empty;
        public double Book { get; set; }
        public double Broker { get; set; }
        public string Hint { get; set; } = string.Empty;

        [ObservableProperty]
        private bool _isSelected;

        public string Display
        {
            get
            {
                if (PrivacyMode.Instance.IsPrivate) return $"{AccountName} cash differs from Fidelity";
                double diff = Broker - Book;
                return $"{AccountName} cash: {Book:C2} here, {Broker:C2} at Fidelity ({(diff >= 0 ? "+" : "−")}{Math.Abs(diff):C2})";
            }
        }
    }

    /// <summary>
    /// One run of "Sync from Fidelity": holds what the Fidelity window captured, asks
    /// labyrinthpark.org what it means (preview: nothing written), and records the ticked
    /// fills and cash corrections (apply: one step-up, idempotent per order).
    /// The window binds to this; it never touches the network itself.
    /// </summary>
    public partial class FidelitySyncSession : ObservableObject
    {
        private readonly LabyrinthParkClient _lp;
        private readonly IDictionary<string, string> _accountMap;
        private readonly Func<string, string> _accountName;
        private readonly string _device;

        public FidelitySyncSession(LabyrinthParkClient lp, IDictionary<string, string> accountMap, Func<string, string> accountName, string device)
        {
            _lp = lp;
            _accountMap = accountMap;
            _accountName = accountName;
            _device = device;
        }

        public ObservableCollection<FidelityOrderRow> Orders { get; } = new();
        public ObservableCollection<FidelityCashRow> CashFixes { get; } = new();
        public ObservableCollection<string> Notes { get; } = new();

        [ObservableProperty]
        private string _status = "Opening Fidelity…";

        /// <summary>True while the embedded browser is showing; false once results are listed.</summary>
        [ObservableProperty]
        private bool _isBrowsing = true;

        [ObservableProperty]
        private bool _isWorking;

        public bool HasOrders => Orders.Count > 0;
        public bool HasCashFixes => CashFixes.Count > 0;
        public bool HasNotes => Notes.Count > 0;
        public int AppliedTrades { get; private set; }
        public int AppliedCash { get; private set; }
        public bool AppliedAnything => AppliedTrades > 0 || AppliedCash > 0;
        public List<string> AppliedSummaries { get; } = new();

        public int SelectedCount => Orders.Count(o => o.IsNew && o.IsSelected) + CashFixes.Count(c => c.IsSelected);
        public string ApplyLabel
        {
            get
            {
                int trades = Orders.Count(o => o.IsNew && o.IsSelected);
                int cash = CashFixes.Count(c => c.IsSelected);
                if (trades == 0 && cash == 0) return "Nothing to record";
                var parts = new List<string>();
                if (trades > 0) parts.Add($"{trades} trade{(trades == 1 ? "" : "s")}");
                if (cash > 0) parts.Add($"{cash} cash balance{(cash == 1 ? "" : "s")}");
                return "Record " + string.Join(" + ", parts);
            }
        }

        private void RaiseCounts()
        {
            OnPropertyChanged(nameof(HasOrders));
            OnPropertyChanged(nameof(HasCashFixes));
            OnPropertyChanged(nameof(HasNotes));
            OnPropertyChanged(nameof(SelectedCount));
            OnPropertyChanged(nameof(ApplyLabel));
            ApplyCommand.NotifyCanExecuteChanged();
        }

        private static string S(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : string.Empty;
        private static double N(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;

        /// <summary>Send what the window captured to the site and list what it found.</summary>
        public async Task LoadPreviewAsync(string ordersText, JsonElement? positionRows)
        {
            IsWorking = true;
            Status = "Reading what Fidelity shows…";
            try
            {
                using var doc = await _lp.PostFidelityPreviewAsync(ordersText ?? string.Empty, positionRows, _accountMap);
                var root = doc.RootElement;
                Orders.Clear();
                CashFixes.Clear();
                Notes.Clear();

                if (root.TryGetProperty("orders", out var orders) && orders.ValueKind == JsonValueKind.Array)
                {
                    // Newest first, the way Fidelity lists them.
                    foreach (var o in orders.EnumerateArray().Reverse())
                    {
                        var row = new FidelityOrderRow
                        {
                            ExternalId = S(o, "externalId"), Date = S(o, "date"), Action = S(o, "action"), Symbol = S(o, "symbol"),
                            Shares = N(o, "shares"), Price = N(o, "price"), Amount = N(o, "amount"), Description = S(o, "description"),
                            AccountLabel = S(o, "accountLabel"), AccountSuffix = S(o, "accountSuffix"), Account = S(o, "account"),
                            StatusText = S(o, "status"), Warning = S(o, "warning"), State = S(o, "state"),
                        };
                        row.AccountName = string.IsNullOrEmpty(row.Account) ? string.Empty : _accountName(row.Account);
                        row.IsSelected = row.IsNew;
                        row.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(FidelityOrderRow.IsSelected)) RaiseCounts(); };
                        Orders.Add(row);
                    }
                }

                var accountsWithShareDiffs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (root.TryGetProperty("positions", out var pos) && pos.ValueKind == JsonValueKind.Object)
                {
                    if (pos.TryGetProperty("shares", out var shares) && shares.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var d in shares.EnumerateArray())
                        {
                            string acct = S(d, "account");
                            accountsWithShareDiffs.Add(acct);
                            bool priv = PrivacyMode.Instance.IsPrivate;
                            Notes.Add(priv
                                ? $"{_accountName(acct)}: {S(d, "symbol")} share count differs from Fidelity."
                                : $"{_accountName(acct)}: {S(d, "symbol")} is {N(d, "book"):#,0.####} shares here but {N(d, "broker"):#,0.####} at Fidelity. Edit the share count on that row to match.");
                        }
                    }
                    if (pos.TryGetProperty("cash", out var cash) && cash.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var c in cash.EnumerateArray())
                        {
                            string acct = S(c, "account");
                            bool clean = !accountsWithShareDiffs.Contains(acct);
                            var row = new FidelityCashRow
                            {
                                Account = acct, AccountName = _accountName(acct), Book = N(c, "book"), Broker = N(c, "broker"),
                                // With shares still off, the cash gap is probably that missing trade:
                                // fixing cash now would count it twice once the trade is entered.
                                Hint = clean ? "Dividends, interest, fees or transfers since the last correction." : "Left unticked: this account's share counts differ too, so a missing trade probably explains it.",
                                IsSelected = clean,
                            };
                            row.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(FidelityCashRow.IsSelected)) RaiseCounts(); };
                            CashFixes.Add(row);
                        }
                    }
                }
                if (root.TryGetProperty("unread", out var unread) && unread.ValueKind == JsonValueKind.Array && unread.GetArrayLength() > 0)
                    Notes.Add("Not read (add by hand if they filled): " + string.Join(" · ", unread.EnumerateArray().Select(u => u.GetString())));

                int fresh = Orders.Count(o => o.IsNew);
                bool sawOrders = root.TryGetProperty("sawOrders", out var so) && so.ValueKind == JsonValueKind.True;
                Status = fresh > 0 ? $"{fresh} filled order{(fresh == 1 ? " is" : "s are")} not in your holdings yet."
                       : CashFixes.Count > 0 ? "Trades are up to date. Cash differs from Fidelity."
                       : Orders.Count > 0 ? "Everything Fidelity shows is already recorded."
                       : sawOrders ? "Fidelity's orders could not be read from that page."
                       : "No orders in the last 30 days on Fidelity's Activity & Orders page.";
                IsBrowsing = false;
            }
            catch (Exception ex)
            {
                Status = "Could not check with Labyrinth Park: " + ex.Message;
                IsBrowsing = false;
            }
            finally
            {
                IsWorking = false;
                RaiseCounts();
            }
        }

        private bool CanApply() => !IsWorking && SelectedCount > 0;

        [RelayCommand(CanExecute = nameof(CanApply))]
        private async Task Apply()
        {
            var picks = Orders.Where(o => o.IsNew && o.IsSelected && !string.IsNullOrEmpty(o.Account)).ToList();
            var cashPicks = CashFixes.Where(c => c.IsSelected).ToList();
            if (picks.Count == 0 && cashPicks.Count == 0) return;
            IsWorking = true;
            ApplyCommand.NotifyCanExecuteChanged();
            Status = "Recording…";
            try
            {
                var orders = picks.Select(o => new { externalId = o.ExternalId, date = o.Date, action = o.Action, symbol = o.Symbol, shares = o.Shares, price = o.Price, amount = o.Amount, account = o.Account, accountSuffix = o.AccountSuffix, description = o.Description }).ToArray();
                var cash = cashPicks.Select(c => new { account = c.Account, amount = c.Broker }).ToArray();
                using var doc = await _lp.PostFidelityApplyAsync(orders, cash, "PortfolioWatch on " + _device);
                var root = doc.RootElement;

                var failed = new List<string>();
                if (root.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array)
                {
                    foreach (var r in results.EnumerateArray())
                    {
                        var row = picks.FirstOrDefault(p => p.ExternalId == S(r, "externalId"));
                        if (row == null) continue;
                        bool ok = r.TryGetProperty("ok", out var okv) && okv.ValueKind == JsonValueKind.True;
                        if (!ok) { failed.Add($"{row.Symbol}: {S(r, "error")}"); continue; }
                        bool duplicate = r.TryGetProperty("duplicate", out var dv) && dv.ValueKind == JsonValueKind.True;
                        if (!duplicate) { AppliedTrades++; AppliedSummaries.Add($"{row.Action} {row.Shares:#,0.###} {row.Symbol} @ {row.Price:C2} ({row.AccountName})"); }
                        row.State = "recorded";
                        row.IsSelected = false;
                    }
                }
                if (root.TryGetProperty("cash", out var cashResults) && cashResults.ValueKind == JsonValueKind.Array)
                {
                    foreach (var r in cashResults.EnumerateArray())
                    {
                        var row = cashPicks.FirstOrDefault(c => c.Account == S(r, "account"));
                        if (row == null) continue;
                        bool ok = r.TryGetProperty("ok", out var okv) && okv.ValueKind == JsonValueKind.True;
                        if (!ok) { failed.Add($"{row.AccountName} cash: {S(r, "error")}"); continue; }
                        AppliedCash++;
                        AppliedSummaries.Add($"{row.AccountName} cash set to Fidelity's balance");
                        CashFixes.Remove(row);
                    }
                }
                Status = failed.Count > 0
                    ? "Some items were not recorded: " + string.Join("; ", failed)
                    : $"Recorded. Your holdings, labyrinthpark.org and the phone widget now match Fidelity{(Notes.Count > 0 ? " (see the notes below)" : "")}.";
            }
            catch (Exception ex)
            {
                Status = "Could not record: " + ex.Message;
            }
            finally
            {
                IsWorking = false;
                RaiseCounts();
            }
        }
    }
}

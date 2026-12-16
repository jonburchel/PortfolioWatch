using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using PortfolioWatch.Models;
using PortfolioWatch.Views;

namespace PortfolioWatch.ViewModels
{
    /// <summary>
    /// Same-day Fidelity sync. The trade-confirmation email (the Gmail path) arrives the
    /// morning after and has no share count; Fidelity's Activity &amp; Orders page has the fill
    /// immediately. "Sync from Fidelity" opens that page in the app's own browser window,
    /// reads the filled orders (and the Positions grid for cash), and records what is new on
    /// labyrinthpark.org, which every client then pulls. When the email does arrive the next
    /// morning, its lines are matched to those trades and retired without asking anything.
    /// </summary>
    public partial class MainViewModel
    {
        [RelayCommand]
        private async Task SyncFromFidelity()
        {
            if (_lp == null || !LabyrinthParkSyncEnabled || !IsLabyrinthParkSignedIn)
            {
                new ConfirmationWindow("Fidelity sync",
                    "Fidelity sync records your trades on labyrinthpark.org, so the desktop, the holdings page and the phone all show the same thing. Turn on Labyrinth Park sync first (menu → Labyrinth Park sync).",
                    isAlert: true, icon: "🏛️").ShowDialog();
                return;
            }

            if (_fidelityAutoRunning)
            {
                StatusMessage = "Fidelity sync is already running by itself; it will finish in a moment.";
                return;
            }

            var session = new FidelitySyncSession(_lp, FidelityAccountMap(), FidelityAccountName, LpSettings.DeviceLabel);
            var window = new FidelitySyncWindow(session, SavedFidelityLogin(), unattended: false, log: FidelityAutoLog);
            _fidelityManualOpen = true;
            try { ShowDialog(window); }
            finally { _fidelityManualOpen = false; }

            if (window.SignInRejected)
            {
                // Same rule as the unattended run: a sign-in Fidelity turned down is not tried again.
                FidelityLogin.SignInRejected = true;
                OnPropertyChanged(nameof(FidelityLoginMenuHeader));
                SaveStocks();
            }
            else if (window.SubmitUnconfirmed && !window.SignedInWithSavedLogin)
            {
                if (++FidelityLogin.UnconfirmedSignIns >= 2) FidelityLogin.SignInRejected = true;
                OnPropertyChanged(nameof(FidelityLoginMenuHeader));
                SaveStocks();
            }
            else if (window.ReadOrders)
            {
                if (window.SignedInWithSavedLogin) FidelityLogin.UnconfirmedSignIns = 0;
                _fidelityAutoPausedUntilUtc = DateTime.MinValue; // a person just got through: automatic runs may resume
            }

            if (!session.AppliedAnything) return;
            await PullFromLabyrinthParkAsync(manual: false);
            await RetireConfirmationsAlreadyJournaledAsync();
            SaveStocks();
            StatusMessage = "Fidelity sync: " + string.Join("; ", session.AppliedSummaries.Take(3)) + (session.AppliedSummaries.Count > 3 ? $" +{session.AppliedSummaries.Count - 3} more" : "");
        }

        /// <summary>Accounts already matched by hand in the email review (last four digits → tab → account).</summary>
        private Dictionary<string, string> FidelityAccountMap()
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in _settingsService.CurrentSettings.FidelityMail.AccountTabMap)
            {
                var tab = Tabs.FirstOrDefault(t => !t.IsAddButton && t.Id == kv.Value);
                if (tab != null && !string.IsNullOrEmpty(tab.AccountCode)) map[kv.Key] = tab.AccountCode!;
            }
            return map;
        }

        private string FidelityAccountName(string code)
        {
            var tab = Tabs.FirstOrDefault(t => !t.IsAddButton && string.Equals(t.AccountCode, code, StringComparison.OrdinalIgnoreCase));
            if (tab != null) return tab.Name;
            return _lpAccountNames.TryGetValue(code, out var name) && !string.IsNullOrEmpty(name) ? name : code;
        }

        private static string UnreadAlertPath => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PortfolioWatch", "fidelity-alert-unread.txt");

        /// <summary>
        /// The automatic path. Fidelity emails an "Order Execution" alert within a minute of a
        /// fill, stating account, BUY/SELL, shares, symbol and price. Each one is checked with
        /// labyrinthpark.org (same ids as the orders page, so nothing is ever recorded twice)
        /// and the new ones are journaled immediately, then announced. Returns false only when
        /// the alerts could not be dealt with and must be retried on the next mail check.
        /// </summary>
        private async Task<bool> ApplyExecutionAlertsAsync(Services.FidelityMailService.FetchResult result)
        {
            if (result.UnreadAlerts.Count > 0)
            {
                // Say so loudly and keep the text: a format change must not fail silently.
                try { System.IO.File.WriteAllText(UnreadAlertPath, string.Join("\n\n-----\n\n", result.UnreadAlerts)); } catch { }
                App.CurrentApp.ShowNotification("Fidelity alert not understood",
                    "An order alert arrived in a form Portfolio Watch could not read, so it was not recorded. Use Fidelity trade sync → Sync from Fidelity now.", true, () => _ = SyncFromFidelity());
                RequestFidelityAutoSync(); // with a saved sign-in, Fidelity's own page settles it
            }
            if (result.Alerts.Count == 0) return true;
            if (_lp == null || !LabyrinthParkSyncEnabled || !IsLabyrinthParkSignedIn)
            {
                FidelityMailStatus = "Fidelity alerts need Labyrinth Park sync turned on to be recorded";
                return false;
            }

            var partial = result.Alerts.Where(a => a.IsPartial).ToList();
            var complete = result.Alerts.Where(a => !a.IsPartial).ToList();
            try
            {
                var recorded = new List<string>();
                var settled = new List<Models.FidelityExecutionAlert>(); // in the journal now: newly recorded, or already there
                if (complete.Count > 0)
                {
                    var orders = complete.Select(a => new { date = a.TradeDate, accountSuffix = a.AccountSuffix, action = a.Action, symbol = a.Symbol, shares = a.Shares, price = a.Price, orderNumber = a.OrderNumber }).ToArray();
                    using var preview = await _lp.PostFidelityPreviewOrdersAsync(orders, FidelityAccountMap());
                    var fresh = new List<object>();
                    if (preview.RootElement.TryGetProperty("orders", out var list) && list.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var o in list.EnumerateArray())
                        {
                            string account = S(o, "account");
                            string state = S(o, "state");
                            if (!string.IsNullOrEmpty(account) && (state == "new" || state == "recorded"))
                                settled.AddRange(complete.Where(a => a.Symbol == S(o, "symbol") && a.Action == S(o, "action") && a.AccountSuffix == S(o, "accountSuffix") && Math.Abs(a.Shares - N(o, "shares")) < 1e-6 && Math.Abs(a.Price - N(o, "price")) < 1e-6));
                            if (state != "new" || string.IsNullOrEmpty(account)) continue; // already journaled, or an account the book does not track
                            fresh.Add(new { externalId = S(o, "externalId"), date = S(o, "date"), action = S(o, "action"), symbol = S(o, "symbol"), shares = N(o, "shares"), price = N(o, "price"), amount = N(o, "amount"), account, accountSuffix = S(o, "accountSuffix"), description = S(o, "description") });
                            string qty = Helpers.PrivacyMode.Instance.IsPrivate ? string.Empty : N(o, "shares").ToString("#,0.###") + " ";
                            recorded.Add($"{S(o, "action")} {qty}{S(o, "symbol")} @ {N(o, "price"):C2} ({FidelityAccountName(account)})");
                        }
                    }
                    if (fresh.Count > 0)
                    {
                        using var applied = await _lp.PostFidelityApplyAsync(fresh.ToArray(), Array.Empty<object>(), "Fidelity alert email via PortfolioWatch on " + LpSettings.DeviceLabel);
                        int failed = applied.RootElement.TryGetProperty("failed", out var f) && f.ValueKind == JsonValueKind.Number ? f.GetInt32() : 0;
                        if (failed > 0) { FidelityMailStatus = $"Fidelity alert: {failed} trade(s) were refused by Labyrinth Park; will retry"; return false; }
                        await PullFromLabyrinthParkAsync(manual: false);
                        FidelityMailStatus = $"Recorded {DateTime.Now:t}: {string.Join("; ", recorded)}";
                        _settingsService.CurrentSettings.FidelityMail.LastStatus = FidelityMailStatus;
                        App.CurrentApp.ShowNotification($"Fidelity: {recorded.Count} trade{(recorded.Count == 1 ? "" : "s")} recorded", string.Join("\n", recorded.Take(5)), false, () => RequestShowAndPin?.Invoke(this, EventArgs.Empty));
                    }
                }
                // Recorded alerts leave the inbox (labelled, read, kept in All Mail). Best effort:
                // the trade is already safe, so a filing hiccup is noted and nothing more.
                if (settled.Count > 0)
                {
                    var fm = _settingsService.CurrentSettings.FidelityMail;
                    string password = Services.FidelityMailService.Unprotect(fm.AppPasswordProtected);
                    var ids = settled.Select(a => a.MessageId).Distinct().ToList();
                    _ = Task.Run(async () =>
                    {
                        string? error = await _fidelityMail.FileRecordedAlertsAsync(fm.GmailAddress, password, ids);
                        if (error != null) System.Diagnostics.Debug.WriteLine("Filing Fidelity alerts failed: " + error);
                    });
                }
                if (partial.Count > 0)
                {
                    App.CurrentApp.ShowNotification("Fidelity: partial fill",
                        string.Join("\n", partial.Take(3).Select(a => $"{a.Action} {a.Symbol} is partly filled")) + "\nIt will be recorded when the order completes; Sync from Fidelity now records it sooner.", false, () => _ = SyncFromFidelity());
                    RequestFidelityAutoSync();
                }
                return true;
            }
            catch (Exception ex)
            {
                FidelityMailStatus = "Fidelity alert could not be recorded yet (will retry): " + ex.Message;
                return false;
            }
        }

        /// <summary>
        /// Pending email confirmations whose trade is already in the journal (recorded by
        /// Fidelity sync, the holdings page or a share edit) are marked done. Matching is on
        /// action, fill price and account within the few days before the email: the email's
        /// security NAME is not trusted for this, since name-to-ticker guesses can be wrong.
        /// </summary>
        private async Task RetireConfirmationsAlreadyJournaledAsync()
        {
            if (_lp == null || !LabyrinthParkSyncEnabled || !IsLabyrinthParkSignedIn) return;
            var pending = FidelityTrades.Where(t => t.IsPending).ToList();
            if (pending.Count == 0) return;
            try
            {
                using var doc = await _lp.GetBootstrapAsync(100);
                if (!doc.RootElement.TryGetProperty("trades", out var trades) || trades.ValueKind != JsonValueKind.Array) return;
                var journal = new List<(DateTime date, string symbol, string action, double price, string account)>();
                foreach (var t in trades.EnumerateArray())
                {
                    if (!DateTime.TryParse(S(t, "date"), out var d)) continue;
                    journal.Add((d.Date, S(t, "symbol").ToUpperInvariant(), S(t, "action").ToUpperInvariant(), N(t, "price"), S(t, "account")));
                }
                bool changed = false;
                foreach (var p in pending)
                {
                    string action = p.IsSell ? "SELL" : "BUY";
                    DateTime mailed = p.EmailDate.ToLocalTime().Date;
                    string? account = Tabs.FirstOrDefault(t => !t.IsAddButton && t.Id == p.TabId)?.AccountCode;
                    var hit = journal.FirstOrDefault(j => j.action == action
                        && Math.Abs(j.price - p.Price) <= 0.0051
                        && (string.IsNullOrEmpty(account) || string.Equals(j.account, account, StringComparison.OrdinalIgnoreCase))
                        && j.date <= mailed && j.date >= mailed.AddDays(-5));
                    if (hit.symbol == null) continue;
                    p.Symbol = hit.symbol;
                    p.Status = "Already recorded";
                    p.ResolvedAt = DateTime.Now;
                    p.RaiseStatusChanged();
                    changed = true;
                }
                if (changed) RaiseFidelityTradeCounts();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("Confirmation reconcile failed: " + ex.Message);
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PortfolioWatch.Models;
using PortfolioWatch.Services;
using PortfolioWatch.Views;

namespace PortfolioWatch.ViewModels
{
    /// <summary>
    /// Labyrinth Park sync: when enabled, labyrinthpark.org is the single source of truth.
    ///  - Tabs, watchlists, tax buckets and RSI thresholds come from the shared PortfolioConfig
    ///    (GET/PUT /api/portal-portfolio/config). Local edits are pushed (debounced); remote
    ///    changes are pulled every 5 minutes.
    ///  - Share counts come from the server snapshot (positions per account). A local share edit
    ///    or an applied Fidelity confirmation becomes a server TRADE (POST /trades with step-up
    ///    reauth); the server applies it to the snapshot and every client picks it up.
    ///  - The desktop's richer flags (earnings, news, options, insider, RVOL, momentum) are pushed
    ///    to /signals so the holdings page and phone show the same icons.
    /// Window geometry, opacity, theme and scale stay local.
    /// </summary>
    public partial class MainViewModel
    {
        private LabyrinthParkClient? _lp;
        private DispatcherTimer? _lpPullTimer;
        private DispatcherTimer? _lpPushTimer;
        private DispatcherTimer? _lpSignalsTimer;
        private bool _lpApplyingRemote;
        private bool _lpPulling;
        private int _lpPendingWrites;
        private string _lpLastConfigJson = string.Empty;
        private Dictionary<string, double> _lpServerShares = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, string> _lpAccountNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // Cash per account, as the server holds it. An account tab shows it on its money-market
        // row (1 share = $1, price $1), so it lands in the tab total and the grand total the same
        // way the broker's account total counts it. Without this the row sat at 0 shares and the
        // desktop total ran short of the site and the broker by all uninvested cash.
        private Dictionary<string, double> _lpServerCash = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        private const string DefaultCashSymbol = "SPAXX";
        private static readonly HashSet<string> CashSymbols = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "SPAXX", "FDRXX", "FCASH", "FZFXX", "CASH" };
        private static bool IsCashSymbol(string? symbol) => !string.IsNullOrEmpty(symbol) && CashSymbols.Contains(symbol);
        /// <summary>The symbol a tab uses for its cash row: the money-market row it already has, else SPAXX.</summary>
        private static string CashRowSymbol(PortfolioTabViewModel tab) => tab.Stocks.FirstOrDefault(st => IsCashSymbol(st.Symbol))?.Symbol ?? DefaultCashSymbol;

        [ObservableProperty]
        private bool _labyrinthParkSyncEnabled;

        [ObservableProperty]
        private string _labyrinthParkStatus = "Not connected";

        [ObservableProperty]
        private bool _isLabyrinthParkSyncing;

        public bool IsLabyrinthParkSignedIn => _lp != null && _lp.HasCredentials;
        public string LabyrinthParkAccountDisplay => IsLabyrinthParkSignedIn ? $"Signed in as {_lp!.Email ?? "(unknown)"}" : "Not signed in";
        public string LabyrinthParkSignInHeader => IsLabyrinthParkSignedIn ? "Sign out of Labyrinth Park" : "Sign in to Labyrinth Park...";

        private LabyrinthParkSettings LpSettings => _settingsService.CurrentSettings.LabyrinthPark ??= new LabyrinthParkSettings();

        partial void OnLabyrinthParkSyncEnabledChanged(bool value)
        {
            if (_isLoading) return;
            LpSettings.Enabled = value;
            SaveStocks();
            if (value) _ = EnableSyncFlowAsync();
            else
            {
                LabyrinthParkStatus = IsLabyrinthParkSignedIn ? "Sync paused (signed in)" : "Not connected";
                _lpPullTimer?.Stop();
            }
        }

        private void RaiseLabyrinthParkState()
        {
            OnPropertyChanged(nameof(IsLabyrinthParkSignedIn));
            OnPropertyChanged(nameof(LabyrinthParkAccountDisplay));
            OnPropertyChanged(nameof(LabyrinthParkSignInHeader));
        }

        // ---------- lifecycle ----------

        private void LoadLabyrinthPark(AppSettings settings)
        {
            var lp = settings.LabyrinthPark ??= new LabyrinthParkSettings();
            _lp ??= new LabyrinthParkClient(lp.BaseUrl);
            _lp.SignedOut -= OnLabyrinthParkSignedOut;
            _lp.SignedOut += OnLabyrinthParkSignedOut;
            if (!string.IsNullOrEmpty(lp.RefreshTokenProtected)) _lp.LoadRefreshToken(lp.RefreshTokenProtected, lp.Email, lp.UserId);
            LabyrinthParkSyncEnabled = lp.Enabled;
            LabyrinthParkStatus = !IsLabyrinthParkSignedIn ? "Not connected" : lp.Enabled ? (string.IsNullOrEmpty(lp.LastStatus) ? "Connected" : lp.LastStatus) : "Sync paused (signed in)";
            RaiseLabyrinthParkState();
        }

        private void SyncLabyrinthParkToSettings(AppSettings settings)
        {
            var lp = settings.LabyrinthPark ??= new LabyrinthParkSettings();
            lp.Enabled = LabyrinthParkSyncEnabled;
            if (_lp != null && _lp.HasCredentials)
            {
                lp.RefreshTokenProtected = _lp.ProtectedRefreshToken;
                lp.Email = _lp.Email ?? lp.Email;
                lp.UserId = _lp.UserId ?? lp.UserId;
            }
        }

        private async Task InitializeLabyrinthParkSyncAsync()
        {
            if (_lpPullTimer == null)
            {
                _lpPullTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(5) };
                _lpPullTimer.Tick += async (s, e) => { if (LabyrinthParkSyncEnabled && IsLabyrinthParkSignedIn) await PullFromLabyrinthParkAsync(manual: false); };
                _lpSignalsTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(3) };
                _lpSignalsTimer.Tick += async (s, e) => { _lpSignalsTimer!.Interval = TimeSpan.FromMinutes(60); await PushDesktopSignalsAsync(); };
            }
            if (LabyrinthParkSyncEnabled && IsLabyrinthParkSignedIn)
            {
                _lpPullTimer.Start();
                _lpSignalsTimer!.Start();
                await PullFromLabyrinthParkAsync(manual: false);
            }
        }

        private void OnLabyrinthParkSignedOut()
        {
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                LpSettings.RefreshTokenProtected = string.Empty;
                LabyrinthParkStatus = "Sign-in expired. Sign in again to resume sync.";
                RaiseLabyrinthParkState();
                SaveStocks();
                App.CurrentApp.ShowNotification("Labyrinth Park sync", "Your sign-in expired. Open the menu and sign in again to resume syncing.", true);
            });
        }

        // ---------- commands ----------

        [RelayCommand]
        private async Task SignInLabyrinthPark()
        {
            if (IsLabyrinthParkSignedIn)
            {
                _lp!.SignOut();
                LpSettings.RefreshTokenProtected = string.Empty;
                LpSettings.Email = string.Empty;
                LpSettings.UserId = string.Empty;
                LabyrinthParkSyncEnabled = false;
                LabyrinthParkStatus = "Not connected";
                RaiseLabyrinthParkState();
                SaveStocks();
                return;
            }
            bool ok = await SignInLabyrinthParkInteractiveAsync();
            if (ok && !LabyrinthParkSyncEnabled) LabyrinthParkSyncEnabled = true; // triggers EnableSyncFlowAsync
            else if (ok) await EnableSyncFlowAsync();
        }

        private async Task<bool> SignInLabyrinthParkInteractiveAsync()
        {
            _lp ??= new LabyrinthParkClient(LpSettings.BaseUrl);
            var window = new LabyrinthParkSignInWindow(LpSettings.BaseUrl);
            if (ShowDialog(window) != true || string.IsNullOrEmpty(window.IdToken))
            {
                LabyrinthParkStatus = "Sign-in cancelled";
                return false;
            }
            if (string.IsNullOrEmpty(window.RefreshToken))
            {
                new ConfirmationWindow("Labyrinth Park", "The sign-in page did not return a refresh token, so Portfolio Watch cannot stay signed in. Please try again.", isAlert: true, icon: "⚠️").ShowDialog();
                return false;
            }
            LpSettings.RefreshTokenProtected = _lp.AdoptSignIn(window.IdToken, window.RefreshToken);
            try
            {
                using var me = await _lp.GetMeAsync();
                LpSettings.Email = _lp.Email ?? string.Empty;
                LpSettings.UserId = _lp.UserId ?? string.Empty;
                LabyrinthParkStatus = $"Signed in as {_lp.Email}";
            }
            catch (Exception ex)
            {
                LabyrinthParkStatus = "Signed in, but /api/me failed: " + ex.Message;
            }
            RaiseLabyrinthParkState();
            SaveStocks();
            return true;
        }

        [RelayCommand]
        private async Task SyncLabyrinthParkNow()
        {
            if (!IsLabyrinthParkSignedIn) { await SignInLabyrinthPark(); return; }
            if (!LabyrinthParkSyncEnabled) { LabyrinthParkSyncEnabled = true; return; }
            await PullFromLabyrinthParkAsync(manual: true);
            await PushDesktopSignalsAsync();
        }

        [RelayCommand]
        private void OpenLabyrinthParkHoldings()
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(LpSettings.BaseUrl.TrimEnd('/') + "/portal/portfolio/holdings") { UseShellExecute = true }); } catch { }
        }

        // ---------- first-time enable ----------

        private async Task EnableSyncFlowAsync()
        {
            try
            {
                if (!IsLabyrinthParkSignedIn)
                {
                    if (!await SignInLabyrinthParkInteractiveAsync()) { LabyrinthParkSyncEnabled = false; return; }
                }
                IsLabyrinthParkSyncing = true;
                LabyrinthParkStatus = "Reading Labyrinth Park config...";
                using var cfgDoc = await _lp!.GetConfigAsync();
                var cfg = cfgDoc.RootElement.TryGetProperty("config", out var c) && c.ValueKind == JsonValueKind.Object ? c : default;
                bool hasTabs = cfg.ValueKind == JsonValueKind.Object && cfg.TryGetProperty("tabs", out var t) && t.ValueKind == JsonValueKind.Array && t.GetArrayLength() > 0;

                if (!hasTabs)
                {
                    // Nothing on the server yet: map this app's tabs onto the site's accounts and upload them.
                    using var acctDoc = await _lp.GetAccountsAsync();
                    var accounts = new List<(string code, string name)>();
                    if (acctDoc.RootElement.TryGetProperty("accounts", out var arr) && arr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var a in arr.EnumerateArray())
                            accounts.Add((a.GetProperty("accountCode").GetString() ?? "", a.TryGetProperty("displayName", out var dn) ? dn.GetString() ?? "" : ""));
                    }
                    var localTabs = Tabs.Where(x => !x.IsAddButton).ToList();
                    var setup = new SyncSetupWindow(localTabs.Select(x => (x.Id, x.Name, x.AccountCode)).ToList(), accounts);
                    if (ShowDialog(setup) != true)
                    {
                        LabyrinthParkSyncEnabled = false;
                        LabyrinthParkStatus = "Sync set-up cancelled";
                        return;
                    }
                    foreach (var tab in localTabs)
                    {
                        tab.AccountCode = setup.Mapping.TryGetValue(tab.Id, out var code) ? code : null;
                    }
                    string json = BuildConfigJson();
                    using var putDoc = await _lp.PutConfigAsync(JsonSerializer.Deserialize<JsonElement>(json));
                    _lpLastConfigJson = json;
                    LabyrinthParkStatus = "Uploaded tabs to Labyrinth Park";
                }

                await InitializeLabyrinthParkSyncAsync();
            }
            catch (LabyrinthParkAuthException ex)
            {
                LabyrinthParkStatus = ex.Message;
                LabyrinthParkSyncEnabled = false;
            }
            catch (Exception ex)
            {
                LabyrinthParkStatus = "Sync set-up failed: " + ex.Message;
                new ConfirmationWindow("Labyrinth Park", "Could not enable sync: " + ex.Message, isAlert: true, icon: "⚠️").ShowDialog();
                LabyrinthParkSyncEnabled = false;
            }
            finally
            {
                IsLabyrinthParkSyncing = false;
                SaveStocks();
            }
        }

        // ---------- pull ----------

        private async Task PullFromLabyrinthParkAsync(bool manual)
        {
            if (_lp == null || !_lp.HasCredentials) return;
            if (_lpPulling) return;
            if (_lpPendingWrites > 0) { if (manual) StatusMessage = "Sync: waiting for pending trades to finish"; return; }
            _lpPulling = true;
            IsLabyrinthParkSyncing = true;
            try
            {
                using var doc = await _lp.GetBootstrapAsync(50);
                _lpApplyingRemote = true;
                try { ApplyRemote(doc.RootElement); }
                finally { _lpApplyingRemote = false; }
                LpSettings.LastPullUtc = DateTime.UtcNow;
                LabyrinthParkStatus = $"Synced {DateTime.Now:t}";
                LpSettings.LastStatus = LabyrinthParkStatus;
                SaveStocks();
                _ = _stockService.UpdatePricesAsync(SelectedRange);
            }
            catch (LabyrinthParkAuthException ex)
            {
                LabyrinthParkStatus = ex.Message;
                if (manual) new ConfirmationWindow("Labyrinth Park", ex.Message, isAlert: true, icon: "⚠️").ShowDialog();
            }
            catch (Exception ex)
            {
                LabyrinthParkStatus = "Sync failed: " + ex.Message;
                if (manual) new ConfirmationWindow("Labyrinth Park", "Sync failed: " + ex.Message, isAlert: true, icon: "⚠️").ShowDialog();
            }
            finally
            {
                _lpPulling = false;
                IsLabyrinthParkSyncing = false;
            }
        }

        private static Guid StableGuid(string id)
        {
            if (Guid.TryParse(id, out var g)) return g;
            var hash = MD5.HashData(Encoding.UTF8.GetBytes(id ?? string.Empty));
            return new Guid(hash);
        }

        private static string S(JsonElement e, string name, string fallback = "")
            => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? (v.GetString() ?? fallback) : fallback;
        private static double N(JsonElement e, string name, double fallback = 0)
            => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : fallback;
        private static bool B(JsonElement e, string name, bool fallback)
            => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False) ? v.GetBoolean() : fallback;

        private void ApplyRemote(JsonElement root)
        {
            // Accounts
            _lpAccountNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (root.TryGetProperty("accounts", out var accounts) && accounts.ValueKind == JsonValueKind.Array)
                foreach (var a in accounts.EnumerateArray()) _lpAccountNames[S(a, "accountCode")] = S(a, "displayName", S(a, "accountCode"));

            // Positions → shares per (account, symbol) and display names
            var shares = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var symbolsByAccount = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            if (root.TryGetProperty("holdings", out var holdings) && holdings.TryGetProperty("positions", out var positions) && positions.ValueKind == JsonValueKind.Array)
            {
                foreach (var p in positions.EnumerateArray())
                {
                    string sym = S(p, "symbol").ToUpperInvariant();
                    string acct = S(p, "account", "default");
                    if (string.IsNullOrEmpty(sym)) continue;
                    string key = acct + "|" + sym;
                    shares[key] = (shares.TryGetValue(key, out var cur) ? cur : 0) + N(p, "shares");
                    if (!names.ContainsKey(sym)) names[sym] = S(p, "name", sym);
                    if (!symbolsByAccount.TryGetValue(acct, out var set)) symbolsByAccount[acct] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    set.Add(sym);
                }
            }
            _lpServerShares = shares;

            // Cash per account
            var cash = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            if (root.TryGetProperty("holdings", out var holdingsForCash) && holdingsForCash.ValueKind == JsonValueKind.Object
                && holdingsForCash.TryGetProperty("cashByAccount", out var cashObj) && cashObj.ValueKind == JsonValueKind.Object)
            {
                foreach (var entry in cashObj.EnumerateObject())
                    if (entry.Value.ValueKind == JsonValueKind.Number) cash[entry.Name] = Math.Round(entry.Value.GetDouble(), 2);
            }
            _lpServerCash = cash;

            var config = root.TryGetProperty("config", out var c) && c.ValueKind == JsonValueKind.Object ? c : default;
            var settings = _settingsService.CurrentSettings;

            if (config.ValueKind == JsonValueKind.Object)
            {
                // Tax categories
                if (config.TryGetProperty("taxCategories", out var cats) && cats.ValueKind == JsonValueKind.Array && cats.GetArrayLength() > 0)
                {
                    var list = new List<TaxCategory>();
                    foreach (var cat in cats.EnumerateArray())
                    {
                        list.Add(new TaxCategory { Id = StableGuid(S(cat, "id")), Name = S(cat, "name", "Category"), ColorHex = S(cat, "colorHex", "#7fb0f1"), Type = (TaxStatusType)Math.Clamp((int)N(cat, "type"), 0, 4) });
                    }
                    settings.TaxCategories = list;
                }

                // Tabs
                var keep = new HashSet<Guid>();
                int index = 0;
                if (config.TryGetProperty("tabs", out var tabs) && tabs.ValueKind == JsonValueKind.Array)
                {
                    foreach (var t in tabs.EnumerateArray())
                    {
                        var id = StableGuid(S(t, "id"));
                        var vm = Tabs.FirstOrDefault(x => !x.IsAddButton && x.Id == id);
                        if (vm == null)
                        {
                            vm = new PortfolioTabViewModel(new PortfolioTab { Id = id, Name = S(t, "name", "Portfolio") });
                            vm.PropertyChanged += Tab_PropertyChanged;
                            vm.Stocks.CollectionChanged += Stocks_CollectionChanged;
                            vm.RequestEditTaxStatus += Tab_RequestEditTaxStatus;
                            Tabs.Insert(Math.Min(index, Math.Max(0, Tabs.Count - 1)), vm);
                        }
                        vm.Name = S(t, "name", vm.Name);
                        string? acct = S(t, "accountCode");
                        vm.AccountCode = string.IsNullOrEmpty(acct) ? null : acct;
                        vm.IsIncludedInTotal = B(t, "includeInTotal", vm.IsIncludedInTotal);

                        // Tax allocations
                        if (t.TryGetProperty("taxAllocations", out var allocs) && allocs.ValueKind == JsonValueKind.Array)
                        {
                            var newAllocs = new List<TaxAllocation>();
                            foreach (var al in allocs.EnumerateArray())
                            {
                                var catId = StableGuid(S(al, "categoryId"));
                                var cat = settings.TaxCategories.FirstOrDefault(x => x.Id == catId);
                                newAllocs.Add(new TaxAllocation { CategoryId = catId, Percentage = N(al, "percent"), Name = cat?.Name ?? "Category", ColorHex = cat?.ColorHex ?? "#7fb0f1", Type = cat?.Type ?? TaxStatusType.Custom });
                            }
                            if (newAllocs.Count > 0) vm.TaxAllocations = new System.Collections.ObjectModel.ObservableCollection<TaxAllocation>(newAllocs);
                        }
                        EnsureTaxAllocations(vm);

                        // Desired symbols: watchlist ∪ positions in the mapped account
                        var desired = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        if (t.TryGetProperty("watchlist", out var wl) && wl.ValueKind == JsonValueKind.Array)
                            foreach (var w in wl.EnumerateArray()) if (w.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(w.GetString())) desired.Add(w.GetString()!.ToUpperInvariant());
                        if (vm.AccountCode != null && symbolsByAccount.TryGetValue(vm.AccountCode, out var held)) foreach (var h in held) desired.Add(h);

                        // Cash: the account's balance rides on the tab's money-market row. The row is
                        // created when there is cash to show and the tab has none yet.
                        double cashAmt = 0;
                        bool hasCash = vm.AccountCode != null && cash.TryGetValue(vm.AccountCode, out cashAmt);
                        string cashSym = CashRowSymbol(vm);
                        if (hasCash && Math.Abs(cashAmt) >= 0.005) desired.Add(cashSym);

                        foreach (var stale in vm.Stocks.Where(st => !desired.Contains(st.Symbol)).ToList()) vm.Stocks.Remove(stale);
                        foreach (var sym in desired)
                        {
                            bool isCashRow = hasCash && sym.Equals(cashSym, StringComparison.OrdinalIgnoreCase);
                            var stock = vm.Stocks.FirstOrDefault(st => st.Symbol.Equals(sym, StringComparison.OrdinalIgnoreCase));
                            if (stock == null)
                            {
                                stock = new Stock { Symbol = sym, Name = isCashRow ? "Cash" : (names.TryGetValue(sym, out var nm) ? nm : sym), Price = isCashRow ? 1 : 0 };
                                vm.Stocks.Add(stock); // Stocks_CollectionChanged wires PropertyChanged
                            }
                            if (isCashRow && stock.Price <= 0) stock.Price = 1; // a money-market share is $1
                            double want = isCashRow ? cashAmt
                                : vm.AccountCode != null && shares.TryGetValue(vm.AccountCode + "|" + sym, out var sh) ? sh : 0;
                            if (Math.Abs(stock.Shares - want) > 1e-9) stock.Shares = want;
                        }

                        // Keep server order
                        int currentIndex = Tabs.IndexOf(vm);
                        int target = Math.Min(index, Math.Max(0, Tabs.Count - 2));
                        if (currentIndex >= 0 && currentIndex != target && target >= 0) Tabs.Move(currentIndex, target);
                        keep.Add(id);
                        index++;
                    }
                }
                foreach (var gone in Tabs.Where(x => !x.IsAddButton && !keep.Contains(x.Id)).ToList())
                {
                    if (SelectedTab == gone) SelectedTab = Tabs.FirstOrDefault(x => !x.IsAddButton && keep.Contains(x.Id));
                    gone.PropertyChanged -= Tab_PropertyChanged;
                    gone.Stocks.CollectionChanged -= Stocks_CollectionChanged;
                    Tabs.Remove(gone);
                }
                if (SelectedTab == null || SelectedTab.IsAddButton) SelectedTab = Tabs.FirstOrDefault(x => !x.IsAddButton);

                // Momentum thresholds & alert prefs
                if (config.TryGetProperty("momentum", out var m) && m.ValueKind == JsonValueKind.Object)
                {
                    RsiOversold = N(m, "rsiOversold", RsiOversold);
                    RsiOverbought = N(m, "rsiOverbought", RsiOverbought);
                    settings.RsiApproachBand = N(m, "rsiApproachBand", settings.RsiApproachBand);
                    MomentumAlertsEnabled = B(m, "alertsEnabled", MomentumAlertsEnabled);
                    MomentumAlertOnApproach = B(m, "alertOnApproach", MomentumAlertOnApproach);
                    MomentumAlertHeldOnly = B(m, "heldOnly", MomentumAlertHeldOnly);
                    ApplyMomentumConfig();
                }
                LpSettings.RemoteConfigUpdatedAt = S(config, "updatedAt");
            }
            else
            {
                // No config on the server yet (should not happen after set-up): only refresh shares for mapped tabs.
                foreach (var vm in Tabs.Where(x => !x.IsAddButton && x.AccountCode != null))
                {
                    string cashSym = CashRowSymbol(vm);
                    foreach (var stock in vm.Stocks)
                    {
                        double want = stock.Symbol.Equals(cashSym, StringComparison.OrdinalIgnoreCase) && cash.TryGetValue(vm.AccountCode!, out var ca) ? ca
                            : shares.TryGetValue(vm.AccountCode + "|" + stock.Symbol, out var sh) ? sh : 0;
                        if (Math.Abs(stock.Shares - want) > 1e-9) stock.Shares = want;
                    }
                }
            }

            if (SelectedTab != null && !IsMergedView) Stocks = SelectedTab.Stocks;
            UpdateServiceStocks();
            UpdateAllIncludedState();
            CalculatePortfolioTotals();
            ApplySortInternal();
            _lpLastConfigJson = BuildConfigJson(); // what we now hold IS the server state; don't echo it back
        }

        // ---------- push config ----------

        private string BuildConfigJson()
        {
            var settings = _settingsService.CurrentSettings;
            var payload = new
            {
                tabs = Tabs.Where(t => !t.IsAddButton).Select(t => new
                {
                    id = t.Id.ToString("D"),
                    name = t.Name,
                    accountCode = t.AccountCode,
                    // Watchlist = symbols this tab shows that are not server positions of its account
                    watchlist = t.Stocks.Where(st => t.AccountCode == null || !_lpServerShares.ContainsKey(t.AccountCode + "|" + st.Symbol)).Select(st => st.Symbol).ToArray(),
                    includeInTotal = t.IsIncludedInTotal,
                    taxAllocations = t.TaxAllocations.Where(a => a.CategoryId != Guid.Empty).Select(a => new { categoryId = a.CategoryId.ToString("D"), percent = a.Percentage }).ToArray(),
                }).ToArray(),
                taxCategories = settings.TaxCategories.Select(c => new { id = c.Id.ToString("D"), name = c.Name, colorHex = c.ColorHex, type = (int)c.Type }).ToArray(),
                momentum = new { rsiOversold = RsiOversold, rsiOverbought = RsiOverbought, rsiApproachBand = settings.RsiApproachBand, alertsEnabled = MomentumAlertsEnabled, alertOnApproach = MomentumAlertOnApproach, heldOnly = MomentumAlertHeldOnly },
                display = new { selectedRange = SelectedRange, sortColumn = SortProperty, sortAscending = IsAscending, isPortfolioMode = IsPortfolioMode },
                updatedBy = LpSettings.DeviceLabel,
            };
            return JsonSerializer.Serialize(payload);
        }

        /// <summary>Called from SyncViewModelToSettings (i.e. on every persisted change): debounced, content-hashed push.</summary>
        private void ScheduleConfigPush()
        {
            if (!LabyrinthParkSyncEnabled || !IsLabyrinthParkSignedIn || _lpApplyingRemote || _isLoading || !_dataLoaded) return;
            string json;
            try { json = BuildConfigJson(); } catch { return; }
            if (json == _lpLastConfigJson) return;
            if (_lpPushTimer == null)
            {
                _lpPushTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
                _lpPushTimer.Tick += async (s, e) => { _lpPushTimer!.Stop(); await PushConfigAsync(); };
            }
            _lpPushTimer.Stop();
            _lpPushTimer.Start();
        }

        private async Task PushConfigAsync()
        {
            if (_lp == null || !_lp.HasCredentials || !LabyrinthParkSyncEnabled) return;
            string json = BuildConfigJson();
            if (json == _lpLastConfigJson) return;
            _lpPendingWrites++;
            try
            {
                using var doc = await _lp.PutConfigAsync(JsonSerializer.Deserialize<JsonElement>(json));
                _lpLastConfigJson = json;
                if (doc.RootElement.TryGetProperty("config", out var cfg)) LpSettings.RemoteConfigUpdatedAt = S(cfg, "updatedAt");
                LabyrinthParkStatus = $"Synced {DateTime.Now:t}";
            }
            catch (Exception ex)
            {
                LabyrinthParkStatus = "Config push failed: " + ex.Message;
            }
            finally
            {
                _lpPendingWrites--;
            }
        }

        // ---------- share edits → trades ----------

        /// <summary>
        /// A share count changed locally (typed in the Shares box). With sync on, the change is
        /// journaled on the server as a BUY/SELL of the delta at the current price; the local
        /// value is reverted if the server refuses.
        /// </summary>
        private void OnLocalSharesChanged(Stock? stock)
        {
            if (stock == null || _lpApplyingRemote || _isLoading || !LabyrinthParkSyncEnabled || !IsLabyrinthParkSignedIn) return;
            var tab = Tabs.FirstOrDefault(t => !t.IsAddButton && t.Stocks.Contains(stock));
            if (tab == null || string.IsNullOrEmpty(tab.AccountCode)) return;
            // The cash row is a balance, not a position: typing a new figure sets the account's
            // cash on the server. It must never be journaled as a BUY/SELL of the money-market fund.
            if (IsCashSymbol(stock.Symbol))
            {
                if (stock.Symbol.Equals(CashRowSymbol(tab), StringComparison.OrdinalIgnoreCase)) _ = PostCashForEditAsync(tab, stock);
                return;
            }
            string key = tab.AccountCode + "|" + stock.Symbol;
            double server = _lpServerShares.TryGetValue(key, out var sv) ? sv : 0;
            double delta = stock.Shares - server;
            if (Math.Abs(delta) < 1e-6) return;
            double price = (double)stock.Price;
            _ = PostTradeForDeltaAsync(stock, tab.AccountCode!, delta, price, $"PortfolioWatch share edit on {LpSettings.DeviceLabel}", DateTime.Now, revertOnFailure: true);
        }

        /// <summary>
        /// The cash row was edited: set that account's cash balance on the server (the figure the
        /// broker shows). Reverted locally if the server refuses.
        /// </summary>
        private async Task PostCashForEditAsync(PortfolioTabViewModel tab, Stock stock)
        {
            if (_lp == null) return;
            string account = tab.AccountCode!;
            double server = _lpServerCash.TryGetValue(account, out var sv) ? sv : 0;
            double want = Math.Round(stock.Shares, 2);
            if (Math.Abs(want - server) < 0.005) return;
            _lpPendingWrites++;
            try
            {
                using var doc = await _lp.PostCashAsync(account, want, $"PortfolioWatch cash edit on {LpSettings.DeviceLabel}");
                _lpServerCash[account] = want;
                LabyrinthParkStatus = $"Cash set {DateTime.Now:t}: {tab.Name} {want:C2}";
            }
            catch (Exception ex)
            {
                LabyrinthParkStatus = "Cash sync failed: " + ex.Message;
                _lpApplyingRemote = true;
                try { stock.Shares = server; } finally { _lpApplyingRemote = false; }
                System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
                    new ConfirmationWindow("Labyrinth Park", $"The cash balance for {tab.Name} was not accepted by Labyrinth Park and has been reverted.\n\n{ex.Message}", isAlert: true, icon: "⚠️").ShowDialog());
            }
            finally
            {
                _lpPendingWrites--;
            }
        }

        // ---------- add / remove rows → trades ----------

        private PortfolioTabViewModel? TabOwning(object? collection) =>
            Tabs.FirstOrDefault(t => !t.IsAddButton && ReferenceEquals(t.Stocks, collection));

        private bool LpLocalEditsFlow => !_lpApplyingRemote && !_isLoading && _dataLoaded && LabyrinthParkSyncEnabled && IsLabyrinthParkSignedIn;

        /// <summary>
        /// A row was deleted from a tab. If the server holds shares of it in the tab's account,
        /// that is a SELL of the whole position (otherwise the next pull would simply put the row
        /// back). Watchlist-only rows need no trade: the debounced config push drops them.
        /// </summary>
        internal void OnLocalStockRemoved(object? collection, Stock stock)
        {
            if (!LpLocalEditsFlow || stock == null) return;
            var tab = TabOwning(collection);
            if (tab == null || string.IsNullOrEmpty(tab.AccountCode)) return;
            string key = tab.AccountCode + "|" + stock.Symbol;
            if (!_lpServerShares.TryGetValue(key, out var server) || Math.Abs(server) < 1e-9) return;
            _ = SellAllOnRemoveAsync(tab, stock, server);
        }

        private async Task SellAllOnRemoveAsync(PortfolioTabViewModel tab, Stock stock, double server)
        {
            bool ok = await PostTradeForDeltaAsync(stock, tab.AccountCode!, -server, (double)stock.Price,
                $"PortfolioWatch removed position on {LpSettings.DeviceLabel}", DateTime.Now, revertOnFailure: false);
            if (ok) return;
            // The server still holds it: put the row back so the app shows the truth.
            _lpApplyingRemote = true;
            try
            {
                stock.Shares = server;
                if (!tab.Stocks.Contains(stock)) tab.Stocks.Add(stock);
            }
            finally { _lpApplyingRemote = false; }
            UpdateServiceStocks();
            CalculatePortfolioTotals();
        }

        /// <summary>
        /// A row with shares arrived in an account tab without its Shares property changing
        /// (e.g. dragged in from another tab): journal the difference versus the server.
        /// </summary>
        internal void OnLocalStockAdded(object? collection, Stock stock)
        {
            if (!LpLocalEditsFlow || stock == null || stock.Shares <= 0) return;
            if (IsCashSymbol(stock.Symbol)) return; // a cash row is a balance; the next pull sets it
            var tab = TabOwning(collection);
            if (tab == null || string.IsNullOrEmpty(tab.AccountCode)) return;
            string key = tab.AccountCode + "|" + stock.Symbol;
            double server = _lpServerShares.TryGetValue(key, out var sv) ? sv : 0;
            double delta = stock.Shares - server;
            if (Math.Abs(delta) < 1e-6) return;
            _ = PostTradeForDeltaAsync(stock, tab.AccountCode!, delta, (double)stock.Price,
                $"PortfolioWatch moved position on {LpSettings.DeviceLabel}", DateTime.Now, revertOnFailure: true);
        }

        /// <summary>Journal a trade on the server and record the resulting server share count.</summary>
        private async Task<bool> PostTradeForDeltaAsync(Stock stock, string accountCode, double delta, double price, string note, DateTime date, bool revertOnFailure)
        {
            if (_lp == null) return false;
            string key = accountCode + "|" + stock.Symbol;
            double server = _lpServerShares.TryGetValue(key, out var sv) ? sv : 0;
            if (price <= 0)
            {
                // The server requires a positive price; fall back to the last known price or refuse.
                price = stock.Price > 0 ? (double)stock.Price : 0;
                if (price <= 0)
                {
                    StatusMessage = $"Sync: no price for {stock.Symbol} yet; share change not sent";
                    if (revertOnFailure) { _lpApplyingRemote = true; try { stock.Shares = server; } finally { _lpApplyingRemote = false; } }
                    return false;
                }
            }
            _lpPendingWrites++;
            try
            {
                string action = delta > 0 ? "BUY" : "SELL";
                using var doc = await _lp.PostTradeAsync(stock.Symbol, action, Math.Round(Math.Abs(delta), 6), Math.Round(price, 4), accountCode, note, date);
                _lpServerShares[key] = server + delta;
                LabyrinthParkStatus = $"Trade sent {DateTime.Now:t}: {action} {Math.Abs(delta):0.####} {stock.Symbol}";
                return true;
            }
            catch (Exception ex)
            {
                LabyrinthParkStatus = "Trade sync failed: " + ex.Message;
                if (revertOnFailure)
                {
                    _lpApplyingRemote = true;
                    try { stock.Shares = server; } finally { _lpApplyingRemote = false; }
                }
                System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
                    new ConfirmationWindow("Labyrinth Park", $"The share change for {stock.Symbol} was not accepted by Labyrinth Park and has been reverted.\n\n{ex.Message}", isAlert: true, icon: "⚠️").ShowDialog());
                return false;
            }
            finally
            {
                _lpPendingWrites--;
            }
        }

        /// <summary>True when local holdings edits/imports must be refused because the server owns the data.</summary>
        private bool LabyrinthParkBlocksLocalImport(string what)
        {
            if (!LabyrinthParkSyncEnabled || !IsLabyrinthParkSignedIn) return false;
            new ConfirmationWindow("Labyrinth Park sync is on",
                $"{what} would overwrite holdings that now come from labyrinthpark.org. Make the change on the holdings page (or record it as a trade), or turn off Labyrinth Park sync first.",
                isAlert: true, icon: "🔒").ShowDialog();
            return true;
        }

        // ---------- desktop flags → web ----------

        private async Task PushDesktopSignalsAsync()
        {
            if (_lp == null || !_lp.HasCredentials || !LabyrinthParkSyncEnabled) return;
            try
            {
                var symbols = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                foreach (var stock in Tabs.Where(t => !t.IsAddButton).SelectMany(t => t.Stocks))
                {
                    if (string.IsNullOrEmpty(stock.Symbol) || symbols.ContainsKey(stock.Symbol)) continue;
                    var flags = new List<object>();
                    if (stock.HasEarningsFlag) flags.Add(new { kind = "earnings", emoji = stock.EarningsEmoji, strength = stock.EarningsSignalStrength * 2, color = stock.EarningsFlagColor, title = $"Earnings: {stock.EarningsStatus}", detail = stock.EarningsDate.HasValue ? $"Earnings date {stock.EarningsDate.Value:MMM d}" : "" });
                    if (stock.HasNewsFlag) flags.Add(new { kind = "news", emoji = "📰", strength = 0.0, color = "#8A8A8A", title = $"{stock.NewsItems.Count} recent headline(s)", detail = string.Join("\n", stock.NewsItems.Take(3).Select(n => "• " + n.Title)) });
                    if (stock.HasOptionsFlag) flags.Add(new { kind = "options", emoji = stock.OptionsEmoji, strength = stock.OptionsSignalStrength * 2, color = stock.SignalStrengthColor, title = "Options market structure", detail = stock.OptionsSummary });
                    if (stock.HasInsiderFlag) flags.Add(new { kind = "insider", emoji = stock.InsiderEmoji, strength = stock.InsiderSignalStrength * 2, color = stock.InsiderSignalColor, title = "Insider activity", detail = $"Net insider transactions {stock.NetInsiderTransactionValue:C0}" });
                    if (stock.HasRVolFlag) flags.Add(new { kind = "rvol", emoji = stock.RVolEmoji, strength = stock.RVolSignalStrength * 2, color = stock.RVolSignalColor, title = $"Relative volume {stock.RVOLDisplay}", detail = "High relative volume indicates institutional participation validating the price move." });
                    if (stock.HasMomentumFlag) flags.Add(new { kind = "momentum", emoji = stock.MomentumEmoji, strength = stock.MomentumSignalStrength * 2, color = stock.MomentumSignalColor, title = stock.RsiZoneText + " / " + stock.MacdStateText, detail = stock.MomentumSummary });
                    symbols[stock.Symbol] = new { flags };
                }
                using var doc = await _lp.PostDesktopSignalsAsync(new { device = LpSettings.DeviceLabel, symbols });
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("Desktop signal push failed: " + ex.Message);
            }
        }
    }
}

using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Input;
using PortfolioWatch.Models;
using PortfolioWatch.Services;
using PortfolioWatch.Views;

namespace PortfolioWatch.ViewModels
{
    /// <summary>
    /// Fully automatic Fidelity sync. The owner saves a Fidelity sign-in once (encrypted with
    /// DPAPI for this Windows user, like the Gmail App Password); on market days the app then
    /// signs in by itself in a parked browser window, reads Activity &amp; Orders and Positions,
    /// and records what is new: fills the alert emails missed (partial fills, a late email),
    /// and cash that moved without a trade (dividends, interest, transfers).
    ///
    /// Guard rails, because this is a brokerage sign-in:
    ///   - the saved sign-in is tried once per run, and never again after Fidelity turns it
    ///     down (<see cref="FidelityLoginSettings.SignInRejected"/>) until the owner re-enters it;
    ///   - the browser is kept alive between runs, overnight and at weekends too, so the session
    ///     carries over and actual sign-ins (each of which needs an authenticator code from the
    ///     owner) stay rare; out of hours it only uses the session, it never signs in;
    ///   - a security-code prompt is shown to the owner, never answered by the app; if nobody
    ///     answers within the hour, automatic runs pause for two hours instead of asking again every run;
    ///   - the app only reads Fidelity's pages. Nothing but the sign-in form is ever filled in.
    /// </summary>
    public partial class MainViewModel
    {
        private DispatcherTimer? _fidelityAutoTimer;
        private FidelitySyncWindow? _fidelityKeeper;
        private TaskCompletionSource<FidelitySyncOutcome>? _fidelityRunDone;
        private bool _fidelityAutoRunning;
        private bool _fidelityManualOpen;
        private bool _fidelityAutoRequested;
        private int _fidelityAutoTimeouts;
        private DateTime _fidelityAutoPausedUntilUtc = DateTime.MinValue;

        private FidelityLoginSettings FidelityLogin => _settingsService.CurrentSettings.FidelityLogin ??= new FidelityLoginSettings();

        public bool IsFidelityLoginSaved => !string.IsNullOrEmpty(FidelityLogin.PasswordProtected);

        public string FidelityLoginMenuHeader =>
            !IsFidelityLoginSaved ? "Fidelity sign-in for automatic sync..."
            : FidelityLogin.SignInRejected ? "Fidelity sign-in (not accepted: update it)..."
            : "Fidelity sign-in (saved, automatic sync on)...";

        public string FidelityAutoStatus => string.IsNullOrEmpty(FidelityLogin.LastStatus) ? "Automatic sync: not run yet" : "Automatic sync " + FidelityLogin.LastStatus;

        private static string FidelityAutoLogPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PortfolioWatch", "fidelity-auto.log");

        /// <summary>What the automatic sync did, for diagnosis. Never contains the sign-in.</summary>
        private static void FidelityAutoLog(string line)
        {
            try
            {
                var file = new FileInfo(FidelityAutoLogPath);
                if (file.Exists && file.Length > 512 * 1024)
                {
                    var keep = File.ReadAllLines(file.FullName);
                    File.WriteAllLines(file.FullName, keep.Skip(keep.Length / 2));
                }
                File.AppendAllText(FidelityAutoLogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}{Environment.NewLine}");
            }
            catch { }
        }

        /// <summary>The saved sign-in, or null when there is none or Fidelity has turned it down.</summary>
        private FidelityAutoLogin? SavedFidelityLogin()
        {
            var fl = FidelityLogin;
            if (fl.SignInRejected) return null;
            string password = FidelityMailService.Unprotect(fl.PasswordProtected);
            if (string.IsNullOrEmpty(password)) return null;
            return new FidelityAutoLogin { Username = FidelityMailService.Unprotect(fl.UsernameProtected), Password = password };
        }

        [RelayCommand]
        private void SetupFidelityLogin()
        {
            var fl = FidelityLogin;
            fl.Prompted = true;
            string note = fl.SignInRejected ? "Fidelity did not accept the saved sign-in, so automatic sign-in is off. Type the current password to turn it back on." : string.Empty;
            var window = new FidelityLoginWindow(FidelityMailService.Unprotect(fl.UsernameProtected), IsFidelityLoginSaved, note);
            bool saved = false;
            if (ShowDialog(window) == true)
            {
                if (window.Result == FidelityLoginResult.Removed)
                {
                    fl.UsernameProtected = string.Empty;
                    fl.PasswordProtected = string.Empty;
                    fl.SignInRejected = false;
                    fl.LastStatus = string.Empty;
                    FidelityAutoLog("saved sign-in removed");
                    CloseFidelityKeeper();
                }
                else if (window.Result == FidelityLoginResult.Saved)
                {
                    fl.UsernameProtected = FidelityMailService.Protect(window.Username);
                    fl.PasswordProtected = FidelityMailService.Protect(window.Password);
                    fl.SignInRejected = false;
                    fl.UnconfirmedSignIns = 0;
                    fl.LastStatus = "starting";
                    _fidelityAutoPausedUntilUtc = DateTime.MinValue;
                    _fidelityAutoRequested = true;
                    saved = true;
                    FidelityAutoLog("sign-in saved");
                }
            }
            OnPropertyChanged(nameof(IsFidelityLoginSaved));
            OnPropertyChanged(nameof(FidelityLoginMenuHeader));
            OnPropertyChanged(nameof(FidelityAutoStatus));
            SaveStocks();
            if (saved) _ = FidelityAutoTickAsync();
        }

        private void StartFidelityAutoSync()
        {
            if (_fidelityAutoTimer != null) return;
            _fidelityAutoTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
            _fidelityAutoTimer.Tick += async (s, e) => await FidelityAutoTickAsync();
            _fidelityAutoTimer.Start();

            // Asked for once, the first time this version runs; afterwards it lives in the menu.
            // Only where the sync it feeds is in use: the saved sign-in does nothing without it.
            if (!IsFidelityLoginSaved && !FidelityLogin.Prompted && LabyrinthParkSyncEnabled && IsLabyrinthParkSignedIn)
            {
                var ask = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
                ask.Tick += (s, e) =>
                {
                    ask.Stop();
                    if (!IsFidelityLoginSaved && !FidelityLogin.Prompted && LabyrinthParkSyncEnabled && IsLabyrinthParkSignedIn) SetupFidelityLogin();
                };
                ask.Start();
            }
        }

        /// <summary>
        /// How often to look, by New York time: every 15 minutes from 9:00 to 16:30 on
        /// weekdays (short enough that the Fidelity session normally survives from one run to
        /// the next), hourly until 20:15 for after-hours fills and the day's final cash, and
        /// not at all overnight or at weekends.
        /// </summary>
        private static TimeSpan? FidelityAutoInterval(DateTime utcNow)
        {
            DateTime et;
            try { et = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc), TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time")); }
            catch { et = utcNow.AddHours(-5); }
            if (et.DayOfWeek == DayOfWeek.Saturday || et.DayOfWeek == DayOfWeek.Sunday) return null;
            int minute = et.Hour * 60 + et.Minute;
            if (minute >= 9 * 60 && minute < 16 * 60 + 30) return TimeSpan.FromMinutes(15);
            if (minute >= 16 * 60 + 30 && minute < 20 * 60 + 15) return TimeSpan.FromMinutes(60);
            return null;
        }

        /// <summary>Run now, outside the schedule (a partial fill or an unreadable alert email).</summary>
        private void RequestFidelityAutoSync()
        {
            if (SavedFidelityLogin() == null) return;
            _fidelityAutoRequested = true;
            _ = FidelityAutoTickAsync();
        }

        private void CloseFidelityKeeper()
        {
            var keeper = _fidelityKeeper;
            _fidelityKeeper = null;
            try { keeper?.Close(); } catch { }
        }

        private async Task FidelityAutoTickAsync()
        {
            if (_fidelityAutoRunning || _fidelityManualOpen) return;
            var fl = FidelityLogin;
            DateTime now = DateTime.UtcNow;
            TimeSpan? interval = FidelityAutoInterval(now);
            bool able = IsFidelityLoginSaved && !fl.SignInRejected && _lp != null && LabyrinthParkSyncEnabled && IsLabyrinthParkSignedIn;
            bool requested = _fidelityAutoRequested;
            bool due = interval.HasValue && now - fl.LastRunUtc >= interval.Value && now >= _fidelityAutoPausedUntilUtc;
            // Out of hours (nights, weekends): Fidelity asks for an authenticator code at every
            // new sign-in, so the session in the parked browser is worth keeping. As long as that
            // browser is still alive it is used every 20 minutes, which keeps the session from
            // idling out and picks up after-hours fills; it never signs in again by itself.
            bool keepAlive = !interval.HasValue && _fidelityKeeper != null && now - fl.LastRunUtc >= TimeSpan.FromMinutes(20);
            if (!able || !(requested || due || keepAlive)) return;
            _fidelityAutoRequested = false;
            bool signInAllowed = requested || due;
            await RunFidelityAutoSyncAsync(requested ? "requested" : due ? "scheduled" : "keep-alive", signInAllowed);
        }

        private async Task RunFidelityAutoSyncAsync(string reason, bool signInAllowed = true)
        {
            var saved = SavedFidelityLogin();
            if (saved == null || _lp == null) return;
            _fidelityAutoRunning = true;
            var fl = FidelityLogin;
            fl.LastRunUtc = DateTime.UtcNow;
            FidelityAutoLog($"--- run ({reason}) ---");
            var session = new FidelitySyncSession(_lp, FidelityAccountMap(), FidelityAccountName, LpSettings.DeviceLabel);
            var done = new TaskCompletionSource<FidelitySyncOutcome>();
            _fidelityRunDone = done;
            try
            {
                FidelitySyncWindow window;
                if (_fidelityKeeper == null)
                {
                    window = new FidelitySyncWindow(session, saved, unattended: true, log: FidelityAutoLog);
                    var w = window;
                    w.RunFinished += outcome => _fidelityRunDone?.TrySetResult(outcome);
                    w.NeedsPerson += message => App.CurrentApp.ShowNotification("Fidelity needs you for a moment", message, true);
                    w.Closed += (_, _) =>
                    {
                        if (!ReferenceEquals(_fidelityKeeper, w)) return;
                        _fidelityKeeper = null;
                        _fidelityRunDone?.TrySetResult(w.Outcome);
                    };
                    _fidelityKeeper = w;
                    w.Show();
                }
                else
                {
                    window = _fidelityKeeper;
                    window.Begin(session, saved, signInAllowed);
                }

                var result = await done.Task;
                string summary;
                switch (result)
                {
                    case FidelitySyncOutcome.Completed:
                        _fidelityAutoTimeouts = 0;
                        if (session.AppliedAnything)
                        {
                            await PullFromLabyrinthParkAsync(manual: false);
                            await RetireConfirmationsAlreadyJournaledAsync();
                            summary = "recorded " + string.Join("; ", session.AppliedSummaries.Take(4)) + (session.AppliedSummaries.Count > 4 ? $" +{session.AppliedSummaries.Count - 4} more" : "");
                            StatusMessage = "Fidelity sync: " + summary;
                            bool priv = Helpers.PrivacyMode.Instance.IsPrivate;
                            App.CurrentApp.ShowNotification(
                                $"Fidelity: {session.AppliedTrades + session.AppliedCash} change{(session.AppliedTrades + session.AppliedCash == 1 ? "" : "s")} recorded",
                                priv ? "Holdings were brought in line with Fidelity." : string.Join("\n", session.AppliedSummaries.Take(5)),
                                false, () => RequestShowAndPin?.Invoke(this, EventArgs.Empty));
                        }
                        else summary = session.Status;
                        break;
                    case FidelitySyncOutcome.SignInRejected:
                        fl.SignInRejected = true;
                        summary = "Fidelity did not accept the saved sign-in. Automatic sign-in is off until you update it.";
                        App.CurrentApp.ShowNotification("Fidelity sign-in not accepted", "Automatic sign-in is off so the account cannot get locked. Update the saved sign-in to turn it back on.", true, () => SetupFidelityLogin());
                        break;
                    case FidelitySyncOutcome.SignInUnconfirmed:
                        if (++fl.UnconfirmedSignIns >= 2)
                        {
                            fl.SignInRejected = true;
                            summary = "Fidelity did not let the saved sign-in through twice in a row. Automatic sign-in is off until you update it.";
                            App.CurrentApp.ShowNotification("Fidelity sign-in is not getting through", "Automatic sign-in is off so the account cannot get locked. Check the saved sign-in, or use Sync from Fidelity now.", true, () => SetupFidelityLogin());
                        }
                        else
                        {
                            _fidelityAutoPausedUntilUtc = DateTime.UtcNow.AddHours(1);
                            summary = "Fidelity did not answer the sign-in. One more try in an hour.";
                        }
                        break;
                    case FidelitySyncOutcome.NeedsPerson:
                    case FidelitySyncOutcome.Closed:
                        _fidelityAutoPausedUntilUtc = DateTime.UtcNow.AddHours(2);
                        summary = "Fidelity asked for something only you can give (a security code). Paused for two hours; \"Sync from Fidelity now\" resumes it.";
                        break;
                    case FidelitySyncOutcome.SessionEnded:
                        summary = "The Fidelity session ended. It signs in again in market hours.";
                        CloseFidelityKeeper();
                        break;
                    case FidelitySyncOutcome.TimedOut:
                        summary = "Fidelity did not load in time. It will be tried again.";
                        if (++_fidelityAutoTimeouts >= 2) { _fidelityAutoTimeouts = 0; CloseFidelityKeeper(); } // start from a fresh browser
                        break;
                    default:
                        summary = string.IsNullOrEmpty(session.Status) ? "The browser could not start." : session.Status;
                        break;
                }
                if (window.SignedInWithSavedLogin) fl.UnconfirmedSignIns = 0;
                fl.LastStatus = $"{DateTime.Now:t}: {summary}";
                FidelityAutoLog($"outcome {result}: {summary}");
            }
            catch (Exception ex)
            {
                fl.LastStatus = $"{DateTime.Now:t}: failed ({ex.Message})";
                FidelityAutoLog("run failed: " + ex.Message);
            }
            finally
            {
                _fidelityAutoRunning = false;
                _fidelityRunDone = null;
                OnPropertyChanged(nameof(FidelityLoginMenuHeader));
                OnPropertyChanged(nameof(FidelityAutoStatus));
                SaveStocks();
            }
        }
    }
}

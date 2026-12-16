using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using PortfolioWatch.Models;

namespace PortfolioWatch.Views
{
    /// <summary>The owner's saved Fidelity sign-in, handed to the window for one run. Never logged.</summary>
    public sealed class FidelityAutoLogin
    {
        public string Username { get; init; } = string.Empty;
        public string Password { get; init; } = string.Empty;
    }

    public enum FidelitySyncOutcome
    {
        None,
        /// <summary>The pages were read and anything new was recorded.</summary>
        Completed,
        /// <summary>The window was closed by hand before it finished.</summary>
        Closed,
        /// <summary>Fidelity did not accept the saved sign-in. Do not try it again.</summary>
        SignInRejected,
        /// <summary>The sign-in was sent but Fidelity neither let it in nor said it was wrong (a hiccup, or a wording this app does not know).</summary>
        SignInUnconfirmed,
        /// <summary>Fidelity asked for something only a person can give (a security code) and nobody did.</summary>
        NeedsPerson,
        /// <summary>A keep-alive run found the session gone. It does not sign in again (that would ask for a code at night).</summary>
        SessionEnded,
        TimedOut,
        BrowserFailed,
    }

    /// <summary>
    /// Fidelity's own website in this app's private WebView2 profile. It READS two pages once
    /// they are showing:
    ///   1. Activity &amp; Orders: the page text, which lists every filled order with account,
    ///      share count, fill price and amount the moment it fills.
    ///   2. Positions: the grid rows, for each account's share counts and cash.
    /// Both go to the <see cref="FidelitySyncSession"/>, which asks labyrinthpark.org what is
    /// new.
    ///
    /// The only thing this code ever types or submits on Fidelity is the sign-in form, and
    /// only when the owner has saved a sign-in for that purpose (<see cref="FidelityAutoLogin"/>).
    /// It tries the saved sign-in ONCE per run and never again after Fidelity turns it down,
    /// so a stale password cannot lock the account. Nothing else is clicked: no trades, no
    /// settings, no security prompts (those are shown to the owner instead).
    ///
    /// Two ways to run:
    ///   - by hand (menu → Sync from Fidelity now): a normal dialog that lists what it found;
    ///   - unattended: the same window parked off screen. It signs in, reads, records what is
    ///     new and reports <see cref="RunFinished"/>. It is kept alive between runs so the
    ///     Fidelity session carries over and sign-ins stay rare. If Fidelity wants a person
    ///     (security code) the window comes on screen.
    /// </summary>
    public partial class FidelitySyncWindow : Window
    {
        private const string ActivityUrl = "https://digital.fidelity.com/ftgw/digital/portfolio/activity";
        private const string PositionsUrl = "https://digital.fidelity.com/ftgw/digital/portfolio/positions";

        // Sign-in page (verified against the live page 2026-12-03, /prgw/digital/signin/retail):
        // input#dom-username-input on a browser Fidelity has not seen, select#dom-select-username
        // once it remembers the username, input#dom-pswd-input, button#dom-login-button.
        private const string UserField = "document.querySelector('#dom-username-input')";
        private const string PasswordField = "(document.querySelector('#dom-pswd-input')||document.querySelector('input[type=password]'))";

        // Runs in the page. Returns a JSON string: which page this is, whether it has finished
        // rendering, and the data. It anchors on words and grid column ids, not layout
        // (verified against the live pages 2026-12-01).
        private const string ProbeScript = @"(function(){try{var d=document,b=d.body,t=b?b.innerText:'',p=location.pathname,vis=function(e){return !!(e&&(e.offsetWidth||e.offsetHeight));},pw=d.querySelector('#dom-pswd-input')||d.querySelector('input[type=password]'),ui=d.querySelector('#dom-username-input'),us=d.querySelector('#dom-select-username'),lb=d.querySelector('#dom-login-button'),h=t.slice(0,6000),o={path:p,login:!!pw||/login|signin/i.test(p),len:t.length,page:'',ready:false};o.pwd=vis(pw);o.plen=pw?pw.value.length:0;o.user=vis(ui)?'input':(vis(us)?'select':'');o.btn=vis(lb)&&!lb.disabled;o.err=o.pwd&&/(do(es)?\s?n.t match|incorrect|not recogni[sz]ed|unable to (log|sign)|try again|locked|too many)/i.test(h);o.blocked=o.pwd&&/(can.t complete this action|unable to process|temporarily unavailable|technical (issue|difficult)|something went wrong)/i.test(h);o.challenge=!o.pwd&&/(security code|verification code|one.time (pass)?code|verify (it.s|that it.s|your identity)|authenticator|sent (you )?a (push |text )?(notification|message|code)|approve (the|this) (request|notification)|don.t ask me again|text me|call me)/i.test(h);o.head=h.slice(0,300).replace(/\s+/g,' ');o.vis=d.visibilityState;if(!window.__pwR){window.__pwR=1;(function f(){window.__pwR++;requestAnimationFrame(f);})();}o.raf=window.__pwR;if(/portfolio\/activity/.test(p)){o.page='activity';o.a1=/Activity\s*(&|and)\s*Orders/i.test(t);o.a2=/Date\s+(Account\s+)?Description/.test(t);o.a3=/[A-Z][a-z]{2}-\d{2}-\d{4}/.test(t)||/no (recent |open |pending )?(orders|activity|results)/i.test(t);o.ready=o.a1&&(o.a2||o.a3);var i=t.search(/Activity and Orders/i);o.text=(i>=0?t.slice(i):t).slice(0,200000);o.snip=o.text.slice(0,400).replace(/\s+/g,' ');}else if(/portfolio\/positions/.test(p)){o.page='positions';var m={};d.querySelectorAll('.ag-row').forEach(function(r){var k=r.getAttribute('row-index');if(k===null)return;var x=m[k]||(m[k]={});r.querySelectorAll('[col-id]').forEach(function(c){var id=c.getAttribute('col-id');if(id==='sym'||id==='qty'||id==='curVal'||id==='cstBasTot')x[id]=c.innerText.trim().replace(/\s*\n\s*/g,' | ');});});var ks=Object.keys(m).sort(function(a,b){return a-b;});o.rows=ks.map(function(k){return m[k];});o.ready=o.rows.some(function(r){return /^Grand total|^Account total/.test(r.sym||'');});}return JSON.stringify(o);}catch(e){return JSON.stringify({error:String(e)});}})()";

        private FidelitySyncSession _session;
        private FidelityAutoLogin? _login;
        // False on the overnight keep-alive runs: use the session if it is still there, but
        // never sign in or ask for anything (Fidelity wants an authenticator code at every
        // new sign-in, and that prompt belongs in the morning, not at 3 a.m.).
        private bool _signInAllowed = true;
        private readonly bool _unattended;
        private readonly Action<string>? _log;
        private readonly DispatcherTimer _poll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        private bool _polling;
        private bool _finished;
        private bool _ready;                 // browser created
        private string _phase = "activity";
        private string _ordersText = string.Empty;
        private int _lastSize = -1;
        private int _stable;
        private DateTime _phaseStarted = DateTime.UtcNow;
        private DateTime _lastNavigate = DateTime.MinValue;
        private DateTime _runStarted = DateTime.UtcNow;

        // sign-in
        private int _loginSeen;
        private bool _loginSubmitted;
        private bool _loginRetriedClick;
        private bool _loginGaveUp;
        private DateTime _loginSubmittedAt;
        private DateTime _strayPageSince = DateTime.MinValue;
        private bool _rememberTicked;
        private int _rememberTries;

        // unattended
        private bool _surfaced;
        private DateTime _surfacedAt;
        private string _lastState = string.Empty;
        private string _lastDiag = string.Empty;
        private int _pollCount;

        public static string UserDataFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PortfolioWatch", "webview2-fidelity");

        public FidelitySyncOutcome Outcome { get; private set; } = FidelitySyncOutcome.None;
        /// <summary>Fidelity turned the saved sign-in down during this run.</summary>
        public bool SignInRejected { get; private set; }
        /// <summary>The saved sign-in was sent and Fidelity gave no clear answer.</summary>
        public bool SubmitUnconfirmed { get; private set; }
        /// <summary>This run got in with the saved sign-in.</summary>
        public bool SignedInWithSavedLogin { get; private set; }
        /// <summary>Fidelity showed a security-code step during this run.</summary>
        public bool ChallengeSeen { get; private set; }
        /// <summary>The orders page was reached and read during this run.</summary>
        public bool ReadOrders { get; private set; }

        /// <summary>Unattended only: a run ended (the window stays alive for the next one).</summary>
        public event Action<FidelitySyncOutcome>? RunFinished;
        /// <summary>Unattended only: the window came on screen because Fidelity wants a person.</summary>
        public event Action<string>? NeedsPerson;

        public FidelitySyncWindow(FidelitySyncSession session, FidelityAutoLogin? login = null, bool unattended = false, Action<string>? log = null)
        {
            InitializeComponent();
            _session = session;
            _login = login;
            _unattended = unattended;
            _log = log;
            DataContext = session;
            if (unattended)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Park();
                ShowInTaskbar = false;
                ShowActivated = false;
                SourceInitialized += (_, _) => SetToolWindow(true);
                // An unattended run finishes by itself; a "read now" button only invites a click that skips the positions check.
                UseNowButton.Visibility = Visibility.Collapsed;
            }
            if (login != null)
                FootNote.Text = "Portfolio Watch signs in with the Fidelity sign-in you saved (kept encrypted on this PC), then only reads the Activity & Orders and Positions pages.";
            _poll.Tick += async (_, _) => await PollAsync();
            Loaded += async (_, _) => await InitAsync();
            Closed += (_, _) =>
            {
                _poll.Stop();
                if (Outcome == FidelitySyncOutcome.None) Outcome = FidelitySyncOutcome.Closed;
                try { Web.Dispose(); } catch { }
            };
        }

        private void Log(string line)
        {
            try { _log?.Invoke(line); } catch { }
        }

        private async Task InitAsync()
        {
            try
            {
                Directory.CreateDirectory(UserDataFolder);
                // The same options for every window on this profile (they share one browser
                // process). Occlusion tracking is off so a page in the parked, off-screen
                // window keeps running at full speed.
                var options = new CoreWebView2EnvironmentOptions("--disable-features=CalculateNativeWinOcclusion");
                var env = await CoreWebView2Environment.CreateAsync(null, UserDataFolder, options);
                await Web.EnsureCoreWebView2Async(env);
                var core = Web.CoreWebView2;
                // This profile exists only for Fidelity; letting it remember the sign-in is the point.
                core.Settings.IsPasswordAutosaveEnabled = true;
                core.Settings.IsGeneralAutofillEnabled = true;
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.IsStatusBarEnabled = false;
                core.NewWindowRequested += (s, e) =>
                {
                    e.Handled = true;
                    try { core.Navigate(e.Uri); } catch { }
                };
                await RestoreSessionAsync(core);
                _ready = true;
                _runStarted = DateTime.UtcNow;
                Navigate(ActivityUrl);
                _session.Status = "Opening Fidelity's Activity & Orders page…";
                _poll.Start();
            }
            catch (Exception ex)
            {
                _session.Status = "The embedded browser (Microsoft Edge WebView2) could not start: " + ex.Message;
                Log("browser failed: " + ex.Message);
                if (_unattended) { Outcome = FidelitySyncOutcome.BrowserFailed; Close(); }
            }
        }

        // ---------- carrying the signed-in session across an app restart ----------
        //
        // Fidelity asks for an authenticator code at every new sign-in, and the signed-in
        // session lives in cookies the browser keeps only in memory, so restarting the app
        // (an update, a reboot of the app) used to cost the owner a code each time. After each
        // successful run the session cookies are therefore written to disk, encrypted for this
        // Windows user exactly like the saved sign-in, and put back when the browser next
        // starts, if that is soon enough for Fidelity still to honour them. One use only.

        private static string SessionPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PortfolioWatch", "fidelity-session.dat");
        private static readonly TimeSpan SessionMaxAge = TimeSpan.FromMinutes(40);

        private sealed class SavedCookie
        {
            public string Name { get; set; } = string.Empty;
            public string Value { get; set; } = string.Empty;
            public string Domain { get; set; } = string.Empty;
            public string Path { get; set; } = "/";
            public bool HttpOnly { get; set; }
            public bool Secure { get; set; }
            public int SameSite { get; set; }
        }

        private async Task SaveSessionAsync()
        {
            try
            {
                var core = Web.CoreWebView2;
                if (core == null) return;
                var all = await core.CookieManager.GetCookiesAsync(null);
                var keep = new System.Collections.Generic.List<SavedCookie>();
                foreach (var c in all)
                {
                    if (!c.IsSession) continue; // the long-lived ones are already on disk in the profile
                    string domain = c.Domain ?? string.Empty;
                    if (!domain.TrimStart('.').EndsWith("fidelity.com", StringComparison.OrdinalIgnoreCase)) continue;
                    keep.Add(new SavedCookie { Name = c.Name, Value = c.Value, Domain = domain, Path = c.Path, HttpOnly = c.IsHttpOnly, Secure = c.IsSecure, SameSite = (int)c.SameSite });
                }
                if (keep.Count == 0) return;
                File.WriteAllText(SessionPath, Services.FidelityMailService.Protect(JsonSerializer.Serialize(keep)));
            }
            catch (Exception ex)
            {
                Log("could not save the session: " + ex.Message);
            }
        }

        private async Task RestoreSessionAsync(CoreWebView2 core)
        {
            try
            {
                var file = new FileInfo(SessionPath);
                if (!file.Exists) return;
                bool fresh = DateTime.UtcNow - file.LastWriteTimeUtc <= SessionMaxAge;
                string packed = fresh ? File.ReadAllText(file.FullName) : string.Empty;
                try { file.Delete(); } catch { }
                if (!fresh) { Log("saved session too old to use"); return; }
                string json = Services.FidelityMailService.Unprotect(packed);
                if (string.IsNullOrEmpty(json)) return;
                var cookies = JsonSerializer.Deserialize<System.Collections.Generic.List<SavedCookie>>(json);
                if (cookies == null) return;
                foreach (var c in cookies)
                {
                    var cookie = core.CookieManager.CreateCookie(c.Name, c.Value, c.Domain, c.Path);
                    cookie.IsHttpOnly = c.HttpOnly;
                    cookie.IsSecure = c.Secure;
                    cookie.SameSite = (CoreWebView2CookieSameSiteKind)c.SameSite;
                    core.CookieManager.AddOrUpdateCookie(cookie);
                }
                Log($"session from before the restart put back ({cookies.Count} cookies)");
                await Task.Delay(150);
            }
            catch (Exception ex)
            {
                Log("could not restore the session: " + ex.Message);
            }
        }

        /// <summary>Unattended: start another run in the same (still signed-in) browser.</summary>
        public void Begin(FidelitySyncSession session, FidelityAutoLogin? login, bool signInAllowed = true)
        {
            _session = session;
            _login = login;
            _signInAllowed = signInAllowed;
            DataContext = session;
            _finished = false;
            _phase = "activity";
            _ordersText = string.Empty;
            _stable = 0; _lastSize = -1;
            _phaseStarted = _runStarted = DateTime.UtcNow;
            _loginSeen = 0; _loginSubmitted = false; _loginRetriedClick = false; _loginGaveUp = false;
            _strayPageSince = DateTime.MinValue;
            _rememberTicked = false; _rememberTries = 0;
            _lastState = string.Empty;
            _lastDiag = string.Empty;
            Outcome = FidelitySyncOutcome.None;
            SignInRejected = false; SubmitUnconfirmed = false; SignedInWithSavedLogin = false; ChallengeSeen = false; ReadOrders = false;
            if (!_ready) return; // still starting: InitAsync navigates
            _session.Status = "Opening Fidelity's Activity & Orders page…";
            Navigate(ActivityUrl);
            _poll.Start();
        }

        private void Navigate(string url)
        {
            _lastNavigate = DateTime.UtcNow;
            try { Web.CoreWebView2?.Navigate(url); } catch { }
        }

        private static bool IsFidelity(string? source)
        {
            if (!Uri.TryCreate(source, UriKind.Absolute, out var uri)) return false;
            return uri.Scheme == Uri.UriSchemeHttps && (uri.Host.Equals("fidelity.com", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith(".fidelity.com", StringComparison.OrdinalIgnoreCase));
        }

        private async Task<JsonDocument?> ProbeAsync()
        {
            var core = Web.CoreWebView2;
            if (core == null || !IsFidelity(core.Source)) return null;
            // ExecuteScriptAsync returns the result JSON-encoded; the script itself returns a JSON string.
            string raw = await core.ExecuteScriptAsync(ProbeScript);
            string? inner = JsonSerializer.Deserialize<string>(raw);
            return string.IsNullOrEmpty(inner) ? null : JsonDocument.Parse(inner);
        }

        private static bool B(JsonElement r, string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
        private static string S(JsonElement r, string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : string.Empty;
        private static int I(JsonElement r, string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;

        private async Task PollAsync()
        {
            if (_polling || _finished) return;
            if (_unattended)
            {
                // Never sit forever: a hidden run that gets nowhere ends, and a window that
                // came on screen for a security code does not wait all day.
                if (!_surfaced && (DateTime.UtcNow - _runStarted).TotalSeconds > 150) { Log("timed out in phase " + _phase + " | " + _lastDiag); EndRun(FidelitySyncOutcome.TimedOut); return; }
                // An authenticator code costs nothing to wait for, so the prompt stays up a good
                // while: a toast is easy to miss, a window on the screen is not.
                if (_surfaced && (DateTime.UtcNow - _surfacedAt).TotalMinutes > 60) { Log("nobody answered Fidelity's prompt"); EndRun(FidelitySyncOutcome.NeedsPerson); return; }
            }
            if (!_session.IsBrowsing) return;
            _polling = true;
            try
            {
                using var doc = await ProbeAsync();
                if (doc == null) return;
                var r = doc.RootElement;
                bool login = B(r, "login");
                string page = S(r, "page");
                bool ready = B(r, "ready");
                bool challenge = B(r, "challenge");
                string path = S(r, "path");
                bool settled = (DateTime.UtcNow - _lastNavigate).TotalSeconds > 4;

                string state = $"{path} page={page} ready={ready} login={login} user={S(r, "user")} pwd={B(r, "pwd")} btn={B(r, "btn")} challenge={challenge} err={B(r, "err")}";
                if (state != _lastState) { _lastState = state; Log(state); }
                _lastDiag = $"len={I(r, "len")} vis={S(r, "vis")} raf={I(r, "raf")} a1={B(r, "a1")} a2={B(r, "a2")} a3={B(r, "a3")} stable={_stable} snip=[{S(r, "snip")}]";
                if (_unattended && !_surfaced && ++_pollCount % 10 == 0) Log("diag " + _lastDiag);

                if (login)
                {
                    _stable = 0; _lastSize = -1;
                    _phaseStarted = DateTime.UtcNow;
                    await HandleSignInAsync(r);
                    return;
                }

                if (_loginSubmitted && !_loginGaveUp && !SignedInWithSavedLogin && path.StartsWith("/ftgw/digital/portfolio", StringComparison.OrdinalIgnoreCase))
                {
                    SignedInWithSavedLogin = true;
                    Log("signed in with the saved sign-in");
                }

                if (_phase == "activity")
                {
                    if (page != "activity")
                    {
                        // After signing in Fidelity may land on another portfolio tab (Summary).
                        // Anywhere else (a security check, a notice) is left alone so nothing
                        // the user is in the middle of gets interrupted.
                        if (settled && path.StartsWith("/ftgw/digital/portfolio", StringComparison.OrdinalIgnoreCase)) { _strayPageSince = DateTime.MinValue; Navigate(ActivityUrl); }
                        else if (settled)
                        {
                            _session.Status = "When Fidelity has finished signing you in, open Accounts & Trade → Portfolio → Activity & Orders.";
                            if (_strayPageSince == DateTime.MinValue) _strayPageSince = DateTime.UtcNow;
                            if (challenge) { ChallengeSeen = true; Surface(ChallengeText, r); await TickRememberDeviceAsync(); }
                            else if ((DateTime.UtcNow - _strayPageSince).TotalSeconds > 25) Surface("Fidelity is showing a page Portfolio Watch does not know. Deal with it below; the sync carries on by itself afterwards.", r);
                        }
                        return;
                    }
                    _strayPageSince = DateTime.MinValue;
                    _session.Status = "Reading Activity & Orders…";
                    if (!ready) { _stable = 0; return; }
                    int size = I(r, "len");
                    if (size == _lastSize) _stable++; else { _stable = 0; _lastSize = size; }
                    if (_stable < 2) return; // same content on three looks: the list has finished loading
                    _ordersText = S(r, "text");
                    ReadOrders = true;
                    _phase = "positions";
                    _stable = 0; _lastSize = -1;
                    _phaseStarted = DateTime.UtcNow;
                    _session.Status = "Orders read. Checking positions and cash…";
                    Navigate(PositionsUrl);
                    return;
                }

                // Positions are a bonus (cash and share-count check): never hold the orders hostage to them.
                if ((DateTime.UtcNow - _phaseStarted).TotalSeconds > 30) { Log("positions not read in time; orders only"); await FinishAsync(null); return; }
                if (page != "positions") { if (settled) Navigate(PositionsUrl); return; }
                if (!ready || !r.TryGetProperty("rows", out var rows) || rows.ValueKind != JsonValueKind.Array) { _stable = 0; return; }
                int count = rows.GetArrayLength();
                if (count == _lastSize) _stable++; else { _stable = 0; _lastSize = count; }
                if (_stable < 2) return;
                await FinishAsync(rows.Clone());
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("Fidelity probe failed: " + ex.Message);
                Log("probe failed: " + ex.Message);
            }
            finally
            {
                _polling = false;
            }
        }

        // ---------- sign-in ----------

        private const string ChallengeText = "Fidelity is asking for a security code. Enter it below and tick \"Remember this device\"; after that the sync signs in by itself.";
        private const string ManualSignInText = "Sign in to Fidelity below. Once you are in, this window reads your recent orders and closes the browser by itself.";

        private async Task HandleSignInAsync(JsonElement r)
        {
            bool pwd = B(r, "pwd"), btn = B(r, "btn"), challenge = B(r, "challenge"), err = B(r, "err");

            if (_unattended && !_signInAllowed)
            {
                Log("the Fidelity session has ended; it signs in again in market hours");
                EndRun(FidelitySyncOutcome.SessionEnded);
                return;
            }

            if (challenge) { ChallengeSeen = true; Surface(ChallengeText, r); await TickRememberDeviceAsync(); return; }

            if (_login == null || _loginGaveUp)
            {
                if (_unattended) Surface(ManualSignInText, r); else _session.Status = ManualSignInText;
                return;
            }

            if (!_loginSubmitted)
            {
                if (!pwd || !btn)
                {
                    _loginSeen = 0;
                    if ((DateTime.UtcNow - _lastNavigate).TotalSeconds > 25) { _loginGaveUp = true; Log("sign-in form not found"); Surface("Fidelity's sign-in page does not look the way Portfolio Watch expects. Sign in below; the sync carries on by itself.", r); }
                    return;
                }
                if (++_loginSeen < 3) { _session.Status = "Signing in to Fidelity…"; return; } // let the form finish wiring itself up
                await SubmitSignInAsync(S(r, "user"), r);
                return;
            }

            double since = (DateTime.UtcNow - _loginSubmittedAt).TotalSeconds;
            if (pwd && since > 2 && B(r, "blocked")) { UnconfirmedSignIn("Fidelity said it could not complete the sign-in right now", r); return; }
            if (pwd && err && since > 2) { RejectSignIn("Fidelity said the sign-in was wrong"); return; }
            if (pwd && since > 6 && !_loginRetriedClick && btn && I(r, "plen") > 0)
            {
                // The form is still sitting there filled in and Fidelity has said nothing:
                // the Enter key did not submit it. Press the button once.
                _loginRetriedClick = true;
                _loginSubmittedAt = DateTime.UtcNow;
                Log("form still filled; pressing Log in");
                try { await Web.CoreWebView2.ExecuteScriptAsync("(function(){var b=document.querySelector('#dom-login-button');if(b)b.click();})()"); } catch { }
                return;
            }
            if (pwd && since > 25) { UnconfirmedSignIn("the sign-in page was still showing 25 s after submitting", r); return; }
            _session.Status = "Signing in to Fidelity…";
        }

        /// <summary>
        /// On Fidelity's security-code screen, pre-tick "Remember this device" when a sign-in
        /// is saved: without it Fidelity asks for a code at every sign-in and nothing can run
        /// unattended. The owner sees the tick before pressing Continue and can clear it; the
        /// code itself is never entered by the app.
        /// </summary>
        private async Task TickRememberDeviceAsync()
        {
            if (_login == null || _rememberTicked || _rememberTries >= 8) return;
            _rememberTries++;
            try
            {
                string result = await EvalAsync("(function(){var c=Array.prototype.slice.call(document.querySelectorAll('input[type=checkbox]'));for(var i=0;i<c.length;i++){var e=c[i],l=((e.labels&&e.labels[0])?e.labels[0].innerText:'')+' '+(e.getAttribute('aria-label')||'')+' '+((e.closest('label')||e.parentElement||{}).innerText||'');if(/remember this device|don.t ask me again/i.test(l)){if(!e.checked)e.click();return e.checked?'on':'off';}}return 'none';})()");
                if (result == "on") { _rememberTicked = true; Log("\"Remember this device\" is ticked"); }
                else if (_rememberTries == 8) Log("could not tick \"Remember this device\" (" + result + ")");
            }
            catch { }
        }

        private void RejectSignIn(string why)
        {
            SignInRejected = true;
            _loginGaveUp = true;
            Log("sign-in rejected: " + why);
            if (_unattended) { EndRun(FidelitySyncOutcome.SignInRejected); return; }
            _session.Status = "Fidelity did not accept the saved sign-in, so it will not be tried again. Sign in below, then update it under Fidelity trade sync → Fidelity sign-in.";
        }

        /// <summary>
        /// Sent, but no clear answer. Not counted as "wrong password" straight away (it may be
        /// a hiccup on Fidelity's side), but not shrugged off either: the caller counts these
        /// and stops after two in a row, so an unrecognised "wrong password" page still cannot
        /// lead to a locked account.
        /// </summary>
        private void UnconfirmedSignIn(string why, JsonElement r)
        {
            SubmitUnconfirmed = true;
            _loginGaveUp = true;
            Log("sign-in unconfirmed: " + why + " [page says: " + S(r, "head") + "]");
            if (_unattended) { EndRun(FidelitySyncOutcome.SignInUnconfirmed); return; }
            _session.Status = "Fidelity did not let the saved sign-in through this time. Sign in below; the sync carries on by itself.";
        }

        private async Task<string> EvalAsync(string script)
        {
            string raw = await Web.CoreWebView2.ExecuteScriptAsync(script);
            try { return JsonSerializer.Deserialize<string>(raw) ?? string.Empty; } catch { return raw ?? string.Empty; }
        }

        /// <summary>Put text into a field the way a keyboard would: focus it, select what is there, insert.</summary>
        private async Task<bool> TypeIntoAsync(string fieldExpr, string value)
        {
            var core = Web.CoreWebView2;
            string focused = await EvalAsync("(function(){var e=" + fieldExpr + ";if(!e)return 'missing';e.focus();if(e.select)e.select();return document.activeElement===e?'ok':'unfocused';})()");
            if (focused == "ok")
            {
                try { await core.CallDevToolsProtocolMethodAsync("Input.insertText", JsonSerializer.Serialize(new { text = value })); } catch { }
            }
            string len = await EvalAsync("(function(){var e=" + fieldExpr + ";return e?String(e.value.length):'-1';})()");
            if (len == value.Length.ToString()) return true;

            // Fallback: set the value and tell the page's framework about it.
            await core.ExecuteScriptAsync("(function(v){var e=" + fieldExpr + ";if(!e)return;var s=Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,'value').set;s.call(e,v);e.dispatchEvent(new Event('input',{bubbles:true}));e.dispatchEvent(new Event('change',{bubbles:true}));})(" + JsonSerializer.Serialize(value) + ")");
            len = await EvalAsync("(function(){var e=" + fieldExpr + ";return e?String(e.value.length):'-1';})()");
            return len == value.Length.ToString();
        }

        private async Task SubmitSignInAsync(string userKind, JsonElement r)
        {
            var login = _login!;
            var core = Web.CoreWebView2;
            _session.Status = "Signing in to Fidelity…";
            try
            {
                // The parked window never has keyboard focus; let the page act as if it did.
                try { await core.CallDevToolsProtocolMethodAsync("Emulation.setFocusEmulationEnabled", "{\"enabled\":true}"); } catch { }

                // "select" means Fidelity already remembers the username on this browser and
                // shows it masked: only the password is asked for.
                if (userKind == "input")
                {
                    if (string.IsNullOrEmpty(login.Username) || !await TypeIntoAsync(UserField, login.Username)) { GiveUpOnForm("could not fill the username", r); return; }
                }
                else if (userKind != "select") { GiveUpOnForm("no username field", r); return; }

                if (!await TypeIntoAsync(PasswordField, login.Password)) { GiveUpOnForm("could not fill the password", r); return; }
                await EvalAsync("(function(){var e=" + PasswordField + ";if(e)e.focus();return 'ok';})()");

                _loginSubmitted = true;
                _loginSubmittedAt = DateTime.UtcNow;
                Log("sign-in submitted (username " + (userKind == "select" ? "remembered by Fidelity" : "typed") + ")");
                const string key = "\"key\":\"Enter\",\"code\":\"Enter\",\"windowsVirtualKeyCode\":13,\"nativeVirtualKeyCode\":13";
                await core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", "{\"type\":\"keyDown\"," + key + ",\"text\":\"\\r\",\"unmodifiedText\":\"\\r\"}");
                await core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", "{\"type\":\"keyUp\"," + key + "}");
            }
            catch (Exception ex)
            {
                Log("sign-in step failed: " + ex.Message);
                if (!_loginSubmitted) GiveUpOnForm("error while filling the form", r);
            }
        }

        private void GiveUpOnForm(string why, JsonElement r)
        {
            _loginGaveUp = true;
            Log("sign-in not attempted: " + why);
            Surface("Portfolio Watch could not fill in Fidelity's sign-in form. Sign in below; the sync carries on by itself.", r);
        }

        // ---------- unattended window handling ----------

        private const int GWL_EXSTYLE = -20;
        private const long WS_EX_TOOLWINDOW = 0x80, WS_EX_APPWINDOW = 0x40000;
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int index, IntPtr value);

        /// <summary>A tool window stays out of Alt+Tab, which is right for the parked window only.</summary>
        private void SetToolWindow(bool on)
        {
            try
            {
                var handle = new WindowInteropHelper(this).Handle;
                if (handle == IntPtr.Zero) return;
                long style = GetWindowLongPtr(handle, GWL_EXSTYLE).ToInt64();
                style = on ? (style | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW : style & ~WS_EX_TOOLWINDOW;
                SetWindowLongPtr(handle, GWL_EXSTYLE, new IntPtr(style));
            }
            catch { }
        }

        /// <summary>Fidelity wants a person: say why, and (unattended) bring the window on screen.</summary>
        private void Surface(string status, JsonElement r)
        {
            _session.Status = status;
            if (!_unattended || _surfaced || !_signInAllowed) return; // a keep-alive run never comes on screen
            _surfaced = true;
            _surfacedAt = DateTime.UtcNow;
            Log("showing the window: " + status + " [page says: " + S(r, "head") + "]");
            SetToolWindow(false);
            ShowInTaskbar = true;
            var area = SystemParameters.WorkArea;
            Left = area.Left + Math.Max(0, (area.Width - ActualWidth) / 2);
            Top = area.Top + Math.Max(0, (area.Height - ActualHeight) / 2);
            try { Activate(); } catch { }
            try { NeedsPerson?.Invoke(status); } catch { }
        }

        /// <summary>Off every screen, just past the right edge of the whole desktop.</summary>
        private void Park()
        {
            Left = SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth + 200;
            Top = SystemParameters.VirtualScreenTop;
        }

        private void Tuck()
        {
            if (!_surfaced) return;
            _surfaced = false;
            Park();
            ShowInTaskbar = false;
            SetToolWindow(true);
        }

        /// <summary>Unattended: this run is over; park the window and keep the browser (and its session) for the next.</summary>
        private void EndRun(FidelitySyncOutcome outcome)
        {
            _finished = true;
            _poll.Stop();
            Outcome = outcome;
            Tuck();
            // Leave Fidelity's page so nothing of theirs keeps running in the parked window;
            // the signed-in session lives in the browser, not the page.
            Navigate("about:blank");
            try { RunFinished?.Invoke(outcome); } catch { }
        }

        private async Task FinishAsync(JsonElement? positionRows)
        {
            if (_finished) return;
            _finished = true;
            _poll.Stop();
            await _session.LoadPreviewAsync(_ordersText, positionRows);
            if (!_unattended) return;
            // Same defaults a person would get in the dialog: new fills, and cash where the
            // share counts already agree. Everything is idempotent on Fidelity's order ids.
            if (_session.SelectedCount > 0 && _session.ApplyCommand.CanExecute(null))
                await _session.ApplyCommand.ExecuteAsync(null);
            await SaveSessionAsync(); // signed in and working: worth carrying across a restart
            EndRun(FidelitySyncOutcome.Completed);
        }

        /// <summary>Manual override: use whatever orders are on screen right now, skipping positions.</summary>
        private async void UseNow_Click(object sender, RoutedEventArgs e)
        {
            if (_finished) return;
            try
            {
                if (string.IsNullOrEmpty(_ordersText))
                {
                    using var doc = await ProbeAsync();
                    if (doc != null && doc.RootElement.TryGetProperty("text", out var tx)) _ordersText = tx.GetString() ?? string.Empty;
                }
                if (string.IsNullOrEmpty(_ordersText))
                {
                    _session.Status = "Open Fidelity's Activity & Orders page in the window below first (Accounts & Trade → Portfolio → Activity & Orders).";
                    return;
                }
                ReadOrders = true;
                await FinishAsync(null);
            }
            catch (Exception ex)
            {
                _session.Status = "Could not read the page: " + ex.Message;
            }
        }

        private void Back_Click(object sender, RoutedEventArgs e)
        {
            _finished = false;
            _phase = "activity";
            _ordersText = string.Empty;
            _stable = 0; _lastSize = -1;
            _phaseStarted = _runStarted = DateTime.UtcNow;
            _session.IsBrowsing = true;
            _session.Status = "Opening Fidelity's Activity & Orders page…";
            Navigate(ActivityUrl);
            _poll.Start();
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}

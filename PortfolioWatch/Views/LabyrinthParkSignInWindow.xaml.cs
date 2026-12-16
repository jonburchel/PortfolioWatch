using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace PortfolioWatch.Views
{
    /// <summary>
    /// Hosts the site's desktop sign-in bridge (/livingdesk-auth, the page LivingDesk also
    /// uses) in our OWN WebView2. After the real Firebase Google sign-in, the page posts
    /// {type:'livingdesk-auth', state, token, refresh} over window.chrome.webview.postMessage.
    /// We accept it only from the site's origin and only when the echoed state equals this
    /// attempt's 256-bit nonce (constant-time). The tokens are handed to the caller unverified;
    /// the server verifies the ID token on every call. Nothing token-shaped is ever logged.
    /// </summary>
    public partial class LabyrinthParkSignInWindow : Window
    {
        private const string MessageType = "livingdesk-auth";
        private readonly string _authUrl;
        private readonly string _expectedState;
        private readonly string _expectedOrigin;
        private bool _done;

        public string? IdToken { get; private set; }
        public string? RefreshToken { get; private set; }

        public static string UserDataFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PortfolioWatch", "webview2-auth");

        public LabyrinthParkSignInWindow(string baseUrl)
        {
            InitializeComponent();
            _expectedState = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            string root = baseUrl.TrimEnd('/');
            _authUrl = $"{root}/livingdesk-auth?state={Uri.EscapeDataString(_expectedState)}&embedded=1&app=portfoliowatch";
            _expectedOrigin = new Uri(root).GetLeftPart(UriPartial.Authority);
            Loaded += async (_, _) => await InitAsync();
        }

        private async System.Threading.Tasks.Task InitAsync()
        {
            try
            {
                Directory.CreateDirectory(UserDataFolder);
                var env = await CoreWebView2Environment.CreateAsync(null, UserDataFolder);
                await Web.EnsureCoreWebView2Async(env);
                var core = Web.CoreWebView2;
                core.Settings.IsWebMessageEnabled = true;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.IsPasswordAutosaveEnabled = false;
                core.Settings.IsGeneralAutofillEnabled = false;
                core.WebMessageReceived += OnWebMessage;
                core.NewWindowRequested += (s, e) =>
                {
                    // Keep any popup (Google account chooser fallback) inside this same view.
                    e.Handled = true;
                    try { core.Navigate(e.Uri); } catch { }
                };
                core.NavigationCompleted += (s, e) =>
                {
                    StatusText.Text = e.IsSuccess
                        ? "Sign in with the Google account you use for labyrinthpark.org. Portfolio Watch will then sync with your holdings page."
                        : "The sign-in page could not be loaded. Check your connection and try again.";
                };
                core.Navigate(_authUrl);
            }
            catch (Exception ex)
            {
                StatusText.Text = "WebView2 is not available on this machine: " + ex.Message + "\nInstall the Microsoft Edge WebView2 Runtime and try again.";
            }
        }

        private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            if (_done) return;
            if (!e.Source.StartsWith(_expectedOrigin + "/", StringComparison.OrdinalIgnoreCase) && !string.Equals(e.Source, _expectedOrigin, StringComparison.OrdinalIgnoreCase)) return;

            string json;
            try { json = e.WebMessageAsJson; } catch { return; }
            try
            {
                using var doc = JsonDocument.Parse(json);
                var r = doc.RootElement;
                if (r.ValueKind != JsonValueKind.Object) return;
                string? S(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                if (S("type") != MessageType) return;
                string? state = S("state");
                if (state == null || !FixedEquals(state, _expectedState))
                {
                    _done = true;
                    DialogResult = false; // a message that fails the state check is terminal
                    Close();
                    return;
                }
                string? token = S("token");
                if (string.IsNullOrEmpty(token)) return;
                IdToken = token;
                RefreshToken = S("refresh");
                _done = true;
                DialogResult = true;
                Close();
            }
            catch { /* ignore malformed messages */ }
        }

        private static bool FixedEquals(string a, string b)
        {
            byte[] ba = Encoding.UTF8.GetBytes(a), bb = Encoding.UTF8.GetBytes(b);
            return ba.Length == bb.Length && CryptographicOperations.FixedTimeEquals(ba, bb);
        }
    }
}

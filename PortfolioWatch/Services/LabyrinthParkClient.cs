using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace PortfolioWatch.Services
{
    /// <summary>
    /// Talks to labyrinthpark.org's portfolio API as the signed-in owner.
    ///
    /// Auth model (same as the site's other native client, LivingDesk):
    ///  - A one-time Google sign-in inside our own WebView2 dialog hands us a Firebase ID
    ///    token plus a REFRESH token (see <see cref="Views.LabyrinthParkSignInWindow"/>).
    ///  - The refresh token is stored DPAPI-protected. Every API call carries a fresh ID
    ///    token in <c>X-Firebase-Token</c> (SWA overwrites <c>Authorization</c>, so the custom
    ///    header is the only reliable carrier). The server verifies it against Google's JWKS.
    ///  - Trades require step-up: POST /api/reauth {request} → nonce, then {confirm, nonce}
    ///    with an ID token minted in the last 5 minutes → short-lived <c>X-Reauth-Token</c>.
    ///    We force a refresh right before confirming so the token's iat is always fresh.
    ///
    /// Nothing here decides access; the site does. Tokens are never logged.
    /// </summary>
    public sealed class LabyrinthParkClient : IDisposable
    {
        public const string DefaultBaseUrl = "https://www.labyrinthpark.org";
        // The site's web API key is not kept in this source. It is read from the sign-in
        // script the site itself serves (the same public value its pages use) and cached.
        private const string WebKeyScriptPath = "/js/livingdesk-auth.js";
        private static readonly System.Text.RegularExpressions.Regex WebKeyPattern =
            new System.Text.RegularExpressions.Regex("apiKey\\s*:\\s*['\"]([A-Za-z0-9_\\-]{20,80})['\"]");
        private static string WebKeyCachePath => System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PortfolioWatch", "site-web-key.txt");
        private string _webKey = string.Empty;
        private const string TokenEndpoint = "https://securetoken.googleapis.com/v1/token";
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("PortfolioWatch.LabyrinthPark.v1");

        private readonly HttpClient _http;
        private readonly SemaphoreSlim _tokenLock = new SemaphoreSlim(1, 1);
        private string _idToken = string.Empty;
        private DateTime _idTokenExpiresUtc = DateTime.MinValue;
        private string _refreshToken = string.Empty;

        public string BaseUrl { get; }
        public string? Email { get; private set; }
        public string? UserId { get; private set; }

        /// <summary>Raised when the refresh token is definitively rejected (revoked / expired): the caller must sign in again.</summary>
        public event Action? SignedOut;

        public LabyrinthParkClient(string? baseUrl = null)
        {
            BaseUrl = (string.IsNullOrWhiteSpace(baseUrl) ? DefaultBaseUrl : baseUrl!).TrimEnd('/');
            // SWA turns 401 into a 302 to "/", so never follow redirects: a 302 IS "unauthenticated".
            _http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(40) };
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("PortfolioWatch/1.2 (Windows)");
            _http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        }

        // ---------- secret storage ----------

        public static string Protect(string secret) => string.IsNullOrEmpty(secret) ? string.Empty
            : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(secret), Entropy, DataProtectionScope.CurrentUser));

        public static string Unprotect(string blob)
        {
            if (string.IsNullOrEmpty(blob)) return string.Empty;
            try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(blob), Entropy, DataProtectionScope.CurrentUser)); }
            catch { return string.Empty; }
        }

        public bool HasCredentials => !string.IsNullOrEmpty(_refreshToken);

        /// <summary>Load a previously stored (protected) refresh token.</summary>
        public void LoadRefreshToken(string protectedRefreshToken, string? email, string? userId)
        {
            _refreshToken = Unprotect(protectedRefreshToken);
            Email = email;
            UserId = userId;
        }

        /// <summary>Adopt the tokens handed back by the sign-in dialog. Returns the protected refresh token for persistence.</summary>
        public string AdoptSignIn(string idToken, string? refreshToken)
        {
            _idToken = idToken ?? string.Empty;
            _idTokenExpiresUtc = JwtExpiry(_idToken);
            Email = JwtClaim(_idToken, "email");
            _refreshToken = refreshToken ?? string.Empty;
            return Protect(_refreshToken);
        }

        public void SignOut()
        {
            _idToken = string.Empty;
            _idTokenExpiresUtc = DateTime.MinValue;
            _refreshToken = string.Empty;
            Email = null;
            UserId = null;
        }

        // ---------- Firebase token handling ----------

        private static string? JwtClaim(string jwt, string name)
        {
            try
            {
                var parts = jwt.Split('.');
                if (parts.Length < 2) return null;
                string payload = parts[1].Replace('-', '+').Replace('_', '/');
                payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
                using var doc = JsonDocument.Parse(Convert.FromBase64String(payload));
                return doc.RootElement.TryGetProperty(name, out var v) ? (v.ValueKind == JsonValueKind.Number ? v.GetRawText() : v.GetString()) : null;
            }
            catch { return null; }
        }

        private static DateTime JwtExpiry(string jwt)
        {
            var exp = JwtClaim(jwt, "exp");
            return long.TryParse(exp, out long seconds) ? DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime : DateTime.MinValue;
        }

        private async Task<(HttpResponseMessage res, string body)> PostRefreshAsync(string webKey, CancellationToken ct)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, TokenEndpoint + "?key=" + Uri.EscapeDataString(webKey))
            {
                Content = new StringContent("grant_type=refresh_token&refresh_token=" + Uri.EscapeDataString(_refreshToken), Encoding.UTF8, "application/x-www-form-urlencoded")
            };
            var res = await _http.SendAsync(req, ct);
            string body = await res.Content.ReadAsStringAsync(ct);
            return (res, body);
        }

        /// <summary>The site's web API key: from memory, then the cache file, then the site.</summary>
        private async Task<string> GetWebKeyAsync(bool refetch, CancellationToken ct)
        {
            if (!refetch)
            {
                if (!string.IsNullOrEmpty(_webKey)) return _webKey;
                try
                {
                    if (System.IO.File.Exists(WebKeyCachePath))
                    {
                        string cached = System.IO.File.ReadAllText(WebKeyCachePath).Trim();
                        if (cached.Length >= 20) return _webKey = cached;
                    }
                }
                catch { }
            }

            string script;
            try
            {
                using var res = await _http.GetAsync(BaseUrl.TrimEnd('/') + WebKeyScriptPath, ct);
                res.EnsureSuccessStatusCode();
                script = await res.Content.ReadAsStringAsync(ct);
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException)
            {
                throw new LabyrinthParkException("web_key_unavailable", "Could not reach Labyrinth Park to read its sign-in settings.");
            }
            var m = WebKeyPattern.Match(script);
            if (!m.Success) throw new LabyrinthParkException("web_key_unavailable", "Labyrinth Park's sign-in settings were not where the app expects them.");
            _webKey = m.Groups[1].Value;
            try
            {
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(WebKeyCachePath)!);
                System.IO.File.WriteAllText(WebKeyCachePath, _webKey);
            }
            catch { }
            return _webKey;
        }

        /// <summary>A valid ID token, refreshed when within 2 minutes of expiry (or when <paramref name="forceFresh"/>).</summary>
        public async Task<string> GetIdTokenAsync(bool forceFresh = false, CancellationToken ct = default)
        {
            await _tokenLock.WaitAsync(ct);
            try
            {
                if (!forceFresh && !string.IsNullOrEmpty(_idToken) && _idTokenExpiresUtc > DateTime.UtcNow.AddMinutes(2)) return _idToken;
                if (string.IsNullOrEmpty(_refreshToken)) throw new LabyrinthParkAuthException("not_signed_in", "Not signed in to Labyrinth Park.");

                string webKey = await GetWebKeyAsync(refetch: false, ct);
                var (res, body) = await PostRefreshAsync(webKey, ct);
                if ((int)res.StatusCode == 400 && body.Contains("API key", StringComparison.OrdinalIgnoreCase))
                {
                    // The cached key is no longer the site's: that says nothing about the sign-in.
                    // Read the key again and try once more before judging the refresh token.
                    res.Dispose();
                    webKey = await GetWebKeyAsync(refetch: true, ct);
                    (res, body) = await PostRefreshAsync(webKey, ct);
                    if ((int)res.StatusCode == 400 && body.Contains("API key", StringComparison.OrdinalIgnoreCase))
                    {
                        res.Dispose();
                        throw new LabyrinthParkException("web_key_rejected", "Google did not accept the site's web key.");
                    }
                }
                using var resOwned = res;
                if ((int)res.StatusCode >= 400 && (int)res.StatusCode < 500)
                {
                    // Google examined the grant and refused it: revoked, expired, user disabled. Purge.
                    SignOut();
                    SignedOut?.Invoke();
                    throw new LabyrinthParkAuthException("refresh_rejected", "Your Labyrinth Park sign-in has expired. Please sign in again.");
                }
                if (!res.IsSuccessStatusCode) throw new LabyrinthParkException("token_refresh_failed", $"Google token service returned {(int)res.StatusCode}.");
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                _idToken = root.GetProperty("id_token").GetString() ?? string.Empty;
                if (root.TryGetProperty("refresh_token", out var rt) && rt.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(rt.GetString())) _refreshToken = rt.GetString()!;
                _idTokenExpiresUtc = JwtExpiry(_idToken);
                Email ??= JwtClaim(_idToken, "email");
                return _idToken;
            }
            finally
            {
                _tokenLock.Release();
            }
        }

        /// <summary>The current protected refresh token (it can rotate on refresh); persist after calls.</summary>
        public string ProtectedRefreshToken => Protect(_refreshToken);

        // ---------- HTTP plumbing ----------

        private async Task<JsonDocument> SendAsync(HttpMethod method, string path, object? body = null, IDictionary<string, string>? extraHeaders = null, bool freshToken = false, CancellationToken ct = default)
        {
            string token = await GetIdTokenAsync(freshToken, ct);
            using var req = new HttpRequestMessage(method, BaseUrl + path);
            req.Headers.TryAddWithoutValidation("X-Firebase-Token", token);
            if (extraHeaders != null) foreach (var kv in extraHeaders) req.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
            if (body != null) req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

            using var res = await _http.SendAsync(req, ct);
            string text = await res.Content.ReadAsStringAsync(ct);
            if (res.StatusCode == HttpStatusCode.Redirect || res.StatusCode == HttpStatusCode.Found || res.StatusCode == HttpStatusCode.Unauthorized)
                throw new LabyrinthParkAuthException("unauthenticated", "Labyrinth Park did not accept the sign-in.");
            if (!res.IsSuccessStatusCode)
            {
                string code = "http_" + (int)res.StatusCode;
                string message = text;
                try
                {
                    using var err = JsonDocument.Parse(text);
                    if (err.RootElement.TryGetProperty("error", out var e)) { code = e.GetString() ?? code; message = code; }
                }
                catch { }
                throw new LabyrinthParkException(code, $"{method} {path} failed: {message}", (int)res.StatusCode);
            }
            return JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text);
        }

        // ---------- API ----------

        /// <summary>Identity + role; also learns our user id for later owner-scoped calls.</summary>
        public async Task<JsonDocument> GetMeAsync(CancellationToken ct = default)
        {
            var doc = await SendAsync(HttpMethod.Get, "/api/me", ct: ct);
            try
            {
                var root = doc.RootElement;
                if (root.TryGetProperty("user", out var u) && u.ValueKind == JsonValueKind.Object)
                {
                    if (u.TryGetProperty("id", out var id)) UserId = id.GetString();
                    if (u.TryGetProperty("email", out var em) && em.ValueKind == JsonValueKind.String) Email = em.GetString();
                }
                else
                {
                    if (root.TryGetProperty("id", out var id2)) UserId = id2.GetString();
                    if (root.TryGetProperty("email", out var em2) && em2.ValueKind == JsonValueKind.String) Email = em2.GetString();
                }
            }
            catch { }
            return doc;
        }

        public Task<JsonDocument> GetBootstrapAsync(int tradeLimit = 100, CancellationToken ct = default)
            => SendAsync(HttpMethod.Get, $"/api/portal-portfolio/bootstrap?limit={tradeLimit}", ct: ct);

        public Task<JsonDocument> GetConfigAsync(CancellationToken ct = default)
            => SendAsync(HttpMethod.Get, "/api/portal-portfolio/config", ct: ct);

        public Task<JsonDocument> PutConfigAsync(object config, CancellationToken ct = default)
            => SendAsync(HttpMethod.Put, "/api/portal-portfolio/config", config, ct: ct);

        public Task<JsonDocument> GetAccountsAsync(CancellationToken ct = default)
            => SendAsync(HttpMethod.Get, "/api/portal-portfolio/accounts", ct: ct);

        public Task<JsonDocument> PostDesktopSignalsAsync(object payload, CancellationToken ct = default)
            => SendAsync(HttpMethod.Post, "/api/portal-portfolio/signals", payload, ct: ct);

        /// <summary>Step-up: a 5-minute X-Reauth-Token, obtained with a freshly minted ID token.</summary>
        public async Task<string> GetReauthTokenAsync(CancellationToken ct = default)
        {
            using var nonceDoc = await SendAsync(HttpMethod.Post, "/api/reauth", new { action = "request" }, freshToken: true, ct: ct);
            string nonce = nonceDoc.RootElement.GetProperty("nonce").GetString() ?? throw new LabyrinthParkException("reauth_nonce_missing", "Reauth nonce missing.");
            using var confirmDoc = await SendAsync(HttpMethod.Post, "/api/reauth", new { action = "confirm", nonce }, freshToken: true, ct: ct);
            return confirmDoc.RootElement.GetProperty("token").GetString() ?? throw new LabyrinthParkException("reauth_token_missing", "Reauth token missing.");
        }

        /// <summary>Journal a trade (and the server applies it to the live snapshot).</summary>
        public async Task<JsonDocument> PostTradeAsync(string symbol, string action, double shares, double price, string account, string note, DateTime? date = null, CancellationToken ct = default)
        {
            string reauth = await GetReauthTokenAsync(ct);
            var body = new
            {
                symbol,
                action,
                shares,
                price,
                account,
                note,
                date = (date ?? DateTime.Now).ToString("yyyy-MM-dd"),
            };
            return await SendAsync(HttpMethod.Post, "/api/portal-portfolio/trades", body, new Dictionary<string, string> { ["X-Reauth-Token"] = reauth }, ct: ct);
        }

        /// <summary>
        /// Set one account's cash balance outright (the server moves its total by the difference).
        /// For what never arrives as a trade: withdrawals, deposits, dividends, interest, fees.
        /// </summary>
        public async Task<JsonDocument> PostCashAsync(string account, double amount, string note, CancellationToken ct = default)
        {
            string reauth = await GetReauthTokenAsync(ct);
            var body = new { account, amount, note };
            return await SendAsync(HttpMethod.Post, "/api/portal-portfolio/cash", body, new Dictionary<string, string> { ["X-Reauth-Token"] = reauth }, ct: ct);
        }

        /// <summary>
        /// What Fidelity's Activity &amp; Orders text (and optionally the Positions grid rows) means
        /// for the book: which fills are new, which are already journaled, where cash differs.
        /// Reads only; nothing is written.
        /// </summary>
        public Task<JsonDocument> PostFidelityPreviewAsync(string ordersText, JsonElement? positions, IDictionary<string, string> accountMap, CancellationToken ct = default)
            => SendAsync(HttpMethod.Post, "/api/portal-portfolio/fidelity/preview", new { ordersText, positions, accountMap }, ct: ct);

        /// <summary>Same check for fills that arrive already structured (Fidelity's execution-alert emails).</summary>
        public Task<JsonDocument> PostFidelityPreviewOrdersAsync(object orders, IDictionary<string, string> accountMap, CancellationToken ct = default)
            => SendAsync(HttpMethod.Post, "/api/portal-portfolio/fidelity/preview", new { orders, accountMap }, ct: ct);

        /// <summary>Journal the chosen Fidelity fills (idempotent per order) and set the chosen cash balances.</summary>
        public async Task<JsonDocument> PostFidelityApplyAsync(object orders, object cash, string source, CancellationToken ct = default)
        {
            string reauth = await GetReauthTokenAsync(ct);
            return await SendAsync(HttpMethod.Post, "/api/portal-portfolio/fidelity/apply", new { orders, cash, source }, new Dictionary<string, string> { ["X-Reauth-Token"] = reauth }, ct: ct);
        }

        public void Dispose()
        {
            _http.Dispose();
            _tokenLock.Dispose();
        }
    }

    public class LabyrinthParkException : Exception
    {
        public string Code { get; }
        public int StatusCode { get; }
        public LabyrinthParkException(string code, string message, int statusCode = 0) : base(message) { Code = code; StatusCode = statusCode; }
    }

    public sealed class LabyrinthParkAuthException : LabyrinthParkException
    {
        public LabyrinthParkAuthException(string code, string message) : base(code, message, 401) { }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MailKit.Security;
using PortfolioWatch.Models;

namespace PortfolioWatch.Services
{
    /// <summary>
    /// Reads Fidelity "Your trade confirmation is available" emails from Gmail over IMAP
    /// (Google App Password) and parses them into <see cref="FidelityTradeConfirmation"/> rows.
    /// Reading never marks, moves or deletes anything. The one write is
    /// <see cref="FileRecordedAlertsAsync"/>: an execution alert that HAS been recorded is
    /// labelled, marked read and taken out of the inbox (kept in All Mail), at the owner's
    /// request, so recorded trades do not pile up as unread mail.
    /// </summary>
    public class FidelityMailService
    {
        private const string ImapHost = "imap.gmail.com";
        private const int ImapPort = 993;
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("PortfolioWatch.FidelityMail.v1");

        // ---------- secret storage (DPAPI, current user) ----------

        public static string Protect(string secret)
        {
            if (string.IsNullOrEmpty(secret)) return string.Empty;
            var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(secret), Entropy, DataProtectionScope.CurrentUser);
            return Convert.ToBase64String(bytes);
        }

        public static string Unprotect(string protectedBase64)
        {
            if (string.IsNullOrEmpty(protectedBase64)) return string.Empty;
            try
            {
                var bytes = ProtectedData.Unprotect(Convert.FromBase64String(protectedBase64), Entropy, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(bytes);
            }
            catch
            {
                return string.Empty;
            }
        }

        // ---------- IMAP ----------

        private static async Task<ImapClient> ConnectAsync(string email, string appPassword, CancellationToken ct)
        {
            var client = new ImapClient { Timeout = 30000 };
            await client.ConnectAsync(ImapHost, ImapPort, SecureSocketOptions.SslOnConnect, ct);
            // Google shows app passwords in groups of four; spaces are not part of the secret.
            await client.AuthenticateAsync(email.Trim(), appPassword.Replace(" ", string.Empty), ct);
            return client;
        }

        /// <summary>Returns null on success, otherwise a human-readable error.</summary>
        public async Task<string?> TestConnectionAsync(string email, string appPassword)
        {
            try
            {
                using var client = await ConnectAsync(email, appPassword, CancellationToken.None);
                var all = client.GetFolder(SpecialFolder.All) ?? client.Inbox;
                await all.OpenAsync(FolderAccess.ReadOnly);
                await client.DisconnectAsync(true);
                return null;
            }
            catch (AuthenticationException)
            {
                return "Gmail rejected the sign-in. Use a Google App Password (not your normal password), and make sure 2-Step Verification is on for the account.";
            }
            catch (Exception ex)
            {
                return $"Could not connect to Gmail: {ex.Message}";
            }
        }

        public class FetchResult
        {
            public List<FidelityTradeConfirmation> Trades { get; } = new();
            public List<string> SeenMessageIds { get; } = new();
            /// <summary>Real-time order-execution alerts (complete: account, action, shares, symbol, price).</summary>
            public List<FidelityExecutionAlert> Alerts { get; } = new();
            /// <summary>Alert message ids; marked processed by the caller only once they are dealt with.</summary>
            public List<string> AlertMessageIds { get; } = new();
            /// <summary>Text of alerts that look like an order execution but could not be read (for diagnosis).</summary>
            public List<string> UnreadAlerts { get; } = new();
            public int EmailsExamined { get; set; }
            public string? Error { get; set; }
        }

        /// <summary>
        /// Finds Fidelity trade-confirmation emails delivered after <paramref name="sinceUtc"/>
        /// whose Message-Id is not in <paramref name="processedIds"/>, and parses them.
        /// </summary>
        public async Task<FetchResult> FetchNewConfirmationsAsync(string email, string appPassword, DateTime sinceUtc, ISet<string> processedIds, CancellationToken ct = default)
        {
            var result = new FetchResult();
            try
            {
                using var client = await ConnectAsync(email, appPassword, ct);
                var folder = client.GetFolder(SpecialFolder.All) ?? client.Inbox;
                await folder.OpenAsync(FolderAccess.ReadOnly, ct);

                // IMAP SINCE is date-granular; we over-fetch a day and de-dup by Message-Id.
                var query = SearchQuery.FromContains("fidelity.com")
                    .And(SearchQuery.SubjectContains("trade confirmation"))
                    .And(SearchQuery.DeliveredAfter(sinceUtc.AddDays(-1).Date));

                var uids = await folder.SearchAsync(query, ct);
                result.EmailsExamined = uids.Count;

                foreach (var uid in uids)
                {
                    ct.ThrowIfCancellationRequested();
                    var message = await folder.GetMessageAsync(uid, ct);
                    string messageId = message.MessageId ?? $"uid:{folder.UidValidity}:{uid.Id}";
                    if (processedIds.Contains(messageId)) continue;

                    // Only the "available online" confirmations carry the trade table.
                    string subject = message.Subject ?? string.Empty;
                    if (subject.IndexOf("trade confirmation", StringComparison.OrdinalIgnoreCase) < 0) continue;

                    var trades = Parse(message.HtmlBody, message.TextBody, messageId, message.Date.UtcDateTime);
                    result.Trades.AddRange(trades);
                    result.SeenMessageIds.Add(messageId);
                }

                // Real-time alerts ("Trade notifications and order status" in Fidelity's Alerts
                // center) come from a different sender within a minute of the fill and, unlike
                // the next-morning confirmation, state the share count.
                //
                // Gmail's IMAP search matches WHOLE WORDS only: FROM "alert" does not find
                // "fidelityalerts@fidelity.com" or "Fidelity Alerts" (that mistake hid the
                // first real alert, 2026-12-03). So ask Gmail only for the domain, which is
                // a word of its own, and pick the alerts out here from the headers.
                var alertQuery = SearchQuery.FromContains("fidelity.com")
                    .And(SearchQuery.DeliveredAfter(sinceUtc.AddDays(-1).Date));
                var alertUids = await folder.SearchAsync(alertQuery, ct);
                var headers = alertUids.Count == 0
                    ? (IList<IMessageSummary>)new List<IMessageSummary>()
                    : await folder.FetchAsync(alertUids, MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope, ct);
                foreach (var header in headers)
                {
                    ct.ThrowIfCancellationRequested();
                    var envelope = header.Envelope;
                    if (envelope == null || !IsAlertSender(envelope.From?.ToString(), envelope.Subject)) continue;
                    string? knownId = envelope.MessageId?.Trim().TrimStart('<').TrimEnd('>');
                    if (!string.IsNullOrEmpty(knownId) && processedIds.Contains(knownId)) continue;
                    var uid = header.UniqueId;
                    var message = await folder.GetMessageAsync(uid, ct);
                    string messageId = message.MessageId ?? $"uid:{folder.UidValidity}:{uid.Id}";
                    if (processedIds.Contains(messageId)) continue;
                    string text = AlertText(message.HtmlBody, message.TextBody);
                    if (!LooksLikeExecutionAlert(message.Subject, text)) { result.SeenMessageIds.Add(messageId); continue; }
                    var alert = ParseExecutionAlert(text, messageId, message.Date.UtcDateTime);
                    if (alert != null) result.Alerts.Add(alert);
                    else result.UnreadAlerts.Add($"Subject: {message.Subject}\n{text}");
                    result.AlertMessageIds.Add(messageId);
                }

                await client.DisconnectAsync(true, ct);
            }
            catch (AuthenticationException)
            {
                result.Error = "Gmail sign-in failed. Re-enter the App Password under Fidelity trade sync → Gmail connection.";
            }
            catch (Exception ex)
            {
                result.Error = $"Mail check failed: {ex.Message}";
            }
            return result;
        }

        // ---------- parsing ----------

        private static readonly Regex AccountSplitHtml = new Regex(@"Account:\s*[Xx*]*(\d{4})", RegexOptions.Compiled);
        private static readonly Regex RowHtml = new Regex(
            @"<td[^>]*>\s*(BOUGHT|SOLD)\s*</td>\s*<td[^>]*>(.*?)</td>\s*<td[^>]*>\s*\$?([\d,]+\.\d+)\s*</td>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Singleline);
        // Plain-text fallback: the table collapses to "ActionSecurityPriceSOLDORACLE CORP129.9350SOLD..."
        // Fidelity prints prices with exactly four decimals and the next row starts immediately
        // with BOUGHT/SOLD, so anchor on that; otherwise a par value inside the name
        // ("...EUR0.09 NY REGISTRY1717.0000") would be mistaken for the price.
        private static readonly Regex RowText = new Regex(@"(BOUGHT|SOLD)(.+?)(\d{1,6}\.\d{4})(?=BOUGHT|SOLD|[\r\n]|$)", RegexOptions.Compiled);
        // Names like "INTEL CORP COM USD0.001" run straight into the price in plain text
        // ("USD0.001122.6059"). When the name ends in a currency code + partial number, try
        // the common par values to split it back apart.
        private static readonly Regex CurrencyTail = new Regex(@"^(?<head>.*?\b(?:USD|EUR|GBP|CHF|CAD|JPY|HKD|AUD|SEK|DKK|NOK|ILS|KRW|TWD|INR))(?<tail>\d*\.?\d*)$", RegexOptions.Compiled);
        private static readonly string[] ParValues = { "0.001", "0.0001", "0.00001", "0.000001", "0.01", "0.1", "0.09", "0.10", "0.02", "0.05", "0.20", "0.25", "0.50", "1.00", "1", "0.0025", "0.00025" };

        private static (string name, string price) SplitParValue(string name, string price)
        {
            var m = CurrencyTail.Match(name);
            if (!m.Success) return (name, price);
            string combined = m.Groups["tail"].Value + price;
            foreach (var par in ParValues)
            {
                if (!combined.StartsWith(par, StringComparison.Ordinal)) continue;
                string rest = combined.Substring(par.Length);
                if (Regex.IsMatch(rest, @"^\d{1,6}\.\d{4}$")) return (m.Groups["head"].Value + par, rest);
            }
            return (name, price);
        }
        private static readonly Regex Tags = new Regex("<[^>]+>", RegexOptions.Compiled);

        public static List<FidelityTradeConfirmation> Parse(string? html, string? text, string messageId, DateTime emailDateUtc)
        {
            var trades = new List<FidelityTradeConfirmation>();

            if (!string.IsNullOrEmpty(html))
            {
                var accountMatches = AccountSplitHtml.Matches(html);
                for (int i = 0; i < accountMatches.Count; i++)
                {
                    int start = accountMatches[i].Index;
                    int end = i + 1 < accountMatches.Count ? accountMatches[i + 1].Index : html.Length;
                    string segment = html.Substring(start, end - start);
                    string suffix = accountMatches[i].Groups[1].Value;
                    foreach (Match row in RowHtml.Matches(segment))
                    {
                        string name = WebUtility.HtmlDecode(Tags.Replace(row.Groups[2].Value, string.Empty)).Trim();
                        name = Regex.Replace(name, @"\s+", " ");
                        if (!double.TryParse(row.Groups[3].Value.Replace(",", ""), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double price)) continue;
                        trades.Add(new FidelityTradeConfirmation
                        {
                            MessageId = messageId,
                            EmailDate = emailDateUtc,
                            AccountSuffix = suffix,
                            Action = row.Groups[1].Value.ToUpperInvariant(),
                            SecurityName = name,
                            Price = price
                        });
                    }
                }
                if (trades.Count > 0) return trades;
            }

            if (!string.IsNullOrEmpty(text))
            {
                var accountMatches = AccountSplitHtml.Matches(text);
                for (int i = 0; i < accountMatches.Count; i++)
                {
                    int start = accountMatches[i].Index;
                    int end = i + 1 < accountMatches.Count ? accountMatches[i + 1].Index : text.Length;
                    string segment = text.Substring(start, end - start);
                    int tableIdx = segment.IndexOf("Price", StringComparison.OrdinalIgnoreCase);
                    if (tableIdx >= 0) segment = segment.Substring(tableIdx + 5);
                    int stop = segment.IndexOf("Full details", StringComparison.OrdinalIgnoreCase);
                    if (stop >= 0) segment = segment.Substring(0, stop);
                    string suffix = accountMatches[i].Groups[1].Value;
                    foreach (Match row in RowText.Matches(segment))
                    {
                        var (name, priceText) = SplitParValue(row.Groups[2].Value.Trim(), row.Groups[3].Value);
                        if (!double.TryParse(priceText, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double price)) continue;
                        trades.Add(new FidelityTradeConfirmation
                        {
                            MessageId = messageId,
                            EmailDate = emailDateUtc,
                            AccountSuffix = suffix,
                            Action = row.Groups[1].Value.ToUpperInvariant(),
                            SecurityName = name,
                            Price = price
                        });
                    }
                }
            }
            return trades;
        }

        // ---------- filing recorded alerts ----------

        /// <summary>Gmail label put on execution alerts once their trade is in the journal.</summary>
        public const string RecordedAlertLabel = "Fidelity/Trade alerts";

        /// <summary>
        /// Label, mark read and archive (remove from the inbox; the mail stays in All Mail, where
        /// this app reads it) the alerts with these Message-Ids. Only called for alerts whose
        /// trade was recorded, so anything still sitting unread in the inbox is something that
        /// needs a look. Returns null on success, otherwise the error; never throws.
        /// </summary>
        public async Task<string?> FileRecordedAlertsAsync(string email, string appPassword, IEnumerable<string> messageIds, CancellationToken ct = default)
        {
            var ids = messageIds.Where(id => !string.IsNullOrEmpty(id) && !id.StartsWith("uid:", StringComparison.Ordinal)).Distinct().ToList();
            if (ids.Count == 0) return null;
            try
            {
                using var client = await ConnectAsync(email, appPassword, ct);
                var folder = client.GetFolder(SpecialFolder.All);
                if (folder == null) { await client.DisconnectAsync(true, ct); return "Gmail's All Mail folder is not available over IMAP."; }
                await folder.OpenAsync(FolderAccess.ReadWrite, ct);
                var uids = new List<UniqueId>();
                foreach (var id in ids) uids.AddRange(await folder.SearchAsync(SearchQuery.HeaderContains("Message-Id", id), ct));
                if (uids.Count > 0)
                {
                    await folder.AddLabelsAsync(uids, new[] { RecordedAlertLabel }, true, ct);
                    await folder.AddFlagsAsync(uids, MessageFlags.Seen, true, ct);
                    // In All Mail, dropping the \Inbox label is Gmail's "archive".
                    await folder.RemoveLabelsAsync(uids, new[] { "\\Inbox" }, true, ct);
                }
                await client.DisconnectAsync(true, ct);
                return null;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        // ---------- real-time order-execution alerts ----------
        //
        // Fidelity's published sample of the alert (help page, 2020):
        //   Order Execution / Account: XXXXX1102 / Your Order to BUY: 50.00 shares of AAPL was FILLED.
        //   Execution Price: $317.52 / Execution Time: 02:07 p.m. ET / Order Number: A23BBCBP
        // The real thing (subject "Fidelity Alerts: Order
        // Execution", from fidelityalerts@fidelity.com shown as Fidelity.Alerts@fidelity.com),
        // as text once the table markup is gone:
        //   Order execution / Account *****1234 / Your order to buy 100.00 shares of AAPL was filled
        //   Filled 100.00 shares @ $200.00 / Execution time 9:32 a.m. ET / Order number 1AB23C4D
        // There is no "Execution Price" line any more: the price is on the "Filled ... @" line,
        // which also gives the executed share count. Both shapes are read. Anything that
        // looks like an execution but does not parse is handed back as unread rather than
        // guessed at. ("Fidelity Alerts: Order Canceled" has no fill and is ignored.)

        private static readonly Regex AlertAccount = new Regex(@"Account\s*:?\s*[Xx*•]+\s*(\d{4})\b", RegexOptions.Compiled);
        private static readonly Regex AlertOrder = new Regex(
            @"order\s+to\s+(BUY|SELL)\b\s*:?\s*([\d,]+(?:\.\d+)?)\s*shares?\s+of\s+([A-Za-z][A-Za-z0-9.\-]{0,9})\s*(?:was|has\s+been|were|is)?\s*(PARTIALLY\s+)?(FILLED|EXECUTED)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex AlertPrice = new Regex(@"(?:Execution|Executed|Fill|Filled|Average)\s*Price\s*:?\s*\$?\s*([\d,]+(?:\.\d+)?)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex AlertPriceAt = new Regex(@"(?:filled|executed)\s+at\s+\$?\s*([\d,]+\.\d+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex AlertFilled = new Regex(@"\bFilled\s*:?\s*([\d,]+(?:\.\d+)?)\s*shares?\s*(?:@|at)\s*\$?\s*([\d,]+(?:\.\d+)?)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex AlertOrderNumber = new Regex(@"Order\s*(?:Number|No\.?|#)\s*:?\s*([A-Za-z0-9]{5,14})\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>The alert as plain text: tags and entities removed, whitespace collapsed.</summary>
        public static string AlertText(string? html, string? text)
        {
            string source = !string.IsNullOrWhiteSpace(html) ? Regex.Replace(Regex.Replace(html!, @"<(style|script)[^>]*>.*?</\1>", " ", RegexOptions.Singleline | RegexOptions.IgnoreCase), "<[^>]+>", " ") : (text ?? string.Empty);
            return Regex.Replace(WebUtility.HtmlDecode(source), @"\s+", " ").Trim();
        }

        /// <summary>True for mail from Fidelity's alerts sender (by address, display name or subject prefix).</summary>
        public static bool IsAlertSender(string? from, string? subject)
        {
            return (from ?? string.Empty).IndexOf("alert", StringComparison.OrdinalIgnoreCase) >= 0
                || (subject ?? string.Empty).TrimStart().StartsWith("Fidelity Alerts", StringComparison.OrdinalIgnoreCase);
        }

        public static bool LooksLikeExecutionAlert(string? subject, string text)
        {
            string s = subject ?? string.Empty;
            bool subjectSays = Regex.IsMatch(s, @"order\s+execut|execut|filled|partial\s+fill", RegexOptions.IgnoreCase);
            bool bodySays = Regex.IsMatch(text, @"shares?\s+of\s+[A-Za-z]", RegexOptions.IgnoreCase) && Regex.IsMatch(text, @"\b(FILLED|EXECUTED|Execution Price)\b", RegexOptions.IgnoreCase);
            return bodySays || (subjectSays && Regex.IsMatch(text, @"order", RegexOptions.IgnoreCase));
        }

        /// <summary>Null when the text is not a complete, readable order execution.</summary>
        public static FidelityExecutionAlert? ParseExecutionAlert(string text, string messageId, DateTime emailDateUtc)
        {
            var order = AlertOrder.Match(text);
            var account = AlertAccount.Match(text);
            var filled = AlertFilled.Match(text);
            var price = AlertPrice.Match(text);
            if (!price.Success) price = AlertPriceAt.Match(text);
            if (!order.Success || !account.Success || !(filled.Success || price.Success)) return null;
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            if (!double.TryParse(order.Groups[2].Value.Replace(",", ""), System.Globalization.NumberStyles.Float, inv, out double shares) || shares <= 0) return null;
            string priceText = filled.Success ? filled.Groups[2].Value : price.Groups[1].Value;
            if (!double.TryParse(priceText.Replace(",", ""), System.Globalization.NumberStyles.Float, inv, out double px) || px <= 0) return null;
            // "Filled N shares @" is what actually executed. Fewer than the order means the
            // order is not complete yet, whatever the sentence above it says.
            bool shortFill = false;
            if (filled.Success)
            {
                if (!double.TryParse(filled.Groups[1].Value.Replace(",", ""), System.Globalization.NumberStyles.Float, inv, out double done) || done <= 0) return null;
                if (done > shares + 1e-6) return null;
                shortFill = done < shares - 1e-6;
            }
            var number = AlertOrderNumber.Match(text);
            return new FidelityExecutionAlert
            {
                MessageId = messageId,
                EmailDateUtc = emailDateUtc,
                AccountSuffix = account.Groups[1].Value,
                Action = order.Groups[1].Value.ToUpperInvariant(),
                Shares = shares,
                Symbol = order.Groups[3].Value.ToUpperInvariant(),
                Price = px,
                OrderNumber = number.Success ? number.Groups[1].Value : string.Empty,
                IsPartial = order.Groups[4].Success || shortFill,
            };
        }

        // ---------- security-name -> symbol matching ----------

        private static readonly HashSet<string> NoiseTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "INC", "INCORPORATED", "CORP", "CORPORATION", "CO", "COM", "COMPANY", "LTD", "LIMITED", "PLC", "NV", "SA", "AG", "SE",
            "HOLDINGS", "HOLDING", "HLDGS", "GROUP", "GRP", "THE", "CL", "CLASS", "A", "B", "C", "USD", "EUR", "SPON", "SPONSORED",
            "ADS", "ADR", "ADRS", "EACH", "REP", "REPSTG", "REPR", "SHS", "SH", "NY", "REGISTRY", "REG", "NEW", "STK", "CAP", "COMMON",
            "STOCK", "ORD", "ORDINARY", "SHARES", "AND", "OF", "DE", "ETF", "TRUST", "FUND", "FD"
        };

        public static HashSet<string> NameTokens(string name)
        {
            var cleaned = Regex.Replace(name.ToUpperInvariant().Replace("&", " AND "), @"[^A-Z0-9 ]", " ");
            var tokens = new HashSet<string>();
            foreach (var t in cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (t.Any(char.IsDigit)) continue;          // "USD0.001", "0.1" etc.
                if (NoiseTokens.Contains(t)) continue;
                tokens.Add(t);
            }
            return tokens;
        }

        /// <summary>Fraction of the email's name tokens found (or prefix-matched) in the candidate's name.</summary>
        public static double NameScore(string emailName, string candidateName)
        {
            var a = NameTokens(emailName);
            var b = NameTokens(candidateName);
            if (a.Count == 0 || b.Count == 0) return 0;
            int hits = 0;
            foreach (var t in a)
            {
                if (b.Contains(t)) { hits++; continue; }
                // "EXPL" vs "EXPLORATION", "MFG" vs "MANUFACTURING"-style abbreviations
                if (t.Length >= 4 && b.Any(x => x.StartsWith(t, StringComparison.Ordinal) || t.StartsWith(x, StringComparison.Ordinal) && x.Length >= 4)) hits++;
            }
            return (double)hits / a.Count;
        }

        /// <summary>
        /// Best matching symbol among stocks already in the app (preferring the target tab),
        /// or null when nothing scores at least 0.5.
        /// </summary>
        public static string? ResolveSymbol(string securityName, IEnumerable<Stock> preferred, IEnumerable<Stock> all)
        {
            string? best = null; double bestScore = 0;
            foreach (var (stock, bonus) in preferred.Select(s => (s, 0.05)).Concat(all.Select(s => (s, 0.0))))
            {
                if (string.IsNullOrEmpty(stock.Name) || string.IsNullOrEmpty(stock.Symbol)) continue;
                double score = NameScore(securityName, stock.Name) + bonus;
                if (score > bestScore) { bestScore = score; best = stock.Symbol; }
            }
            return bestScore >= 0.5 ? best : null;
        }
    }
}

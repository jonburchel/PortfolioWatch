using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace PortfolioWatch.Models
{
    /// <summary>
    /// One row from a Fidelity "Your trade confirmation is available" email.
    /// Fidelity includes account (last 4), BOUGHT/SOLD, the security's legal name and the
    /// execution price, but NOT the quantity, so the user supplies that when applying.
    /// </summary>
    public partial class FidelityTradeConfirmation : ObservableObject
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string MessageId { get; set; } = string.Empty;
        public DateTime EmailDate { get; set; }
        public string AccountSuffix { get; set; } = string.Empty;   // e.g. "1234"
        public string Action { get; set; } = string.Empty;          // "BOUGHT" or "SOLD"
        public string SecurityName { get; set; } = string.Empty;    // e.g. "ORACLE CORP"
        public double Price { get; set; }
        public double? ParsedQuantity { get; set; }                 // only if Fidelity ever includes it

        private string? _symbol;
        public string? Symbol { get => _symbol; set => SetProperty(ref _symbol, value); }

        private Guid? _tabId;
        public Guid? TabId { get => _tabId; set => SetProperty(ref _tabId, value); }

        private string _status = "Pending";                         // Pending / Applied / Skipped
        public string Status { get => _status; set => SetProperty(ref _status, value); }

        public DateTime? ResolvedAt { get; set; }
        public double? AppliedQuantity { get; set; }

        // --- transient UI state for the review window ---
        private string _quantityText = string.Empty;
        [JsonIgnore] public string QuantityText { get => _quantityText; set => SetProperty(ref _quantityText, value); }

        private bool _soldAll;
        [JsonIgnore] public bool SoldAll { get => _soldAll; set => SetProperty(ref _soldAll, value); }

        private string _currentSharesDisplay = string.Empty;
        [JsonIgnore] public string CurrentSharesDisplay { get => _currentSharesDisplay; set => SetProperty(ref _currentSharesDisplay, value); }

        private string _rowError = string.Empty;
        [JsonIgnore] public string RowError { get => _rowError; set => SetProperty(ref _rowError, value); }

        [JsonIgnore] public bool IsPending => Status == "Pending";
        [JsonIgnore] public bool IsSell => Action.Equals("SOLD", StringComparison.OrdinalIgnoreCase);
        [JsonIgnore] public bool IsBuy => !IsSell;
        [JsonIgnore] public string ActionColor => IsSell ? "#e74c3c" : "#2ecc71";
        [JsonIgnore] public string PriceDisplay => Price > 0 ? Price.ToString("C2") : string.Empty;
        [JsonIgnore] public string DateDisplay => EmailDate.ToLocalTime().ToString("MMM d");
        [JsonIgnore] public string AccountDisplay => $"...{AccountSuffix}";
        [JsonIgnore] public string Summary => $"{Action} {SecurityName} @ {PriceDisplay}";

        public void RaiseStatusChanged()
        {
            OnPropertyChanged(nameof(Status));
            OnPropertyChanged(nameof(IsPending));
        }
    }

    /// <summary>
    /// One real-time "Order Execution" alert email from Fidelity. Unlike the next-morning
    /// confirmation it is complete (account, action, shares, symbol, price), so it can be
    /// recorded with nobody watching.
    /// </summary>
    public class FidelityExecutionAlert
    {
        public string MessageId { get; set; } = string.Empty;
        public DateTime EmailDateUtc { get; set; }
        public string AccountSuffix { get; set; } = string.Empty;
        public string Action { get; set; } = string.Empty;          // BUY / SELL
        public double Shares { get; set; }
        public string Symbol { get; set; } = string.Empty;
        public double Price { get; set; }
        public string OrderNumber { get; set; } = string.Empty;
        public bool IsPartial { get; set; }

        /// <summary>Trade date as Fidelity dates it: US Eastern.</summary>
        public string TradeDate
        {
            get
            {
                try { return TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(EmailDateUtc, DateTimeKind.Utc), TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time")).ToString("yyyy-MM-dd"); }
                catch { return EmailDateUtc.ToLocalTime().ToString("yyyy-MM-dd"); }
            }
        }
    }

    /// <summary>
    /// The Fidelity sign-in the owner saved so the app can sync by itself. Both values are
    /// DPAPI-protected for the current Windows user (base64); they are never written in the
    /// clear, never logged, and never sent anywhere but Fidelity's own sign-in page.
    /// </summary>
    public class FidelityLoginSettings
    {
        public string UsernameProtected { get; set; } = string.Empty;
        public string PasswordProtected { get; set; } = string.Empty;
        /// <summary>Fidelity turned the saved sign-in down: it is not tried again until re-entered.</summary>
        public bool SignInRejected { get; set; }
        /// <summary>Sign-ins in a row that were sent and got no clear answer. Two stops automatic sign-in.</summary>
        public int UnconfirmedSignIns { get; set; }
        /// <summary>The one-time "save a sign-in?" dialog has been shown.</summary>
        public bool Prompted { get; set; }
        public DateTime LastRunUtc { get; set; } = DateTime.MinValue;
        public string LastStatus { get; set; } = string.Empty;
    }

    public class FidelityMailSettings
    {
        public bool Enabled { get; set; } = false;
        public string GmailAddress { get; set; } = string.Empty;
        /// <summary>Google App Password, DPAPI-protected (current user) and base64 encoded.</summary>
        public string AppPasswordProtected { get; set; } = string.Empty;
        public DateTime LastCheckedUtc { get; set; } = DateTime.MinValue;
        public string LastStatus { get; set; } = string.Empty;
        public List<string> ProcessedMessageIds { get; set; } = new List<string>();
        /// <summary>Fidelity account suffix (last 4 digits) -> portfolio tab id.</summary>
        public Dictionary<string, Guid> AccountTabMap { get; set; } = new Dictionary<string, Guid>();
        public List<FidelityTradeConfirmation> Trades { get; set; } = new List<FidelityTradeConfirmation>();
    }
}

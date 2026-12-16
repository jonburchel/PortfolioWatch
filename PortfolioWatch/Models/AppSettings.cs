using System.Collections.Generic;

namespace PortfolioWatch.Models
{
    public enum AppTheme
    {
        System,
        Light,
        Dark
    }

    public class LabyrinthParkSettings
    {
        public bool Enabled { get; set; } = false;
        public string BaseUrl { get; set; } = "https://www.labyrinthpark.org";
        public string Email { get; set; } = string.Empty;
        public string UserId { get; set; } = string.Empty;
        /// <summary>Firebase refresh token, DPAPI-protected (current user).</summary>
        public string RefreshTokenProtected { get; set; } = string.Empty;
        public string DeviceLabel { get; set; } = System.Environment.MachineName;
        public System.DateTime LastPullUtc { get; set; } = System.DateTime.MinValue;
        public string RemoteConfigUpdatedAt { get; set; } = string.Empty;
        public string LastStatus { get; set; } = string.Empty;
    }

    public class PortfolioTab
    {
        public System.Guid Id { get; set; } = System.Guid.NewGuid();
        public string Name { get; set; } = "Portfolio";
        public bool IsIncludedInTotal { get; set; } = true;
        /// <summary>Labyrinth Park account code this tab mirrors (roth, blink, 401k-primary...). Null = pure watchlist.</summary>
        public string? AccountCode { get; set; }
        public List<Stock> Stocks { get; set; } = new List<Stock>();
        public List<TaxAllocation> TaxAllocations { get; set; } = new List<TaxAllocation>();
    }

    public class MomentumAlert
    {
        public System.DateTime Time { get; set; }
        public string Symbol { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Detail { get; set; } = string.Empty;
        public string Side { get; set; } = "Buy"; // "Buy" or "Sell"
        public bool IsHeadsUp { get; set; }
        public double? Price { get; set; }
        public double? Rsi { get; set; }
        public double? HeldShares { get; set; }

        public string TimeDisplay => Time.ToString("MM/dd HH:mm");
        public string HeldNote => HeldShares.HasValue && HeldShares.Value > 0 ? $"  (holding {HeldShares.Value:0.##} sh)" : string.Empty;
        public string Icon => Side == "Buy" ? "🧊" : "🔥";
        public string Color => Side == "Buy" ? "#2ecc71" : "#e74c3c";
        public string PriceDisplay => Price.HasValue ? Price.Value.ToString("C2") : string.Empty;
        public string RsiDisplay => Rsi.HasValue ? $"RSI {Rsi.Value:0}" : string.Empty;
        public string KindDisplay => IsHeadsUp ? "heads-up" : "signal";
    }

    public class AppSettings
    {
        public List<TaxCategory> TaxCategories { get; set; } = new List<TaxCategory>();
        public List<PortfolioTab> Tabs { get; set; } = new List<PortfolioTab>();
        public List<Stock> Stocks { get; set; } = new List<Stock>(); // Kept for backward compatibility
        public double WindowLeft { get; set; } = -9;
        public double WindowTop { get; set; } = double.NaN;
        public double WindowWidth { get; set; } = 600;
        public double WindowHeight { get; set; } = 800;
        public string WindowTitle { get; set; } = "Watchlist";
        public string SortColumn { get; set; } = "Symbol";
        public bool SortAscending { get; set; } = true;
        public bool IsFirstRun { get; set; } = true;
        public bool IsIndexesVisible { get; set; } = true;
        public bool IsPortfolioMode { get; set; } = false;
        public bool IsMergedView { get; set; } = false;
        public bool ShowFloatingWindowIntradayPercent { get; set; } = true;
        public bool ShowFloatingWindowTotalValue { get; set; } = false;
        // Private mode: share counts and dollar amounts masked everywhere (per device).
        public bool PrivateMode { get; set; } = false;
        public bool ShowFloatingWindowIntradayGraph { get; set; } = true;
        public bool StartWithWindows { get; set; } = true;
        public AppTheme Theme { get; set; } = AppTheme.System;
        public double WindowOpacity { get; set; } = 0.85;
        public double UIScale { get; set; } = 1.0;
        public string SelectedRange { get; set; } = "1d";
        public int SelectedTabIndex { get; set; } = 0;
        
        // Momentum (RSI / MACD) alert settings
        public bool MomentumAlertsEnabled { get; set; } = true;
        public bool MomentumAlertOnApproach { get; set; } = true;     // "heads-up" alerts when nearing a threshold / crossover
        public bool MomentumAlertHeldOnly { get; set; } = false;      // only alert for positions with shares > 0
        public bool ShowChartSignals { get; set; } = true;            // MACD / RSI ticks and trigger-price lines on the row graphs
        public double RsiOversold { get; set; } = 30;
        public double RsiOverbought { get; set; } = 70;
        public double RsiApproachBand { get; set; } = 5;
        public List<MomentumAlert> MomentumAlertHistory { get; set; } = new List<MomentumAlert>();

        // Fidelity trade-confirmation email sync (Gmail via IMAP)
        public FidelityMailSettings FidelityMail { get; set; } = new FidelityMailSettings();

        // Saved Fidelity sign-in for unattended sync (DPAPI-protected)
        public FidelityLoginSettings FidelityLogin { get; set; } = new FidelityLoginSettings();

        // Labyrinth Park (labyrinthpark.org) — the single source of truth for tabs and holdings when enabled
        public LabyrinthParkSettings LabyrinthPark { get; set; } = new LabyrinthParkSettings();

        // Update Settings
        public bool IsUpdateCheckEnabled { get; set; } = true;
        public System.DateTime? UpdateSnoozedUntil { get; set; }
        public System.DateTime LastUpdateCheck { get; set; } = System.DateTime.MinValue;
    }
}

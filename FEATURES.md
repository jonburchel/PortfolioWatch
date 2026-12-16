# PortfolioWatch Features & Implementation Details

This document provides an exhaustive breakdown of the features, behaviors, and technical implementation details of the PortfolioWatch application (v1.1.0).

## 1. Core Architecture

*   **Framework**: WPF (Windows Presentation Foundation) targeting .NET 8.0.
*   **Pattern**: MVVM (Model-View-ViewModel) using `CommunityToolkit.Mvvm`.
*   **Entry Point**: `App.xaml.cs` handles application startup, single-instance enforcement (Mutex), theme application, and window initialization.
*   **Single Instance**: Enforces a single running instance using a named Mutex (`PortfolioWatch_Singleton_Mutex`). If a second instance is started, it brings the existing instance to the foreground and exits.

## 2. User Interface (UI) & UX

### 2.1. Windows & Navigation
The application consists of two synchronized windows:
1.  **Floating Window (`FloatingWindow.xaml`)**:
    *   **Role**: A small, always-on-top widget (pyramid icon) that acts as the anchor.
    *   **Behavior**:
        *   **Draggable**: Can be moved around the screen.
        *   **Sticky Positioning**: Syncs its position with the Main Window.
        *   **Hover**: Hovering over the icon temporarily shows the Main Window (peeking).
        *   **Click**: Toggles the "Pinned" state of the Main Window.
        *   **Context Menu**: Right-click provides access to application commands (Exit).
        *   **Opacity**: Dims when not interacting to reduce distraction.
        *   **Portfolio Decorations**: When in Portfolio Mode, the widget can overlay real-time data on top of the icon:
            *   **Intraday %**: Displays the daily percentage change (Color-coded Green/Red).
            *   **Total Value**: Displays the current total portfolio value.
            *   **Mini Sparkline**: A small intraday chart visualizing performance relative to the previous close.
            *   **Visibility**: These elements are configurable via Settings and appear over a darkened scrim for contrast.
2.  **Main Window (`MainWindow.xaml`)**:
    *   **Role**: The primary interface displaying the stock list and portfolio data.
    *   **Behavior**:
        *   **Auto-Hide**: Automatically hides when the mouse leaves the window (unless pinned).
        *   **Pinning**: When pinned (via clicking the Floating Window), it stays visible and ignores auto-hide logic.
        *   **Positioning**: Automatically positions itself relative to the Floating Window (Top-Right or Bottom-Right logic depending on screen space, though currently hardcoded to offset).
        *   **Animations**: Fade-in animation on load.
        *   **Sizing**: Enforces a minimum size of 550x550 pixels to ensure usability.

### 2.2. Theming
*   **Themes**: Supports Light, Dark, and System (follows Windows setting) themes.
*   **Implementation**: Uses ResourceDictionaries (`Themes/DarkTheme.xaml`, `Themes/LightTheme.xaml`) swapped dynamically in `App.xaml.cs`.
*   **Resources**: Defines brushes for backgrounds, text, borders, and semantic colors (Positive/Negative/Accent).

### 2.3. Tray Icon
*   **Library**: `Hardcodet.NotifyIcon.Wpf`.
*   **Features**:
    *   Shows application icon in the system tray.
    *   **Left-Click**: Shows/Activates the Main Window.
    *   **Context Menu**: Shared context menu with the Main Window (Settings, Exit, etc.).

## 3. Stock & Portfolio Management

### 3.1. Data Sources
*   **Quotes & Charts**: Scraped from Yahoo Finance (unofficial) via `StockService`.
*   **Search**: Yahoo Finance Autocomplete API.
*   **Earnings**: Scraped from Nasdaq API (unofficial).

### 3.2. Watchlist Features
*   **Add Stock**:
    *   Search bar with debounced autocomplete (300ms delay).
    *   Supports adding by Symbol.
    *   Prevents duplicate entries.
*   **Remove Stock**: Context menu option or delete button (hover behavior) on stock items.
*   **Sorting**:
    *   Sort by Symbol, Name, Change %, Day $ Change, Market Value.
    *   **Portfolio Sort Logic**: When sorting by value/gain, stocks with 0 shares are sorted separately at the bottom (by change %) to keep the portfolio view clean.
*   **Sparklines**:
    *   Visualizes price history for the selected range (1d, 5d, 1mo, etc.).
    *   **Color Coded**: Green if price > previous close, Red otherwise.
    *   **Baseline**: Dashed line indicating the previous close price.
    *   **Tooltip**: Hovering a sparkline shows the specific price, % change, and time for that data point.

### 3.3. Portfolio Mode
*   **Toggle**: "Portfolio Mode" switch in the UI.
*   **Functionality**:
    *   Allows entering "Shares" count for each stock.
    *   Calculates **Market Value** (Price * Shares).
    *   Calculates **Day Gain/Loss** ($ and %).
    *   **Total Portfolio Header**: Displays the aggregated total value and daily change of all holdings.
    *   **Portfolio Sparkline**: Aggregates the historical price action of all holdings into a single master chart.
    *   **Pie Chart**: Visualizes asset allocation (hidden if < 2 stocks with value).

### 3.4. Earnings Data
*   **Indicators**:
    *   **Upcoming**: Shows a calendar icon if earnings are within the next 7 days.
    *   **Beat/Miss**: Shows a green arrow (Beat) or red arrow (Miss) based on the last reported EPS vs Estimate.
*   **Data**: Fetched asynchronously to avoid blocking UI.

### 3.5. Notifications & Flags
The application uses a system of emoji-based flags to alert the user to significant events or data points for each stock. Each flag includes a "Signal Strength" rating (0-10) overlaid on the icon to indicate the magnitude or conviction of the signal.

*   **Earnings Flag**:
    *   **Icons**:
        *   **Upcoming (📅)**: Earnings report is scheduled within the next 7 days.
        *   **Beat (🎯)**: Most recent earnings report beat analyst estimates.
        *   **Miss (📉)**: Most recent earnings report missed analyst estimates.
    *   **Signal Strength**:
        *   **Upcoming**: Fixed at **6.0/10** (Neutral/Unknown magnitude).
        *   **Beat/Miss**: Calculated based on the **Earnings Surprise %**.
            *   Scale: 2% surprise = 2.0/10, scaling up to 20% surprise = 10.0/10.
            *   Logic: Larger surprises typically drive larger price moves.

*   **News Flag**:
    *   **Icon**: **Breaking News (📰)**.
    *   **Trigger**: Indicates recent news articles are available for the stock.
    *   **Filtering**: The system automatically filters out low-quality sources and "junk" news to ensure only relevant headlines trigger the flag.

*   **Options Flag**:
    *   **Icons**:
        *   **Bullish (🐂)**: Positive directional confidence.
        *   **Bearish (🐻)**: Negative directional confidence.
    *   **Trigger**: Requires unusual volume/gamma AND an options impact date within 7 days.
    *   **Logic & Signal Interpretation**:
        The signal is derived from a "tug-of-war" between two primary forces:
        1.  **Max Pain (Magnet Pull)**: The price point at which the most options contracts expire worthless. Market Makers are incentivized to pin the stock price near this level, creating a "magnetic" pull.
        2.  **Flow Sentiment**: The ratio of Call vs. Put volume, representing active trader sentiment.
        
        The final signal is a weighted average: `(MagnetPull * 0.4) + (FlowSentiment * 0.6)`.
        
        *   **Aligned Signals**: When both forces agree, the trend is considered strong.
            *   **Expiration Warning**: If expiration is imminent (<= 3 days), this alignment is interpreted as a "Magnet" or "Pin" rather than an infinite trend.
        *   **Conflicting Signals**:
            *   **Flow Overpowers Max Pain**: Traders are betting heavily against the house.
                *   **Volatility Trap**: If expiration is imminent, aggressive flow fighting Max Pain suggests the price will struggle to break out and may get stuck near the current level.
                *   **Standard**: Max Pain acts as a temporary drag/prop. Once expiration passes, the stock may surge/drop as pressure releases.
            *   **Max Pain Overpowers Flow**: Market Maker incentives are too strong for current volume.
                *   **Gravity Wins**: If expiration is imminent, dealers are successfully pinning the price. Volatility will be crushed.
                *   **Standard**: The price is being pulled toward Max Pain until expiration.
    *   **Signal Strength**:
        *   **Metric**: The raw directional confidence score (-0.4 to +0.4 typical range) is scaled to a **0-10 rating**.
        *   **Calculation**: `Signal Strength = Min(|Directional Confidence| * 25, 10.0)`.
        *   **Expiration Dampening**: If expiration is imminent (<= 3 days) AND the price is already within 1.5% of the Max Pain target, the signal strength is **reduced by 70%**. This reflects that the "move" is effectively over (price is pinned), even if the structural forces remain high.
        *   **Powder Keg Override**: If the raw signal strength exceeds **9.0** AND expiration is imminent, the system flags a **"Critical Mass"** event. This overrides the standard implication text to warn of a potential "Gamma Squeeze" or violent move, as the options structure is overloaded.
        *   **Visuals**: Overlaid text color indicates direction (Green = Bullish, Red = Bearish).

*   **Insider Flag**:
    *   **Icon**: **Insider Activity (💼)**.
    *   **Trigger**: Significant net insider buying or selling.
    *   **Signal Strength**:
        *   **Buying (Accumulation)**: High conviction signal.
            *   Scale: Logarithmic scale from $50k (2.0/10) to $10M (10.0/10).
            *   Logic: Real money buying is always a strong signal.
        *   **Selling (Distribution)**: Adaptive signal based on Market Cap.
            *   Scale: Logarithmic scale relative to company size.
            *   Thresholds: A $10M sell is a 10/10 signal for a small cap, but might be a 2/10 for a mega-cap.
            *   Logic: Executives sell for many reasons (taxes, diversification), so the threshold for a "warning" is much higher than for buying.

*   **RVOL Flag**:
    *   **Icon**: **High Volume (🏦)**.
    *   **Trigger**: Relative Volume (RVOL) > 1.5x.
    *   **Signal Strength**:
        *   Scale: Linear scale from 1.5x (2.0/10) to 5.0x (10.0/10).
        *   Logic: Higher relative volume indicates institutional participation and validates the price move.
    *   **Color**: Green if price is up, Red if price is down.

*   **Momentum Flag (RSI / MACD)**:
    *   **Icons**:
        *   **Buy-side (🧊)**: RSI in or near the oversold zone, a fresh MACD bullish crossover, or MACD converging toward one.
        *   **Sell-side (🔥)**: RSI in or near the overbought zone, a fresh MACD bearish crossover, or MACD converging toward one.
    *   **Data**: Computed locally from ~1 year of daily closes (Yahoo chart API, `interval=1d&range=1y`, fetched once per stock per day) plus the live price as today's provisional bar, so the values move intraday. Indicators: Wilder RSI(14) and MACD(12, 26, 9) with the signal EMA seeded from an SMA (standard charting-package convention). See `Helpers/TechnicalIndicators.cs` and `Stock.RecalculateMomentum()`.
    *   **RSI Readout**: Every stock row shows `RSI nn.n` (one decimal, so the number always agrees with its colour) under the symbol once history has loaded. The colour is a *zone* colour, directional: green = at/below the buy threshold, yellow-green = within the approach band (default 5 points) of it, grey = neutral, orange = within the approach band of the sell threshold, red = at/above it. Hover or click it (or the flag) for the full popup.
    *   **MACD Chip**: Next to the RSI readout, only when there is something to act on: `MACD ▲ today` / `MACD ▼ 2d ago` for a signal-line cross within the last 3 bars, or `MACD ▲ in ~3d` / `MACD ▼ in ~3d` when the gap is closing fast enough to cross within ~10 trading days. ▲ = toward/after a bullish cross, ▼ = bearish.
    *   **Crossover Outlook** (`TechnicalIndicators.CrossOutlook`): the gap velocity is the average per-bar shrink of |histogram| over the last 2-3 bars (positive = converging); the ETA is |histogram| / velocity when the latest bar shrank, i.e. the implied trading days to a cross at the current pace. The popup's *Crossover outlook* row reads e.g. "Closing in on a bullish cross: gap 2.53, narrowing 0.87/day, about 3 trading days away at this pace", or "Gap widening: bearish momentum still building, no cross in sight". *Converging* (used for the 🧊/🔥 lean and the heads-up alert) = three straight shrinking bars now ≤15% of the 60-day range, OR two straight shrinking bars with an ETA ≤ 5 days.
    *   **Popup**: RSI value and zone, a one-line explanation of what RSI(14) is, a 60-day RSI mini-chart with dashed 30/70 guides and the colour legend; MACD gap (histogram), a one-line explanation of MACD(12, 26, 9), a 60-day mini-chart, MACD/signal values, state and the crossover outlook; a plain-English read of what the two indicators say together; the stock's last 8 signals; signal strength. Explanations and legends follow the configured thresholds.
    *   **Signal Strength** (0-10): RSI contributes 4.0 at the threshold rising to 10 at 10 points beyond it (2.0-4.0 inside the approach band). A MACD crossover contributes 6.0 on the day of the cross, decaying by 1.0 per day for 3 days; MACD convergence contributes 2.0. When RSI and MACD agree on direction the result gets a +2.0 confirmation bonus. RSI extremes take precedence over MACD when they disagree, because the RSI thresholds are the explicit buy/sell triggers.
    *   **Notifications**: Windows toast notifications (via the tray icon) when any of these happen, each at most once per stock per event per trading day (`Stock.MomentumAlertsSent`), so restarts and intraday wobble don't re-alert:
        *   RSI crosses below the oversold threshold (default 30) — buy zone; RSI crosses back above it — classic buy trigger.
        *   RSI crosses above the overbought threshold (default 70) — sell zone; RSI crosses back below it — classic sell trigger.
        *   MACD line crosses above / below its signal line (bullish / bearish crossover), with a note on whether it happened below or above the zero line.
        *   MACD line crosses the zero line (intermediate trend change).
        *   *Heads-up* alerts (toggleable): RSI enters the approach band, or MACD becomes *converging* (see Crossover Outlook above); the toast is titled with the ETA when known, e.g. "MACD bullish cross in ~3d".
    *   **Settings** (menu → *Momentum alerts (RSI / MACD)*): enable/disable notifications, heads-up alerts on/off, held-positions-only, editable RSI thresholds, and an **alert history** window (last 200 alerts with price and RSI at the time, persisted in `settings.json`). Indexes get indicators but never raise alerts.
    *   **Trading note**: RSI 30/70 are the thresholds; the *trigger* most traders act on is the re-cross (RSI turning back up through 30, or back down through 70), ideally confirmed by a MACD crossover in the same direction. The popup text and the confirmation bonus are built around that sequence.

### 3.5b. Fidelity Trade Sync (Gmail)
*   **Problem it solves**: Fidelity has no retail API, so holdings had to be re-typed after every trade. Fidelity does, however, email "Your trade confirmation is available" the morning after each trade. The app watches Gmail for those and turns each line into a one-click holdings update.
*   **What the email contains**: account (last 4 digits), BOUGHT/SOLD, the security's legal name (e.g. `MICRON TECHNOLOGY INC COM`) and the execution price. It does **not** contain the quantity, so the user supplies that (or ticks *sold all*).
*   **Connection**: Gmail over IMAP (`imap.gmail.com:993`, MailKit) using a **Google App Password**. The password is stored DPAPI-encrypted for the current Windows user (`FidelityMailSettings.AppPasswordProtected`). Read-only: nothing is marked, moved or deleted. Setup lives under menu → *Fidelity trade sync (Gmail)* → *Gmail connection...*, which tests the login before saving.
*   **Polling**: 45 s after startup, then every 10 minutes. First run looks back 7 days; later runs overlap 2 days and de-duplicate by Message-Id (`ProcessedMessageIds`, capped at 500).
*   **Parsing** (`FidelityMailService.Parse`): the HTML table (`Account: XXXXX1234` + `Action | Security | Price` rows) is preferred; the plain-text body (where the table collapses to `...PriceSOLDORACLE CORP129.9350SOLD...`) is the fallback. Multiple accounts and multiple fills per email are handled.
*   **Symbol resolution**: the legal name is tokenized with corporate noise words removed (INC, CORP, COM, SPON ADS, CL C, NY REGISTRY, USD0.001...) and scored against the names of stocks already in the app (preferring the mapped tab), with abbreviation-prefix matching (`EXPL` ≈ `EXPLORATION`). Below a 0.5 score it falls back to Yahoo search. The user can always edit the symbol before applying.
*   **Account → tab mapping**: the first time an account suffix appears the user picks the tab; the choice is remembered (`AccountTabMap`) and pre-selected afterwards.
*   **Review window** (*Review trades...*): each pending line shows date, action, security, price and account, with Tab, Symbol, Shares (or *sold all*), the current share count in that tab, and Apply / Skip. Apply adds or subtracts shares (a BOUGHT for a symbol not yet in the tab adds it, like the search box does). Applied/skipped rows stay listed, greyed, up to 100.
*   **Notifications**: one toast per check summarising the new lines; clicking it opens the review window.

### 3.5d. Private Mode
*   **What it is**: a per-device switch (eye button next to the main window's menu, or *Private mode* in either menu) that masks every share count and dollar amount with dots while percentages, allocation pies, day %, gain % and the momentum signals stay visible. For screenshots, or for showing the app to a visitor. Persisted in `settings.json` (`PrivateMode`); never synced, so the phone and the website each have their own switch (the holdings page has a *Private* button in its header, the widget a checkbox in its setup screen).
*   **How**: `Helpers.PrivacyMode.Instance` is a static `INotifyPropertyChanged` flag the view model mirrors, so ToolTips and Popups (outside the window's visual tree) can bind to it; `Converters.PrivateMaskConverter` formats a number with the given format string or returns the mask. The shares editor is hidden behind a masked TextBlock; the floating widget's total-value decoration is suppressed while private.

### 3.5c. Labyrinth Park Sync (single source of truth)
*   **What it is**: menu → *Labyrinth Park sync*. When enabled, labyrinthpark.org owns the data: tabs, watchlists, tax buckets, RSI thresholds and alert preferences live in the site's shared `PortfolioConfig`; share counts come from the site's holdings snapshot (one position list per brokerage account). The desktop app, the holdings web page and the phone widget all read the same records.
*   **Sign-in**: the site's desktop bridge page (`/livingdesk-auth?app=portfoliowatch&embedded=1`) runs the real Google sign-in inside the app's own WebView2 (`Views/LabyrinthParkSignInWindow`). It hands back a Firebase ID token plus a refresh token over the native bridge (state-nonce checked, constant time). The refresh token is stored DPAPI-protected; ID tokens are refreshed via Google's securetoken endpoint and sent as `X-Firebase-Token` (`Services/LabyrinthParkClient.cs`).
*   **First enable**: if the site has no config yet, `Views/SyncSetupWindow` asks which site account (roth, blink, 401k-primary…) each local tab mirrors, or "watchlist only"; the local tabs are then uploaded as the initial config.
*   **Pull** (start-up, every 5 min, *Sync now*): `GET /api/portal-portfolio/bootstrap` → tabs are rebuilt from the config (symbols = watchlist ∪ positions of the mapped account), share counts set from positions, tax buckets and thresholds applied. Stock objects are kept where symbols match so charts/flags don't flicker. Window geometry, opacity, theme and scale stay local.
*   **Push**: any persisted local change rebuilds the config JSON; if it differs from the last known server state it is `PUT` after a 2.5 s debounce. Editing a share count in a mapped tab becomes a server **trade** (BUY/SELL of the delta at the current price, with step-up reauth via `/api/reauth`); if the server refuses, the local value reverts. Applying a Fidelity confirmation posts the trade with the email's price/date. Normalize, screenshot import and `.pwatch` open are refused while sync is on (they would overwrite server holdings).
*   **Flags to the web**: every hour (and after a manual sync) the desktop pushes its computed flags (earnings, news, options, insider, RVOL, momentum) to `POST /api/portal-portfolio/signals`, so the holdings page shows the same icons and explanations. RSI/MACD themselves are also computed server-side (`api/shared/portfolio-signals.js`, a port of `TechnicalIndicators.cs`) so the web and phone never depend on the desktop being on.

*   **Row add/remove with sync on**: deleting a row from an account tab records a SELL of the server's whole position for that account (so the site, phone and other desktops drop it too); if the server refuses, the row is put back. A row with shares arriving in an account tab (e.g. dragged from another tab) journals the difference as a BUY/SELL. Watchlist-only rows need no trade: the debounced config push drops/adds them. Also reachable from the widget's right-click menu, not only the main window's ☰ menu.
*   **Cash with sync on**: each account's cash balance (`holdings.cashByAccount` in the bootstrap) rides on that tab's money-market row (SPAXX by default; 1 share = $1), so it counts in the tab total and the grand total exactly as the broker's account total does. The row is created on pull when the account has cash and the tab has none. Editing the row's share count does **not** journal a trade: it sets the account's cash on the server (`POST /api/portal-portfolio/cash`, same step-up reauth as a trade) and reverts if the server refuses. This is how withdrawals, deposits, dividends, interest and fees get corrected, since Fidelity sends no trade confirmation for them. Trades still move cash on their own, server-side.

### 3.6. Tabbed Portfolio
*   **Overview**: The application supports multiple portfolios organized via tabs, allowing users to categorize holdings (e.g., "Long Term", "Speculative", "Tech Sector").
*   **Management**:
    *   **Create**: Click the `+` button in the tab header to create a new empty portfolio tab.
    *   **Rename**: Double-click a tab header to enter edit mode. Press Enter or click away to save.
    *   **Delete**: Hovering over a tab reveals an `x` button. Deleting a tab requires confirmation if it contains stocks.
    *   **Reorder**: Tabs can be reordered via drag-and-drop. Visual indicators show the drop target.
    *   **Duplicate**: Right-click a tab to duplicate it (including all stocks and share counts).
*   **Behaviors**:
    *   **Include in Total**: Each tab has a checkbox to "Include in Total". Unchecking this excludes the tab's value from the global "Total Portfolio" aggregation.
    *   **Per-Tab Visualization**: Each tab features its own mini pie chart in the header, visualizing the asset allocation within that specific portfolio.
    *   **Scrolling**: The tab bar supports horizontal scrolling with dynamic arrow buttons that appear when tabs overflow the available width.

### 3.7. Tax Status Allocation
*   **Overview**: Provides a high-level view of the portfolio's tax exposure by categorizing assets into tax buckets (e.g., Taxable, Roth, Traditional IRA).
*   **Configuration**:
    *   **Per-Tab Settings**: Each portfolio tab can be assigned a specific tax allocation profile (e.g., "100% Roth" or "50% Taxable / 50% Traditional").
    *   **Edit Dialog**: Accessed via the context menu on a tab header, allowing users to define custom percentage splits across various tax status types.
*   **Aggregation Logic**:
    *   The application calculates a global tax allocation by weighting each tab's allocation against the total market value of the stocks contained within that tab.
    *   **Example**: If Tab A ($10k) is 100% Roth and Tab B ($10k) is 100% Taxable, the global allocation is 50% Roth / 50% Taxable.
*   **Visualization**:
    *   **Aggregate Chart**: A dedicated pie chart in the main dashboard visualizes the total portfolio's tax breakdown.

### 3.8. Merged Portfolio View
*   **Toggle**: "Merged View" checkbox in the main UI.
*   **Functionality**:
    *   **Aggregation**: Dynamically combines stocks from all tabs that have "Include in Total" checked.
    *   **Grouping**: Stocks with the same symbol across different tabs are grouped into a single entry, with their share counts summed.
    *   **Visuals**:
        *   Hides the tab headers to reinforce the unified nature of the view.
        *   Displays a "Merged View (Read-Only)" banner at the top of the list.
    *   **Read-Only**: Share counts in this view are read-only. To modify holdings, users must switch back to the specific tab where the stock resides.
    *   **Import Behavior**: Importing data while in Merged View automatically disables the view and switches to the imported tab (or the first valid tab) to prevent confusion.

### 3.9. CUSIP Support
*   **Overview**: The application supports tracking private CUSIPs (often used for private equity or specific fund classes) by mapping them to public equivalent funds.
*   **Mechanism**:
    *   **AI Resolution**: When a CUSIP is encountered, the system uses Gemini AI to identify a publicly traded fund that tracks the same underlying assets or index.
    *   **Conversion Ratio**: The system calculates a "Tracking Ratio" to equate the private CUSIP's value to the public fund's share price. This ensures the portfolio value remains accurate even though the tracking symbol differs.
*   **Entry Points**:
    *   **Manual Search**: Entering a valid 9-character CUSIP in the main search bar triggers the resolution process. Users are prompted to confirm the fund name and quantity/value to establish the tracking baseline.
    *   **Screenshot Import**: The screenshot import tool automatically detects CUSIPs in the image text. It attempts to resolve them in bulk during the import process, flagging any that cannot be tracked.

### 3.10. Screenshot Import
*   **Overview**: Allows users to bulk import holdings by pasting screenshots of their brokerage accounts.
*   **Workflow**:
    *   **Input**: Users paste images (Ctrl+V) into the import window.
    *   **Processing**: Images are sent to a secure, stateless Azure service powered by Gemini AI.
    *   **Extraction**: The AI identifies Account Names, Symbols/Fund Names, Share Counts, and Values.
*   **Capabilities**:
    *   **Multi-Account Support**: Automatically detects different accounts in the screenshots and creates separate portfolio tabs for each (e.g., "Fidelity - Individual", "Vanguard - Roth IRA").
    *   **CUSIP Detection**: Identifies private CUSIPs and attempts to resolve them to public equivalents (see Section 3.9).
    *   **Privacy**: The processing is anonymous and stateless; no images or data are logged or stored on the server.
*   **Limitations**:
    *   **Duplicates**: Does not automatically deduplicate holdings if the same position is pasted multiple times.
    *   **Accuracy**: Relies on OCR and AI interpretation; results should be verified by the user.

## 4. Data Persistence & Settings

### 4.1. Settings File
*   **Location**: `%AppData%\PortfolioWatch\settings.json`.
*   **Format**: JSON.
*   **Content**:
    *   Window positions and dimensions.
    *   Portfolios (Name, Stocks, Share Counts, "Include in Total" preference).
    *   User preferences (Theme, Opacity, Sort Order, Range).
    *   Update settings (Last check time, Snooze time).
    *   Momentum alert settings (enabled, heads-up, held-only, RSI thresholds) and the alert history; per-stock last RSI/MACD values and alert de-duplication dates. Daily close history itself is not persisted (re-fetched on startup).

### 4.2. Import/Export
*   **Export**: Saves the current watchlist and settings to a user-selected JSON file.
    *   **Standard Export**: Exports the portfolio exactly as is.
    *   **Normalized Export**: Allows exporting the portfolio with share counts adjusted to match a target total value (e.g., $1,000,000) while maintaining the current asset allocation percentages. Useful for modeling or sharing strategies without revealing actual wealth.
        *   **Tax Allocations**: Includes tax allocation details in the export. If exported from Merged View, it uses the aggregated tax allocations; otherwise, it uses the active tab's allocations.
    *   **Metadata**: Exports include the Portfolio Name (`WindowTitle`) to ensure the context is preserved upon import.
*   **Import**: Loads watchlist and settings from a JSON file, merging/overwriting current state and restoring the Portfolio Name.

### 4.3. Start with Windows
*   **Implementation**: Uses Windows Registry (`HKCU\Software\Microsoft\Windows\CurrentVersion\Run`).
*   **Toggle**: Checkbox in the Settings menu.

## 5. Auto-Update System

### 5.1. Update Check
*   **Source**: GitHub Releases API (latest release).
*   **Frequency**:
    *   **Startup**: Checks immediately on app launch.
    *   **Daily**: Checks every 24 hours if the app is left running.
    *   **Manual**: "Check for updates" button in the context menu.
*   **Logic** (`UpdateService.IsReleaseNewer`): an update is offered only when the running file's SHA-256 matches no release asset **and** the release is ahead of the running build:
    *   release tag version (stripping 'v') higher than the assembly version: offered;
    *   lower: never offered, whatever its date;
    *   equal: offered only if the release was published after this build was made;
    *   a tag that is not a version number: dates alone decide.
*   **Why**: until 2026-12-16 a hash mismatch alone counted as "update available". A build made on this machine never matches a published hash, so the app offered the v1.0 release of 2025-12-12 as an update and replaced the 1.1.0 build with it (dropping every newer setting from `settings.json` on its first save).
*   **Publishing a release**: raise `<Version>` in the csproj first and tag the release with that number; a release whose tag is not above the builds already in use is ignored by them.

### 5.2. Update Application
*   **Verification**:
    *   Downloads `SHA256SUMS` from the release assets.
    *   Calculates SHA256 hash of the downloaded executable.
    *   Aborts if hashes do not match.
*   **Installation**:
    1.  Downloads the new `.exe` to a temporary location.
    2.  Generates a temporary batch script (`update.bat`).
    3.  **Batch Script Logic**:
        *   Waits for the current process to exit (looping check).
        *   Overwrites the old `.exe` with the new one.
        *   Restarts the application.
        *   Deletes itself.
    4.  App launches the batch script and shuts down.

## 6. Technical Components

### 6.1. Services
*   **`StockService`**:
    *   `HttpClient` management (headers, timeouts).
    *   Parsing logic for Yahoo Finance HTML/JSON and Nasdaq JSON.
    *   Parallel data fetching for quotes (using `Task.WhenAll`).
*   **`SettingsService`**:
    *   Serialization/Deserialization of `AppSettings`.
    *   Registry management for startup.
*   **`UpdateService`**:
    *   GitHub API interaction.
    *   File download and hash verification.
    *   Batch script generation.

### 6.2. ViewModels
*   **`MainViewModel`**:
    *   **State**: Manages `ObservableCollection<Stock>`, search results, and UI state (Busy, Portfolio Mode, etc.).
    *   **Timers**:
        *   `_timer` (60s): Refreshes stock prices.
        *   `_earningsTimer` (4h): Refreshes earnings data.
    *   **Commands**: RelayCommands for all UI interactions (Refresh, Add, Remove, Sort, etc.).

### 6.3. Converters
*   **`SparklineConverter`**: Converts a `List<double>` of prices into a `StreamGeometry` for drawing the graph.
*   **`PieSliceConverter`**: Converts a percentage (0-1) into a pie slice `StreamGeometry`.
*   **`ValueConverters`**: Formatting helpers (Zero to Empty String).
*   **`VisibilityConverters`**: Boolean/Double to Visibility logic.

## 7. External Dependencies
*   `CommunityToolkit.Mvvm`: MVVM pattern support (ObservableObject, RelayCommand).
*   `Hardcodet.NotifyIcon.Wpf`: System tray icon support.
*   `Newtonsoft.Json`: JSON parsing (for API responses).
*   `System.Text.Json`: JSON serialization (for settings).
*   `HtmlAgilityPack`: HTML parsing (for Yahoo Finance scraping).

### Batched alert toasts (digest)
Momentum alerts no longer pop one Windows toast each. New alerts queue for a 25-second settle
window, and while nobody has touched the keyboard or mouse for two minutes (GetLastInputInfo)
they keep accumulating. When input resumes, everything queued since you stepped away arrives as
ONE tray balloon (`Views/AlertDigestBalloon`): "📣 N momentum signals since 6:32 AM", firm signals
first, then heads-ups, each with price, RSI, held shares and time. Click it for the full alert
history window; ✕ dismisses. A lone alert still uses the ordinary toast. The same digest idea is
mirrored on the holdings page (🔔 Alerts bell, browser Notification API while the page is open)
and in the Android widget 1.11 (one notification per batch, polled every 10 minutes).

### Fidelity sync (orders page, same day)

Menu: *Fidelity trade sync -> Sync from Fidelity now (today's orders)...* (`SyncFromFidelityCommand`, `MainViewModel.FidelitySync.cs`). Requires Labyrinth Park sync to be on.

- **Why**: Fidelity's trade-confirmation email (the Gmail path) arrives the morning after a trade and has no share count. The Activity & Orders page has account, shares, fill price and amount the moment an order fills.
- **How**: `Views/FidelitySyncWindow` hosts Fidelity's own site in a private WebView2 profile (`%APPDATA%/PortfolioWatch/webview2-fidelity`, password autosave on). The user signs in on Fidelity's page; the window only reads: the Activity & Orders page text, then the Positions grid rows (cells by ag-grid `col-id`: `sym`, `qty`, `curVal`, `cstBasTot`). It types and clicks nothing on Fidelity, with one exception: the sign-in form, when a sign-in has been saved (next section).
- **Parsing is server-side** (`site/api/shared/fidelity-activity.js`, shared with the holdings page's paste dialog): `POST /api/portal-portfolio/fidelity/preview` classifies each order (new / already recorded / account not tracked / not filled) and compares cash and share counts; `POST .../fidelity/apply` journals the ticked fills and sets the ticked cash balances. Each fill has a stable `externalId`, so running the sync twice cannot double-record.
- **Cash**: compared as Fidelity cash + pending activity (unsettled trades) against the book after the new fills. A cash correction is pre-ticked only when that account's share counts all match.
- **Email follow-up**: when the confirmation email arrives next morning, `RetireConfirmationsAlreadyJournaledAsync` marks lines whose trade is already journaled (same action, price, account, within five days) as "Already recorded" instead of asking for a share count.

### Fidelity automatic sync (saved sign-in)

Menu: *Fidelity trade sync -> Fidelity sign-in...* (`SetupFidelityLoginCommand`, `MainViewModel.FidelityAuto.cs`). Asked for once on first run of this version.

- **What**: with a saved sign-in the app signs in to Fidelity by itself and runs the same orders + positions read as above, with nobody watching, then records the new fills and the cash corrections the dialog would have pre-ticked.
- **Storage**: `AppSettings.FidelityLogin` (`UsernameProtected`, `PasswordProtected`), DPAPI for the current Windows user, same as the Gmail App Password. Not in the config pushed to labyrinthpark.org, not in exports, never logged.
- **Sign-in** (`FidelitySyncWindow.SubmitSignInAsync`): on `/prgw/digital/signin/retail`, `#dom-username-input` (or `#dom-select-username` when Fidelity remembers the username), `#dom-pswd-input`, `#dom-login-button`. Text goes in through DevTools `Input.insertText` and Enter, i.e. as keyboard input. This is the only form the app ever fills in on Fidelity.
- **Schedule** (`FidelityAutoInterval`, New York time, weekdays): every 15 minutes 9:00 to 16:30, hourly to 20:15, nothing overnight or at weekends. Also run at once after a partial-fill or unreadable alert email, and right after a sign-in is saved.
- **Parked window**: the unattended window sits off screen (tool window, not in Alt+Tab) and is kept alive between runs so the Fidelity session carries over; it is closed out of hours.
- **Guard rails**: one sign-in attempt per run; a sign-in Fidelity calls wrong sets `SignInRejected` and is never tried again until re-entered; two sign-ins in a row with no clear answer do the same; a security-code prompt brings the window on screen for the owner (the app never answers it) and, if ignored for an hour, pauses automatic runs for two hours; "Remember this device" is pre-ticked on that screen.
- **Log**: `%APPDATA%/PortfolioWatch/fidelity-auto.log` (page states and outcomes, no secrets).
- **Relation to the alert emails**: the execution-alert email path still records fills within about two minutes without signing in to anything. This path adds what emails cannot: partial fills, missed emails, and cash that moves without a trade.

### Technical chart and graph signals ("fancy graphs")

- **Open**: click a stock row's graph, or "Open the full chart" in the Momentum popup (`OpenTechnicalChartCommand`, `MainViewModel.Charts.cs`). One window per symbol (`Views/TechnicalChartWindow`), not modal, follows the live price.
- **What it draws** (`Controls/TechnicalChart.cs`, one custom-rendered element): daily closes with the 12 / 26-day EMAs; the MACD panel (MACD line in the theme's foreground colour, i.e. black on the light theme; signal line red; the gap as bars); the RSI panel with its bands. Range 3M / 6M / 1Y.
- **Past signals** (`ChartAnalysis.Events`): MACD crosses are triangles on the price line and dots where the two lines meet; RSI events are diamonds (solid = the trigger, leaving a zone; hollow = entering a zone). Green is the buy side, red the sell side. Hovering one shows the date, the close that day, the change since, and what it means.
- **Trigger prices** (`ChartAnalysis.Levels`): the close at which the NEXT signal fires, drawn as a dashed line with a tag in the right margin when it is near (within 6%, or RSI inside its approach band, or MACD converging) and listed under the chart always. These are exact, not estimates: EMA and Wilder smoothing are linear in the coming close, so `P* = (S - Ef(1-kf) + Es(1-ks)) / (kf - ks)` puts MACD on its signal line, and `d = (n-1)(rL - G)` (up) or `(n-1)(L - G/r)` (down), `r = T/(100-T)`, puts RSI on threshold `T`. "Today's close" when the last bar is today's, otherwise "the next close". Checked against an independent recomputation (gap 0.0000, RSI 30.00 / 70.00).
- **On the row graphs** (menu: Momentum -> *Show MACD / RSI on the graphs*, `ShowChartSignals`, on by default): `Controls/RowSignalOverlay.cs` draws over the price line in real pixels, reproducing the sparkline converters' mapping: the MACD line and red signal line as hairlines with a dot at each cross (daily values, so only on ranges spanning 12+ trading days; needs 240 px), a small triangle (MACD cross) or diamond (RSI trigger) on the price line at every past signal (needs 170 px), and a short dashed line at the right-hand end at each near trigger price, with the price printed (needs 320 px; a price off the graph's range is named at the top or bottom edge with an arrow). The element takes no mouse input; `MainWindow.FillSignalTooltip` asks it `EventAt` / `LevelAt` and the graph tooltip shows that signal in full (what, date, close, change since, meaning).
- **Ranges**: 3M and 6M were added between 30D and 1Y (`3mo`, `6mo`: daily bars; volume bucketed daily / weekly). The site's display-config whitelist accepts them (site commit be785c2). Daily closes for the indicators are now fetched for two years so a one-year graph has MACD from its first bar.
- **Chart window placement**: the main window is always-on-top, so the chart opens beside it when the screen has room and is itself always-on-top when it does not; either way it is raised above the foreground app when opened.
- **Wording**: these are what the indicators say ("buy signal" is the textbook name of the event), not advice. The window says so.
- **Checking a change**: `PortfolioWatch.exe --render-chart SYMBOL out.png [bars] [hoverX,hoverY]` (`Helpers/ChartRenderHarness.cs`) draws the window to a PNG without starting the app, plus `out.png.row.png` (the row graph overlay, 5x) and `out.png.txt` (levels and recent events).
- **Signal strength** (`SignalStrength` in `Helpers/ChartAnalysis.cs`): every signal is rated by whether the other indicator agrees, because a MACD cross on its own misfires often. MACD buy cross, scored on three things (sells mirror it): (1) washed out going in: lowest RSI of the previous 10 bars oversold = 2 points, within the approach band = 1, within twice the band = 0.5; (2) not already run: RSI on the day within twice the band of oversold = +1, under 50 = +0.5, over 60 = -1; (3) MACD line below zero at the cross = +0.5. Strong is 2.5+, Moderate 1.5+, else Weak. The row chip rates a cross from the last three days as the setup stands today, so the rating fades as the move runs; the row's RSI readout shows the recent extreme being judged ("RSI 48 (low 27)"). History: v1 looked back only (Strong beside a neutral RSI with nothing on the row to explain it); v2 used only the day's RSI (too strict: MACD lags, so almost nothing could be Strong); v3 is this combination, at Jon's request that it be correct rather than either of our first ideas. RSI trigger (leaving a zone): Strong when MACD already confirms (right side of its signal line, or crossed within 5 bars), else Moderate. RSI entering a zone is a heads-up and always Weak. Strong signals are drawn larger with a ring (and a BUY / SELL tag on the full chart), weak ones small and faint; trigger prices carry a star when strong; the row chip reads "★ MACD ▲ today" or "MACD ▲ today · weak"; hover cards give the reason ("RSI was oversold (27) 6 trading days earlier; it was 46 at the cross; MACD is turning up from below zero"). A weak cross is demoted to a heads-up alert; a strong one is announced as STRONG.
- **Hairlines on 1D / 5D**: a daily MACD is a single point on a one-day graph, so there the hairlines are the MACD of the graph's own 5- or 15-minute bars (fainter, no cross dots; the buy / sell signals stay the daily ones). The tooltip says which kind is showing. Width thresholds: markers 100, hairlines 130, printed trigger prices 250.
- **Fidelity session across restarts**: after each successful unattended run the session cookies are saved DPAPI-encrypted (`%APPDATA%/PortfolioWatch/fidelity-session.dat`) and restored once at the next start if under 40 minutes old, so updating the app does not cost an authenticator code.

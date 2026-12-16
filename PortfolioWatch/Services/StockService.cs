using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Globalization;
using System.Net;
using System.IO;
using System.Windows.Media.Imaging;
using PortfolioWatch.Models;

namespace PortfolioWatch.Services
{
    public class StockService : IStockService
    {
        private readonly List<Stock> _stocks;
        private readonly List<Stock> _indexes;
        private readonly HttpClient _httpClient;
        private string _crumb = string.Empty;
        private bool _crumbAttempted = false;

        public event Action<Stock, Helpers.MomentumEvent>? MomentumSignalDetected;

        // Recompute RSI/MACD for a stock (cheap: ~250 points) and surface any new events.
        // Indexes get their indicators computed (shown in the UI) but never raise alerts.
        private void RunMomentum(Stock stock)
        {
            try
            {
                var events = stock.RecalculateMomentum();
                if (events.Count == 0) return;
                bool isIndex;
                lock (_indexes) { isIndex = _indexes.Contains(stock); }
                if (isIndex) return;
                foreach (var ev in events)
                {
                    MomentumSignalDetected?.Invoke(stock, ev);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Momentum calc failed for {stock.Symbol}: {ex.Message}");
            }
        }

        // Fallback cache of upcoming earnings dates keyed by symbol. Built from Nasdaq's
        // per-day calendar endpoint (api/calendar/earnings?date=...) because the per-symbol
        // analyst/{symbol}/earnings-date endpoint sometimes returns an empty announcement
        // (e.g. when Zacks hasn't published the date), even on the morning of report day.
        private readonly Dictionary<string, DateTime> _upcomingEarningsCalendar =
            new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private DateTime? _upcomingEarningsCalendarBuiltFor;
        private readonly SemaphoreSlim _upcomingEarningsCalendarLock = new SemaphoreSlim(1, 1);

        private async Task<T> ExecuteWithRetryAsync<T>(Func<Task<T>> action, int maxRetries = 3, int delayMs = 1000)
        {
            for (int i = 0; i < maxRetries; i++)
            {
                try
                {
                    return await action();
                }
                catch (Exception ex) when (i < maxRetries - 1)
                {
                    System.Diagnostics.Debug.WriteLine($"Retry attempt {i + 1} failed: {ex.Message}");
                    await Task.Delay(delayMs * (i + 1));
                }
            }
            return await action();
        }

        public StockService()
        {
            var handler = new HttpClientHandler
            {
                AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate,
                UseCookies = true,
                CookieContainer = new CookieContainer()
            };
            _httpClient = new HttpClient(handler);
            _httpClient.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/91.0.4472.124 Safari/537.36");
            _httpClient.DefaultRequestHeaders.Add("Accept", "application/json, text/plain, */*");
            _httpClient.DefaultRequestHeaders.Add("Accept-Language", "en-US,en;q=0.9");

            _indexes = new List<Stock>
            {
                new Stock { Symbol = "^DJI", Name = "Dow Jones" },
                new Stock { Symbol = "^IXIC", Name = "Nasdaq" },
                new Stock { Symbol = "^GSPC", Name = "S&P 500" }
            };

            _stocks = GetDefaultStocks();
        }

        public List<Stock> GetDefaultStocks()
        {
            return new List<Stock>
            {
                new Stock { Symbol = "MSFT", Name = "Microsoft Corp" },
                new Stock { Symbol = "AAPL", Name = "Apple Inc" },
                new Stock { Symbol = "GOOGL", Name = "Alphabet Inc" },
                new Stock { Symbol = "AMZN", Name = "Amazon.com Inc" },
                new Stock { Symbol = "TSLA", Name = "Tesla Inc" },
                new Stock { Symbol = "NVDA", Name = "NVIDIA Corp" },
                new Stock { Symbol = "META", Name = "Meta Platforms" },
                new Stock { Symbol = "NFLX", Name = "Netflix Inc" },
                new Stock { Symbol = "AMD", Name = "Advanced Micro Devices" },
                new Stock { Symbol = "INTC", Name = "Intel Corp" }
            };
        }

        public Task<ServiceResult<List<Stock>>> GetStocksAsync()
        {
            return Task.FromResult(ServiceResult<List<Stock>>.Ok(_stocks));
        }

        public Task<ServiceResult<List<Stock>>> GetIndexesAsync()
        {
            return Task.FromResult(ServiceResult<List<Stock>>.Ok(_indexes));
        }

        public async Task<ServiceResult<List<(string Symbol, string Name)>>> SearchStocksAsync(string query)
        {
            if (string.IsNullOrWhiteSpace(query)) 
                return ServiceResult<List<(string, string)>>.Ok(new List<(string, string)>());

            try
            {
                var url = $"https://query1.finance.yahoo.com/v1/finance/search?q={Uri.EscapeDataString(query)}&quotesCount=10&newsCount=0";
                var response = await ExecuteWithRetryAsync(() => _httpClient.GetStringAsync(url));
                
                using var doc = JsonDocument.Parse(response);
                var quotes = doc.RootElement.GetProperty("quotes");
                
                var results = new List<(string Symbol, string Name)>();
                
                foreach (var quote in quotes.EnumerateArray())
                {
                    if (quote.TryGetProperty("symbol", out var symbolProp))
                    {
                        string symbol = symbolProp.GetString() ?? "";
                        string name = "";
                        
                        if (quote.TryGetProperty("shortname", out var nameProp))
                            name = nameProp.GetString() ?? "";
                        else if (quote.TryGetProperty("longname", out var longNameProp))
                            name = longNameProp.GetString() ?? "";
                            
                        if (!string.IsNullOrEmpty(symbol))
                        {
                            results.Add((symbol, name ?? symbol));
                        }
                    }
                }
                
                return ServiceResult<List<(string, string)>>.Ok(results);
            }
            catch (Exception ex)
            {
                return ServiceResult<List<(string, string)>>.Fail($"Search failed: {ex.Message}");
            }
        }

        public async Task<ServiceResult<(string Symbol, string Name)>> GetStockDetailsAsync(string query)
        {
            var searchResult = await SearchStocksAsync(query);
            if (!searchResult.Success)
            {
                return ServiceResult<(string, string)>.Fail(searchResult.ErrorMessage ?? "Unknown error");
            }

            var results = searchResult.Data;
            if (results == null || results.Count == 0)
            {
                 return ServiceResult<(string, string)>.Fail("Stock not found");
            }

            var match = results.FirstOrDefault(r => r.Symbol.Equals(query, StringComparison.OrdinalIgnoreCase));
            
            if (match.Symbol == null && results.Count > 0)
            {
                // If no exact match, take the first one
                match = results[0];
            }
            
            if (string.IsNullOrEmpty(match.Symbol))
            {
                 return ServiceResult<(string, string)>.Fail("Stock not found");
            }

            return ServiceResult<(string, string)>.Ok(match);
        }

        public async Task<ServiceResult<List<StockSearchResult>>> GetQuotesAsync(IEnumerable<string> symbols)
        {
            var symbolList = symbols.ToList();
            if (!symbolList.Any()) 
                return ServiceResult<List<StockSearchResult>>.Ok(new List<StockSearchResult>());

            try 
            {
                await EnsureCrumbAsync();
                
                var joinedSymbols = string.Join(",", symbolList.Select(Uri.EscapeDataString));
                var url = $"https://query1.finance.yahoo.com/v7/finance/quote?symbols={joinedSymbols}&crumb={_crumb}";
                
                var response = await ExecuteWithRetryAsync(() => _httpClient.GetStringAsync(url));
                
                using var doc = JsonDocument.Parse(response);
                if (doc.RootElement.TryGetProperty("quoteResponse", out var quoteResponse) && 
                    quoteResponse.TryGetProperty("result", out var result) && 
                    result.ValueKind == JsonValueKind.Array)
                {
                    var searchResults = new List<StockSearchResult>();
                    
                    foreach (var item in result.EnumerateArray())
                    {
                        var quote = new StockSearchResult();
                        
                        if (item.TryGetProperty("symbol", out var sym))
                            quote.Symbol = sym.GetString() ?? "";
                            
                        if (item.TryGetProperty("regularMarketPrice", out var price))
                            quote.Price = price.GetDouble();
                            
                        if (item.TryGetProperty("regularMarketChange", out var change))
                            quote.Change = change.GetDouble();
                            
                        if (item.TryGetProperty("regularMarketChangePercent", out var changePct))
                            quote.ChangePercent = changePct.GetDouble();

                        if (item.TryGetProperty("shortName", out var name))
                            quote.Name = name.GetString() ?? "";
                        else if (item.TryGetProperty("longName", out var longName))
                            quote.Name = longName.GetString() ?? "";

                        if (!string.IsNullOrEmpty(quote.Symbol))
                        {
                            searchResults.Add(quote);
                        }
                    }
                    
                    return ServiceResult<List<StockSearchResult>>.Ok(searchResults);
                }
                
                return ServiceResult<List<StockSearchResult>>.Fail("Invalid response format from quote endpoint");
            }
            catch (Exception ex)
            {
                return ServiceResult<List<StockSearchResult>>.Fail($"Failed to get quotes: {ex.Message}");
            }
        }

        public void SetStocks(List<Stock> stocks)
        {
            _stocks.Clear();
            _stocks.AddRange(stocks);
        }

        public Stock CreateStock(string symbol, string? name = null, string range = "1d")
        {
            symbol = symbol.ToUpper();
            if (string.IsNullOrEmpty(name)) name = symbol;
            
            var stock = new Stock
            {
                Symbol = symbol,
                Name = name
            };
            
            // Fire and forget update
            _ = UpdateAllStockDataAsync(stock, range);

            return stock;
        }

        private string GetEffectiveSymbol(Stock stock)
        {
            return (stock.IsCusip && !string.IsNullOrEmpty(stock.TrackingFundSymbol)) 
                ? stock.TrackingFundSymbol 
                : stock.Symbol;
        }

        private async Task UpdateAllStockDataAsync(Stock stock, string range)
        {
            await EnsureCrumbAsync();
            // Kick off the 100-day-avg-volume refresh as fire-and-forget so price
            // refresh never blocks on it. EnsureHundredDayAverageVolumeAsync is
            // self-throttled (cached per stock per UTC day).
            _ = Task.Run(() => EnsureHundredDayAverageVolumeAsync(stock));
            _ = Task.Run(() => EnsureDailyClosesAsync(stock));
            await Task.WhenAll(
                UpdateStockDataAsync(stock, range),
                UpdateStockAuxiliaryDataAsync(stock)
            );
        }

        private async Task UpdateStockAuxiliaryDataAsync(Stock stock)
        {
            await Task.WhenAll(
                UpdateStockEarningsAsync(stock),
                UpdateStockNewsAsync(stock),
                UpdateOptionsDataAsync(stock),
                UpdateInsiderDataAsync(stock),
                UpdateRVolDataAsync(stock)
            );
        }

        private async Task EnsureCrumbAsync()
        {
            if (!string.IsNullOrEmpty(_crumb) || _crumbAttempted) return;
            _crumbAttempted = true;

            try
            {
                // 1. Get Cookies
                await ExecuteWithRetryAsync(() => _httpClient.GetAsync("https://fc.yahoo.com"));
                
                // 2. Get Crumb
                string crumbUrl = "https://query1.finance.yahoo.com/v1/test/getcrumb";
                _crumb = await ExecuteWithRetryAsync(() => _httpClient.GetStringAsync(crumbUrl));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to get crumb: {ex.Message}");
            }
        }

        public void AddStock(string symbol)
        {
            var stock = CreateStock(symbol);
            _stocks.Add(stock);
        }

        public void RemoveStock(Stock stock)
        {
            _stocks.Remove(stock);
        }

        public async Task<ServiceResult<bool>> UpdatePricesAsync(string range = "1d")
        {
            try
            {
                // Refresh per-bar baseline data in the background. Cached after the
                // first successful fetch each day, so this is essentially free on
                // subsequent ticks.
                foreach (var s in _stocks.Concat(_indexes))
                {
                    var captured = s;
                    _ = Task.Run(() => EnsureHundredDayAverageVolumeAsync(captured));
                    _ = Task.Run(() => EnsureDailyClosesAsync(captured));
                }

                var tasks = _stocks.Concat(_indexes).Select(s => UpdateStockDataAsync(s, range));
                await Task.WhenAll(tasks);
                return ServiceResult<bool>.Ok(true);
            }
            catch (Exception ex)
            {
                return ServiceResult<bool>.Fail($"Failed to update prices: {ex.Message}");
            }
        }

        public async Task<ServiceResult<bool>> UpdateEarningsAsync()
        {
            try
            {
                await EnsureUpcomingEarningsCalendarAsync();
                var tasks = _stocks.Select(stock => UpdateStockEarningsAsync(stock));
                await Task.WhenAll(tasks);
                return ServiceResult<bool>.Ok(true);
            }
            catch (Exception ex)
            {
                return ServiceResult<bool>.Fail($"Failed to update earnings: {ex.Message}");
            }
        }

        // Builds (or refreshes once per day) a symbol -> earnings-date map by walking
        // Nasdaq's daily calendar endpoint for today through today + 7 days. Used as a
        // fallback when the per-symbol earnings-date endpoint has no announcement.
        private async Task EnsureUpcomingEarningsCalendarAsync()
        {
            var today = DateTime.Now.Date;
            if (_upcomingEarningsCalendarBuiltFor == today) return;

            await _upcomingEarningsCalendarLock.WaitAsync();
            try
            {
                if (_upcomingEarningsCalendarBuiltFor == today) return;

                var fresh = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
                for (int offset = 0; offset <= 7; offset++)
                {
                    var day = today.AddDays(offset);
                    var url = $"https://api.nasdaq.com/api/calendar/earnings?date={day:yyyy-MM-dd}";
                    try
                    {
                        var json = await ExecuteWithRetryAsync(() => _httpClient.GetStringAsync(url));
                        using var doc = JsonDocument.Parse(json);
                        if (!doc.RootElement.TryGetProperty("data", out var data) ||
                            data.ValueKind != JsonValueKind.Object) continue;
                        if (!data.TryGetProperty("rows", out var rows) ||
                            rows.ValueKind != JsonValueKind.Array) continue;

                        foreach (var row in rows.EnumerateArray())
                        {
                            if (!row.TryGetProperty("symbol", out var symProp)) continue;
                            var sym = symProp.GetString();
                            if (string.IsNullOrWhiteSpace(sym)) continue;
                            // First occurrence wins: dates are visited in chronological order,
                            // so a stock that appears on multiple days keeps the earliest one.
                            if (!fresh.ContainsKey(sym)) fresh[sym] = day;
                        }
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"Earnings calendar fetch failed for {day:yyyy-MM-dd}: {ex.Message}");
                    }
                }

                _upcomingEarningsCalendar.Clear();
                foreach (var kv in fresh) _upcomingEarningsCalendar[kv.Key] = kv.Value;
                _upcomingEarningsCalendarBuiltFor = today;
            }
            finally
            {
                _upcomingEarningsCalendarLock.Release();
            }
        }

        public async Task<ServiceResult<bool>> UpdateNewsAsync()
        {
            try
            {
                var tasks = _stocks.Select(stock => UpdateStockNewsAsync(stock));
                await Task.WhenAll(tasks);
                return ServiceResult<bool>.Ok(true);
            }
            catch (Exception ex)
            {
                return ServiceResult<bool>.Fail($"Failed to update news: {ex.Message}");
            }
        }

        public async Task<ServiceResult<bool>> UpdateAuxiliaryDataAsync()
        {
            try
            {
                await EnsureCrumbAsync();
                var tasks = _stocks.Concat(_indexes).Select(stock => UpdateStockAuxiliaryDataAsync(stock));
                await Task.WhenAll(tasks);
                return ServiceResult<bool>.Ok(true);
            }
            catch (Exception ex)
            {
                return ServiceResult<bool>.Fail($"Failed to update auxiliary data: {ex.Message}");
            }
        }

        public async Task<ServiceResult<bool>> UpdateAllDataAsync(string range = "1d")
        {
            try
            {
                await EnsureCrumbAsync();
                var tasks = _stocks.Concat(_indexes).Select(stock => UpdateAllStockDataAsync(stock, range));
                await Task.WhenAll(tasks);
                return ServiceResult<bool>.Ok(true);
            }
            catch (Exception ex)
            {
                return ServiceResult<bool>.Fail($"Failed to update all data: {ex.Message}");
            }
        }

        public Task<ServiceResult<bool>> UpdateLogosAsync()
        {
            // Deprecated: Logos removed
            return Task.FromResult(ServiceResult<bool>.Ok(true));
        }

        private async Task UpdateStockNewsAsync(Stock stock)
        {
            try
            {
                string symbol = GetEffectiveSymbol(stock);
                // Request more items initially to allow for filtering
                var url = $"https://query1.finance.yahoo.com/v1/finance/search?q={symbol}&newsCount=20";
                var response = await ExecuteWithRetryAsync(() => _httpClient.GetStringAsync(url));
                
                using var doc = JsonDocument.Parse(response);
                if (doc.RootElement.TryGetProperty("news", out var newsArray) && newsArray.ValueKind == JsonValueKind.Array)
                {
                    var newsItems = new List<NewsItem>();
                    
                    // Noise Filters
                    var blockedSources = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                    {
                        "The Motley Fool", "Zacks Equity Research", "InvestorPlace", "Seeking Alpha", 
                        "Benzinga", "MarketWatch", "TheStreet", "TipRanks", "Simply Wall St", "GuruFocus",
                        "Barrons", "Bloomberg", "IBD", "Investors Business Daily"
                    };

                    var blockedPrefixes = new[] 
                    { 
                        "Why", "Prediction", "Here's", "3 Stocks", "5 Stocks", "7 Stocks", "Best", "Top", 
                        "Is ", "Should You", "Where Will", "Could ", "Forget ", "Opinion"
                    };

                    var blockedTerms = new[]
                    {
                        "Analyst", "Upgrade", "Downgrade", "Price Target", "Buy Rating", "Sell Rating", 
                        "Strong Buy", "Strong Sell", "Prediction"
                    };

                    // Determine cutoff date (Close of Business on the last full day of trading)
                    var easternZone = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
                    var nowEastern = TimeZoneInfo.ConvertTime(DateTime.Now, easternZone);
                    DateTime cutoff;

                    // Helper to get previous weekday
                    DateTime GetPreviousWeekday(DateTime date)
                    {
                        do { date = date.AddDays(-1); }
                        while (date.DayOfWeek == DayOfWeek.Saturday || date.DayOfWeek == DayOfWeek.Sunday);
                        return date;
                    }

                    // Try to use stock data to determine the last full trading day
                    if (stock.Timestamps != null && stock.Timestamps.Count > 0)
                    {
                        // Timestamps are in Local Time (from UpdateStockDataAsync)
                        var lastTsLocal = stock.Timestamps.Last();
                        var lastTsEastern = TimeZoneInfo.ConvertTime(lastTsLocal, TimeZoneInfo.Local, easternZone);
                        
                        // Check if the last data point represents a market close (>= 15:55)
                        // Market closes at 16:00 ET.
                        bool isMarketClosedForDay = lastTsEastern.Hour >= 16 || (lastTsEastern.Hour == 15 && lastTsEastern.Minute >= 55);
                        
                        if (isMarketClosedForDay)
                        {
                            // We have a full day of data for this date
                            cutoff = lastTsEastern.Date.AddHours(16);
                        }
                        else
                        {
                            // Partial day (market still open, or half-day)
                            // Cutoff is the close of the PREVIOUS trading day
                            cutoff = GetPreviousWeekday(lastTsEastern.Date).AddHours(16);
                        }
                    }
                    else
                    {
                        // Fallback if no data available yet
                        if (nowEastern.DayOfWeek == DayOfWeek.Saturday || nowEastern.DayOfWeek == DayOfWeek.Sunday)
                        {
                             // Weekend -> Last Friday
                             var lastFri = nowEastern.Date;
                             while (lastFri.DayOfWeek != DayOfWeek.Friday) lastFri = lastFri.AddDays(-1);
                             cutoff = lastFri.AddHours(16);
                        }
                        else
                        {
                            // Weekday
                            if (nowEastern.Hour >= 16)
                            {
                                // After close -> Today
                                cutoff = nowEastern.Date.AddHours(16);
                            }
                            else
                            {
                                // Before close -> Yesterday (or Fri)
                                cutoff = GetPreviousWeekday(nowEastern.Date).AddHours(16);
                            }
                        }
                    }

                    foreach (var item in newsArray.EnumerateArray())
                    {
                        if (item.TryGetProperty("providerPublishTime", out var timeProp))
                        {
                            long unixSeconds = timeProp.GetInt64();
                            var publishedAt = DateTimeOffset.FromUnixTimeSeconds(unixSeconds).ToOffset(easternZone.BaseUtcOffset).DateTime;

                            if (publishedAt > cutoff)
                            {
                                string title = item.GetProperty("title").GetString() ?? "";
                                string source = item.TryGetProperty("publisher", out var pub) ? pub.GetString() ?? "" : "";

                                // Apply Filters
                                if (blockedSources.Contains(source)) continue;
                                if (blockedPrefixes.Any(p => title.StartsWith(p, StringComparison.OrdinalIgnoreCase))) continue;
                                if (blockedTerms.Any(t => title.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0)) continue;
                                if (title.Contains("Earnings", StringComparison.OrdinalIgnoreCase)) continue; // Filter earnings noise as we have a flag for that

                                // Relevance Check: Must contain Symbol or Company Name
                                string simpleName = stock.Name.Split(' ')[0];
                                // Avoid matching very short common words if they happen to be the name (unlikely for major stocks but safe to check)
                                if (simpleName.Length < 3 && stock.Name.Contains(" ")) simpleName = stock.Name;

                                bool containsSymbol = title.IndexOf(symbol, StringComparison.OrdinalIgnoreCase) >= 0;
                                bool containsName = title.IndexOf(simpleName, StringComparison.OrdinalIgnoreCase) >= 0;

                                if (!containsSymbol && !containsName) continue;

                                string imageUrl = "";
                                if (item.TryGetProperty("thumbnail", out var thumb) && 
                                    thumb.TryGetProperty("resolutions", out var resolutions) && 
                                    resolutions.ValueKind == JsonValueKind.Array && 
                                    resolutions.GetArrayLength() > 0)
                                {
                                    // Get the second resolution if available (usually better quality), otherwise first
                                    var resIndex = resolutions.GetArrayLength() > 1 ? 1 : 0;
                                    if (resolutions[resIndex].TryGetProperty("url", out var urlProp))
                                    {
                                        imageUrl = urlProp.GetString() ?? "";
                                    }
                                }

                                var newsItem = new NewsItem
                                {
                                    Title = title,
                                    PublishedAt = publishedAt,
                                    Url = item.TryGetProperty("link", out var link) ? link.GetString() ?? "" : "",
                                    Source = source,
                                    ImageUrl = imageUrl
                                };

                                // Image pre-loading removed to improve startup speed
                                // UI will bind to ImageUrl directly

                                newsItems.Add(newsItem);
                            }
                        }
                    }

                    var finalItems = newsItems.OrderByDescending(n => n.PublishedAt).Take(2).ToList();
                    stock.NewsItems = finalItems;

                    // Background Image Pre-caching (Non-blocking)
                    _ = Task.Run(async () =>
                    {
                        foreach (var item in finalItems)
                        {
                            if (!string.IsNullOrEmpty(item.ImageUrl))
                            {
                                try
                                {
                                    var bytes = await _httpClient.GetByteArrayAsync(item.ImageUrl);
                                    
                                    if (System.Windows.Application.Current != null)
                                    {
                                        await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                                        {
                                            try
                                            {
                                                var image = new BitmapImage();
                                                using (var mem = new MemoryStream(bytes))
                                                {
                                                    mem.Position = 0;
                                                    image.BeginInit();
                                                    image.CreateOptions = BitmapCreateOptions.PreservePixelFormat;
                                                    image.CacheOption = BitmapCacheOption.OnLoad;
                                                    image.UriSource = null;
                                                    image.StreamSource = mem;
                                                    image.EndInit();
                                                }
                                                image.Freeze();
                                                item.ImageSource = image;
                                            }
                                            catch { /* Ignore image creation errors */ }
                                        });
                                    }
                                }
                                catch { /* Ignore download errors */ }
                            }
                        }
                    });
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to update news for {stock.Symbol}: {ex.Message}");
            }
        }

        private async Task UpdateStockEarningsAsync(Stock stock)
        {
            try
            {
                string symbol = GetEffectiveSymbol(stock);

                // Ensure the daily earnings calendar is populated so the fallback below
                // can fire even when this method is reached via the per-stock auxiliary
                // refresh path (UpdateStockAuxiliaryDataAsync), not just the bulk path.
                await EnsureUpcomingEarningsCalendarAsync();

                double ParseDouble(JsonElement element, string propName)
                {
                    if (element.TryGetProperty(propName, out var prop))
                    {
                        if (prop.ValueKind == JsonValueKind.Number) return prop.GetDouble();
                        if (prop.ValueKind == JsonValueKind.String && double.TryParse(prop.GetString(), out var val)) return val;
                    }
                    return 0;
                }

                // 1. Check for recent earnings (Beat/Miss)
                var surpriseUrl = $"https://api.nasdaq.com/api/company/{symbol}/earnings-surprise";
                var surpriseResponse = await ExecuteWithRetryAsync(() => _httpClient.GetStringAsync(surpriseUrl));
                
                using var surpriseDoc = JsonDocument.Parse(surpriseResponse);
                
                if (surpriseDoc.RootElement.TryGetProperty("data", out var data) &&
                    data.ValueKind != JsonValueKind.Null &&
                    data.TryGetProperty("earningsSurpriseTable", out var table) &&
                    table.ValueKind != JsonValueKind.Null &&
                    table.TryGetProperty("rows", out var rows) &&
                    rows.ValueKind == JsonValueKind.Array &&
                    rows.GetArrayLength() > 0)
                {
                    var lastReport = rows[0];
                    if (lastReport.TryGetProperty("dateReported", out var dateProp) && dateProp.GetString() is string dateReportedStr)
                    {
                        if (DateTime.TryParse(dateReportedStr, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dateReported))
                        {
                            // Check if reported within last 7 days
                            if ((DateTime.Now.Date - dateReported.Date).TotalDays <= 7 && (DateTime.Now.Date - dateReported.Date).TotalDays >= 0)
                            {
                                var eps = ParseDouble(lastReport, "eps");
                                var forecast = ParseDouble(lastReport, "consensusForecast");
                                var percentSurprise = ParseDouble(lastReport, "percentageSurprise");
                                
                                // Normalize percentage (API returns 23.5 for 23.5%, Model expects 0.235)
                                stock.EarningsSurprisePercent = percentSurprise / 100.0;

                                if (percentSurprise > 0)
                                {
                                    stock.EarningsStatus = "Beat";
                                    stock.EarningsMessage = $"Earnings Beat!\nReported: {dateReported:d}\nActual: {eps}\nForecast: {forecast}\nBeat by: {percentSurprise}%";
                                }
                                else
                                {
                                    stock.EarningsStatus = "Miss";
                                    stock.EarningsMessage = $"Earnings Miss.\nReported: {dateReported:d}\nActual: {eps}\nForecast: {forecast}\nMissed by: {Math.Abs(percentSurprise)}%";
                                }
                                return; // Found recent earnings, no need to check upcoming
                            }
                        }
                    }
                }

                // If we haven't returned by now, it means no recent earnings beat/miss was found.
                // Reset status to None before checking upcoming, so we don't keep stale flags.
                stock.EarningsStatus = "None";

                // 2. Check for upcoming earnings
                // Use analyst endpoint as company endpoint often returns 404
                var dateUrl = $"https://api.nasdaq.com/api/analyst/{symbol}/earnings-date";
                var dateResponse = await ExecuteWithRetryAsync(() => _httpClient.GetStringAsync(dateUrl));

                using var dateDoc = JsonDocument.Parse(dateResponse);

                bool dateAssignedFromAnalyst = false;
                if (dateDoc.RootElement.TryGetProperty("data", out var dateData) &&
                    dateData.ValueKind != JsonValueKind.Null)
                {
                    // Try to parse from announcement string: "Earnings announcement* for LULU: Dec 11, 2025"
                    if (dateData.TryGetProperty("announcement", out var announcementProp) &&
                        announcementProp.GetString() is string announcement)
                    {
                        var parts = announcement.Split(':');
                        if (parts.Length > 1)
                        {
                            var dateStr = parts[1].Trim();
                            // Try parsing "Dec 11, 2025"
                            if (DateTime.TryParse(dateStr, new CultureInfo("en-US"), DateTimeStyles.None, out var earningsDate))
                            {
                                dateAssignedFromAnalyst = true;
                                // Check if upcoming in next 7 days (approx 5 business days)
                                if (earningsDate >= DateTime.Now.Date && (earningsDate - DateTime.Now.Date).TotalDays <= 7)
                                {
                                    stock.EarningsStatus = "Upcoming";
                                    stock.EarningsDate = earningsDate;
                                    stock.EarningsMessage = $"Earnings Upcoming\nDate: {earningsDate:d}";
                                }
                                else
                                {
                                    stock.EarningsStatus = "None";
                                }
                            }
                        }
                    }
                }

                // 3. Fallback: when the per-symbol endpoint has no parseable date (Nasdaq's
                // analyst feed is missing dates for some tickers, e.g. AMAT on report day),
                // consult the daily earnings calendar we pre-fetched.
                if (!dateAssignedFromAnalyst &&
                    _upcomingEarningsCalendar.TryGetValue(symbol, out var calendarDate) &&
                    calendarDate >= DateTime.Now.Date &&
                    (calendarDate - DateTime.Now.Date).TotalDays <= 7)
                {
                    stock.EarningsStatus = "Upcoming";
                    stock.EarningsDate = calendarDate;
                    stock.EarningsMessage = $"Earnings Upcoming\nDate: {calendarDate:d}";
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to update earnings for {stock.Symbol}: {ex.Message}");
                // Expose error in UI for debugging
                stock.EarningsMessage = $"Error: {ex.Message}";
                if (stock.EarningsStatus == null) stock.EarningsStatus = "None";
            }
        }

        private async Task UpdateOptionsDataAsync(Stock stock)
        {
            try
            {
                string symbol = GetEffectiveSymbol(stock);

                // The front-expiry call also returns the full list of expiration dates.
                var url = $"https://query2.finance.yahoo.com/v7/finance/options/{symbol}?crumb={_crumb}";
                var response = await ExecuteWithRetryAsync(() => _httpClient.GetStringAsync(url));

                using var doc = JsonDocument.Parse(response);
                var result = doc.RootElement.GetProperty("optionChain").GetProperty("result")[0];

                double spot = (double)stock.Price;
                if (spot <= 0 && result.TryGetProperty("quote", out var quoteEl) &&
                    quoteEl.TryGetProperty("regularMarketPrice", out var rmp))
                {
                    spot = rmp.GetDouble();
                }
                if (spot <= 0) return;

                var expirations = new List<long>();
                if (result.TryGetProperty("expirationDates", out var expProp) && expProp.ValueKind == JsonValueKind.Array)
                {
                    foreach (var e in expProp.EnumerateArray()) expirations.Add(e.GetInt64());
                }
                if (expirations.Count == 0) return;

                const int MaxExpiries = 4;
                int expiryCount = Math.Min(MaxExpiries, expirations.Count);

                long callVolTotal = 0, putVolTotal = 0, callOITotal = 0, putOITotal = 0;
                var aggStrikeOI = new Dictionary<double, (long callOI, long putOI)>();
                double? frontAtmIv = null, farAtmIv = null;
                double frontCallIvAtm = 0, frontPutIvAtm = 0;
                double skewWeightedSum = 0, skewWeight = 0;

                for (int i = 0; i < expiryCount; i++)
                {
                    long expUnix = expirations[i];
                    JsonDocument? extraDoc = null;
                    try
                    {
                        JsonElement optionBlock;
                        if (i == 0)
                        {
                            var opts0 = result.GetProperty("options");
                            if (opts0.GetArrayLength() == 0) continue;
                            optionBlock = opts0[0];
                        }
                        else
                        {
                            // Subsequent expiries require a per-date fetch.
                            var exUrl = $"https://query2.finance.yahoo.com/v7/finance/options/{symbol}?date={expUnix}&crumb={_crumb}";
                            var exResp = await ExecuteWithRetryAsync(() => _httpClient.GetStringAsync(exUrl));
                            extraDoc = JsonDocument.Parse(exResp);
                            var exResult = extraDoc.RootElement.GetProperty("optionChain").GetProperty("result")[0];
                            var optsArr = exResult.GetProperty("options");
                            if (optsArr.GetArrayLength() == 0) continue;
                            optionBlock = optsArr[0];
                        }

                        var calls = optionBlock.GetProperty("calls");
                        var puts = optionBlock.GetProperty("puts");

                        double atmCallIv = 0, atmPutIv = 0;
                        double bestCallDist = double.MaxValue, bestPutDist = double.MaxValue;
                        var callIvByStrike = new List<(double strike, double iv)>();
                        var putIvByStrike = new List<(double strike, double iv)>();

                        foreach (var call in calls.EnumerateArray())
                        {
                            long vol = call.TryGetProperty("volume", out var v) ? (long)v.GetDouble() : 0;
                            long oi = call.TryGetProperty("openInterest", out var o) ? (long)o.GetDouble() : 0;
                            callVolTotal += vol; callOITotal += oi;
                            double strike = call.GetProperty("strike").GetDouble();
                            aggStrikeOI.TryGetValue(strike, out var exCall);
                            aggStrikeOI[strike] = (exCall.callOI + oi, exCall.putOI);
                            if (call.TryGetProperty("impliedVolatility", out var ivp))
                            {
                                double iv = ivp.GetDouble();
                                if (iv > 0)
                                {
                                    callIvByStrike.Add((strike, iv));
                                    double d = Math.Abs(strike - spot);
                                    if (d < bestCallDist) { bestCallDist = d; atmCallIv = iv; }
                                }
                            }
                        }
                        foreach (var put in puts.EnumerateArray())
                        {
                            long vol = put.TryGetProperty("volume", out var v) ? (long)v.GetDouble() : 0;
                            long oi = put.TryGetProperty("openInterest", out var o) ? (long)o.GetDouble() : 0;
                            putVolTotal += vol; putOITotal += oi;
                            double strike = put.GetProperty("strike").GetDouble();
                            aggStrikeOI.TryGetValue(strike, out var exPut);
                            aggStrikeOI[strike] = (exPut.callOI, exPut.putOI + oi);
                            if (put.TryGetProperty("impliedVolatility", out var ivp))
                            {
                                double iv = ivp.GetDouble();
                                if (iv > 0)
                                {
                                    putIvByStrike.Add((strike, iv));
                                    double d = Math.Abs(strike - spot);
                                    if (d < bestPutDist) { bestPutDist = d; atmPutIv = iv; }
                                }
                            }
                        }

                        double atmIv = 0; int n = 0;
                        if (atmCallIv > 0) { atmIv += atmCallIv; n++; }
                        if (atmPutIv > 0) { atmIv += atmPutIv; n++; }
                        atmIv = n > 0 ? atmIv / n : 0;

                        double daysToExp = (DateTimeOffset.FromUnixTimeSeconds(expUnix).UtcDateTime - DateTime.UtcNow).TotalDays;
                        double tYears = Math.Max(daysToExp, 0) / 365.0;

                        if (i == 0)
                        {
                            frontAtmIv = atmIv > 0 ? atmIv : (double?)null;
                            frontCallIvAtm = atmCallIv;
                            frontPutIvAtm = atmPutIv;
                        }
                        if (farAtmIv == null && daysToExp >= 25 && atmIv > 0)
                        {
                            farAtmIv = atmIv;
                        }

                        // Delta-free 25-delta skew proxy: strike offset ~ 0.674 * sigma * sqrt(T).
                        if (atmIv > 0 && tYears > 0)
                        {
                            double off = 0.674 * atmIv * Math.Sqrt(tYears);
                            double putIv = NearestIv(putIvByStrike, spot * Math.Exp(-off));
                            double callIv = NearestIv(callIvByStrike, spot * Math.Exp(off));
                            if (putIv > 0 && callIv > 0)
                            {
                                double w = 1.0 / (1.0 + i); // weight nearer expiries more
                                skewWeightedSum += (putIv - callIv) * w;
                                skewWeight += w;
                            }
                        }
                    }
                    finally
                    {
                        extraDoc?.Dispose();
                    }
                }

                stock.CallVolume = callVolTotal;
                stock.PutVolume = putVolTotal;
                stock.TotalVolume = callVolTotal + putVolTotal;
                stock.OpenInterest = callOITotal + putOITotal;
                stock.AtmIv = frontAtmIv;
                stock.FarAtmIv = farAtmIv;
                stock.CallIV = frontCallIvAtm > 0 ? frontCallIvAtm : (double?)null;
                stock.PutIV = frontPutIvAtm > 0 ? frontPutIvAtm : (double?)null;
                stock.PutCallSkew = skewWeight > 0 ? (double?)(skewWeightedSum / skewWeight) : null;

                // Front expiry is the nearest catalyst date.
                stock.OptionsImpactDate = DateTimeOffset.FromUnixTimeSeconds(expirations[0]).LocalDateTime;

                // Max Pain across all aggregated expiries.
                double minPainValue = double.MaxValue;
                double maxPainStrike = 0;
                foreach (var candidate in aggStrikeOI.Keys)
                {
                    double totalPain = 0;
                    foreach (var kvp in aggStrikeOI)
                    {
                        double strike = kvp.Key;
                        if (candidate > strike) totalPain += (candidate - strike) * kvp.Value.callOI;
                        else if (candidate < strike) totalPain += (strike - candidate) * kvp.Value.putOI;
                    }
                    if (totalPain < minPainValue) { minPainValue = totalPain; maxPainStrike = candidate; }
                }
                stock.MaxPainPrice = (decimal)maxPainStrike;

                // Open-interest concentration (Herfindahl). High => a genuine pin; low => diffuse.
                double totalOI = 0;
                foreach (var x in aggStrikeOI.Values) totalOI += x.callOI + x.putOI;
                double herf = 0;
                if (totalOI > 0)
                {
                    foreach (var x in aggStrikeOI.Values)
                    {
                        double share = (x.callOI + x.putOI) / totalOI;
                        herf += share * share;
                    }
                }
                stock.MaxPainConcentration = herf;

                // Realized volatility for IV-vs-realized context (best effort, light extra call).
                stock.RealizedVol = await FetchRealizedVolAsync(symbol);

                // Unusual volume heuristic on the aggregated front expiries.
                stock.UnusualOptionsVolume = stock.TotalVolume > 1000 &&
                    (stock.CallVolume > 2 * stock.PutVolume || stock.PutVolume > 2 * stock.CallVolume);

                stock.RefreshDirectionalConfidence();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to update options for {stock.Symbol}: {ex.Message}");
            }
        }

        // Returns the implied volatility of the contract whose strike is closest to target (0 if none).
        private static double NearestIv(List<(double strike, double iv)> rows, double target)
        {
            double best = 0, bestDist = double.MaxValue;
            foreach (var r in rows)
            {
                double d = Math.Abs(r.strike - target);
                if (d < bestDist) { bestDist = d; best = r.iv; }
            }
            return best;
        }

        // 20-day annualized realized volatility from daily closes. Best effort; null on failure.
        private async Task<double?> FetchRealizedVolAsync(string symbol)
        {
            try
            {
                var url = $"https://query1.finance.yahoo.com/v8/finance/chart/{Uri.EscapeDataString(symbol)}?interval=1d&range=2mo";
                var response = await ExecuteWithRetryAsync(() => _httpClient.GetStringAsync(url));
                using var doc = JsonDocument.Parse(response);
                var chart = doc.RootElement.GetProperty("chart");
                if (chart.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null) return null;
                var result = chart.GetProperty("result")[0];
                var closesEl = result.GetProperty("indicators").GetProperty("quote")[0].GetProperty("close");
                var closes = new List<double>();
                foreach (var c in closesEl.EnumerateArray())
                {
                    if (c.ValueKind == JsonValueKind.Number) closes.Add(c.GetDouble());
                }
                if (closes.Count < 21) return null;

                int n = 20;
                var rets = new List<double>();
                for (int i = closes.Count - n; i < closes.Count; i++)
                {
                    if (closes[i - 1] > 0 && closes[i] > 0)
                        rets.Add(Math.Log(closes[i] / closes[i - 1]));
                }
                if (rets.Count < 2) return null;

                double mean = rets.Average();
                double variance = rets.Sum(r => (r - mean) * (r - mean)) / (rets.Count - 1);
                return Math.Sqrt(variance) * Math.Sqrt(252);
            }
            catch
            {
                return null;
            }
        }

        private async Task UpdateInsiderDataAsync(Stock stock)
        {
            try
            {
                string symbol = GetEffectiveSymbol(stock);
                var url = $"https://query2.finance.yahoo.com/v10/finance/quoteSummary/{symbol}?modules=insiderTransactions,netSharePurchaseActivity,institutionOwnership&crumb={_crumb}";
                var response = await ExecuteWithRetryAsync(() => _httpClient.GetStringAsync(url));
                
                using var doc = JsonDocument.Parse(response);
                var result = doc.RootElement.GetProperty("quoteSummary").GetProperty("result")[0];

                // Insider Transactions List
                if (result.TryGetProperty("insiderTransactions", out var transactions) && transactions.TryGetProperty("transactions", out var transArray))
                {
                    var list = new List<InsiderTransaction>();
                    foreach (var t in transArray.EnumerateArray())
                    {
                        if (t.TryGetProperty("startDate", out var dateProp) && dateProp.TryGetProperty("fmt", out var dateFmt))
                        {
                            var dateStr = dateFmt.GetString();
                            if (DateTime.TryParse(dateStr, out var date))
                            {
                                var person = t.GetProperty("filerName").GetString() ?? "Unknown";
                                var shares = t.GetProperty("shares").GetProperty("raw").GetDouble();
                                var value = t.TryGetProperty("value", out var v) && v.TryGetProperty("raw", out var vr) ? (decimal)vr.GetDouble() : 0;
                                
                                // If value is missing, estimate
                                if (value == 0 && shares > 0) value = (decimal)shares * stock.Price;

                                // Determine type (Buy/Sell) based on text or shares sign?
                                // Usually "Sale" or "Purchase" in transactionText
                                string type = "Buy";
                                string text = t.GetProperty("transactionText").GetString() ?? "";
                                if (text.Contains("Sale", StringComparison.OrdinalIgnoreCase) || text.Contains("Sold", StringComparison.OrdinalIgnoreCase))
                                    type = "Sell";
                                
                                list.Add(new InsiderTransaction
                                {
                                    Date = date,
                                    Person = person,
                                    TransactionType = type,
                                    Value = value
                                });
                            }
                        }
                    }
                    
                    // Filter to last 6 months to be relevant
                    var cutoff = DateTime.Now.AddMonths(-6);
                    var recentTransactions = list.Where(x => x.Date >= cutoff).OrderByDescending(x => x.Date).Take(10).ToList();
                    
                    stock.InsiderTransactions = recentTransactions;

                    // Calculate Net Insider Value from these specific transactions
                    // This ensures our "Genius" signal logic matches the data shown to the user
                    // and avoids the massive aggregate numbers from 'netSharePurchaseActivity'
                    decimal netValue = 0;
                    foreach (var tx in recentTransactions)
                    {
                        if (tx.TransactionType == "Buy")
                            netValue += tx.Value;
                        else
                            netValue -= tx.Value;
                    }
                    stock.NetInsiderTransactionValue = netValue;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to update insider data for {stock.Symbol}: {ex.Message}");
            }
        }

        private async Task UpdateRVolDataAsync(Stock stock)
        {
            try
            {
                string symbol = GetEffectiveSymbol(stock);
                var url = $"https://query2.finance.yahoo.com/v10/finance/quoteSummary/{symbol}?modules=summaryDetail,price&crumb={_crumb}";
                var response = await ExecuteWithRetryAsync(() => _httpClient.GetStringAsync(url));
                
                using var doc = JsonDocument.Parse(response);
                var result = doc.RootElement.GetProperty("quoteSummary").GetProperty("result")[0];

                long avgVolume = 0;
                long currentVolume = 0;

                if (result.TryGetProperty("summaryDetail", out var summary) && summary.TryGetProperty("averageVolume", out var avgVolProp))
                {
                    avgVolume = (long)avgVolProp.GetProperty("raw").GetDouble();
                }
                else if (result.TryGetProperty("price", out var price) && price.TryGetProperty("averageDailyVolume3Month", out var avgVol3m))
                {
                    avgVolume = (long)avgVol3m.GetProperty("raw").GetDouble();
                }

                if (result.TryGetProperty("price", out var priceModule) && priceModule.TryGetProperty("regularMarketVolume", out var volProp))
                {
                    currentVolume = (long)volProp.GetProperty("raw").GetDouble();
                }

                // Market Cap
                if (result.TryGetProperty("summaryDetail", out var summaryDetail) && summaryDetail.TryGetProperty("marketCap", out var capProp))
                {
                    stock.MarketCap = (decimal)capProp.GetProperty("raw").GetDouble();
                }
                else if (result.TryGetProperty("price", out var priceMod) && priceMod.TryGetProperty("marketCap", out var capProp2))
                {
                    stock.MarketCap = (decimal)capProp2.GetProperty("raw").GetDouble();
                }

                stock.AverageVolume = avgVolume;
                stock.CurrentVolume = currentVolume;
                
                // For RVOL, we ideally want "Average Volume at this time of day".
                // Since we don't have that granular data easily without storing history, 
                // we will use a simplified model:
                // Expected Volume = Average Volume * DayProgress
                // RVOL = Current Volume / Expected Volume
                
                // However, volume is U-shaped (high at open/close). Linear approximation is poor but better than nothing.
                // Let's just use the full day average for now as the denominator for "AverageVolumeByTimeOfDay" 
                // but scale it by progress if we want "Pacing".
                // The prompt asked for "Relative Volume (RVOL) > 1.5". Usually this means "Current Volume / Average Volume for this time of day".
                // If we use full day average, RVOL will be low in the morning.
                
                // Let's use the linear approximation for now:
                if (stock.DayProgress > 0.05) // Avoid division by near-zero at open
                {
                    stock.AverageVolumeByTimeOfDay = (long)(avgVolume * stock.DayProgress);
                }
                else
                {
                    stock.AverageVolumeByTimeOfDay = (long)(avgVolume * 0.05); // Floor at 5%
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to update RVOL for {stock.Symbol}: {ex.Message}");
            }
        }

        private class ChartResult
        {
            public double Price { get; set; }
            public double PreviousClose { get; set; }
            public long RegularMarketTime { get; set; }
            public List<double> History { get; set; } = new();
            public List<DateTime> Timestamps { get; set; } = new();
            public List<double> Volume { get; set; } = new();
        }

        // Some indexes (e.g. ^GSPC, ^IXIC) report no meaningful volume from Yahoo.
        // Use a tracking ETF as a volume proxy so the dashed baseline + intraday
        // volume line still convey "is today busy or quiet?" for the index.
        private static readonly Dictionary<string, string> ETFVolumeProxyMap =
            new(StringComparer.OrdinalIgnoreCase)
            {
                { "^GSPC", "SPY" },
                { "^IXIC", "QQQ" },
                { "^DJI",  "DIA" },
                { "^RUT",  "IWM" }
            };

        private async Task<ChartResult?> FetchChartDataAsync(string symbol, string range)
        {
            try
            {
                string interval = "5m";
                switch (range)
                {
                    case "1d": interval = "5m"; break;
                    case "5d": interval = "15m"; break;
                    case "1mo": interval = "60m"; break;
                    case "3mo": interval = "1d"; break;
                    case "6mo": interval = "1d"; break;
                    case "1y": interval = "1d"; break;
                    case "5y": interval = "1wk"; break;
                    case "10y": interval = "1mo"; break;
                    default: interval = "5m"; break;
                }

                var url = $"https://query1.finance.yahoo.com/v8/finance/chart/{Uri.EscapeDataString(symbol)}?interval={interval}&range={range}";
                var response = await ExecuteWithRetryAsync(() => _httpClient.GetStringAsync(url));
                
                using var doc = JsonDocument.Parse(response);
                var chart = doc.RootElement.GetProperty("chart");
                
                if (chart.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null)
                {
                    return null;
                }

                var result = chart.GetProperty("result")[0];
                var meta = result.GetProperty("meta");
                
                var data = new ChartResult();

                if (meta.TryGetProperty("regularMarketPrice", out var priceProp))
                    data.Price = priceProp.GetDouble();
                
                if (meta.TryGetProperty("regularMarketTime", out var timeProp))
                    data.RegularMarketTime = timeProp.GetInt64();

                if (meta.TryGetProperty("chartPreviousClose", out var prevCloseProp))
                    data.PreviousClose = prevCloseProp.GetDouble();
                else if (meta.TryGetProperty("previousClose", out var prevCloseProp2))
                    data.PreviousClose = prevCloseProp2.GetDouble();

                if (result.TryGetProperty("timestamp", out var timestamps) && 
                    result.TryGetProperty("indicators", out var indicators) &&
                    indicators.TryGetProperty("quote", out var quoteArray) &&
                    quoteArray.GetArrayLength() > 0 &&
                    quoteArray[0].TryGetProperty("close", out var closes))
                {
                    var timestampList = timestamps.EnumerateArray().ToList();
                    var closeList = closes.EnumerateArray().ToList();
                    // Volume is parallel to close; absent / null entries map to 0.
                    var volumeList = quoteArray[0].TryGetProperty("volume", out var volProp) && volProp.ValueKind == JsonValueKind.Array
                        ? volProp.EnumerateArray().ToList()
                        : new List<JsonElement>();

                    for (int i = 0; i < Math.Min(timestampList.Count, closeList.Count); i++)
                    {
                        if (closeList[i].ValueKind != JsonValueKind.Null)
                        {
                            data.History.Add(closeList[i].GetDouble());
                            long unixSeconds = timestampList[i].GetInt64();
                            data.Timestamps.Add(DateTimeOffset.FromUnixTimeSeconds(unixSeconds).LocalDateTime);

                            double bucketVol = 0;
                            if (i < volumeList.Count && volumeList[i].ValueKind == JsonValueKind.Number)
                            {
                                bucketVol = volumeList[i].GetDouble();
                            }
                            data.Volume.Add(bucketVol);
                        }
                    }
                }
                
                return data;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to fetch chart data for {symbol}: {ex.Message}");
                return null;
            }
        }

        // Fetches the last 100 trading days of daily volume from Yahoo, averages it,
        // and caches the result on the Stock. Cached results are reused for the rest
        // of the UTC day, so this fires at most once per stock per day. Index symbols
        // are routed through ETFVolumeProxyMap because Yahoo returns 0-volume for
        // most index tickers.
        private async Task EnsureHundredDayAverageVolumeAsync(Stock stock)
        {
            try
            {
                if (stock == null) return;
                if (stock.HundredDayAverageVolumeFetchedUtc.Date == DateTime.UtcNow.Date && stock.HundredDayAverageVolume > 0)
                {
                    return; // Already fresh today
                }

                string symbol = GetEffectiveSymbol(stock);
                if (ETFVolumeProxyMap.TryGetValue(symbol, out var proxy))
                {
                    symbol = proxy;
                }
                if (string.IsNullOrWhiteSpace(symbol)) return;

                // 1y of daily bars gives ~252 trading days; we slice the last 100.
                var url = $"https://query1.finance.yahoo.com/v8/finance/chart/{Uri.EscapeDataString(symbol)}?interval=1d&range=1y";
                var response = await ExecuteWithRetryAsync(() => _httpClient.GetStringAsync(url));

                using var doc = JsonDocument.Parse(response);
                var chart = doc.RootElement.GetProperty("chart");
                if (chart.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null) return;

                var resultsArr = chart.GetProperty("result");
                if (resultsArr.GetArrayLength() == 0) return;
                var result = resultsArr[0];

                if (!result.TryGetProperty("indicators", out var indicators)) return;
                if (!indicators.TryGetProperty("quote", out var quoteArr) || quoteArr.GetArrayLength() == 0) return;
                if (!quoteArr[0].TryGetProperty("volume", out var volProp) || volProp.ValueKind != JsonValueKind.Array) return;

                var allVolumes = new List<double>();
                foreach (var v in volProp.EnumerateArray())
                {
                    if (v.ValueKind == JsonValueKind.Number)
                    {
                        var d = v.GetDouble();
                        if (d > 0) allVolumes.Add(d);
                    }
                }

                if (allVolumes.Count == 0) return;

                // Take the most recent 100 trading days (or all we have if fewer).
                var lastN = allVolumes.Count > 100
                    ? allVolumes.GetRange(allVolumes.Count - 100, 100)
                    : allVolumes;

                long avg = (long)lastN.Average();
                if (avg <= 0) return;

                stock.HundredDayAverageVolume = avg;
                stock.HundredDayAverageVolumeFetchedUtc = DateTime.UtcNow;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"100d avg volume fetch failed for {stock?.Symbol}: {ex.Message}");
            }
        }

        private async Task UpdateStockDataAsync(Stock stock, string range)
        {
            try
            {
                string symbol = GetEffectiveSymbol(stock);

                // 1. Fetch Main Range Data
                var mainData = await FetchChartDataAsync(symbol, range);
                if (mainData == null) return;

                // Update Stock Price immediately
                stock.Price = (decimal)mainData.Price;
                
                // Always update history (clears it if empty)
                stock.History = mainData.History;
                stock.Timestamps = mainData.Timestamps;
                stock.Volume = mainData.Volume;

                if (range == "1d")
                {
                    // Intraday: Use previous close from meta
                    if (mainData.PreviousClose > 0)
                    {
                        stock.Change = (decimal)(mainData.Price - mainData.PreviousClose);
                        stock.ChangePercent = (mainData.Price - mainData.PreviousClose) / mainData.PreviousClose * 100;
                    }

                    // Calculate Day Progress
                    // Market hours: 9:30 AM - 4:00 PM ET
                    try
                    {
                        var easternZone = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
                        var now = TimeZoneInfo.ConvertTime(DateTime.Now, easternZone);
                        
                        // Check if data is from a previous day
                        bool isPreviousDayData = false;
                        if (mainData.RegularMarketTime > 0)
                        {
                            var marketTime = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(mainData.RegularMarketTime), easternZone).DateTime;
                            if (marketTime.Date < now.Date)
                            {
                                isPreviousDayData = true;
                            }
                        }

                        // Also check for weekends explicitly just in case
                        bool isWeekend = now.DayOfWeek == DayOfWeek.Saturday || now.DayOfWeek == DayOfWeek.Sunday;

                        if (isPreviousDayData || isWeekend)
                        {
                            stock.DayProgress = 1.0;
                        }
                        else
                        {
                            var today = now.Date;
                            var marketOpen = today.AddHours(9).AddMinutes(30);
                            var marketClose = today.AddHours(16);

                            if (now < marketOpen)
                            {
                                stock.DayProgress = 0;
                            }
                            else if (now > marketClose)
                            {
                                stock.DayProgress = 1.0;
                            }
                            else
                            {
                                var totalMinutes = (marketClose - marketOpen).TotalMinutes;
                                var elapsedMinutes = (now - marketOpen).TotalMinutes;
                                stock.DayProgress = Math.Max(0, Math.Min(1.0, elapsedMinutes / totalMinutes));
                            }
                        }
                    }
                    catch
                    {
                        stock.DayProgress = 1.0;
                    }

                    // Populate Intraday Properties (Same as Main)
                    stock.IntradayChange = stock.Change;
                    stock.IntradayChangePercent = stock.ChangePercent;
                    stock.IntradayHistory = new List<double>(stock.History);
                    stock.IntradayTimestamps = new List<DateTime>(stock.Timestamps);
                    stock.IntradayVolume = new List<double>(mainData.Volume);
                }
                else
                {
                    // Historical: Use first data point as baseline
                    stock.DayProgress = 1.0;
                    if (stock.History.Count > 0)
                    {
                        double baseline = stock.History[0];
                        stock.Change = (decimal)(mainData.Price - baseline);
                        stock.ChangePercent = (mainData.Price - baseline) / baseline * 100;
                    }
                    else if (mainData.PreviousClose > 0)
                    {
                        // Fallback if no history but we have previous close
                        stock.Change = (decimal)(mainData.Price - mainData.PreviousClose);
                        stock.ChangePercent = (mainData.Price - mainData.PreviousClose) / mainData.PreviousClose * 100;
                    }

                    // Fetch Intraday Data Separately for Floating Window
                    var intradayData = await FetchChartDataAsync(symbol, "1d");
                    if (intradayData != null)
                    {
                        if (intradayData.PreviousClose > 0)
                        {
                            stock.IntradayChange = (decimal)(intradayData.Price - intradayData.PreviousClose);
                            stock.IntradayChangePercent = (intradayData.Price - intradayData.PreviousClose) / intradayData.PreviousClose * 100;
                        }
                        stock.IntradayHistory = intradayData.History;
                        stock.IntradayTimestamps = intradayData.Timestamps;
                        stock.IntradayVolume = intradayData.Volume;
                    }
                }

                // Live price is in: refresh RSI/MACD with today's provisional bar.
                RunMomentum(stock);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to update {stock.Symbol}: {ex.Message}");
            }
        }

        // Fetches two years of completed daily closes for RSI/MACD. Two, so the indicators are
        // already warmed up at the start of a one-year graph (MACD needs 34 bars before its
        // first value). Cached per stock per UTC day.
        // Uses the stock's own symbol (not the ETF volume proxy) because these are prices.
        private async Task EnsureDailyClosesAsync(Stock stock)
        {
            try
            {
                if (stock == null) return;
                if (stock.DailyClosesFetchedUtc.Date == DateTime.UtcNow.Date && stock.DailyCloses.Count > 0) return;

                string symbol = GetEffectiveSymbol(stock);
                if (string.IsNullOrWhiteSpace(symbol)) return;

                var url = $"https://query1.finance.yahoo.com/v8/finance/chart/{Uri.EscapeDataString(symbol)}?interval=1d&range=2y";
                var response = await ExecuteWithRetryAsync(() => _httpClient.GetStringAsync(url));

                using var doc = JsonDocument.Parse(response);
                var chart = doc.RootElement.GetProperty("chart");
                if (chart.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null) return;
                var resultsArr = chart.GetProperty("result");
                if (resultsArr.GetArrayLength() == 0) return;
                var result = resultsArr[0];

                if (!result.TryGetProperty("timestamp", out var tsArr) || tsArr.ValueKind != JsonValueKind.Array) return;
                if (!result.TryGetProperty("indicators", out var indicators)) return;
                if (!indicators.TryGetProperty("quote", out var quoteArr) || quoteArr.GetArrayLength() == 0) return;
                if (!quoteArr[0].TryGetProperty("close", out var closeArr) || closeArr.ValueKind != JsonValueKind.Array) return;

                TimeZoneInfo? et = null;
                try { et = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"); } catch { }

                var closes = new List<double>();
                var dates = new List<DateTime>();
                var tsList = tsArr.EnumerateArray().ToList();
                var closeList = closeArr.EnumerateArray().ToList();
                int count = Math.Min(tsList.Count, closeList.Count);
                for (int i = 0; i < count; i++)
                {
                    if (closeList[i].ValueKind != JsonValueKind.Number) continue; // Yahoo emits null for missing bars
                    double c = closeList[i].GetDouble();
                    if (c <= 0) continue;
                    var dto = DateTimeOffset.FromUnixTimeSeconds(tsList[i].GetInt64());
                    var date = et != null ? TimeZoneInfo.ConvertTime(dto, et).Date : dto.UtcDateTime.Date;
                    if (dates.Count > 0 && dates[dates.Count - 1] == date)
                    {
                        closes[closes.Count - 1] = c; // same-day duplicate: keep the latest
                        continue;
                    }
                    closes.Add(c);
                    dates.Add(date);
                }

                if (closes.Count < 35) return; // not enough for MACD(26)+signal(9)

                stock.DailyCloses = closes;
                stock.DailyCloseDates = dates;
                stock.DailyClosesFetchedUtc = DateTime.UtcNow;

                RunMomentum(stock);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Daily closes fetch failed for {stock?.Symbol}: {ex.Message}");
            }
        }
    }
}

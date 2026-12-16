using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace PortfolioWatch.Models
{
    public class NewsItem : ObservableObject
    {
        public string Title { get; set; } = string.Empty;
        public string Summary { get; set; } = string.Empty;
        public string Url { get; set; } = string.Empty;
        public string ImageUrl { get; set; } = string.Empty;

        private ImageSource? _imageSource;
        [JsonIgnore]
        public ImageSource? ImageSource
        {
            get => _imageSource;
            set => SetProperty(ref _imageSource, value);
        }

        public string Source { get; set; } = string.Empty;
        public DateTime PublishedAt { get; set; }
    }

    public class InsiderTransaction
    {
        public DateTime Date { get; set; }
        public string Person { get; set; } = string.Empty;
        public string TransactionType { get; set; } = string.Empty; // "Buy" or "Sell"
        public decimal Value { get; set; }
        public string ValueDisplay => Value.ToString("C0");
        public string DateDisplay => Date.ToString("MM/dd");
        public string Color => TransactionType.Equals("Buy", StringComparison.OrdinalIgnoreCase) ? "#2ecc71" : "#e74c3c";
    }

    public class MomentumSignalRecord
    {
        public DateTime Date { get; set; }
        public string Title { get; set; } = string.Empty;
        public string Side { get; set; } = "Buy"; // "Buy" or "Sell"
        public bool IsHeadsUp { get; set; }
        public string DateDisplay => Date.ToString("MM/dd");
        public string Color => Side == "Buy" ? "#2ecc71" : "#e74c3c";
        public string Icon => Side == "Buy" ? "🧊" : "🔥";
    }

    public class Stock : ObservableObject
    {
        private string _symbol = string.Empty;
        public string Symbol
        {
            get => _symbol;
            set => SetProperty(ref _symbol, value);
        }

        private string _name = string.Empty;
        public string Name
        {
            get => _name;
            set => SetProperty(ref _name, value);
        }

        private decimal _price;
        public decimal Price
        {
            get => _price;
            set
            {
                if (SetProperty(ref _price, value))
                {
                    OnPropertyChanged(nameof(IsUp));
                    OnPropertyChanged(nameof(MarketValue));
                    OnPropertyChanged(nameof(DayChangeValue));
                    OnPropertyChanged(nameof(SharesDisplay));
                    RefreshDirectionalConfidence();
                }
            }
        }

        private decimal _change;
        public decimal Change
        {
            get => _change;
            set
            {
                if (SetProperty(ref _change, value))
                {
                    OnPropertyChanged(nameof(IsUp));
                    OnPropertyChanged(nameof(DayChangeValue));
                }
            }
        }

        private double _changePercent;
        public double ChangePercent
        {
            get => _changePercent;
            set => SetProperty(ref _changePercent, value);
        }

        private double _dayProgress = 1.0;
        public double DayProgress
        {
            get => _dayProgress;
            set => SetProperty(ref _dayProgress, value);
        }

        public bool IsUp => Change >= 0;

        public double PreviousClose => (double)(Price - Change);

        private List<double> _history = new List<double>();
        public List<double> History
        {
            get => _history;
            set => SetProperty(ref _history, value);
        }

        private List<DateTime> _timestamps = new List<DateTime>();
        public List<DateTime> Timestamps
        {
            get => _timestamps;
            set => SetProperty(ref _timestamps, value);
        }

        // Per-bar share volume parallel to History/Timestamps. Unlike IntradayVolume
        // (which is always 1D 5-min bars), this list reflects the current SelectedRange
        // and uses whatever interval Yahoo returns for that range (15m, 60m, 1d, 1wk, 1mo).
        // The volume-bars converter aggregates these into wider buckets at render time
        // (e.g. hourly for 5d, daily for 1mo, weekly for 1y, monthly for 5y, quarterly for 10y).
        private List<double> _volume = new List<double>();
        public List<double> Volume
        {
            get => _volume;
            set => SetProperty(ref _volume, value);
        }

        private double _shares;
        public double Shares
        {
            get => _shares;
            set
            {
                if (SetProperty(ref _shares, value))
                {
                    if (IsCusip && CusipConversionRatio > 0)
                    {
                        TrackingShares = value * CusipConversionRatio;
                    }
                    OnPropertyChanged(nameof(MarketValue));
                    OnPropertyChanged(nameof(DayChangeValue));
                    OnPropertyChanged(nameof(IntradayChangeValue));
                    OnPropertyChanged(nameof(SharesDisplay));
                }
            }
        }

        public string SharesDisplay
        {
            get
            {
                if (Shares == 0) return string.Empty;

                // Calculate needed precision to affect a penny
                // 10^-N * Price < 0.01 => 10^N > 100 * Price => N > Log10(100 * Price)
                int decimals = 0;
                if (Price > 0)
                {
                    decimals = (int)Math.Ceiling(Math.Log10((double)Price * 100));
                }
                
                decimals = Math.Max(0, decimals);
                if (decimals > 8) decimals = 8; // Cap at reasonable max

                // Create format string like "0.#####"
                string format = "0";
                if (decimals > 0)
                {
                    format += "." + new string('#', decimals);
                }

                return Shares.ToString(format);
            }
            set
            {
                if (string.IsNullOrWhiteSpace(value))
                {
                    Shares = 0;
                }
                else if (double.TryParse(value, out double result))
                {
                    Shares = result;
                }
            }
        }

        // --- CUSIP Tracking ---
        private bool _isCusip;
        public bool IsCusip
        {
            get => _isCusip;
            set
            {
                if (SetProperty(ref _isCusip, value))
                {
                    OnPropertyChanged(nameof(MarketValue));
                    OnPropertyChanged(nameof(DayChangeValue));
                    OnPropertyChanged(nameof(IntradayChangeValue));
                    OnPropertyChanged(nameof(CusipEmoji));
                }
            }
        }

        public string CusipEmoji => IsCusip ? "⭐" : string.Empty;

        private string _trackingFundSymbol = string.Empty;
        public string TrackingFundSymbol
        {
            get => _trackingFundSymbol;
            set => SetProperty(ref _trackingFundSymbol, value);
        }

        private string _trackingFundName = string.Empty;
        public string TrackingFundName
        {
            get => _trackingFundName;
            set => SetProperty(ref _trackingFundName, value);
        }

        private double _trackingShares;
        public double TrackingShares
        {
            get => _trackingShares;
            set
            {
                if (SetProperty(ref _trackingShares, value))
                {
                    OnPropertyChanged(nameof(MarketValue));
                    OnPropertyChanged(nameof(DayChangeValue));
                    OnPropertyChanged(nameof(IntradayChangeValue));
                }
            }
        }

        private double _cusipConversionRatio;
        public double CusipConversionRatio
        {
            get => _cusipConversionRatio;
            set => SetProperty(ref _cusipConversionRatio, value);
        }

        private decimal _marketCap;
        public decimal MarketCap
        {
            get => _marketCap;
            set
            {
                if (SetProperty(ref _marketCap, value))
                {
                    OnPropertyChanged(nameof(InsiderSignalStrength));
                    OnPropertyChanged(nameof(InsiderSignalStrengthDisplay));
                }
            }
        }

        public decimal MarketValue => IsCusip ? (decimal)TrackingShares * Price : (decimal)Shares * Price;

        public decimal DayChangeValue => IsCusip ? (decimal)TrackingShares * Change : (decimal)Shares * Change;

        // --- Intraday Specific Properties (Always 1D) ---

        private decimal _intradayChange;
        public decimal IntradayChange
        {
            get => _intradayChange;
            set
            {
                if (SetProperty(ref _intradayChange, value))
                {
                    OnPropertyChanged(nameof(IntradayChangeValue));
                    OnPropertyChanged(nameof(IntradayIsUp));
                }
            }
        }

        private double _intradayChangePercent;
        public double IntradayChangePercent
        {
            get => _intradayChangePercent;
            set => SetProperty(ref _intradayChangePercent, value);
        }

        public bool IntradayIsUp => IntradayChange >= 0;

        private List<double> _intradayHistory = new List<double>();
        public List<double> IntradayHistory
        {
            get => _intradayHistory;
            set => SetProperty(ref _intradayHistory, value);
        }

        private List<DateTime> _intradayTimestamps = new List<DateTime>();
        public List<DateTime> IntradayTimestamps
        {
            get => _intradayTimestamps;
            set => SetProperty(ref _intradayTimestamps, value);
        }

        // --- Volume Tracking (Intraday + 100-day baseline) ---
        // IntradayVolume[i] is the share volume during the bar ending at IntradayTimestamps[i].
        // HundredDayAverageVolume is the mean daily volume over the last 100 trading days.
        // IntradayAverageVolumePerBar (= 100d avg / 78 bars) is the dashed-baseline level
        // a stock should sit at if its current bar volume is "normal" (1:1 with the avg).
        private const double BarsPerTradingDay = 78.0; // 6.5h US session / 5min bars

        private List<double> _intradayVolume = new List<double>();
        public List<double> IntradayVolume
        {
            get => _intradayVolume;
            set => SetProperty(ref _intradayVolume, value);
        }

        private long _hundredDayAverageVolume;
        public long HundredDayAverageVolume
        {
            get => _hundredDayAverageVolume;
            set
            {
                if (SetProperty(ref _hundredDayAverageVolume, value))
                {
                    OnPropertyChanged(nameof(IntradayAverageVolumePerBar));
                }
            }
        }

        // UTC timestamp of the last successful 100d average fetch. Used to refresh
        // the cached value once per calendar day without re-fetching on every tick.
        public DateTime HundredDayAverageVolumeFetchedUtc { get; set; } = DateTime.MinValue;

        public double IntradayAverageVolumePerBar =>
            _hundredDayAverageVolume > 0 ? _hundredDayAverageVolume / BarsPerTradingDay : 0;

        // ------------------------------------------------

        public decimal IntradayChangeValue => IsCusip ? (decimal)TrackingShares * IntradayChange : (decimal)Shares * IntradayChange;

        // ------------------------------------------------

        private double _portfolioPercentage;
        public double PortfolioPercentage
        {
            get => _portfolioPercentage;
            set => SetProperty(ref _portfolioPercentage, value);
        }

        // Earnings Properties
        private DateTime? _earningsDate;
        public DateTime? EarningsDate
        {
            get => _earningsDate;
            set
            {
                if (SetProperty(ref _earningsDate, value))
                {
                    OnPropertyChanged(nameof(EarningsDaysRemaining));
                }
            }
        }

        private string _earningsStatus = "None"; // None, Upcoming, Beat, Miss
        public string EarningsStatus
        {
            get => _earningsStatus;
            set
            {
                if (SetProperty(ref _earningsStatus, value))
                {
                    OnPropertyChanged(nameof(HasEarningsFlag));
                    OnPropertyChanged(nameof(EarningsFlagColor));
                    OnPropertyChanged(nameof(EarningsEmoji));
                    OnPropertyChanged(nameof(EarningsDaysRemaining));
                }
            }
        }

        private string _earningsMessage = string.Empty;
        public string EarningsMessage
        {
            get => _earningsMessage;
            set => SetProperty(ref _earningsMessage, value);
        }

        private double _earningsSurprisePercent;
        public double EarningsSurprisePercent
        {
            get => _earningsSurprisePercent;
            set
            {
                if (SetProperty(ref _earningsSurprisePercent, value))
                {
                    OnPropertyChanged(nameof(EarningsSignalStrength));
                    OnPropertyChanged(nameof(EarningsSignalStrengthDisplay));
                }
            }
        }

        public bool HasEarningsFlag => EarningsStatus != "None";

        public string EarningsFlagColor => EarningsStatus switch
        {
            "Upcoming" => "#3498db", // Blue
            "Beat" => "#2ecc71",     // Green
            "Miss" => "#e74c3c",     // Red
            _ => "Transparent"
        };

        public string EarningsEmoji => EarningsStatus switch
        {
            "Upcoming" => "📅",
            "Beat" => "🎯",
            "Miss" => "📉",
            _ => string.Empty
        };

        public string EarningsDaysRemaining
        {
            get
            {
                if (EarningsStatus == "Upcoming" && EarningsDate.HasValue)
                {
                    var days = (EarningsDate.Value.Date - DateTime.Now.Date).TotalDays;
                    if (days >= 0)
                    {
                        return $"{(int)Math.Ceiling(days)}d";
                    }
                }
                return string.Empty;
            }
        }

        public double EarningsSignalStrength
        {
            get
            {
                if (EarningsStatus == "Upcoming") return 3.0; // Neutral/Unknown magnitude
                
                double absSurprise = Math.Abs(EarningsSurprisePercent);
                
                // Continuous scale from 2% (Score 1.0) to 20% (Score 5.0)
                if (absSurprise < 0.02) return 1.0;
                if (absSurprise >= 0.20) return 5.0;

                // Linear interpolation: 1 + (ratio of range) * 4
                return 1.0 + ((absSurprise - 0.02) / (0.20 - 0.02)) * 4.0;
            }
        }

        public string EarningsSignalStrengthDisplay => (EarningsSignalStrength * 2).ToString("0.0");

        // News Properties
        private List<NewsItem> _newsItems = new List<NewsItem>();
        public List<NewsItem> NewsItems
        {
            get => _newsItems;
            set
            {
                if (SetProperty(ref _newsItems, value))
                {
                    OnPropertyChanged(nameof(HasNewsFlag));
                    OnPropertyChanged(nameof(NewsEmoji));
                }
            }
        }

        public bool HasNewsFlag => NewsItems != null && NewsItems.Any();

        public string NewsEmoji => HasNewsFlag ? "📰" : string.Empty;

        // --- Orange Flag: Options & Market Structure ---

        private DateTime? _optionsImpactDate;
        public DateTime? OptionsImpactDate
        {
            get => _optionsImpactDate;
            set
            {
                if (SetProperty(ref _optionsImpactDate, value))
                {
                    OnPropertyChanged(nameof(HasOptionsFlag));
                    OnPropertyChanged(nameof(OptionsEmoji));
                }
            }
        }

        private bool _unusualOptionsVolume;
        public bool UnusualOptionsVolume
        {
            get => _unusualOptionsVolume;
            set
            {
                if (SetProperty(ref _unusualOptionsVolume, value))
                {
                    OnPropertyChanged(nameof(HasOptionsFlag));
                    OnPropertyChanged(nameof(OptionsEmoji));
                }
            }
        }

        private bool _gammaExposureCritical;
        public bool GammaExposureCritical
        {
            get => _gammaExposureCritical;
            set
            {
                if (SetProperty(ref _gammaExposureCritical, value))
                {
                    OnPropertyChanged(nameof(HasOptionsFlag));
                    OnPropertyChanged(nameof(OptionsEmoji));
                }
            }
        }

        public bool HasOptionsFlag => (UnusualOptionsVolume || GammaExposureCritical) && 
                                      OptionsImpactDate.HasValue && 
                                      (OptionsImpactDate.Value - DateTime.Now.Date).TotalDays <= 7;

        public string OptionsEmoji
        {
            get
            {
                if (!HasOptionsFlag) return string.Empty;
                // Bullish if DirectionalConfidence is positive, Bearish if negative
                return DirectionalConfidence >= 0 ? "🐂" : "🐻";
            }
        }

        public double OptionsSignalStrength => Math.Min(Math.Abs(DirectionalConfidence) * 12.5, 5.0); // Scale 0-0.4 to 0-5, clamped

        private decimal _maxPainPrice;
        public decimal MaxPainPrice
        {
            get => _maxPainPrice;
            set => SetProperty(ref _maxPainPrice, value);
        }

        public string MaxPainColor => MaxPainPrice > Price ? "#2ecc71" : "#e74c3c";

        private long _callVolume;
        public long CallVolume
        {
            get => _callVolume;
            set => SetProperty(ref _callVolume, value);
        }

        private long _putVolume;
        public long PutVolume
        {
            get => _putVolume;
            set => SetProperty(ref _putVolume, value);
        }

        private long _totalVolume;
        public long TotalVolume
        {
            get => _totalVolume;
            set => SetProperty(ref _totalVolume, value);
        }

        private double? _callIV;
        public double? CallIV
        {
            get => _callIV;
            set => SetProperty(ref _callIV, value);
        }

        private double? _putIV;
        public double? PutIV
        {
            get => _putIV;
            set => SetProperty(ref _putIV, value);
        }

        private long _openInterest;
        public long OpenInterest
        {
            get => _openInterest;
            set
            {
                if (SetProperty(ref _openInterest, value))
                    OnPropertyChanged(nameof(GammaRiskDisplay));
            }
        }

        private long _averageVolume;
        public long AverageVolume
        {
            get => _averageVolume;
            set
            {
                if (SetProperty(ref _averageVolume, value))
                    OnPropertyChanged(nameof(GammaRiskDisplay));
            }
        }

        public string GammaRiskDisplay => (AverageVolume > 0 && OpenInterest > 2 * AverageVolume) ? "High" : "Normal";
        public string GammaRiskColor => GammaRiskDisplay == "High" ? "#e74c3c" : "#2ecc71";

        // --- IV / skew / term-structure (populated across the front expiries) ---

        private double? _atmIv;
        public double? AtmIv
        {
            get => _atmIv;
            set => SetProperty(ref _atmIv, value);
        }

        private double? _farAtmIv;
        public double? FarAtmIv
        {
            get => _farAtmIv;
            set => SetProperty(ref _farAtmIv, value);
        }

        // Blended 25-delta skew: OTM put IV minus OTM call IV (positive = puts richer = bearish tilt).
        private double? _putCallSkew;
        public double? PutCallSkew
        {
            get => _putCallSkew;
            set => SetProperty(ref _putCallSkew, value);
        }

        // 20-day annualized realized volatility, used to judge whether IV is rich or cheap.
        private double? _realizedVol;
        public double? RealizedVol
        {
            get => _realizedVol;
            set => SetProperty(ref _realizedVol, value);
        }

        // Herfindahl concentration of open interest across strikes (0..1). High = a real "pin".
        private double _maxPainConcentration;
        public double MaxPainConcentration
        {
            get => _maxPainConcentration;
            set => SetProperty(ref _maxPainConcentration, value);
        }

        // Term-structure slope: far ATM IV minus front ATM IV. Negative = backwardation (acute stress).
        public double? TermStructureSlope => (AtmIv.HasValue && FarAtmIv.HasValue) ? FarAtmIv - AtmIv : null;

        // IV vs realized: > 1 means options price in more movement than the stock has actually made.
        public double? IvToRealizedRatio => (AtmIv.HasValue && RealizedVol.HasValue && RealizedVol.Value > 0) ? AtmIv / RealizedVol : null;

        public string AtmIvDisplay => AtmIv.HasValue ? $"{AtmIv.Value:0.0%}" : "n/a";
        public string PutCallSkewDisplay => PutCallSkew.HasValue ? PutCallSkew.Value.ToString("+0.0%;-0.0%;0.0%") : "n/a";
        public string TermStructureDisplay => TermStructureSlope.HasValue ? TermStructureSlope.Value.ToString("+0.0%;-0.0%;0.0%") : "n/a";

        // Days until the next earnings report (null if unknown / not scheduled within the tracked window).
        public int? DaysToEarnings => EarningsDate.HasValue
            ? (int?)Math.Ceiling((EarningsDate.Value.Date - DateTime.Now.Date).TotalDays)
            : null;

        // A binary earnings event inside this window makes any DIRECTIONAL options read unreliable.
        public bool EarningsImminentForOptions => DaysToEarnings.HasValue && DaysToEarnings.Value >= 0 && DaysToEarnings.Value <= 10;

        private double? _cachedDirectionalConfidence;
        public double DirectionalConfidence
        {
            get
            {
                if (!_cachedDirectionalConfidence.HasValue)
                {
                    _cachedDirectionalConfidence = CalculateDirectionalConfidence();
                }
                return _cachedDirectionalConfidence.Value;
            }
        }

        // Confidence in the DIRECTION above, in [0,1], computed as a side effect of
        // CalculateDirectionalConfidence so the two never drift apart.
        private double _cachedOptionsConfidence;
        public double OptionsConfidence
        {
            get
            {
                if (!_cachedDirectionalConfidence.HasValue)
                {
                    _cachedDirectionalConfidence = CalculateDirectionalConfidence();
                }
                return _cachedOptionsConfidence;
            }
        }

        public string OptionsConfidenceDisplay => $"{OptionsConfidence * 100:0}%";

        public void RefreshDirectionalConfidence()
        {
            _cachedDirectionalConfidence = null;
            OnPropertyChanged(nameof(DirectionalConfidence));
            OnPropertyChanged(nameof(OptionsConfidence));
            OnPropertyChanged(nameof(OptionsConfidenceDisplay));
            OnPropertyChanged(nameof(OptionsFlagIconKind));
            OnPropertyChanged(nameof(NetFlowDisplay));
            OnPropertyChanged(nameof(OptionsSummary));
            OnPropertyChanged(nameof(OptionsEmoji));
            OnPropertyChanged(nameof(SignalStrengthDisplay));
            OnPropertyChanged(nameof(SignalStrengthColor));
            OnPropertyChanged(nameof(AtmIvDisplay));
            OnPropertyChanged(nameof(PutCallSkewDisplay));
            OnPropertyChanged(nameof(TermStructureDisplay));
        }

        private double CalculateDirectionalConfidence()
        {
            _cachedOptionsConfidence = 0.0;

            if (Price == 0 || TotalVolume == 0 || MaxPainPrice == 0) return 0;

            // Step 1: Magnet pull toward Max Pain, SCALED by how concentrated open interest
            // actually is. A Max Pain far from spot but spread thinly across many strikes is
            // not a real "pin" and must not be read as a strong directional pull. This is the
            // fix for parabolic names (e.g. MU) whose Max Pain lags far below spot mechanically.
            double magnetPullRaw = (double)((MaxPainPrice - Price) / Price);
            double concentrationScale = Math.Min(1.0, MaxPainConcentration / 0.05);
            double magnetPull = magnetPullRaw * concentrationScale;

            // Step 2: Flow sentiment (call vs put volume, aggregated across the front expiries).
            double flowSentiment = (double)(CallVolume - PutVolume) / TotalVolume;

            // Step 3: Volatility skew. Puts richer than calls (positive skew) is a bearish tilt;
            // this is the PRICE the market puts on options, which is harder to fake than volume.
            double skewDir = PutCallSkew.HasValue ? (-PutCallSkew.Value * 3.0) : 0.0;

            double dc = (0.30 * magnetPull) + (0.45 * flowSentiment) + (0.25 * skewDir);
            dc = Math.Max(-1.0, Math.Min(1.0, dc));

            // ---- Confidence [0,1]: how much to TRUST the direction above ----
            // c_data: do we actually have IV + volume?
            double cData = (AtmIv.HasValue && TotalVolume > 0) ? 1.0 : 0.4;
            // c_depth: thin chains are noisy. ~0.5 at 1,000 contracts, rising with liquidity.
            double cDepth = 1.0 / (1.0 + Math.Exp(-(Math.Log10(Math.Max(TotalVolume, 1)) - 3.0)));
            // c_agree: do magnet, flow and skew point the same way?
            int sMagnet = magnetPull > 0 ? 1 : (magnetPull < 0 ? -1 : 0);
            int sFlow = flowSentiment > 0 ? 1 : (flowSentiment < 0 ? -1 : 0);
            int sSkew = PutCallSkew.HasValue ? (skewDir > 0 ? 1 : (skewDir < 0 ? -1 : 0)) : 0;
            int nonZero = 0, agreeSum = 0;
            foreach (int s in new[] { sMagnet, sFlow, sSkew }) { if (s != 0) { nonZero++; agreeSum += s; } }
            double cAgree = nonZero > 0 ? Math.Abs(agreeSum) / (double)nonZero : 0.0;
            // c_event: a binary earnings event in the window makes any DIRECTIONAL read unreliable.
            double cEvent = EarningsImminentForOptions ? 0.25 : 1.0;

            double conf = cData * (0.5 + 0.5 * cDepth) * (0.4 + 0.6 * cAgree) * cEvent;
            _cachedOptionsConfidence = Math.Max(0.0, Math.Min(1.0, conf));

            return dc;
        }

        // Iconography: Up Arrow (> 0.3), Down Arrow (< -0.3), Circle (Between)
        public string OptionsFlagIconKind
        {
            get
            {
                if (DirectionalConfidence > 0.3) return "Up";
                if (DirectionalConfidence < -0.3) return "Down";
                return "Neutral";
            }
        }

        public string NetFlowDisplay => (CallVolume > PutVolume) ? "Bullish" : "Bearish";
        public string NetFlowColor => (CallVolume > PutVolume) ? "#2ecc71" : "#e74c3c";

        private int DaysToExpiration => OptionsImpactDate.HasValue ? (int)Math.Ceiling((OptionsImpactDate.Value.Date - DateTime.Now.Date).TotalDays) : 999;
        private bool IsExpirationImminent => DaysToExpiration <= 3;
        private double DistToMaxPainPct => (Price > 0 && MaxPainPrice > 0) ? (double)(Math.Abs(Price - MaxPainPrice) / Price) : 1.0;
        private bool ShouldDampenSignal => IsExpirationImminent && DistToMaxPainPct < 0.015;

        public string SignalStrengthDisplay
        {
            get
            {
                double val = Math.Abs(DirectionalConfidence) * 25;
                if (ShouldDampenSignal)
                {
                    val *= 0.3;
                }
                return Math.Min(10.0, val).ToString("0.0");
            }
        }
        public string SignalStrengthColor => DirectionalConfidence >= 0 ? "#2ecc71" : "#e74c3c";

        public string OptionsSummary
        {
            get
            {
                if (Price == 0 || TotalVolume == 0) return "Insufficient data.";

                double magnetPull = (double)((MaxPainPrice - Price) / Price);
                double flowSentiment = (double)(CallVolume - PutVolume) / TotalVolume;
                double confidence = DirectionalConfidence;

                bool isMagnetBullish = magnetPull >= 0;
                bool isFlowBullish = flowSentiment >= 0;
                bool isOverallBullish = confidence >= 0;

                string magnetStr = isMagnetBullish ? "Bullish" : "Bearish";
                string flowStr = isFlowBullish ? "Bullish" : "Bearish";
                string dateStr = OptionsImpactDate.HasValue ? OptionsImpactDate.Value.ToString("M/d") : "upcoming expiration";
                
                string explanation;
                string implication;

                // --- PHASE 2: TEXT GENERATION ---
                if (isMagnetBullish == isFlowBullish)
                {
                    explanation = $"Both Max Pain (${MaxPainPrice:0.00}) and Options Flow are {magnetStr}. Market structure and trader sentiment are aligned.";

                    if (IsExpirationImminent)
                    {
                        // Warn that this is a "Target" or "Pin", not an infinite trend
                        implication = $"EXPIRATION WARNING: With {DaysToExpiration} days left, this structure is acting as a MAGNET. Expect price to be pinned to ${MaxPainPrice:0.00} to kill premium. Upside is likely capped.";
                    }
                    else
                    {
                        implication = $"Expect this trend to continue through the {dateStr} expiration.";
                    }
                }
                else
                {
                    if (isOverallBullish == isFlowBullish)
                    {
                        explanation = $"{flowStr} Options Flow is overpowering the {magnetStr} pull of Max Pain (${MaxPainPrice:0.00}). Traders are betting against the house.";
                        
                        if (isFlowBullish)
                        {
                             // If bullish flow near expiration, warn about the "Ceiling" of Max Pain
                             implication = IsExpirationImminent
                                ? $"VOLATILITY TRAP: Aggressive buying is fighting the Max Pain gravity (${MaxPainPrice:0.00}). The price is likely to get stuck near this level and struggle to break higher unless volume explodes."
                                : $"Max Pain is currently acting as a drag on the price. Once this 'magnet' expires on {dateStr}, the stock may surge upward as that artificial pressure is released.";
                        }
                        else
                        {
                             implication = IsExpirationImminent
                                ? $"Price is heavy, but Max Pain (${MaxPainPrice:0.00}) may act as a floor/support for the next {DaysToExpiration} days."
                                : $"Max Pain is currently propping up the price. Once this support expires on {dateStr}, the stock may drop further as that artificial support is removed.";
                        }
                    }
                    else
                    {
                        explanation = $"The {magnetStr} pull of Max Pain (${MaxPainPrice:0.00}) is overpowering {flowStr} Options Flow. Market Maker incentives are weighing heavier than current volume.";
                        
                        // If Magnet Wins near expiration, it means the Pin is successful.
                        implication = IsExpirationImminent
                            ? $"GRAVITY WINS: Dealers are successfully pinning the price to ${MaxPainPrice:0.00}. Volatility will be crushed into Friday."
                            : $"The price is being pulled toward ${MaxPainPrice:0.00}. This magnetic pressure will persist until the {dateStr} expiration.";
                    }
                }

                // --- PHASE 3: SIGNAL STRENGTH ADJUSTMENT ---
                if (ShouldDampenSignal)
                {
                    explanation += " [Signal Dampened: Price is already pinned at target.]";
                }

                // NEW: Powder Keg Logic
                double rawStrength = Math.Abs(DirectionalConfidence) * 25;
                if (rawStrength > 9.0 && IsExpirationImminent)
                {
                     implication = "CRITICAL MASS: Options structure is overloaded (Score > 9). This is not a stable trend. Expect a violent move toward Max Pain or a massive breakout (Gamma Squeeze). This is a binary gamble, not a trade.";
                }

                string trust = $"Confidence: {OptionsConfidenceDisplay} (how much to trust the direction above).";
                if (EarningsImminentForOptions)
                {
                    trust += $" NOTE: earnings in {DaysToEarnings} day(s), so this is an EVENT-DRIVEN volatility setup, not a reliable directional call. Put-heavy flow into earnings is usually hedging, not a bet that price falls.";
                }
                if (PutCallSkew.HasValue)
                {
                    string skewWord = PutCallSkew.Value > 0 ? "puts richer than calls (downside hedging/fear)" : "calls richer than puts (upside demand)";
                    trust += $" 25\u0394 skew {PutCallSkewDisplay} = {skewWord}; ATM IV {AtmIvDisplay}";
                    if (TermStructureSlope.HasValue)
                    {
                        trust += TermStructureSlope.Value < 0
                            ? ", term structure backwardated (front-loaded stress)."
                            : ", term structure in contango (no acute stress).";
                    }
                    else
                    {
                        trust += ".";
                    }
                }

                return $"Signal Strength: {SignalStrengthDisplay}/10\n\n{explanation}\n\n{implication}\n\n{trust}";
            }
        }

        // --- Purple Flag: Insider Conviction ---

        private decimal _netInsiderTransactionValue;
        public decimal NetInsiderTransactionValue
        {
            get => _netInsiderTransactionValue;
            set
            {
                if (SetProperty(ref _netInsiderTransactionValue, value))
                {
                    OnPropertyChanged(nameof(HasInsiderFlag));
                    OnPropertyChanged(nameof(InsiderSentiment));
                    OnPropertyChanged(nameof(InsiderEmoji));
                }
            }
        }

        private List<InsiderTransaction> _insiderTransactions = new List<InsiderTransaction>();
        public List<InsiderTransaction> InsiderTransactions
        {
            get => _insiderTransactions;
            set => SetProperty(ref _insiderTransactions, value);
        }

        public bool HasInsiderFlag => InsiderSignalStrength > 0;

        public string InsiderEmoji => HasInsiderFlag ? "💼" : string.Empty;

        public string InsiderSentiment => NetInsiderTransactionValue > 0 ? "Accumulating" : "Distributing";

        public double InsiderSignalStrength
        {
            get
            {
                decimal absValue = Math.Abs(NetInsiderTransactionValue);
                double absValDouble = (double)absValue;

                if (NetInsiderTransactionValue > 0) // Buy
                {
                    // "Genius" Logic for Buys:
                    // Buys are high conviction signals. We use a Logarithmic Scale based on Absolute Dollar Value.
                    // A $10M buy is a massive signal regardless of company size.
                    // Range: $50k (Score 1.0) to $10M (Score 5.0)
                    
                    const double minVal = 50_000;
                    const double maxVal = 10_000_000;

                    if (absValDouble < minVal) return 0; // Ignore small buys
                    if (absValDouble >= maxVal) return 5.0;

                    // Logarithmic Interpolation
                    double logVal = Math.Log10(absValDouble);
                    double logMin = Math.Log10(minVal);
                    double logMax = Math.Log10(maxVal);

                    return 1.0 + ((logVal - logMin) / (logMax - logMin)) * 4.0;
                }
                else // Sell
                {
                    // "Genius" Logic for Sells:
                    // Sells are often noise (tax, diversification). We need an Adaptive Scale based on Market Cap.
                    // We define a "Max Threshold" (10/10 score) that scales with company size but has a ceiling.
                    
                    // Default to $100B (Large Cap) if Market Cap is missing to be conservative
                    decimal capDecimal = MarketCap > 0 ? MarketCap : 100_000_000_000m; 
                    
                    // Target Max: 0.05% of Market Cap
                    decimal maxThresholdDec = capDecimal * 0.0005m; 
                    
                    // Clamp the Max Threshold:
                    // Floor: $10M (For Small Caps, selling $10M is huge)
                    // Ceiling: $500M (For Mega Caps, selling $500M is huge, even if < 0.05%)
                    if (maxThresholdDec < 10_000_000m) maxThresholdDec = 10_000_000m;
                    if (maxThresholdDec > 500_000_000m) maxThresholdDec = 500_000_000m;

                    double maxVal = (double)maxThresholdDec;
                    double minVal = maxVal / 20.0; // Min threshold is 5% of the Max threshold

                    if (absValDouble < minVal) return 0; // Ignore noise
                    if (absValDouble >= maxVal) return 5.0;

                    // Logarithmic Interpolation for Sells
                    double logVal = Math.Log10(absValDouble);
                    double logMin = Math.Log10(minVal);
                    double logMax = Math.Log10(maxVal);

                    return 1.0 + ((logVal - logMin) / (logMax - logMin)) * 4.0;
                }
            }
        }

        public string InsiderSignalStrengthDisplay => (InsiderSignalStrength * 2).ToString("0.0");

        public string InsiderSignalColor => NetInsiderTransactionValue > 0 ? "#2ecc71" : "#e74c3c";

        // --- Yellow Flag: Relative Volume (RVOL) ---

        private long _currentVolume;
        public long CurrentVolume
        {
            get => _currentVolume;
            set
            {
                if (SetProperty(ref _currentVolume, value))
                {
                    OnPropertyChanged(nameof(RVOL));
                    OnPropertyChanged(nameof(HasRVolFlag));
                    OnPropertyChanged(nameof(RVOLDisplay));
                    OnPropertyChanged(nameof(RVolEmoji));
                }
            }
        }

        private long _averageVolumeByTimeOfDay;
        public long AverageVolumeByTimeOfDay
        {
            get => _averageVolumeByTimeOfDay;
            set
            {
                if (SetProperty(ref _averageVolumeByTimeOfDay, value))
                {
                    OnPropertyChanged(nameof(RVOL));
                    OnPropertyChanged(nameof(HasRVolFlag));
                    OnPropertyChanged(nameof(RVOLDisplay));
                    OnPropertyChanged(nameof(RVolEmoji));
                }
            }
        }

        public double RVOL => _averageVolumeByTimeOfDay > 0 ? (double)_currentVolume / _averageVolumeByTimeOfDay : 0;

        public bool HasRVolFlag => RVolSignalStrength > 0;

        public string RVolEmoji => HasRVolFlag ? "🏦" : string.Empty;

        public string RVOLDisplay => $"{RVOL:0.0}x";

        public double RVolSignalStrength
        {
            get
            {
                // Continuous scale from 1.5x (Score 1.0) to 5.0x (Score 5.0)
                // 10x was too high; 5x is already an extreme outlier.
                if (RVOL < 1.5) return 0; // Ignore noise
                if (RVOL >= 5.0) return 5.0;

                return 1.0 + ((RVOL - 1.5) / (5.0 - 1.5)) * 4.0;
            }
        }

        public string RVolSignalStrengthDisplay => (RVolSignalStrength * 2).ToString("0.0");

        // RVOL validates the move. If price is up, it's a positive signal. If price is down, it's a negative signal.
        public string RVolSignalColor => Change >= 0 ? "#2ecc71" : "#e74c3c";

        // --- Momentum Flag: RSI (Wilder 14) + MACD (12/26/9) on daily closes ---
        // DailyCloses holds ~1y of completed daily bars (fetched once per day by StockService).
        // RecalculateMomentum() appends/replaces today's bar with the live Price so the
        // indicators move intraday, then detects threshold crossings and crossovers.

        public static Helpers.MomentumConfig MomentumConfig { get; set; } = new Helpers.MomentumConfig();

        [JsonIgnore] public List<double> DailyCloses { get; set; } = new List<double>();
        [JsonIgnore] public List<DateTime> DailyCloseDates { get; set; } = new List<DateTime>();
        [JsonIgnore] public DateTime DailyClosesFetchedUtc { get; set; } = DateTime.MinValue;

        private double? _rsi;
        public double? Rsi
        {
            get => _rsi;
            set => SetProperty(ref _rsi, value);
        }

        private double? _macdLine;
        public double? MacdLine
        {
            get => _macdLine;
            set => SetProperty(ref _macdLine, value);
        }

        private double? _macdSignal;
        public double? MacdSignal
        {
            get => _macdSignal;
            set => SetProperty(ref _macdSignal, value);
        }

        private double? _macdHistogram;
        public double? MacdHistogram
        {
            get => _macdHistogram;
            set => SetProperty(ref _macdHistogram, value);
        }

        // Date of the most recent MACD/signal crossover and its direction.
        public DateTime? LastMacdCrossDate { get; set; }
        public bool LastMacdCrossIsBullish { get; set; }
        // Trading bars since that crossover (0 = crossed on the current bar).
        public int MacdBarsSinceCross { get; set; } = -1;
        public bool MacdIsConverging { get; set; }
        // Per-bar shrink of |histogram| (positive = lines converging) and the implied trading
        // days until MACD and signal cross at that pace (null when widening/flat/just crossed).
        public double MacdGapVelocity { get; set; }
        public double? MacdCrossEtaBars { get; set; }

        // Last ~60 bars of each indicator for the popup mini-charts (not persisted).
        [JsonIgnore] public List<double> RsiSeries { get; set; } = new List<double>();
        [JsonIgnore] public List<double> MacdSeries { get; set; } = new List<double>();
        [JsonIgnore] public List<double> MacdSignalSeries { get; set; } = new List<double>();
        [JsonIgnore] public List<double> MacdHistogramSeries { get; set; } = new List<double>();
        /// <summary>Past signals and the prices of the next ones, refreshed with every momentum recalculation (drives the graph overlays).</summary>
        [JsonIgnore] public Helpers.ChartAnalysis? ChartSignals { get; private set; }

        // Alert bookkeeping: event kind -> bar date it last fired on (one alert per event per trading day),
        // plus a short per-stock history shown in the popup.
        public Dictionary<string, DateTime> MomentumAlertsSent { get; set; } = new Dictionary<string, DateTime>();
        public List<MomentumSignalRecord> RecentMomentumSignals { get; set; } = new List<MomentumSignalRecord>();

        [JsonIgnore] public bool HasMomentumData => Rsi.HasValue;
        // One decimal so the number always agrees with the zone colour (29.6 and 30.4 differ).
        // The row readout. When RSI has been to an extreme in the last two weeks and has since
        // moved off it, that extreme is shown too ("RSI 48 (low 27)"): it is what the strength
        // dots on the MACD chip are judging, so it has to be visible beside them.
        [JsonIgnore]
        public string RsiDisplay
        {
            get
            {
                if (!Rsi.HasValue) return string.Empty;
                var s = ChartSignals;
                if (s != null && s.Count > 0)
                {
                    var c = MomentumConfig;
                    var (low, _, high, _) = s.RsiRange(s.Count - 1);
                    if (!double.IsNaN(low) && low <= c.RsiOversold + c.RsiApproachBand && Rsi.Value - low >= 3) return $"RSI {Rsi.Value:0} (low {low:0})";
                    if (!double.IsNaN(high) && high >= c.RsiOverbought - c.RsiApproachBand && high - Rsi.Value >= 3) return $"RSI {Rsi.Value:0} (high {high:0})";
                }
                return $"RSI {Rsi.Value:0.0}";
            }
        }
        [JsonIgnore] public string RsiValueDisplay => Rsi.HasValue ? Rsi.Value.ToString("0.0") : "n/a";

        [JsonIgnore]
        public string RsiZoneText
        {
            get
            {
                if (!Rsi.HasValue) return "No data";
                var c = MomentumConfig; double r = Rsi.Value;
                if (r <= c.RsiOversold) return "Oversold";
                if (r <= c.RsiOversold + c.RsiApproachBand) return "Approaching oversold";
                if (r >= c.RsiOverbought) return "Overbought";
                if (r >= c.RsiOverbought - c.RsiApproachBand) return "Approaching overbought";
                return "Neutral";
            }
        }

        // Zone colour, directional: cools toward green as RSI falls into the buy zone and warms
        // toward red as it rises into the sell zone. Grey = neutral; yellow-green / orange =
        // within the approach band of the buy / sell threshold; green / red = inside the zone.
        [JsonIgnore]
        public string RsiColor
        {
            get
            {
                if (!Rsi.HasValue) return "#8A8A8A";
                var c = MomentumConfig; double r = Rsi.Value;
                if (r <= c.RsiOversold) return "#2ecc71";
                if (r >= c.RsiOverbought) return "#e74c3c";
                if (r <= c.RsiOversold + c.RsiApproachBand) return "#9ACD32";
                if (r >= c.RsiOverbought - c.RsiApproachBand) return "#F39C12";
                return "#8A8A8A";
            }
        }

        // Plain-English explanations shown in the popup; numbers follow the configured thresholds.
        [JsonIgnore] public string RsiExplainText { get { var c = MomentumConfig; return $"Relative Strength Index over the last {c.RsiPeriod} trading days: a 0–100 gauge of how lopsided recent gains vs. losses have been. Under {c.RsiOversold:0} = oversold (buy zone); over {c.RsiOverbought:0} = overbought (sell zone)."; } }
        [JsonIgnore] public string RsiChartCaption { get { var c = MomentumConfig; return $"Last 60 trading days. Dashed lines: {c.RsiOverbought:0} sell / {c.RsiOversold:0} buy thresholds."; } }
        [JsonIgnore] public string RsiColorLegend { get { var c = MomentumConfig; return $"Colour: green ≤ {c.RsiOversold:0} buy zone · yellow-green within {c.RsiApproachBand:0} of {c.RsiOversold:0} · grey neutral · orange within {c.RsiApproachBand:0} of {c.RsiOverbought:0} · red ≥ {c.RsiOverbought:0} sell zone."; } }
        [JsonIgnore] public string MacdExplainText { get { var c = MomentumConfig; return $"Moving Average Convergence/Divergence: the {c.MacdFast}-day minus the {c.MacdSlow}-day exponential moving average of price (blue), with its own {c.MacdSignal}-day average as the signal line (amber). Blue crossing above amber = bullish cross; below = bearish. Bars show the gap between the two lines."; } }

        [JsonIgnore] public string MacdLineDisplay => MacdLine.HasValue ? MacdLine.Value.ToString("+0.00;-0.00;0.00") : "n/a";
        [JsonIgnore] public string MacdSignalDisplay => MacdSignal.HasValue ? MacdSignal.Value.ToString("+0.00;-0.00;0.00") : "n/a";
        [JsonIgnore] public string MacdHistogramDisplay => MacdHistogram.HasValue ? MacdHistogram.Value.ToString("+0.00;-0.00;0.00") : "n/a";
        [JsonIgnore] public string MacdColor => MacdHistogram.HasValue ? (MacdHistogram.Value >= 0 ? "#2ecc71" : "#e74c3c") : "#8A8A8A";

        [JsonIgnore]
        public string MacdStateText
        {
            get
            {
                if (!MacdHistogram.HasValue || !MacdLine.HasValue) return "No data";
                string bias = MacdHistogram.Value >= 0 ? "Bullish (MACD above signal)" : "Bearish (MACD below signal)";
                string trend = MacdLine.Value >= 0 ? "above zero" : "below zero";
                string since = MacdBarsSinceCross == 0 ? "crossed today"
                             : MacdBarsSinceCross == 1 ? "crossed 1 day ago"
                             : MacdBarsSinceCross > 1 ? $"crossed {MacdBarsSinceCross} days ago" : "";
                return $"{bias}, {trend}{(since.Length > 0 ? ", " + since : "")}";
            }
        }

        // ---- Crossover outlook: has it just crossed, is it about to, and how fast? ----
        [JsonIgnore] public bool MacdRecentlyCrossed => MacdBarsSinceCross >= 0 && MacdBarsSinceCross <= 3;
        [JsonIgnore] public bool MacdCrossIsNear => !MacdRecentlyCrossed && MacdCrossEtaBars.HasValue && MacdCrossEtaBars.Value <= 10;
        private string MacdCrossWhen => MacdBarsSinceCross == 0 ? "today" : MacdBarsSinceCross == 1 ? "1 day ago" : $"{MacdBarsSinceCross} days ago";
        private static string TradingDays(double eta) { int d = Helpers.TechnicalIndicators.EtaDays(eta); return d == 1 ? "1 trading day" : $"{d} trading days"; }

        [JsonIgnore]
        public string MacdOutlookText
        {
            get
            {
                if (!MacdHistogram.HasValue) return "No data";
                double gap = Math.Abs(MacdHistogram.Value);
                if (MacdRecentlyCrossed)
                    return LastMacdCrossIsBullish
                        ? $"Bullish cross {MacdCrossWhen}: MACD is now above its signal line."
                        : $"Bearish cross {MacdCrossWhen}: MACD is now below its signal line.";
                string toward = MacdHistogram.Value < 0 ? "bullish" : "bearish";
                if (MacdCrossEtaBars.HasValue)
                {
                    double eta = MacdCrossEtaBars.Value;
                    if (eta <= 10) return $"Closing in on a {toward} cross: gap {gap:0.00}, narrowing {MacdGapVelocity:0.00}/day, about {TradingDays(eta)} away at this pace.";
                    if (eta <= 30) return $"Gap narrowing slowly toward a {toward} cross (~{TradingDays(eta)} at this pace).";
                    return $"Gap narrowing, but too slowly to call a {toward} cross.";
                }
                if (MacdGapVelocity < 0)
                    return MacdHistogram.Value >= 0
                        ? "Gap widening: bullish momentum still building, no cross in sight."
                        : "Gap widening: bearish momentum still building, no cross in sight.";
                return "Gap steady: no cross in sight.";
            }
        }

        /// <summary>The rating (and the reason for it) of whatever the MACD chip is announcing: the latest cross, or the one coming.</summary>
        private (Helpers.SignalStrength strength, string note)? MacdChipRating
        {
            get
            {
                var s = ChartSignals;
                if (s == null) return null;
                // A cross from a day or three ago is rated as the setup stands NOW (today's RSI and
                // the two weeks behind it), so the rating fades once the move has run.
                if (MacdRecentlyCrossed) return s.RateMacdCross(LastMacdCrossIsBullish ? Helpers.MomentumSide.Buy : Helpers.MomentumSide.Sell, s.Count - 1, true);
                if (MacdCrossIsNear && s.Levels.FirstOrDefault(l => l.Key == "macd") is { } level) return (level.Strength, level.StrengthNote);
                return null;
            }
        }

        private Helpers.SignalStrength? MacdChipStrength => MacdChipRating?.strength;

        /// <summary>Three dots, filled by strength, shown on every MACD chip so the rating is always visible.</summary>
        [JsonIgnore]
        public string MacdStrengthMeter => MacdChipStrength switch
        {
            Helpers.SignalStrength.Strong => "●●●",
            Helpers.SignalStrength.Moderate => "●●○",
            Helpers.SignalStrength.Weak => "●○○",
            _ => string.Empty,
        };

        [JsonIgnore] public bool HasMacdStrength => MacdChipRating.HasValue;

        /// <summary>The rating in words with its reason, for the Momentum popup.</summary>
        [JsonIgnore]
        public string MacdStrengthText
        {
            get
            {
                var rated = MacdChipRating;
                if (rated == null) return string.Empty;
                string word = rated.Value.strength == Helpers.SignalStrength.Strong ? "●●● Strong" : rated.Value.strength == Helpers.SignalStrength.Weak ? "●○○ Weak" : "●●○ Moderate";
                return $"{word}: {rated.Value.note}.";
            }
        }

        [JsonIgnore]
        public string MacdOutlookColor
        {
            get
            {
                if (!MacdHistogram.HasValue) return "#8A8A8A";
                var rated = MacdChipStrength;
                // Strong signals are bright, weak ones recede.
                if (MacdRecentlyCrossed && rated == Helpers.SignalStrength.Strong) return LastMacdCrossIsBullish ? "#00E676" : "#FF5252";
                if (MacdRecentlyCrossed && rated == Helpers.SignalStrength.Weak) return LastMacdCrossIsBullish ? "#5E8F73" : "#A86A6A";
                if (MacdCrossIsNear && rated == Helpers.SignalStrength.Weak) return "#8A8A8A";
                if (MacdRecentlyCrossed) return LastMacdCrossIsBullish ? "#2ecc71" : "#e74c3c";
                if (MacdCrossIsNear) return MacdHistogram.Value < 0 ? "#9ACD32" : "#F39C12";
                if (!MacdCrossEtaBars.HasValue && MacdGapVelocity < 0) return MacdHistogram.Value >= 0 ? "#2ecc71" : "#e74c3c";
                return "#8A8A8A";
            }
        }

        // Compact row readout, shown only when there is something to act on: a cross within the
        // last 3 bars, or one expected within ~10 trading days at the current pace.
        [JsonIgnore] public bool HasMacdChip => MacdHistogram.HasValue && (MacdRecentlyCrossed || MacdCrossIsNear);
        [JsonIgnore]
        public string MacdChipText
        {
            get
            {
                if (!HasMacdChip) return string.Empty;
                var rated = MacdChipStrength;
                string lead = rated == Helpers.SignalStrength.Strong ? "★ " : string.Empty;
                string tail = rated.HasValue ? " " + MacdStrengthMeter : string.Empty;   // every chip carries its rating
                if (MacdRecentlyCrossed)
                    return lead + (LastMacdCrossIsBullish ? "MACD ▲ " : "MACD ▼ ") + (MacdBarsSinceCross == 0 ? "today" : $"{MacdBarsSinceCross}d") + tail;
                return lead + (MacdHistogram!.Value < 0 ? "MACD ▲ in ~" : "MACD ▼ in ~") + Helpers.TechnicalIndicators.EtaDays(MacdCrossEtaBars!.Value) + "d" + tail;
            }
        }

        // Which way the combined read leans. RSI extremes take precedence over MACD because
        // they are the explicit buy/sell thresholds; MACD fills in when RSI is neutral.
        private Helpers.MomentumSide? MomentumLean
        {
            get
            {
                var c = MomentumConfig;
                if (Rsi.HasValue)
                {
                    if (Rsi.Value <= c.RsiOversold + c.RsiApproachBand) return Helpers.MomentumSide.Buy;
                    if (Rsi.Value >= c.RsiOverbought - c.RsiApproachBand) return Helpers.MomentumSide.Sell;
                }
                if (MacdBarsSinceCross >= 0 && MacdBarsSinceCross <= 3) return LastMacdCrossIsBullish ? Helpers.MomentumSide.Buy : Helpers.MomentumSide.Sell;
                if (MacdIsConverging && MacdHistogram.HasValue) return MacdHistogram.Value < 0 ? Helpers.MomentumSide.Buy : Helpers.MomentumSide.Sell;
                return null;
            }
        }

        [JsonIgnore] public bool HasMomentumFlag => MomentumSignalStrength > 0;
        [JsonIgnore] public string MomentumEmoji => MomentumLean == Helpers.MomentumSide.Buy ? "🧊" : (MomentumLean == Helpers.MomentumSide.Sell ? "🔥" : string.Empty);
        [JsonIgnore] public string MomentumSignalColor => MomentumLean == Helpers.MomentumSide.Sell ? "#e74c3c" : "#2ecc71";
        [JsonIgnore] public bool IsMomentumBuySide => MomentumLean == Helpers.MomentumSide.Buy;

        // 0-5 scale like the other flags (displayed x2 as "/10").
        [JsonIgnore]
        public double MomentumSignalStrength
        {
            get
            {
                var lean = MomentumLean;
                if (lean == null) return 0;
                var c = MomentumConfig;

                double rsiComp = 0;
                Helpers.MomentumSide? rsiSide = null;
                if (Rsi.HasValue)
                {
                    double r = Rsi.Value;
                    if (r <= c.RsiOversold) { rsiComp = 2.0 + Math.Min(3.0, (c.RsiOversold - r) / 10.0 * 3.0); rsiSide = Helpers.MomentumSide.Buy; }
                    else if (r <= c.RsiOversold + c.RsiApproachBand) { rsiComp = 1.0 + (c.RsiOversold + c.RsiApproachBand - r) / Math.Max(1, c.RsiApproachBand); rsiSide = Helpers.MomentumSide.Buy; }
                    else if (r >= c.RsiOverbought) { rsiComp = 2.0 + Math.Min(3.0, (r - c.RsiOverbought) / 10.0 * 3.0); rsiSide = Helpers.MomentumSide.Sell; }
                    else if (r >= c.RsiOverbought - c.RsiApproachBand) { rsiComp = 1.0 + (r - (c.RsiOverbought - c.RsiApproachBand)) / Math.Max(1, c.RsiApproachBand); rsiSide = Helpers.MomentumSide.Sell; }
                }

                double macdComp = 0;
                Helpers.MomentumSide? macdSide = null;
                if (MacdBarsSinceCross >= 0 && MacdBarsSinceCross <= 3)
                {
                    macdComp = 3.0 - 0.5 * MacdBarsSinceCross;
                    macdSide = LastMacdCrossIsBullish ? Helpers.MomentumSide.Buy : Helpers.MomentumSide.Sell;
                }
                else if (MacdIsConverging && MacdHistogram.HasValue)
                {
                    macdComp = 1.0;
                    macdSide = MacdHistogram.Value < 0 ? Helpers.MomentumSide.Buy : Helpers.MomentumSide.Sell;
                }

                double strength;
                if (rsiSide == lean && macdSide == lean) strength = Math.Max(rsiComp, macdComp) + 1.0; // confirmation bonus
                else if (rsiSide == lean) strength = rsiComp;
                else strength = macdComp;
                return Math.Max(0, Math.Min(5.0, strength));
            }
        }

        [JsonIgnore] public string MomentumSignalStrengthDisplay => (MomentumSignalStrength * 2).ToString("0.0");

        [JsonIgnore]
        public string MomentumSummary
        {
            get
            {
                if (!Rsi.HasValue) return "Daily history not loaded yet.";
                var c = MomentumConfig;
                var lines = new List<string>();
                double r = Rsi.Value;

                if (r <= c.RsiOversold) lines.Add($"RSI {r:0.0} is below {c.RsiOversold:0}: oversold / buy zone. The classic entry trigger is RSI turning back up through {c.RsiOversold:0}.");
                else if (r <= c.RsiOversold + c.RsiApproachBand) lines.Add($"RSI {r:0.0} is approaching the {c.RsiOversold:0} buy threshold.");
                else if (r >= c.RsiOverbought) lines.Add($"RSI {r:0.0} is above {c.RsiOverbought:0}: overbought / sell zone. The classic exit trigger is RSI turning back down through {c.RsiOverbought:0}.");
                else if (r >= c.RsiOverbought - c.RsiApproachBand) lines.Add($"RSI {r:0.0} is approaching the {c.RsiOverbought:0} sell threshold.");
                else lines.Add($"RSI {r:0.0} is neutral (between {c.RsiOversold:0} and {c.RsiOverbought:0}).");

                if (MacdHistogram.HasValue && MacdLine.HasValue)
                {
                    string m;
                    if (MacdBarsSinceCross >= 0 && MacdBarsSinceCross <= 3)
                        m = LastMacdCrossIsBullish
                            ? $"MACD made a bullish crossover {(MacdBarsSinceCross == 0 ? "today" : MacdBarsSinceCross + " day(s) ago")}{(MacdLine.Value < 0 ? " from below zero (early-stage turn)" : "")}."
                            : $"MACD made a bearish crossover {(MacdBarsSinceCross == 0 ? "today" : MacdBarsSinceCross + " day(s) ago")}{(MacdLine.Value > 0 ? " from above zero (momentum fading)" : "")}.";
                    else if (MacdCrossEtaBars.HasValue && MacdCrossEtaBars.Value <= 10)
                        m = $"MACD gap is narrowing about {MacdGapVelocity:0.00} a day; at that pace the lines cross in roughly {TradingDays(MacdCrossEtaBars.Value)} ({(MacdHistogram.Value < 0 ? "bullish" : "bearish")}).";
                    else if (MacdIsConverging)
                        m = MacdHistogram.Value < 0 ? "MACD histogram is shrinking toward zero: a bullish crossover looks close." : "MACD histogram is shrinking toward zero: a bearish crossover looks close.";
                    else
                        m = MacdHistogram.Value >= 0 ? "MACD is above its signal line (bullish momentum)." : "MACD is below its signal line (bearish momentum).";
                    m += MacdLine.Value >= 0 ? " MACD is above zero, so the intermediate trend is up." : " MACD is below zero, so the intermediate trend is down.";
                    lines.Add(m);
                }

                var lean = MomentumLean;
                if (lean != null)
                {
                    bool bothAgree = Rsi.HasValue && MacdHistogram.HasValue &&
                        ((lean == Helpers.MomentumSide.Buy && r <= c.RsiOversold + c.RsiApproachBand && MacdHistogram.Value >= 0) ||
                         (lean == Helpers.MomentumSide.Sell && r >= c.RsiOverbought - c.RsiApproachBand && MacdHistogram.Value < 0));
                    lines.Add(bothAgree
                        ? (lean == Helpers.MomentumSide.Buy ? "RSI and MACD agree: oversold with momentum already turning up. Strongest version of the buy setup." : "RSI and MACD agree: overbought with momentum already rolling over. Strongest version of the sell setup.")
                        : (lean == Helpers.MomentumSide.Buy ? "Lean: buy-side. Wait for MACD to confirm (bullish cross) before acting on RSI alone." : "Lean: sell-side. Wait for MACD to confirm (bearish cross) before acting on RSI alone."));
                }
                return string.Join("\n\n", lines);
            }
        }

        private void RaiseMomentumChanged()
        {
            foreach (var name in new[]
            {
                nameof(HasMomentumData), nameof(RsiDisplay), nameof(RsiValueDisplay), nameof(RsiZoneText), nameof(RsiColor),
                nameof(MacdLineDisplay), nameof(MacdSignalDisplay), nameof(MacdHistogramDisplay), nameof(MacdColor), nameof(MacdStateText),
                nameof(MacdOutlookText), nameof(MacdOutlookColor), nameof(HasMacdChip), nameof(MacdChipText), nameof(MacdStrengthMeter), nameof(MacdStrengthText), nameof(HasMacdStrength), nameof(MacdRecentlyCrossed), nameof(MacdCrossIsNear),
                nameof(RsiExplainText), nameof(RsiChartCaption), nameof(RsiColorLegend), nameof(MacdExplainText),
                nameof(HasMomentumFlag), nameof(MomentumEmoji), nameof(MomentumSignalColor), nameof(IsMomentumBuySide),
                nameof(MomentumSignalStrength), nameof(MomentumSignalStrengthDisplay), nameof(MomentumSummary),
                nameof(RsiSeries), nameof(MacdSeries), nameof(MacdSignalSeries), nameof(MacdHistogramSeries), nameof(RecentMomentumSignals), nameof(ChartSignals)
            })
            {
                OnPropertyChanged(name);
            }
        }

        /// <summary>
        /// The daily closes with today's bar taken from the live price: replaced when the
        /// history already has a bar for today, appended once the market has opened and the
        /// price has moved. Shared by the momentum flag and the technical chart so both
        /// always describe the same bars.
        /// </summary>
        private void DailySeriesWithLive(out List<double> closes, out List<DateTime> dates, out DateTime todayEt)
        {
            closes = new List<double>(DailyCloses);
            dates = new List<DateTime>(DailyCloseDates);

            bool marketOpenedToday;
            try
            {
                var et = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
                var nowEt = TimeZoneInfo.ConvertTime(DateTime.Now, et);
                todayEt = nowEt.Date;
                marketOpenedToday = nowEt.DayOfWeek != DayOfWeek.Saturday && nowEt.DayOfWeek != DayOfWeek.Sunday && nowEt.TimeOfDay >= new TimeSpan(9, 30, 0);
            }
            catch
            {
                todayEt = DateTime.Now.Date;
                marketOpenedToday = true;
            }

            double live = (double)Price;
            if (live > 0 && dates.Count == closes.Count && dates.Count > 0)
            {
                var lastDate = dates[dates.Count - 1].Date;
                if (lastDate == todayEt)
                {
                    closes[closes.Count - 1] = live;
                }
                else if (lastDate < todayEt && marketOpenedToday && Math.Abs(live - closes[closes.Count - 1]) > 1e-9)
                {
                    closes.Add(live);
                    dates.Add(todayEt);
                }
            }
        }

        /// <summary>
        /// Everything the technical chart draws (series, past signals, the prices at which
        /// the next signals fire), or null until a year of daily closes has loaded.
        /// </summary>
        public Helpers.ChartAnalysis? BuildChartAnalysis()
        {
            if (DailyCloses == null || DailyCloses.Count < 35 || DailyCloseDates == null || DailyCloseDates.Count != DailyCloses.Count) return null;
            DailySeriesWithLive(out var closes, out var dates, out DateTime todayEt);
            bool lastIsToday = dates.Count > 0 && dates[dates.Count - 1].Date == todayEt;
            return Helpers.ChartAnalysis.Build(closes, dates, MomentumConfig, lastIsToday);
        }

        /// <summary>
        /// Recomputes RSI/MACD from DailyCloses plus the live Price as today's provisional bar.
        /// Returns the momentum events that are NEW for the current bar (deduplicated per event
        /// kind per trading day via MomentumAlertsSent). Safe to call on every price tick.
        /// </summary>
        public List<Helpers.MomentumEvent> RecalculateMomentum()
        {
            var newEvents = new List<Helpers.MomentumEvent>();
            if (DailyCloses == null || DailyCloses.Count < 35) return newEvents;

            var cfg = MomentumConfig;
            DailySeriesWithLive(out var closes, out var dates, out DateTime todayEt);

            var rsi = Helpers.TechnicalIndicators.Rsi(closes, cfg.RsiPeriod);
            var (macd, signal, hist) = Helpers.TechnicalIndicators.Macd(closes, cfg.MacdFast, cfg.MacdSlow, cfg.MacdSignal);
            int n = closes.Count;

            Rsi = double.IsNaN(rsi[n - 1]) ? null : rsi[n - 1];
            MacdLine = double.IsNaN(macd[n - 1]) ? null : macd[n - 1];
            MacdSignal = double.IsNaN(signal[n - 1]) ? null : signal[n - 1];
            MacdHistogram = double.IsNaN(hist[n - 1]) ? null : hist[n - 1];

            // Most recent crossover
            MacdBarsSinceCross = -1;
            LastMacdCrossDate = null;
            for (int i = n - 1; i >= 1; i--)
            {
                if (double.IsNaN(hist[i]) || double.IsNaN(hist[i - 1])) break;
                if ((hist[i] >= 0) != (hist[i - 1] >= 0))
                {
                    MacdBarsSinceCross = n - 1 - i;
                    LastMacdCrossIsBullish = hist[i] >= 0;
                    LastMacdCrossDate = dates.Count == n ? dates[i] : null;
                    break;
                }
            }

            // Crossover outlook: converging flag, gap velocity and implied days-to-cross.
            var outlook = Helpers.TechnicalIndicators.CrossOutlook(hist, n);
            MacdIsConverging = outlook.Converging;
            MacdGapVelocity = outlook.Velocity;
            MacdCrossEtaBars = outlook.EtaBars;

            static List<double> Tail(double[] s, int count)
            {
                var list = new List<double>(count);
                for (int i = Math.Max(0, s.Length - count); i < s.Length; i++) if (!double.IsNaN(s[i])) list.Add(s[i]);
                return list;
            }
            RsiSeries = Tail(rsi, 60);
            MacdSeries = Tail(macd, 60);
            MacdSignalSeries = Tail(signal, 60);
            MacdHistogramSeries = Tail(hist, 60);

            // The chart's view of the same bars: past signals, trigger prices, and each one's
            // strength (does the other indicator agree?). Built first so alerts can carry the rating.
            try { ChartSignals = Helpers.ChartAnalysis.Build(closes, dates, cfg, dates.Count == n && dates[n - 1].Date == todayEt); }
            catch { ChartSignals = null; }
            var crossToday = ChartSignals?.Events.LastOrDefault(e => e.IsMacd && e.Index == n - 1);

            // Event detection + per-day de-duplication
            var barDate = dates.Count == n ? dates[n - 1].Date : todayEt;
            foreach (var detected in Helpers.TechnicalIndicators.DetectEvents(rsi, macd, signal, hist, cfg))
            {
                var ev = detected;
                // A MACD cross is announced with its rating. A weak one (RSI neutral) is demoted
                // to a heads-up: worth knowing about, not worth an alarm.
                if (crossToday != null && (ev.Kind == Helpers.MomentumEventKind.MacdBullishCross || ev.Kind == Helpers.MomentumEventKind.MacdBearishCross))
                {
                    string tag = crossToday.Strength == Helpers.SignalStrength.Strong ? " · STRONG" : crossToday.Strength == Helpers.SignalStrength.Weak ? " · weak" : string.Empty;
                    ev = ev with { Title = ev.Title + tag, Detail = ev.Detail + " Strength: " + crossToday.StrengthNote + ".", IsHeadsUp = ev.IsHeadsUp || crossToday.Strength == Helpers.SignalStrength.Weak };
                }
                string key = ev.Kind.ToString();
                if (MomentumAlertsSent.TryGetValue(key, out var sentOn) && sentOn.Date == barDate) continue;
                MomentumAlertsSent[key] = barDate;
                newEvents.Add(ev);

                RecentMomentumSignals.Insert(0, new MomentumSignalRecord
                {
                    Date = barDate,
                    Title = ev.Title,
                    Side = ev.Side.ToString(),
                    IsHeadsUp = ev.IsHeadsUp
                });
                if (RecentMomentumSignals.Count > 8) RecentMomentumSignals.RemoveRange(8, RecentMomentumSignals.Count - 8);
            }

            RaiseMomentumChanged();
            return newEvents;
        }

        public Stock Clone()
        {
            return new Stock
            {
                Rsi = this.Rsi,
                MacdLine = this.MacdLine,
                MacdSignal = this.MacdSignal,
                MacdHistogram = this.MacdHistogram,
                LastMacdCrossDate = this.LastMacdCrossDate,
                LastMacdCrossIsBullish = this.LastMacdCrossIsBullish,
                MacdBarsSinceCross = this.MacdBarsSinceCross,
                MacdIsConverging = this.MacdIsConverging,
                MacdGapVelocity = this.MacdGapVelocity,
                MacdCrossEtaBars = this.MacdCrossEtaBars,
                DailyCloses = new List<double>(this.DailyCloses),
                DailyCloseDates = new List<DateTime>(this.DailyCloseDates),
                ChartSignals = this.ChartSignals,
                DailyClosesFetchedUtc = this.DailyClosesFetchedUtc,
                RsiSeries = new List<double>(this.RsiSeries),
                MacdSeries = new List<double>(this.MacdSeries),
                MacdSignalSeries = new List<double>(this.MacdSignalSeries),
                MacdHistogramSeries = new List<double>(this.MacdHistogramSeries),
                MomentumAlertsSent = new Dictionary<string, DateTime>(this.MomentumAlertsSent),
                RecentMomentumSignals = new List<MomentumSignalRecord>(this.RecentMomentumSignals),
                Symbol = this.Symbol,
                Name = this.Name,
                Price = this.Price,
                Change = this.Change,
                ChangePercent = this.ChangePercent,
                DayProgress = this.DayProgress,
                History = new List<double>(this.History),
                Timestamps = new List<DateTime>(this.Timestamps),
                Volume = new List<double>(this.Volume),
                Shares = this.Shares,
                MarketCap = this.MarketCap,
                PortfolioPercentage = this.PortfolioPercentage,

                // Preserve intraday fields so merged/normalized clones don't zero out widget totals.
                IntradayChange = this.IntradayChange,
                IntradayChangePercent = this.IntradayChangePercent,
                IntradayHistory = new List<double>(this.IntradayHistory),
                IntradayTimestamps = new List<DateTime>(this.IntradayTimestamps),
                IntradayVolume = new List<double>(this.IntradayVolume),
                HundredDayAverageVolume = this.HundredDayAverageVolume,
                HundredDayAverageVolumeFetchedUtc = this.HundredDayAverageVolumeFetchedUtc,

                EarningsDate = this.EarningsDate,
                EarningsStatus = this.EarningsStatus,
                EarningsMessage = this.EarningsMessage,
                EarningsSurprisePercent = this.EarningsSurprisePercent,
                NewsItems = new List<NewsItem>(this.NewsItems),
                OptionsImpactDate = this.OptionsImpactDate,
                UnusualOptionsVolume = this.UnusualOptionsVolume,
                GammaExposureCritical = this.GammaExposureCritical,
                MaxPainPrice = this.MaxPainPrice,
                CallVolume = this.CallVolume,
                PutVolume = this.PutVolume,
                TotalVolume = this.TotalVolume,
                CallIV = this.CallIV,
                PutIV = this.PutIV,
                AtmIv = this.AtmIv,
                FarAtmIv = this.FarAtmIv,
                PutCallSkew = this.PutCallSkew,
                RealizedVol = this.RealizedVol,
                MaxPainConcentration = this.MaxPainConcentration,
                OpenInterest = this.OpenInterest,
                AverageVolume = this.AverageVolume,
                NetInsiderTransactionValue = this.NetInsiderTransactionValue,
                InsiderTransactions = new List<InsiderTransaction>(this.InsiderTransactions),
                CurrentVolume = this.CurrentVolume,
                AverageVolumeByTimeOfDay = this.AverageVolumeByTimeOfDay,
                IsCusip = this.IsCusip,
                TrackingFundSymbol = this.TrackingFundSymbol,
                TrackingFundName = this.TrackingFundName,
                TrackingShares = this.TrackingShares,
                CusipConversionRatio = this.CusipConversionRatio
            };
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace PortfolioWatch.Converters
{
    // Volume overlay converters. They render to the same logical 60x20 coordinate
    // space the existing sparkline converters use; WPF Path Stretch="Fill" then
    // rescales the geometry to whatever the actual chart container is.
    //
    // Layout: bottom 30% of the chart is reserved for volume.
    //   y=20 (bottom)  -> volume of 0
    //   y=17 (mid-band) -> volume == baseline  (the dashed flat line sits here)
    //   y=14 (top of band) -> volume >= 2x baseline  (clamped)
    // This puts the baseline visually centered in the band so it's easy to see at
    // a glance whether the current bar is above or below average.
    //
    // Per-range bucket strategy (volume bars only - the price line keeps Yahoo's
    // raw bar density). Yahoo returns volume parallel to its price bars; we
    // aggregate adjacent bars into wider buckets matching typical financial-chart
    // expectations: 5d -> hour, 1mo -> day, 1y -> week, 5y -> month, 10y -> quarter.
    // The dashed baseline is scaled to the bucket duration so "1x" means "this
    // bucket's volume == 100-day-average daily volume * (trading days per bucket)".
    public abstract class SparklineVolumeBaseConverter : IMultiValueConverter
    {
        protected const double LogicalWidth = 60.0;
        protected const double LogicalHeight = 20.0;
        protected const double BandTopY = 14.0;        // logical y for 2x baseline (clamp)
        protected const double BandBaselineY = 17.0;   // logical y for 1x baseline
        protected const double BandBottomY = 20.0;     // logical y for 0 volume

        // 5min bars per US trading day (6.5h / 5min).
        protected const double BarsPerTradingDayIntraday = 78.0;

        // Map a raw volume value to a logical y coordinate within the band.
        // baseline -> BandBaselineY, 0 -> BandBottomY, >=2*baseline -> BandTopY.
        protected static double VolumeToY(double volume, double baseline)
        {
            if (baseline <= 0) return BandBottomY;
            double ratio = volume / baseline;
            if (ratio < 0) ratio = 0;
            if (ratio > 2) ratio = 2;
            // Linear: ratio=0 -> BandBottomY, ratio=1 -> BandBaselineY, ratio=2 -> BandTopY.
            return BandBottomY - ratio * (BandBottomY - BandBaselineY);
        }

        // Approximate US trading days contained in one bucket of the given range,
        // used to scale the daily 100d-average baseline to the bucket's expected
        // total volume. Constants pick conservative typical-month/quarter sizes.
        protected static double TradingDaysPerBucket(string selectedRange)
        {
            switch (selectedRange)
            {
                case "1d":  return 1.0 / BarsPerTradingDayIntraday; // 5-min bar
                case "5d":  return 1.0 / 6.5;                       // hourly bucket within trading day
                case "1mo": return 1.0;                             // daily bucket
                case "3mo": return 1.0;                             // daily bucket (one bar per trading day)
                case "6mo": return 5.0;                             // weekly bucket
                case "1y":  return 5.0;                             // weekly bucket
                case "5y":  return 21.0;                            // monthly bucket (~21 trading days/mo)
                case "10y": return 63.0;                            // quarterly bucket (~63 trading days/qtr)
                default:    return 1.0 / BarsPerTradingDayIntraday;
            }
        }

        // Compute a stable bucket key for grouping Yahoo bars at the right
        // granularity for the selected range. All ticks falling in the same
        // bucket (e.g. same calendar hour for 5d) are summed.
        protected static long BucketKey(DateTime ts, string selectedRange)
        {
            switch (selectedRange)
            {
                case "5d":
                    return ts.Year * 1_000_000L + ts.DayOfYear * 100L + ts.Hour;
                case "1mo":
                case "3mo":
                    return ts.Year * 1000L + ts.DayOfYear;
                case "6mo":
                case "1y":
                {
                    // ISO-week-ish: anchor by year + week-of-year. We don't need
                    // strict ISO 8601 here - any monotonic week index is fine.
                    var calendar = CultureInfo.InvariantCulture.Calendar;
                    int week = calendar.GetWeekOfYear(ts, CalendarWeekRule.FirstDay, DayOfWeek.Monday);
                    return ts.Year * 100L + week;
                }
                case "5y":
                    return ts.Year * 100L + ts.Month;
                case "10y":
                    return ts.Year * 10L + ((ts.Month - 1) / 3); // 0..3 quarter index
                default:
                    return ts.Ticks; // 1d (or fallback): each tick is its own bucket
            }
        }

        // Aggregate raw per-Yahoo-bar volumes into chronologically-ordered buckets
        // for the given range. Returns a list of (startIdx, endIdx, summedVolume)
        // tuples where the indices reference positions in the original raw volume
        // list - this lets the renderer position each bucket's bar at the same
        // index range that the corresponding price points occupy.
        protected static List<(int StartIdx, int EndIdx, double Volume)> AggregateBuckets(
            List<double> volumes,
            List<DateTime> timestamps,
            string selectedRange)
        {
            var result = new List<(int, int, double)>();
            if (volumes == null || timestamps == null || volumes.Count == 0 ||
                volumes.Count != timestamps.Count) return result;

            // Single sequential pass since timestamps are chronological: when the
            // bucket key changes we close the previous bucket and start a new one.
            long currentKey = BucketKey(timestamps[0], selectedRange);
            int currentStart = 0;
            int currentEnd = 0;
            double currentSum = volumes[0];

            for (int i = 1; i < volumes.Count; i++)
            {
                long key = BucketKey(timestamps[i], selectedRange);
                if (key != currentKey)
                {
                    result.Add((currentStart, currentEnd, currentSum));
                    currentKey = key;
                    currentStart = i;
                    currentSum = 0;
                }
                currentSum += volumes[i];
                currentEnd = i;
            }
            result.Add((currentStart, currentEnd, currentSum));
            return result;
        }

        // Force-bounds trick: insert two invisible figures spanning the full
        // logical extent so Path Stretch="Fill" maps consistently regardless of
        // how compressed the actual data is. The existing price converters use
        // the same approach.
        protected static void EmitForceBounds(StreamGeometryContext ctx)
        {
            ctx.BeginFigure(new Point(0, 0), false, false);
            ctx.BeginFigure(new Point(LogicalWidth, LogicalHeight), false, false);
        }

        public abstract object Convert(object[] values, Type targetType, object parameter, CultureInfo culture);

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }

    // Renders volume as filled bars along the bottom of the chart.
    //
    // Bindings (in order):
    //   0: List<double>  Volume                       (range-aware per-bar volume)
    //   1: double        DayProgress                  (used only in 1D mode)
    //   2: long/double   HundredDayAverageVolume      (used to scale baseline by range;
    //                                                  for the portfolio-header chart this
    //                                                  is `IntradayPortfolioVolumeBaseline`
    //                                                  which is already a per-5m baseline of 1.0)
    //   3: List<DateTime> Timestamps                  (parallel to Volume)
    //   4: string        SelectedRange
    //
    // The Path that hosts this geometry should use Fill (not Stroke) and the same
    // VolumeColorBrush. Bars are drawn with a small gap between them for clarity.
    public class SparklineVolumeBarsConverter : SparklineVolumeBaseConverter
    {
        // Fraction of each time-bin slot that the bar actually fills. The remainder
        // is split as gap on each side so bars are visually distinct.
        private const double BarFillRatio = 0.85;

        public override object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            if (values.Length < 3) return Geometry.Empty;

            var volumes = values[0] as List<double>;
            double dayProgress = values[1] is double dp ? dp : 1.0;
            double baselineSource = ToDouble(values[2]);
            var timestamps = (values.Length > 3) ? values[3] as List<DateTime> : null;
            string selectedRange = (values.Length > 4) ? (values[4] as string ?? "1d") : "1d";
            bool oneDayOnly = string.Equals(parameter as string, "1DOnly", StringComparison.OrdinalIgnoreCase);

            if (volumes == null || volumes.Count == 0 || baselineSource <= 0) return Geometry.Empty;

            // The portfolio header chart binds an intraday-only data source
            // (IntradayPortfolioVolumeRatio) but its SelectedRange tracks the
            // global range. Pass ConverterParameter="1DOnly" so the chart hides
            // the volume overlay whenever the user picks a non-1D range.
            if (oneDayOnly && selectedRange != "1d") return Geometry.Empty;

            if (selectedRange == "1d")
            {
                // Per-stock charts pass the 100-day daily average; scale to per-5min.
                // Portfolio header passes a pre-scaled ratio baseline (1.0 == "average")
                // so we must not double-scale it.
                double oneDayBaseline = oneDayOnly
                    ? baselineSource
                    : baselineSource * TradingDaysPerBucket("1d");
                return Build1DBars(volumes, dayProgress, oneDayBaseline);
            }
            return BuildRangeBars(volumes, timestamps, baselineSource, selectedRange);
        }

        // 1D path: each volume sample is its own bar. Bars tile from x=0 to x=LogicalWidth*dayProgress.
        // Baseline is the per-5min baseline (i.e. baselineSource itself, scaled inside the call site).
        private static Geometry Build1DBars(List<double> volumes, double dayProgress, double baseline)
        {
            double progress = Math.Max(0, Math.Min(1, dayProgress));
            double totalWidth = LogicalWidth * progress;
            if (totalWidth <= 0) return Geometry.Empty;

            int count = volumes.Count;
            double slotWidth = totalWidth / count;
            double barWidth = slotWidth * BarFillRatio;
            double gap = (slotWidth - barWidth) / 2.0;

            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                EmitForceBounds(ctx);
                for (int i = 0; i < count; i++)
                {
                    double topY = VolumeToY(volumes[i], baseline);
                    if (topY >= BandBottomY) continue;

                    double left = i * slotWidth + gap;
                    double right = left + barWidth;
                    if (right <= left) continue;

                    EmitBar(ctx, left, right, topY);
                }
            }
            geometry.Freeze();
            return geometry;
        }

        // Non-1D path: aggregate Yahoo's bars into wider buckets and render one
        // bar per bucket. Bars are positioned by raw-index range (matching the
        // price line's index-based spacing) so each volume bar sits exactly
        // under the section of price line that produced it. This naturally
        // compresses out overnight/weekend gaps because Yahoo only returns bars
        // during trading hours/days - calendar-time spacing has been replaced.
        private static Geometry BuildRangeBars(
            List<double> volumes,
            List<DateTime>? timestamps,
            double hundredDayDailyAvg,
            string selectedRange)
        {
            if (timestamps == null || timestamps.Count != volumes.Count || timestamps.Count == 0)
                return Geometry.Empty;

            var buckets = AggregateBuckets(volumes, timestamps, selectedRange);
            if (buckets.Count == 0) return Geometry.Empty;

            // Per-bucket baseline: 100-day daily average * trading-days-per-bucket.
            double bucketBaseline = hundredDayDailyAvg * TradingDaysPerBucket(selectedRange);
            if (bucketBaseline <= 0) return Geometry.Empty;

            int totalCount = volumes.Count;
            // Slot width per raw bar; bucket bars span the contiguous slots of the
            // raw bars they consumed.
            double slotPerRawBar = totalCount > 0 ? LogicalWidth / totalCount : 0;
            if (slotPerRawBar <= 0) return Geometry.Empty;

            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                EmitForceBounds(ctx);
                foreach (var (startIdx, endIdx, vol) in buckets)
                {
                    if (vol <= 0) continue;
                    double topY = VolumeToY(vol, bucketBaseline);
                    if (topY >= BandBottomY) continue;

                    double slotLeft = startIdx * slotPerRawBar;
                    double slotRight = (endIdx + 1) * slotPerRawBar;
                    double slotWidth = slotRight - slotLeft;
                    double barWidth = slotWidth * BarFillRatio;
                    double gap = (slotWidth - barWidth) / 2.0;

                    double xLeft = slotLeft + gap;
                    double xRight = slotRight - gap;
                    if (xRight - xLeft < 0.001) continue;

                    EmitBar(ctx, xLeft, xRight, topY);
                }
            }
            geometry.Freeze();
            return geometry;
        }

        private static void EmitBar(StreamGeometryContext ctx, double left, double right, double topY)
        {
            ctx.BeginFigure(new Point(left, topY), true, true);
            ctx.LineTo(new Point(right, topY), false, false);
            ctx.LineTo(new Point(right, BandBottomY), false, false);
            ctx.LineTo(new Point(left, BandBottomY), false, false);
        }

        private static double ToDouble(object? o)
        {
            switch (o)
            {
                case double d: return d;
                case long l: return l;
                case int i: return i;
                case decimal m: return (double)m;
                case float f: return f;
                default: return 0;
            }
        }
    }

    // Renders the dashed flat baseline line at the "1x volume" level (mid-band).
    // For all ranges where we have a non-zero baseline source.
    //
    // Bindings (in order):
    //   0: long/double  baseline source (HundredDayAverageVolume, or
    //                   IntradayPortfolioVolumeBaseline = 1.0 for the portfolio chart)
    //   1: string       SelectedRange
    public class SparklineVolumeBaselineConverter : SparklineVolumeBaseConverter
    {
        public override object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            if (values.Length < 1) return Geometry.Empty;
            double baselineSource = ToDouble(values[0]);
            string selectedRange = (values.Length > 1) ? (values[1] as string ?? "1d") : "1d";
            bool oneDayOnly = string.Equals(parameter as string, "1DOnly", StringComparison.OrdinalIgnoreCase);

            // Mirrors the bars converter: the portfolio header chart hides its
            // baseline at non-1D ranges since its underlying data is 1D-only.
            if (oneDayOnly && selectedRange != "1d") return Geometry.Empty;

            // For the portfolio header, the source is already a "1.0 == average"
            // ratio baseline rather than a raw daily average, so any non-zero
            // value means we should draw the line. For per-stock charts, source
            // is the 100d daily average; multiplying by trading-days-per-bucket
            // keeps the dashed line centered in the band.
            double bucketBaseline = baselineSource * TradingDaysPerBucket(selectedRange);
            if (bucketBaseline <= 0) return Geometry.Empty;

            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                EmitForceBounds(ctx);
                ctx.BeginFigure(new Point(0, BandBaselineY), false, false);
                ctx.LineTo(new Point(LogicalWidth, BandBaselineY), true, true);
            }
            geometry.Freeze();
            return geometry;
        }

        private static double ToDouble(object? o)
        {
            switch (o)
            {
                case double d: return d;
                case long l: return l;
                case int i: return i;
                case decimal m: return (double)m;
                case float f: return f;
                default: return 0;
            }
        }
    }
}

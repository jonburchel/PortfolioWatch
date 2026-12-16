using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace PortfolioWatch.Converters
{
    /// <summary>
    /// Draws a List&lt;double&gt; as a polyline inside a 100x100 box (use Stretch="Fill" on the Path).
    /// ConverterParameter: "min,max" to fix the vertical scale (e.g. "0,100" for RSI), or
    /// "auto" to fit the data. When a second binding (another series) is supplied via the
    /// multi-converter, both are scaled together so they can be overlaid.
    /// </summary>
    public class IndicatorLineConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            var series = values.Length > 0 ? values[0] as IList<double> : null;
            if (series == null || series.Count < 2) return Geometry.Empty;

            var (min, max) = IndicatorScale.Resolve(parameter as string, values.Skip(0).OfType<IList<double>>());
            return IndicatorScale.BuildLine(series, min, max);
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }

    /// <summary>Horizontal guide line at a fixed level (ConverterParameter "level;min,max", e.g. "70;0,100").</summary>
    public class IndicatorLevelConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            var p = (parameter as string ?? "0;auto").Split(';');
            if (!double.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double level)) return Geometry.Empty;
            var (min, max) = IndicatorScale.Resolve(p.Length > 1 ? p[1] : "auto", values.OfType<IList<double>>());
            if (max <= min) return Geometry.Empty;
            double y = 100 - (level - min) / (max - min) * 100;
            if (y < 0 || y > 100) return Geometry.Empty;
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(new Point(0, y), false, false);
                ctx.LineTo(new Point(100, y), true, false);
            }
            g.Freeze();
            return g;
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }

    /// <summary>
    /// Histogram bars around zero. ConverterParameter "pos" draws only bars >= 0, "neg" only bars &lt; 0,
    /// so two Paths with different fills can be stacked. Scaled symmetrically to the largest |value|.
    /// </summary>
    public class IndicatorHistogramConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var series = value as IList<double>;
            if (series == null || series.Count == 0) return Geometry.Empty;
            double maxAbs = series.Select(Math.Abs).DefaultIfEmpty(0).Max();
            if (maxAbs <= 0) return Geometry.Empty;
            bool positive = (parameter as string ?? "pos") == "pos";

            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                int n = series.Count;
                double slot = 100.0 / n;
                double barW = Math.Max(0.5, slot * 0.7);
                for (int i = 0; i < n; i++)
                {
                    double v = series[i];
                    if (positive ? v < 0 : v >= 0) continue;
                    double h = Math.Abs(v) / maxAbs * 50;
                    double x = i * slot + (slot - barW) / 2;
                    double top = v >= 0 ? 50 - h : 50;
                    ctx.BeginFigure(new Point(x, top), true, true);
                    ctx.LineTo(new Point(x + barW, top), false, false);
                    ctx.LineTo(new Point(x + barW, top + h), false, false);
                    ctx.LineTo(new Point(x, top + h), false, false);
                }
            }
            g.Freeze();
            return g;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }

    internal static class IndicatorScale
    {
        public static (double min, double max) Resolve(string? parameter, IEnumerable<IList<double>> seriesForAuto)
        {
            if (!string.IsNullOrEmpty(parameter) && parameter != "auto")
            {
                var parts = parameter.Split(',');
                if (parts.Length == 2
                    && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double fmin)
                    && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double fmax)
                    && fmax > fmin)
                {
                    return (fmin, fmax);
                }
            }

            double min = double.MaxValue, max = double.MinValue;
            foreach (var s in seriesForAuto)
            {
                foreach (var v in s) { if (v < min) min = v; if (v > max) max = v; }
            }
            if (min == double.MaxValue) return (0, 1);
            if (max - min < 1e-9) { min -= 1; max += 1; }
            double pad = (max - min) * 0.08;
            return (min - pad, max + pad);
        }

        public static Geometry BuildLine(IList<double> series, double min, double max)
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                int n = series.Count;
                for (int i = 0; i < n; i++)
                {
                    double x = n == 1 ? 0 : i * 100.0 / (n - 1);
                    double y = 100 - (series[i] - min) / (max - min) * 100;
                    y = Math.Max(0, Math.Min(100, y));
                    if (i == 0) ctx.BeginFigure(new Point(x, y), false, false);
                    else ctx.LineTo(new Point(x, y), true, false);
                }
            }
            g.Freeze();
            return g;
        }
    }
}

using System;
using System.Globalization;
using System.Windows.Data;
using PortfolioWatch.Helpers;

namespace PortfolioWatch.Converters
{
    /// <summary>
    /// values[0] = the number, values[1] = PrivacyMode.IsPrivate; parameter = the .NET format
    /// string to use when not private (e.g. "C2" or "+$#,##0.00;-$#,##0.00;$0.00").
    /// </summary>
    public class PrivateMaskConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            bool isPrivate = values.Length > 1 && values[1] is bool b && b;
            if (isPrivate) return PrivacyMode.Mask;
            if (values.Length == 0 || values[0] == null) return string.Empty;
            string fmt = parameter as string ?? "C2";
            try
            {
                return values[0] switch
                {
                    decimal d => d.ToString(fmt, culture),
                    double d => d.ToString(fmt, culture),
                    float f => f.ToString(fmt, culture),
                    int i => i.ToString(fmt, culture),
                    long l => l.ToString(fmt, culture),
                    IFormattable f => f.ToString(fmt, culture),
                    _ => values[0].ToString() ?? string.Empty,
                };
            }
            catch { return values[0].ToString() ?? string.Empty; }
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }
}

using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using ArcAndOffice.Models;

namespace ArcAndOffice.Converters;

/// <summary>Maps a <see cref="QuotationStatus"/> or <see cref="DocumentState"/> to a badge background brush.</summary>
public class StatusToBrushConverter : IValueConverter
{
    private static SolidColorBrush Brush(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    private static readonly SolidColorBrush Draft = Brush("#5C5750");
    private static readonly SolidColorBrush Issued = Brush("#141312");
    private static readonly SolidColorBrush Sent = Brush("#A85408");
    private static readonly SolidColorBrush Approved = Brush("#2E6B3E");
    private static readonly SolidColorBrush Rejected = Brush("#B3261E");
    private static readonly SolidColorBrush Expired = Brush("#7A5C3E");

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        QuotationStatus.Draft => Draft,
        QuotationStatus.Sent => Sent,
        QuotationStatus.Approved => Approved,
        QuotationStatus.Rejected => Rejected,
        QuotationStatus.Expired => Expired,
        DocumentState.Issued => Issued,
        DocumentState.Paid => Approved,
        DocumentState.Unpaid or DocumentState.PartlyPaid => Sent,
        DocumentState.Overdue => Rejected,
        DocumentState.Voided => Expired,
        _ => Draft
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>True when a <see cref="QuotationStatus"/> has left Draft (see <see cref="QuotationStatusExtensions.IsIssued"/>).</summary>
public class IsIssuedConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is QuotationStatus s && s.IsIssued();

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>Visible when the value is not null (or not an empty string). Pass "Invert" to flip.</summary>
public class NullToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var hasValue = value is string s ? !string.IsNullOrWhiteSpace(s) : value is not null;
        if (parameter is string p && p.Equals("Invert", StringComparison.OrdinalIgnoreCase)) hasValue = !hasValue;
        return hasValue ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>Boolean to Visibility with optional "Invert" parameter.</summary>
public class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var flag = value is true;
        if (parameter is string p && p.Equals("Invert", StringComparison.OrdinalIgnoreCase)) flag = !flag;
        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is Visibility v && v == Visibility.Visible;
}

/// <summary>Visible when an integer value is 0 (used for "empty list" placeholders).</summary>
public class ZeroToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is int i && i == 0 ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>
/// Border for a grid cell or column heading: a 1px separator on the right, except in the last column (the grid's own
/// border closes the table there, so there is no double line). Values: the column's display index and the column count.
/// The parameter "header" adds the 1px line under a column heading.
/// </summary>
public class LastColumnSeparatorConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        var bottom = parameter as string == "header" ? 1 : 0;
        var right = values.Length == 2 && values[0] is int index && values[1] is int count && index < count - 1 ? 1 : 0;
        return new Thickness(0, 0, right, bottom);
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>True when the bound text equals the converter parameter (used to mark the active filter chip).</summary>
public class EqualsParameterConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => string.Equals(value as string, parameter as string, StringComparison.Ordinal);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public class InverseBooleanConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;
}

/// <summary>Shows "%" for percentage discounts and the currency label for fixed ones.</summary>
public class DiscountTypeToLabelConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        DiscountType.Percentage => "%",
        DiscountType.Fixed => "Fixed",
        _ => string.Empty
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        "%" => DiscountType.Percentage,
        "Fixed" => DiscountType.Fixed,
        _ => Binding.DoNothing
    };
}

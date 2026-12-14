using System.Windows.Markup;

namespace QuotationCalculationGenerator.Helpers;

/// <summary>
/// XAML markup extension that supplies all values of an enum, e.g.
/// <c>ItemsSource="{helpers:EnumBindingSource {x:Type models:QuotationStatus}}"</c>.
/// </summary>
[MarkupExtensionReturnType(typeof(Array))]
public class EnumBindingSourceExtension : MarkupExtension
{
    public Type? EnumType { get; set; }

    public EnumBindingSourceExtension() { }

    public EnumBindingSourceExtension(Type enumType) => EnumType = enumType;

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        if (EnumType is null || !EnumType.IsEnum)
            throw new InvalidOperationException("EnumType must be an enum type.");
        return Enum.GetValues(EnumType);
    }
}

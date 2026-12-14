using Wpf.Ui.Controls;

namespace QuotationCalculationGenerator.Helpers;

/// <summary>An entry of the sidebar menu.</summary>
public sealed class NavigationItem
{
    public NavigationItem(string title, SymbolRegular icon, Type viewModelType, Func<Task<bool>> navigate)
    {
        Title = title;
        Icon = icon;
        ViewModelType = viewModelType;
        Navigate = navigate;
    }

    public string Title { get; }
    public SymbolRegular Icon { get; }
    public Type ViewModelType { get; }

    /// <summary>Performs the navigation; returns false when it was cancelled.</summary>
    public Func<Task<bool>> Navigate { get; }
}

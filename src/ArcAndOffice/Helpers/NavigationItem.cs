using ArcAndOffice.Security;
using Wpf.Ui.Controls;

namespace ArcAndOffice.Helpers;

/// <summary>An entry of the sidebar menu.</summary>
public sealed class NavigationItem
{
    public NavigationItem(string title, SymbolRegular icon, Type viewModelType, Func<Task<bool>> navigate,
        Permission? required = null, string group = "")
    {
        Title = title;
        Icon = icon;
        ViewModelType = viewModelType;
        Navigate = navigate;
        Required = required;
        Group = group;
    }

    public string Title { get; }

    /// <summary>The heading this entry is listed under in the sidebar.</summary>
    public string Group { get; }
    public SymbolRegular Icon { get; }
    public Type ViewModelType { get; }

    /// <summary>The permission needed to see this page in the menu. Null means everyone who is signed in.</summary>
    public Permission? Required { get; }

    /// <summary>Performs the navigation; returns false when it was cancelled.</summary>
    public Func<Task<bool>> Navigate { get; }
}

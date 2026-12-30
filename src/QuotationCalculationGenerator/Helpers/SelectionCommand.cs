using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace QuotationCalculationGenerator.Helpers;

/// <summary>What the user picked in a selector: the row it belongs to (its DataContext) and the new value.</summary>
public sealed record SelectionChangeRequest(object? Item, object? NewValue);

/// <summary>
/// Runs a command when the user changes a Selector's (e.g. ComboBox) selection, passing a
/// <see cref="SelectionChangeRequest"/>. Lets a grid row's dropdown call the page view model without code-behind.
/// Bind SelectedItem one-way: the view model saves, then reloads the row.
/// </summary>
public static class SelectionCommand
{
    public static readonly DependencyProperty CommandProperty = DependencyProperty.RegisterAttached(
        "Command", typeof(ICommand), typeof(SelectionCommand), new PropertyMetadata(null, OnCommandChanged));

    public static ICommand? GetCommand(DependencyObject d) => (ICommand?)d.GetValue(CommandProperty);
    public static void SetCommand(DependencyObject d, ICommand? value) => d.SetValue(CommandProperty, value);

    private static void OnCommandChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Selector selector) return;
        selector.SelectionChanged -= OnSelectionChanged;
        if (e.NewValue is not null) selector.SelectionChanged += OnSelectionChanged;
    }

    private static void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // Ignore the initial selection made by the binding when the row is created.
        if (sender is not Selector selector || !selector.IsLoaded || e.AddedItems.Count == 0) return;
        if (e.RemovedItems.Count == 0) return;

        var request = new SelectionChangeRequest(selector.DataContext, e.AddedItems[0]);
        var command = GetCommand(selector);
        if (command?.CanExecute(request) == true) command.Execute(request);
    }
}

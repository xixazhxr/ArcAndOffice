using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using ArcAndOffice.Accounting;

namespace ArcAndOffice.Helpers;

/// <summary>
/// Builds a DataGrid's columns from a <see cref="ReportTable"/>, because each report has different columns:
/// <c>helpers:ReportGrid.Table="{Binding Table}"</c>. Money and counts are right-aligned, text is trimmed with an ellipsis.
/// </summary>
public static class ReportGrid
{
    public static readonly DependencyProperty TableProperty = DependencyProperty.RegisterAttached(
        "Table", typeof(ReportTable), typeof(ReportGrid), new PropertyMetadata(null, OnTableChanged));

    public static ReportTable? GetTable(DependencyObject d) => (ReportTable?)d.GetValue(TableProperty);
    public static void SetTable(DependencyObject d, ReportTable? value) => d.SetValue(TableProperty, value);

    private static void OnTableChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not DataGrid grid) return;
        grid.Columns.Clear();
        if (e.NewValue is not ReportTable table) return;

        var rightHeader = Application.Current.TryFindResource("RightHeader") as Style;
        var leftHeader = Application.Current.TryFindResource(typeof(DataGridColumnHeader)) as Style;
        for (var i = 0; i < table.Columns.Count; i++)
        {
            var column = table.Columns[i];
            var right = column.Kind is ReportColumnKind.Money or ReportColumnKind.Integer;

            var cellStyle = new Style(typeof(TextBlock));
            cellStyle.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center));
            cellStyle.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
            if (right)
            {
                cellStyle.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right));
                cellStyle.Setters.Add(new Setter(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Stretch));
                cellStyle.Setters.Add(new Setter(System.Windows.Documents.Typography.NumeralAlignmentProperty, FontNumeralAlignment.Tabular));
            }

            grid.Columns.Add(new DataGridTextColumn
            {
                Header = column.Header,
                Binding = new Binding($"Cells[{i}]"),
                Width = new DataGridLength(column.Weight, DataGridLengthUnitType.Star),
                MinWidth = right ? 62 : 70,
                ElementStyle = cellStyle,
                HeaderStyle = right ? rightHeader : leftHeader,
                IsReadOnly = true
            });
        }
    }
}

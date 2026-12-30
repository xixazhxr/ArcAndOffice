using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ArcAndOffice.Accounting;
using ArcAndOffice.Data.Repositories;
using ArcAndOffice.Helpers;
using ArcAndOffice.Services;

namespace ArcAndOffice.ViewModels;

public sealed record ReportChoice(ReportKind Kind, string Name);

/// <summary>A report row with its values already formatted for the screen.</summary>
public sealed record ReportRowView(IReadOnlyList<string> Cells, bool IsTotal);

/// <summary>Pick a report and a period, see it, and save it as PDF or Excel.</summary>
public partial class ReportsViewModel : ObservableObject, INavigationAware
{
    private readonly IReportService _reports;
    private readonly IReportExportService _export;
    private readonly ISettingsRepository _settings;
    private readonly IDialogService _dialogs;
    private readonly AccountingUi _ui;
    private bool _ready;

    public ReportsViewModel(IReportService reports, IReportExportService export, ISettingsRepository settings, IDialogService dialogs,
        AccountingUi ui, TimeProvider time)
    {
        _reports = reports;
        _export = export;
        _settings = settings;
        _dialogs = dialogs;
        _ui = ui;
        var today = time.GetLocalNow().Date;
        _year = today.Year;
        _month = today.Month;
        Years = Enumerable.Range(today.Year - 6, 8).Reverse().ToList();
        Choices = Enum.GetValues<ReportKind>().Select(k => new ReportChoice(k, k.Label())).ToList();
        _selectedChoice = Choices[0];
    }

    public IReadOnlyList<ReportChoice> Choices { get; }
    public IReadOnlyList<int> Years { get; }
    public IReadOnlyList<MonthChoice> Months { get; } = MonthChoice.All.Where(m => m.Number > 0).ToList();   // a report is for one real month

    public ObservableCollection<ReportRowView> Rows { get; } = new();

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowMonth), nameof(ShowYear))] private ReportChoice _selectedChoice;
    [ObservableProperty] private int _year;
    [ObservableProperty] private int _month;

    /// <summary>The report on screen. Bound by the grid behaviour, which builds its columns from it.</summary>
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(ExportCommand))] private ReportTable? _table;
    [ObservableProperty] private string _title = string.Empty;
    [ObservableProperty] private string _subtitle = string.Empty;
    [ObservableProperty] private string? _footnote;
    [ObservableProperty] private string _status = string.Empty;

    public bool ShowMonth => SelectedChoice.Kind.NeedsMonth();
    public bool ShowYear => SelectedChoice.Kind.NeedsYear();

    partial void OnSelectedChoiceChanged(ReportChoice value) { if (_ready) _ = RunAsync(); }
    partial void OnYearChanged(int value) { if (_ready) _ = RunAsync(); }
    partial void OnMonthChanged(int value) { if (_ready) _ = RunAsync(); }

    public async Task OnNavigatedToAsync(object? parameter)
    {
        _ready = true;
        await RunAsync();
    }

    [RelayCommand]
    private Task RunAsync() => _ui.RunAsync("Could not build the report", async () =>
    {
        var table = await _reports.BuildAsync(SelectedChoice.Kind, Year, Month);
        var culture = CultureInfo.CurrentCulture;
        Rows.Clear();
        foreach (var row in table.Rows)
            Rows.Add(new ReportRowView(table.Columns.Select((c, i) => ReportExportService.Format(i < row.Cells.Count ? row.Cells[i] : null, c.Kind, culture)).ToList(), row.IsTotal));
        Title = table.Title;
        Subtitle = table.Subtitle;
        Footnote = table.Footnote;
        Status = table.IsEmpty ? "Nothing to report for this period." : $"{table.Rows.Count(r => !r.IsTotal)} line(s).";
        Table = table;
    });

    private bool CanExport() => Table is not null;

    /// <summary>Saves the report on screen as PDF or Excel; the format is picked in the save dialog.</summary>
    [RelayCommand(CanExecute = nameof(CanExport))]
    private Task ExportAsync() => _ui.RunAsync("Export failed", async () =>
    {
        if (Table is not { } table) return;
        var name = $"{table.Title} {table.Subtitle}".Replace(' ', '-');
        var path = _dialogs.ShowSaveFileDialog("Save report (PDF or Excel)", ReportExportService.FileFilter,
            string.Concat(name.Where(c => Array.IndexOf(Path.GetInvalidFileNameChars(), c) < 0)));
        if (path is null) return;

        var company = await _settings.GetAsync();
        if (string.Equals(Path.GetExtension(path), ".xlsx", StringComparison.OrdinalIgnoreCase))
            await Task.Run(() => _export.ExportXlsx(table, company, path));
        else
            await Task.Run(() => _export.ExportPdf(table, company, Path.ChangeExtension(path, ".pdf")));
        Status = $"Saved to {path}";
    });
}

using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ArcAndOffice.Data.Repositories;
using ArcAndOffice.Helpers;
using ArcAndOffice.Models;
using ArcAndOffice.Services;

namespace ArcAndOffice.ViewModels;

public partial class DashboardViewModel : ObservableObject, INavigationAware
{
    public const string AllStatuses = "All";
    public const string ConvertedFilter = "Converted to invoice";

    private readonly IQuotationRepository _quotations;
    private readonly ISettingsRepository _settings;
    private readonly INavigationService _navigation;
    private readonly IDialogService _dialogs;
    private readonly IQuotationExportService _export;
    private readonly IPdfExportService _pdf;
    private List<Quotation> _all = new();
    private HashSet<int> _invoiced = new();

    public DashboardViewModel(IQuotationRepository quotations, ISettingsRepository settings,
        INavigationService navigation, IDialogService dialogs, IQuotationExportService export, IPdfExportService pdf)
    {
        _quotations = quotations;
        _settings = settings;
        _navigation = navigation;
        _dialogs = dialogs;
        _export = export;
        _pdf = pdf;
    }

    public IReadOnlyList<string> StatusFilters { get; } =
        new[] { AllStatuses }.Concat(Enum.GetNames<QuotationStatus>()).Append(ConvertedFilter).ToList();

    public ObservableCollection<Quotation> Quotations { get; } = new();

    [ObservableProperty] private int _totalQuotations;
    [ObservableProperty] private decimal _pendingValue;
    [ObservableProperty] private int _pendingCount;
    [ObservableProperty] private decimal _approvedValue;
    [ObservableProperty] private int _approvedCount;
    [ObservableProperty] private int _draftCount;
    [ObservableProperty] private int _rejectedCount;
    [ObservableProperty] private int _expiredCount;
    [ObservableProperty] private int _convertedCount;
    [ObservableProperty] private double _conversionRate;
    [ObservableProperty] private string _conversionDetail = string.Empty;
    [ObservableProperty] private string _currencySymbol = CompanySettings.DefaultCurrencySymbol;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private string _selectedStatusFilter = AllStatuses;
    [ObservableProperty] private Quotation? _selectedQuotation;

    partial void OnSearchTextChanged(string value) => ApplyFilter();
    partial void OnSelectedStatusFilterChanged(string value) => ApplyFilter();

    public async Task OnNavigatedToAsync(object? parameter) => await RefreshAsync();

    /// <summary>Clicking a count shows only those quotations; clicking the active one again shows all.</summary>
    [RelayCommand]
    private void FilterByStatus(string status) => SelectedStatusFilter = SelectedStatusFilter == status ? AllStatuses : status;

    [RelayCommand]
    private async Task RefreshAsync()
    {
        IsBusy = true;
        try
        {
            await _quotations.MarkExpiredAsync();
            CurrencySymbol = (await _settings.GetAsync()).CurrencySymbol;
            _all = await _quotations.GetAllAsync();
            _invoiced = await _quotations.GetInvoicedQuotationIdsAsync();
            UpdateMetrics();
            ApplyFilter();
        }
        catch (Exception ex)
        {
            await _dialogs.ShowErrorAsync("Could not load quotations", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void UpdateMetrics()
    {
        TotalQuotations = _all.Count;

        var sent = _all.Where(q => q.Status == QuotationStatus.Sent).ToList();
        PendingCount = sent.Count;
        PendingValue = sent.Sum(q => q.GrandTotal);

        var approved = _all.Where(q => q.Status == QuotationStatus.Approved).ToList();
        ApprovedCount = approved.Count;
        ApprovedValue = approved.Sum(q => q.GrandTotal);

        DraftCount = _all.Count(q => q.Status == QuotationStatus.Draft);
        RejectedCount = _all.Count(q => q.Status == QuotationStatus.Rejected);
        ExpiredCount = _all.Count(q => q.Status == QuotationStatus.Expired);
        ConvertedCount = _all.Count(q => _invoiced.Contains(q.Id));

        // Conversion = approved / all quotations that actually reached the client (i.e. not drafts).
        var issued = _all.Count(q => q.Status != QuotationStatus.Draft);
        ConversionRate = issued == 0 ? 0 : (double)ApprovedCount / issued;
        ConversionDetail = $"{ApprovedCount} of {issued} issued";
    }

    private void ApplyFilter()
    {
        IEnumerable<Quotation> query = _all;

        if (SelectedStatusFilter == ConvertedFilter)
            query = query.Where(q => _invoiced.Contains(q.Id));
        else if (SelectedStatusFilter != AllStatuses && Enum.TryParse<QuotationStatus>(SelectedStatusFilter, out var status))
            query = query.Where(q => q.Status == status);

        var term = SearchText?.Trim();
        if (!string.IsNullOrEmpty(term))
        {
            query = query.Where(q =>
                q.QuotationNumber.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                q.ClientCompanyName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                (q.ProjectName?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (q.ClientContactPerson?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        Quotations.Clear();
        foreach (var q in query) Quotations.Add(q);
    }

    [RelayCommand]
    private Task NewQuotationAsync() => _navigation.NavigateToAsync<QuotationEditorViewModel>();

    [RelayCommand]
    private async Task OpenQuotationAsync(Quotation? quotation)
    {
        quotation ??= SelectedQuotation;
        if (quotation is null) return;
        await _navigation.NavigateToAsync<QuotationEditorViewModel>(quotation.Id);
    }

    /// <summary>Prints one quotation straight from the list.</summary>
    [RelayCommand]
    private async Task PrintQuotationAsync(Quotation? quotation)
    {
        if (quotation is null) return;
        try
        {
            IsBusy = true;
            var full = await _quotations.GetByIdAsync(quotation.Id);
            if (full is null) return;
            var company = await _settings.GetAsync();
            var path = await Task.Run(() => _pdf.CreatePreview(full, company));
            if (!_dialogs.PrintFile(path))
                await _dialogs.ShowInfoAsync("Document opened", "Your PDF viewer has no direct print command, so the quotation was opened instead. Press Ctrl+P there to print it.");
        }
        catch (Exception ex)
        {
            await _dialogs.ShowErrorAsync("Print failed", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Exports one quotation to PDF, Excel (.xlsx) or CSV — the format is picked in the save dialog.</summary>
    [RelayCommand]
    private async Task ExportQuotationAsync(Quotation? quotation)
    {
        if (quotation is null) return;
        try
        {
            var full = await _quotations.GetByIdAsync(quotation.Id);
            if (full is null) return;
            var company = await _settings.GetAsync();

            var path = _dialogs.ShowSaveFileDialog("Export quotation (PDF, Excel or CSV)",
                IQuotationExportService.QuotationFileFilter, SuggestFileName(full));
            if (path is null) return;

            await Task.Run(() => _export.ExportQuotation(full, company, path));
            await OfferToOpenAsync(path);
        }
        catch (Exception ex)
        {
            await _dialogs.ShowErrorAsync("Export failed", ex.Message);
        }
    }

    /// <summary>Exports the quotations currently shown in the grid (search + status filter applied) to Excel or CSV.</summary>
    [RelayCommand]
    private async Task ExportListAsync()
    {
        if (Quotations.Count == 0)
        {
            await _dialogs.ShowInfoAsync("Export list", "There are no quotations in the current view to export.");
            return;
        }

        try
        {
            var company = await _settings.GetAsync();
            var suffix = SelectedStatusFilter == AllStatuses ? "All" : SelectedStatusFilter;
            var path = _dialogs.ShowSaveFileDialog("Export quotation list (Excel or CSV)",
                IQuotationExportService.ListFileFilter, $"Quotations_{suffix}_{DateTime.Today:yyyyMMdd}");
            if (path is null) return;

            var rows = Quotations.ToList();
            await Task.Run(() => _export.ExportQuotationList(rows, company, path));
            await OfferToOpenAsync(path);
        }
        catch (Exception ex)
        {
            await _dialogs.ShowErrorAsync("Export failed", ex.Message);
        }
    }

    private async Task OfferToOpenAsync(string path)
    {
        if (await _dialogs.ConfirmAsync("Export complete", $"Saved to:\n{path}\n\nOpen it now?", "Open", "Close"))
            _dialogs.OpenWithShell(path);
    }

    /// <summary>Status picked from the dropdown in the grid. Saved straight away (status only, content untouched).</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task ChangeStatusAsync(SelectionChangeRequest? request)
    {
        if (request?.Item is not Quotation q || request.NewValue is not QuotationStatus status || status == q.Status)
            return;

        if (q.Status.IsIssued() && status == QuotationStatus.Draft)
        {
            await _dialogs.ShowErrorAsync("Cannot go back to Draft",
                $"{q.QuotationNumber} has been issued ({q.Status}). To change its contents, open it and create a new revision.");
            ApplyFilter(); // puts the dropdown back to the saved status
            return;
        }

        if (!q.Status.IsIssued() &&
            !await _dialogs.ConfirmAsync("Change status",
                $"Mark {q.QuotationNumber} as {status}?\n\nOnce it leaves Draft its contents are locked; later changes need a new revision.",
                $"Mark as {status}"))
        {
            ApplyFilter();
            return;
        }

        try
        {
            await _quotations.UpdateStatusAsync(q.Id, status);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            await _dialogs.ShowErrorAsync("Could not change status", ex.Message);
            ApplyFilter();
        }
    }

    [RelayCommand]
    private async Task DeleteQuotationAsync(Quotation? quotation)
    {
        if (quotation is null) return;
        if (!await _dialogs.ConfirmAsync("Delete quotation",
                $"Delete {quotation.QuotationNumber} for {quotation.ClientCompanyName}? This cannot be undone.", "Delete"))
            return;

        try
        {
            await _quotations.DeleteAsync(quotation.Id);
        }
        catch (InvalidOperationException ex)
        {
            await _dialogs.ShowErrorAsync("Cannot delete quotation", ex.Message);
            return;
        }
        await RefreshAsync();
    }

    /// <summary>
    /// Default file name WITHOUT extension, so the save dialog appends the extension of the chosen format.
    /// Dots and commas are stripped because a dot would otherwise be read as an extension.
    /// </summary>
    internal static string SuggestFileName(Quotation q) => SuggestFileName(q.QuotationNumber, q.ClientCompanyName);

    internal static string SuggestFileName(string number, string? client)
    {
        var raw = string.IsNullOrWhiteSpace(client) ? number : $"{number}_{client}";
        var cleaned = string.Concat(raw.Split(Path.GetInvalidFileNameChars().Concat(new[] { '.', ',' }).ToArray()));
        return string.Join('_', cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}

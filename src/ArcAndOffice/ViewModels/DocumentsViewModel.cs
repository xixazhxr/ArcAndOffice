using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ArcAndOffice.Data.Repositories;
using ArcAndOffice.Models;
using ArcAndOffice.Services;

namespace ArcAndOffice.ViewModels;

/// <summary>Every invoice, delivery order, receipt and credit note, with what customers still owe.</summary>
public partial class DocumentsViewModel(IDocumentRepository documents, ISettingsRepository settings,
    INavigationService navigation, IDialogService dialogs, IPdfExportService pdf) : ObservableObject, INavigationAware
{
    public const string All = "All";
    private List<DocumentSummary> _all = [];

    public IReadOnlyList<string> TypeFilters { get; } = [All, .. Enum.GetValues<DocumentType>().Select(t => t.Label())];
    public IReadOnlyList<string> StateFilters { get; } = [All, .. Enum.GetValues<DocumentState>().Select(s => s.Label())];

    public ObservableCollection<DocumentSummary> Documents { get; } = new();

    [ObservableProperty] private ReceivablesAging _aging = new(0, 0, 0, 0, 0);
    [ObservableProperty] private InvoiceSummary _summary = new(0, 0, 0, 0, 0);
    [ObservableProperty] private string _currencySymbol = CompanySettings.DefaultCurrencySymbol;
    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private string _selectedType = All;
    [ObservableProperty] private string _selectedState = All;
    [ObservableProperty] private DocumentSummary? _selectedDocument;
    [ObservableProperty] private bool _isBusy;

    partial void OnSearchTextChanged(string value) => ApplyFilter();
    partial void OnSelectedTypeChanged(string value) => ApplyFilter();
    partial void OnSelectedStateChanged(string value) => ApplyFilter();

    public Task OnNavigatedToAsync(object? parameter) => RefreshAsync();

    [RelayCommand]
    private async Task RefreshAsync()
    {
        IsBusy = true;
        try
        {
            CurrencySymbol = (await settings.GetAsync()).CurrencySymbol;
            _all = await documents.GetAllAsync();
            Aging = ReceivablesAging.From(_all);
            Summary = InvoiceSummary.From(_all);
            ApplyFilter();
        }
        catch (Exception ex)
        {
            await dialogs.ShowErrorAsync("Could not load documents", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ApplyFilter()
    {
        var term = SearchText.Trim();
        Documents.Clear();
        foreach (var d in _all.Where(d =>
                     (SelectedType == All || d.TypeLabel == SelectedType) &&
                     (SelectedState == All || d.StateLabel == SelectedState) &&
                     (term.Length == 0 || new[] { d.Document.Number, d.SourceNumber, d.Document.ClientCompanyName, d.Document.Reference }
                         .Any(t => t?.Contains(term, StringComparison.OrdinalIgnoreCase) == true))))
            Documents.Add(d);
    }

    [RelayCommand]
    private async Task OpenAsync(DocumentSummary? document)
    {
        document ??= SelectedDocument;
        if (document is not null) await navigation.NavigateToAsync<DocumentDetailViewModel>(document.Id);
    }

    /// <summary>Saves the document's PDF where the person chooses.</summary>
    [RelayCommand]
    private async Task DownloadPdfAsync(DocumentSummary? document)
    {
        if (document is null) return;
        try
        {
            var full = (await documents.GetDetailAsync(document.Id))?.Summary;
            if (full is null) return;
            var number = full.Document.Number ?? $"{full.TypeLabel} draft";
            var path = dialogs.ShowSaveFileDialog("Download PDF", "PDF document (*.pdf)|*.pdf",
                DashboardViewModel.SuggestFileName(number, full.Document.ClientCompanyName));
            if (path is null) return;
            var company = await settings.GetAsync();
            await Task.Run(() => pdf.Export(full, company, path));
        }
        catch (Exception ex)
        {
            await dialogs.ShowErrorAsync("Download failed", ex.Message);
        }
    }

    /// <summary>Prints the document straight from the list.</summary>
    [RelayCommand]
    private async Task PrintAsync(DocumentSummary? document)
    {
        if (document is null) return;
        try
        {
            var full = (await documents.GetDetailAsync(document.Id))?.Summary;
            if (full is null) return;
            var company = await settings.GetAsync();
            var path = await Task.Run(() => pdf.CreatePreview(full, company));
            if (!dialogs.PrintFile(path))
                await dialogs.ShowInfoAsync("Document opened", "Your PDF viewer has no direct print command, so the document was opened instead. Press Ctrl+P there to print it.");
        }
        catch (Exception ex)
        {
            await dialogs.ShowErrorAsync("Print failed", ex.Message);
        }
    }
}

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QuotationCalculationGenerator.Data.Repositories;
using QuotationCalculationGenerator.Models;
using QuotationCalculationGenerator.Services;

namespace QuotationCalculationGenerator.ViewModels;

/// <summary>Every invoice, delivery order, receipt and credit note, with what customers still owe.</summary>
public partial class DocumentsViewModel(IDocumentRepository documents, ISettingsRepository settings,
    INavigationService navigation, IDialogService dialogs) : ObservableObject, INavigationAware
{
    public const string All = "All";
    private List<DocumentSummary> _all = [];

    public IReadOnlyList<string> TypeFilters { get; } = [All, .. Enum.GetValues<DocumentType>().Select(t => t.Label())];
    public IReadOnlyList<string> StateFilters { get; } = [All, .. Enum.GetValues<DocumentState>().Select(s => s.Label())];

    public ObservableCollection<DocumentSummary> Documents { get; } = new();

    [ObservableProperty] private ReceivablesAging _aging = new(0, 0, 0, 0, 0);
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
}

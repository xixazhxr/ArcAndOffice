using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QuotationCalculationGenerator.Data.Repositories;
using QuotationCalculationGenerator.Models;
using QuotationCalculationGenerator.Services;

namespace QuotationCalculationGenerator.ViewModels;

/// <summary>Products &amp; services catalog (list + detail form).</summary>
public partial class CatalogViewModel : ObservableObject, INavigationAware
{
    private readonly ICatalogRepository _repository;
    private readonly ISettingsRepository _settings;
    private readonly IDialogService _dialogs;
    private List<CatalogItem> _all = new();
    private decimal _defaultTaxRate;

    public CatalogViewModel(ICatalogRepository repository, ISettingsRepository settings, IDialogService dialogs)
    {
        _repository = repository;
        _settings = settings;
        _dialogs = dialogs;
    }

    public ObservableCollection<CatalogItem> Items { get; } = new();

    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private string _currencySymbol = CompanySettings.DefaultCurrencySymbol;
    [ObservableProperty] private CatalogItem? _selectedItem;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsEditing), nameof(EditorTitle))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(DeleteCommand), nameof(CancelCommand))]
    private CatalogItem? _editingItem;

    public bool IsEditing => EditingItem is not null;
    public string EditorTitle => EditingItem is { Id: 0 } ? "New product / service" : "Edit product / service";

    public IReadOnlyList<string> SuggestedUnits { get; } =
        new[] { "pcs", "unit", "set", "box", "hour", "day", "month", "user/yr", "license", "lot", "m", "kg" };

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    partial void OnSelectedItemChanged(CatalogItem? value) => EditingItem = value?.Clone();

    public async Task OnNavigatedToAsync(object? parameter)
    {
        var settings = await _settings.GetAsync();
        CurrencySymbol = settings.CurrencySymbol;
        _defaultTaxRate = settings.DefaultTaxRate;
        await LoadAsync();
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        _all = await _repository.GetAllAsync();
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var term = SearchText?.Trim();
        var query = string.IsNullOrEmpty(term)
            ? _all
            : _all.Where(c =>
                c.Code.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                c.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                (c.Description?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false));

        Items.Clear();
        foreach (var c in query) Items.Add(c);
    }

    [RelayCommand]
    private void New()
    {
        SelectedItem = null;
        EditingItem = new CatalogItem { TaxRate = _defaultTaxRate };
    }

    private bool HasEditing() => EditingItem is not null;
    private bool CanDelete() => EditingItem is { Id: > 0 };

    [RelayCommand(CanExecute = nameof(HasEditing))]
    private async Task SaveAsync()
    {
        if (EditingItem is null) return;

        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(EditingItem.Name)) errors.Add("• Name is required.");
        if (EditingItem.UnitPrice < 0 || EditingItem.CostPrice < 0) errors.Add("• Prices cannot be negative.");
        if (EditingItem.TaxRate is < 0 or > 100) errors.Add("• Tax rate must be between 0 and 100.");
        var code = EditingItem.Code?.Trim() ?? string.Empty;
        if (code.Length > 0 && _all.Any(c => c.Id != EditingItem.Id && string.Equals(c.Code, code, StringComparison.OrdinalIgnoreCase)))
            errors.Add($"• Code '{code}' is already used.");

        if (errors.Count > 0)
        {
            await _dialogs.ShowInfoAsync("Please fix the following", string.Join(Environment.NewLine, errors));
            return;
        }

        try
        {
            EditingItem.Code = code;
            EditingItem.Name = EditingItem.Name.Trim();
            var saved = await _repository.SaveAsync(EditingItem);
            await LoadAsync();
            SelectedItem = Items.FirstOrDefault(c => c.Id == saved.Id);
        }
        catch (Exception ex)
        {
            await _dialogs.ShowErrorAsync("Save failed", ex.InnerException?.Message ?? ex.Message);
        }
    }

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private async Task DeleteAsync()
    {
        if (EditingItem is not { Id: > 0 } item) return;
        if (!await _dialogs.ConfirmAsync("Delete item",
                $"Delete '{item.Name}' from the catalog? Existing quotations are not affected.", "Delete"))
            return;

        await _repository.DeleteAsync(item.Id);
        EditingItem = null;
        await LoadAsync();
    }

    [RelayCommand(CanExecute = nameof(HasEditing))]
    private void Cancel()
    {
        SelectedItem = null;
        EditingItem = null;
    }
}

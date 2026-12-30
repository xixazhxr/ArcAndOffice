using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QuotationCalculationGenerator.Helpers;
using QuotationCalculationGenerator.Services;
using Wpf.Ui.Controls;

namespace QuotationCalculationGenerator.ViewModels;

public partial class MainViewModel : ObservableObject
{
    private bool _syncingSelection;

    public MainViewModel(INavigationService navigation)
    {
        Navigation = navigation;
        Navigation.Navigated += OnNavigated;

        MenuItems = new ObservableCollection<NavigationItem>
        {
            new("Dashboard", SymbolRegular.Home24, typeof(DashboardViewModel), () => Navigation.NavigateToAsync<DashboardViewModel>()),
            new("Quotation Editor", SymbolRegular.DocumentEdit24, typeof(QuotationEditorViewModel), () => Navigation.NavigateToAsync<QuotationEditorViewModel>()),
            new("Invoices & Documents", SymbolRegular.ReceiptMoney24, typeof(DocumentsViewModel), () => Navigation.NavigateToAsync<DocumentsViewModel>()),
            new("Customers", SymbolRegular.People24, typeof(CustomerViewModel), () => Navigation.NavigateToAsync<CustomerViewModel>()),
            new("Products & Services", SymbolRegular.BoxMultiple24, typeof(CatalogViewModel), () => Navigation.NavigateToAsync<CatalogViewModel>()),
            new("Company Settings", SymbolRegular.Settings24, typeof(SettingsViewModel), () => Navigation.NavigateToAsync<SettingsViewModel>()),
        };
    }

    public INavigationService Navigation { get; }

    public ObservableCollection<NavigationItem> MenuItems { get; }

    public string AppTitle => "Quotation Calculation Generator";

    [ObservableProperty]
    private NavigationItem? _selectedMenuItem;

    partial void OnSelectedMenuItemChanged(NavigationItem? value)
    {
        if (_syncingSelection || value is null) return;
        _ = NavigateFromMenuAsync(value);
    }

    private async Task NavigateFromMenuAsync(NavigationItem item)
    {
        if (!await item.Navigate())
        {
            // Navigation was vetoed: restore the highlight to the page that is still shown.
            await Task.Yield();
            SyncSelection(Navigation.CurrentViewModel?.GetType());
        }
    }

    [RelayCommand]
    private Task NewQuotationAsync() => Navigation.NavigateToAsync<QuotationEditorViewModel>();

    public Task InitializeAsync() => Navigation.NavigateToAsync<DashboardViewModel>();

    private void OnNavigated(object? sender, ObservableObject vm) => SyncSelection(vm.GetType());

    private void SyncSelection(Type? vmType)
    {
        _syncingSelection = true;
        SelectedMenuItem = MenuItems.FirstOrDefault(m => m.ViewModelType == vmType);
        _syncingSelection = false;
    }
}

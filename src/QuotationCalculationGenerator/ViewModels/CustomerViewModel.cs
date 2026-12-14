using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QuotationCalculationGenerator.Data.Repositories;
using QuotationCalculationGenerator.Models;
using QuotationCalculationGenerator.Services;

namespace QuotationCalculationGenerator.ViewModels;

/// <summary>Customer address book (list + detail form).</summary>
public partial class CustomerViewModel : ObservableObject, INavigationAware
{
    private readonly ICustomerRepository _repository;
    private readonly IDialogService _dialogs;
    private List<Customer> _all = new();

    public CustomerViewModel(ICustomerRepository repository, IDialogService dialogs)
    {
        _repository = repository;
        _dialogs = dialogs;
    }

    public ObservableCollection<Customer> Customers { get; } = new();

    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private Customer? _selectedCustomer;

    /// <summary>Detached copy edited by the form; null when nothing is being edited.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsEditing), nameof(EditorTitle))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(DeleteCommand), nameof(CancelCommand))]
    private Customer? _editingCustomer;

    public bool IsEditing => EditingCustomer is not null;
    public string EditorTitle => EditingCustomer is { Id: 0 } ? "New customer" : "Edit customer";

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    partial void OnSelectedCustomerChanged(Customer? value) => EditingCustomer = value?.Clone();

    public Task OnNavigatedToAsync(object? parameter) => LoadAsync();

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
                c.CompanyName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                (c.ContactPerson?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (c.Email?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false));

        Customers.Clear();
        foreach (var c in query) Customers.Add(c);
    }

    [RelayCommand]
    private void New()
    {
        SelectedCustomer = null;
        EditingCustomer = new Customer();
    }

    private bool HasEditing() => EditingCustomer is not null;
    private bool CanDelete() => EditingCustomer is { Id: > 0 };

    [RelayCommand(CanExecute = nameof(HasEditing))]
    private async Task SaveAsync()
    {
        if (EditingCustomer is null) return;
        if (string.IsNullOrWhiteSpace(EditingCustomer.CompanyName))
        {
            await _dialogs.ShowInfoAsync("Customer", "Company name is required.");
            return;
        }

        try
        {
            EditingCustomer.CompanyName = EditingCustomer.CompanyName.Trim();
            var saved = await _repository.SaveAsync(EditingCustomer);
            await LoadAsync();
            SelectedCustomer = Customers.FirstOrDefault(c => c.Id == saved.Id);
        }
        catch (Exception ex)
        {
            await _dialogs.ShowErrorAsync("Save failed", ex.InnerException?.Message ?? ex.Message);
        }
    }

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private async Task DeleteAsync()
    {
        if (EditingCustomer is not { Id: > 0 } customer) return;
        if (!await _dialogs.ConfirmAsync("Delete customer",
                $"Delete '{customer.CompanyName}'? Existing quotations keep their copy of the client details.", "Delete"))
            return;

        await _repository.DeleteAsync(customer.Id);
        EditingCustomer = null;
        await LoadAsync();
    }

    [RelayCommand(CanExecute = nameof(HasEditing))]
    private void Cancel()
    {
        SelectedCustomer = null;
        EditingCustomer = null;
    }
}

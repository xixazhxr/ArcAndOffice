using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ArcAndOffice.Data.Repositories;
using ArcAndOffice.Models;
using ArcAndOffice.Services;

namespace ArcAndOffice.ViewModels;

/// <summary>Suppliers: the companies we buy from (list + detail form).</summary>
public partial class SuppliersViewModel : ObservableObject, INavigationAware
{
    private readonly ISupplierRepository _repository;
    private readonly IDialogService _dialogs;
    private List<Supplier> _all = new();

    public SuppliersViewModel(ISupplierRepository repository, IDialogService dialogs)
    {
        _repository = repository;
        _dialogs = dialogs;
    }

    public ObservableCollection<Supplier> Suppliers { get; } = new();

    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private Supplier? _selectedSupplier;

    /// <summary>Detached copy edited by the form; null when nothing is being edited.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsEditing), nameof(EditorTitle))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(DeleteCommand), nameof(CancelCommand))]
    private Supplier? _editingSupplier;

    public bool IsEditing => EditingSupplier is not null;
    public string EditorTitle => EditingSupplier is { Id: 0 } ? "New supplier" : "Edit supplier";

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    partial void OnSelectedSupplierChanged(Supplier? value) => EditingSupplier = value?.Clone();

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

        Suppliers.Clear();
        foreach (var c in query) Suppliers.Add(c);
    }

    [RelayCommand]
    private void New()
    {
        SelectedSupplier = null;
        EditingSupplier = new Supplier();
    }

    private bool HasEditing() => EditingSupplier is not null;
    private bool CanDelete() => EditingSupplier is { Id: > 0 };

    [RelayCommand(CanExecute = nameof(HasEditing))]
    private async Task SaveAsync()
    {
        if (EditingSupplier is null) return;
        if (string.IsNullOrWhiteSpace(EditingSupplier.CompanyName))
        {
            await _dialogs.ShowInfoAsync("Supplier", "Company name is required.");
            return;
        }

        try
        {
            EditingSupplier.CompanyName = EditingSupplier.CompanyName.Trim();
            var saved = await _repository.SaveAsync(EditingSupplier);
            await LoadAsync();
            SelectedSupplier = Suppliers.FirstOrDefault(c => c.Id == saved.Id);
        }
        catch (Exception ex)
        {
            await _dialogs.ShowErrorAsync("Save failed", ex.InnerException?.Message ?? ex.Message);
        }
    }

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private async Task DeleteAsync()
    {
        if (EditingSupplier is not { Id: > 0 } supplier) return;
        if (!await _dialogs.ConfirmAsync("Delete supplier",
                $"Delete '{supplier.CompanyName}'? Documents filed against this supplier are kept; only the link is removed.", "Delete"))
            return;

        try
        {
            await _repository.DeleteAsync(supplier.Id);
        }
        catch (ArcAndOffice.Security.PermissionDeniedException ex)
        {
            await _dialogs.ShowErrorAsync("Not allowed", ex.Message);
            return;
        }

        EditingSupplier = null;
        await LoadAsync();
    }

    [RelayCommand(CanExecute = nameof(HasEditing))]
    private void Cancel()
    {
        SelectedSupplier = null;
        EditingSupplier = null;
    }
}

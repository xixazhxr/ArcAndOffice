using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ArcAndOffice.Helpers;
using ArcAndOffice.Security;
using ArcAndOffice.Services;
using Wpf.Ui.Controls;

namespace ArcAndOffice.ViewModels;

public partial class MainViewModel : ObservableObject
{
    private readonly ISessionService _session;
    private readonly IAuthService _auth;
    private readonly ISessionTimeoutMonitor _timeout;
    private readonly IAccountDialogService _accountDialogs;
    private readonly IAuditService _audit;
    private readonly List<NavigationItem> _allItems;
    private bool _syncingSelection;

    public MainViewModel(INavigationService navigation, ISessionService session, IAuthService auth,
        ISessionTimeoutMonitor timeout, IAccountDialogService accountDialogs, IAuditService audit, GuideViewModel guide)
    {
        Navigation = navigation;
        _session = session;
        _auth = auth;
        _timeout = timeout;
        _accountDialogs = accountDialogs;
        _audit = audit;
        Guide = guide;

        Navigation.Navigated += OnNavigated;
        _session.Changed += (_, _) => OnSessionChanged();
        _timeout.TimedOut += (_, _) => Lock();

        _allItems = new List<NavigationItem>
        {
            new("Dashboard", SymbolRegular.Home24, typeof(DashboardViewModel), () => Navigation.NavigateToAsync<DashboardViewModel>(), Permission.ViewQuotations, "Sales"),
            new("Quotation Editor", SymbolRegular.DocumentEdit24, typeof(QuotationEditorViewModel), () => Navigation.NavigateToAsync<QuotationEditorViewModel>(), Permission.EditQuotations, "Sales"),
            new("Invoices & Documents", SymbolRegular.ReceiptMoney24, typeof(DocumentsViewModel), () => Navigation.NavigateToAsync<DocumentsViewModel>(), Permission.ViewDocuments, "Sales"),
            new("Customers", SymbolRegular.People24, typeof(CustomerViewModel), () => Navigation.NavigateToAsync<CustomerViewModel>(), Permission.ViewCustomers, "Directory"),
            new("Suppliers", SymbolRegular.Building24, typeof(SuppliersViewModel), () => Navigation.NavigateToAsync<SuppliersViewModel>(), Permission.ViewSuppliers, "Directory"),
            new("Products & Services", SymbolRegular.BoxMultiple24, typeof(CatalogViewModel), () => Navigation.NavigateToAsync<CatalogViewModel>(), Permission.ViewCatalog, "Directory"),
            new("Account Management", SymbolRegular.Wallet24, typeof(AccountManagementViewModel), () => Navigation.NavigateToAsync<AccountManagementViewModel>(), Permission.ViewAccounts, "Money"),
            new("Reports", SymbolRegular.DataBarVertical24, typeof(ReportsViewModel), () => Navigation.NavigateToAsync<ReportsViewModel>(), Permission.ViewAccounts, "Money"),
            new("Company Documents", SymbolRegular.Folder24, typeof(CompanyDocumentsViewModel), () => Navigation.NavigateToAsync<CompanyDocumentsViewModel>(), Permission.ViewFiles, "Records"),
            new("Users", SymbolRegular.PeopleSettings24, typeof(UsersViewModel), () => Navigation.NavigateToAsync<UsersViewModel>(), Permission.ManageUsers, "Admin"),
            new("Activity Log", SymbolRegular.History24, typeof(ActivityLogViewModel), () => Navigation.NavigateToAsync<ActivityLogViewModel>(), Permission.ViewAuditLog, "Admin"),
            new("Company Settings", SymbolRegular.Settings24, typeof(SettingsViewModel), () => Navigation.NavigateToAsync<SettingsViewModel>(), Permission.ManageSettings, "Admin"),
        };
        MenuItems = new ObservableCollection<NavigationItem>();

        // The guide shows each page it talks about behind the popup, by going through the same door as the menu.
        Guide.NavigateTo = async type =>
        {
            if (_allItems.FirstOrDefault(i => i.ViewModelType == type) is { } item && MenuItems.Contains(item)) await item.Navigate();
        };
    }

    public INavigationService Navigation { get; }

    /// <summary>The first-time guide popup (also opened from the sidebar's ? button).</summary>
    public GuideViewModel Guide { get; }

    /// <summary>The menu entries the signed-in user's role may open.</summary>
    public ObservableCollection<NavigationItem> MenuItems { get; }

    public string AppTitle => "ArcAndOffice";

    /// <summary>Shown at the foot of the sidebar, so a screenshot or a phone call can say which version it is.</summary>
    public string VersionText { get; } =
        $"ArcAndOffice {typeof(MainViewModel).Assembly.GetName().Version?.ToString(3)} · local database";

    /// <summary>Raised after sign-out, so the application can show the sign-in window again.</summary>
    public event EventHandler? SignedOut;

    [ObservableProperty] private NavigationItem? _selectedMenuItem;

    [ObservableProperty] private string _userName = string.Empty;
    [ObservableProperty] private string _userRole = string.Empty;

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(NewQuotationCommand))]
    private bool _canCreateQuotation;

    // The lock screen: shown after a stretch with no keyboard or mouse use. It covers the data but keeps
    // whatever page and unsaved edits are open, so the same person can carry on after typing their password.
    [ObservableProperty] private bool _isLocked;
    [ObservableProperty] private string _unlockPassword = string.Empty;
    [ObservableProperty] private string? _unlockError;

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

    private bool CanStartQuotation() => CanCreateQuotation;

    [RelayCommand(CanExecute = nameof(CanStartQuotation))]
    private Task NewQuotationAsync() => Navigation.NavigateToAsync<QuotationEditorViewModel>();

    /// <summary>Builds the menu for whoever just signed in and opens the first page.</summary>
    public async Task InitializeAsync()
    {
        OnSessionChanged();
        IsLocked = false;
        _timeout.Start();
        await Navigation.NavigateToAsync<DashboardViewModel>();
        await Guide.OpenIfFirstTimeAsync();   // only for someone who has not seen it
    }

    private void OnSessionChanged()
    {
        var user = _session.User;
        UserName = user?.DisplayName ?? string.Empty;
        UserRole = user?.Role.ToString() ?? string.Empty;
        CanCreateQuotation = _session.Has(Permission.EditQuotations);

        _syncingSelection = true;
        MenuItems.Clear();
        foreach (var item in _allItems.Where(i => i.Required is not { } p || _session.Has(p)))
            MenuItems.Add(item);
        _syncingSelection = false;
        SyncSelection(Navigation.CurrentViewModel?.GetType());
    }

    private void OnNavigated(object? sender, ObservableObject vm) => SyncSelection(vm.GetType());

    private void SyncSelection(Type? vmType)
    {
        _syncingSelection = true;
        SelectedMenuItem = MenuItems.FirstOrDefault(m => m.ViewModelType == vmType);
        _syncingSelection = false;
    }

    private void Lock()
    {
        if (!_session.IsAuthenticated || IsLocked) return;
        _timeout.Stop();
        UnlockPassword = string.Empty;
        UnlockError = null;
        IsLocked = true;
        _ = _audit.LogAsync("Session locked", "No keyboard or mouse use");
    }

    [RelayCommand]
    private async Task UnlockAsync()
    {
        UnlockError = null;
        if (await _auth.VerifyPasswordAsync(UnlockPassword))
        {
            UnlockPassword = string.Empty;
            IsLocked = false;
            _timeout.Start();
            await _audit.LogAsync("Session unlocked");
            return;
        }

        UnlockPassword = string.Empty;
        UnlockError = "That password is not correct.";
    }

    /// <summary>Signs out. Asks about unsaved work first, unless the session is locked (then it is discarded on purpose).</summary>
    [RelayCommand]
    private async Task SignOutAsync()
    {
        if (!IsLocked && Navigation.CurrentViewModel is INavigationGuard guard && !await guard.CanNavigateAwayAsync())
            return;

        _timeout.Stop();
        await _auth.SignOutAsync();
        Navigation.Reset();   // nothing the last person had open stays in memory for the next one
        IsLocked = false;
        UnlockPassword = string.Empty;
        UnlockError = null;
        SignedOut?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void ChangePassword() => _accountDialogs.ShowChangePassword(forced: false);
}

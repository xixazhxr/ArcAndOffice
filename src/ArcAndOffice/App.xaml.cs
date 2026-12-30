using System.IO;
using System.Windows;
using System.Windows.Threading;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QuestPDF.Infrastructure;
using ArcAndOffice.Accounting;
using ArcAndOffice.Data;
using ArcAndOffice.Data.Repositories;
using ArcAndOffice.Files;
using ArcAndOffice.Helpers;
using ArcAndOffice.Security;
using ArcAndOffice.Services;
using ArcAndOffice.ViewModels;
using ArcAndOffice.Views;

namespace ArcAndOffice;

/// <summary>Composition root: configures DI, initializes the database and shows the main window.</summary>
public partial class App : Application
{
    private ServiceProvider? _services;

    public App()
    {
        // Lets users type "12." or "0.0" into live-bound numeric text boxes without the text being re-formatted mid-typing.
        FrameworkCompatibilityPreferences.KeepTextBoxDisplaySynchronizedWithTextProperty = false;
        QuestPDF.Settings.License = LicenseType.Community;
    }

    private static ServiceProvider ConfigureServices()
    {
        var services = new ServiceCollection();

        // Data
        services.AddDbContextFactory<AppDbContext>(o => o.UseSqlite(AppPaths.ConnectionString));
        services.AddSingleton<DbInitializer>();
        services.AddSingleton<IQuotationRepository, QuotationRepository>();
        services.AddSingleton<ICustomerRepository, CustomerRepository>();
        services.AddSingleton<IDocumentRepository, DocumentRepository>();
        services.AddSingleton<ICatalogRepository, CatalogRepository>();
        services.AddSingleton<ISettingsRepository, SettingsRepository>();
        services.AddSingleton<ISupplierRepository, SupplierRepository>();
        services.AddSingleton<IDatabaseBackupService>(_ => new DatabaseBackupService(AppPaths.DatabasePath, AppPaths.BackupDirectory));

        // Security: who is signed in, passwords, the activity log
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IPasswordHasher, PasswordHasher>();
        services.AddSingleton<SessionService>();
        services.AddSingleton<ISessionService>(sp => sp.GetRequiredService<SessionService>());
        services.AddSingleton<ICurrentUser>(sp => sp.GetRequiredService<SessionService>());
        services.AddSingleton<IAuditService, AuditService>();
        services.AddSingleton<IAuthService, AuthService>();
        services.AddSingleton<IUserService, UserService>();
        services.AddSingleton<SessionTimeoutMonitor>();
        services.AddSingleton<ISessionTimeoutMonitor>(sp => sp.GetRequiredService<SessionTimeoutMonitor>());

        // Company Documents: files live in the folder from Company Settings (default: Files inside the data folder)
        services.AddSingleton<IStorageLocation>(sp => new SettingsStorageLocation(
            sp.GetRequiredService<ISettingsRepository>(), Path.Combine(AppPaths.DataDirectory, "Files")));
        services.AddSingleton<IFileStorage, LocalFileStorage>();
        services.AddSingleton<ICompanyFileService, CompanyFileService>();

        // Account Management and reports
        services.AddSingleton<IAccountingService, AccountingService>();
        services.AddSingleton<IReportService, ReportService>();
        services.AddSingleton<IReportExportService, ReportExportService>();

        // Services
        services.AddSingleton<ICalculationService, CalculationService>();
        services.AddSingleton<IAccountDialogService, AccountDialogService>();
        services.AddSingleton<IPdfExportService, PdfExportService>();
        services.AddSingleton<ISpreadsheetExportService, SpreadsheetExportService>();
        services.AddSingleton<IQuotationExportService, QuotationExportService>();
        services.AddSingleton<IDialogService, DialogService>();
        services.AddSingleton<INavigationService, NavigationService>();

        // View models (pages are transient so each visit starts fresh)
        services.AddSingleton<MainViewModel>();
        services.AddTransient<DashboardViewModel>();
        services.AddTransient<QuotationEditorViewModel>();
        services.AddTransient<DocumentsViewModel>();
        services.AddTransient<DocumentDetailViewModel>();
        services.AddTransient<CustomerViewModel>();
        services.AddTransient<CatalogViewModel>();
        services.AddTransient<SettingsViewModel>();
        services.AddTransient<SuppliersViewModel>();
        services.AddTransient<CompanyDocumentsViewModel>();
        services.AddSingleton<AccountingUi>();
        services.AddTransient<AccountManagementViewModel>();
        services.AddTransient<AccountOverviewViewModel>();
        services.AddTransient<IncomeViewModel>();
        services.AddTransient<ExpensesViewModel>();
        services.AddTransient<PayablesViewModel>();
        services.AddTransient<ReceivablesViewModel>();
        services.AddTransient<ReportsViewModel>();
        services.AddTransient<UsersViewModel>();
        services.AddTransient<ActivityLogViewModel>();
        services.AddTransient<LoginViewModel>();
        services.AddTransient<ChangePasswordViewModel>();

        // Views (page views are resolved through implicit DataTemplates in Views/Styles.xaml)
        services.AddSingleton<MainWindow>();

        return services.BuildServiceProvider();
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;

        _services = ConfigureServices();

        // Back up before migrations run, so an upgrade can always be undone. A failed backup must not stop the app.
        try
        {
            _services.GetRequiredService<IDatabaseBackupService>().RunDailyBackup();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"The automatic backup could not be made:\n\n{ex.Message}\n\nThe app will start anyway. " +
                            "You can make a backup from Company Settings.",
                "ArcAndOffice", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        try
        {
            await _services.GetRequiredService<DbInitializer>().InitializeAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"The database could not be initialized:\n\n{ex.Message}\n\nLocation: {AppPaths.DatabasePath}",
                "ArcAndOffice", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(-1);
            return;
        }

        // Every window (sign-in, change password, main) is re-coloured once it has opened; see ApplyPalette.
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((_, _) =>
            Dispatcher.BeginInvoke(ApplyPalette, DispatcherPriority.ContextIdle)));

        _services.GetRequiredService<ICompanyFileService>().ClearPreviews();   // leftovers from a crash or a viewer that was still open

        // Nothing is shown until someone has signed in (or, on a fresh install, created the first administrator).
        if (!await SignInAsync())
        {
            Shutdown();
            return;
        }

        var window = _services.GetRequiredService<MainWindow>();
        MainWindow = window;
        window.Closed += (_, _) => Shutdown();

        var main = _services.GetRequiredService<MainViewModel>();
        main.SignedOut += async (_, _) => await ContinueAfterSignOutAsync(window, main);
        _services.GetRequiredService<SessionTimeoutMonitor>().WatchInput();

        window.Show();
        ApplyPalette();
        await main.InitializeAsync();
    }

    /// <summary>Shows the sign-in window until someone signs in. False means the window was closed instead.</summary>
    private async Task<bool> SignInAsync()
    {
        var services = _services!;
        var dialogs = services.GetRequiredService<IAccountDialogService>();
        var auth = services.GetRequiredService<IAuthService>();
        while (true)
        {
            var outcome = await dialogs.ShowSignInAsync();
            if (outcome is null) return false;
            if (!outcome.MustChangePassword) return true;

            // An administrator gave this account a temporary password: it has to be replaced before anything else.
            if (dialogs.ShowChangePassword(forced: true)) return true;
            await auth.SignOutAsync("Signed out (the required password change was not made)");
        }
    }

    private async Task ContinueAfterSignOutAsync(Window window, MainViewModel main)
    {
        window.Hide();
        _services!.GetRequiredService<ICompanyFileService>().ClearPreviews();   // the next person must not find the last one's opened papers
        if (!await SignInAsync())
        {
            Shutdown();
            return;
        }

        window.Show();
        await main.InitializeAsync();
    }

    /// <summary>
    /// When its window opens, WPF-UI writes the Windows accent colour straight into the application resources, where
    /// it wins over merged dictionaries. Writing our palette to the same place afterwards keeps the app orange.
    /// </summary>
    private static void ApplyPalette()
    {
        var palette = Current.Resources.MergedDictionaries.First(d => d.Source?.OriginalString.EndsWith("Theme.xaml") == true);
        foreach (var key in palette.Keys) Current.Resources[key] = palette[key];
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _services?.GetService<ICompanyFileService>()?.ClearPreviews();
        _services?.Dispose();
        base.OnExit(e);
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        if (e.Exception is PermissionDeniedException denied)
            MessageBox.Show(denied.Message, "Not allowed", MessageBoxButton.OK, MessageBoxImage.Information);
        else
            MessageBox.Show(e.Exception.Message, "Unexpected error", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}

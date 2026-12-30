using System.IO;
using System.Windows;
using System.Windows.Threading;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QuestPDF.Infrastructure;
using Serilog;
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

    internal static ServiceProvider ConfigureServices()
    {
        var services = new ServiceCollection();

        // Data
        services.AddDbContextFactory<AppDbContext>(o => o.UseSqlite(AppPaths.ConnectionString));
        services.AddSingleton(sp => new DbInitializer(sp.GetRequiredService<IDbContextFactory<AppDbContext>>(),
            sp.GetRequiredService<ICalculationService>(), DbInitializer.DemoDataRequested));
        services.AddSingleton<IQuotationRepository, QuotationRepository>();
        services.AddSingleton<ICustomerRepository, CustomerRepository>();
        services.AddSingleton<IDocumentRepository, DocumentRepository>();
        services.AddSingleton<ICatalogRepository, CatalogRepository>();
        services.AddSingleton<ISettingsRepository, SettingsRepository>();
        services.AddSingleton<ISupplierRepository, SupplierRepository>();
        services.AddSingleton<IDatabaseBackupService>(sp => new DatabaseBackupService(AppPaths.DatabasePath, AppPaths.BackupDirectory,
            user: sp.GetRequiredService<ICurrentUser>()));
        services.AddSingleton<IAppLifetime, AppLifetime>();

        // Security: who is signed in, passwords, the activity log
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IPasswordHasher, PasswordHasher>();
        services.AddSingleton<SessionService>();
        services.AddSingleton<ISessionService>(sp => sp.GetRequiredService<SessionService>());
        services.AddSingleton<ICurrentUser>(sp => sp.GetRequiredService<SessionService>());
        services.AddSingleton<IAuditService, AuditService>();
        services.AddSingleton<IAuthService, AuthService>();
        services.AddSingleton<IUserService, UserService>();
        services.AddSingleton<IGuideService, GuideService>();
        services.AddSingleton<GuideViewModel>();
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
        AppLogging.Initialize();
        Log.Information("Starting ArcAndOffice {Version} on {OS}, .NET {Runtime}. Data folder: {DataFolder}. Demo data: {Demo}",
            typeof(App).Assembly.GetName().Version, Environment.OSVersion.VersionString, Environment.Version, AppPaths.DataDirectory, DbInitializer.DemoDataRequested);

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            Log.Fatal(args.ExceptionObject as Exception, "Unhandled exception (terminating: {Terminating})", args.IsTerminating);
            Log.CloseAndFlush();
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error(args.Exception, "A background task failed and nobody was waiting for it");
            args.SetObserved();
        };

        AppLifetime.WaitForPreviousCopy(e.Args);   // after a restore the new copy starts while the old one is still closing
        _services = ConfigureServices();

        // A restore chosen in Company Settings is applied here, before anything has opened the database.
        RestoreOutcome? restored = null;
        try
        {
            restored = _services.GetRequiredService<IDatabaseBackupService>().ApplyPendingRestore();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "A staged restore could not be applied");
            MessageBox.Show($"The restore could not be finished, so your data was left as it was:\n\n{ex.Message}",
                "ArcAndOffice", MessageBoxButton.OK, MessageBoxImage.Error);
        }

        // Back up before migrations run, so an upgrade can always be undone. A failed backup must not stop the app.
        try
        {
            _services.GetRequiredService<IDatabaseBackupService>().RunDailyBackup();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "The automatic backup could not be made");
            MessageBox.Show($"The automatic backup could not be made:\n\n{ex.Message}\n\nThe app will start anyway. " +
                            "You can make a backup from Company Settings.",
                "ArcAndOffice", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        try
        {
            var initializer = _services.GetRequiredService<DbInitializer>();

            // An upgrade changes the structure of real data. If the safety copy cannot be made (a full disk, say), stop
            // rather than go ahead without one: the old version of the app will still open the old data.
            if (File.Exists(AppPaths.DatabasePath) && await initializer.UpgradeNeededAsync())
            {
                var beforeUpgrade = Path.Combine(AppPaths.BackupDirectory, $"before-upgrade-{DateTime.Now:yyyyMMdd-HHmmss}.db");
                try
                {
                    _services.GetRequiredService<IDatabaseBackupService>().BackupTo(beforeUpgrade);
                    Log.Information("This version changes the database structure. A safety copy was saved as {File}", Path.GetFileName(beforeUpgrade));
                }
                catch (Exception ex)
                {
                    Log.Fatal(ex, "The safety backup before an upgrade could not be made");
                    AppLogging.Close();
                    MessageBox.Show($"This version needs to update your data, and the safety copy it makes first could not be saved:\n\n{ex.Message}\n\n" +
                                    "Nothing has been changed. Free some disk space, or check that the Backups folder can be written to, then start the app again.",
                        "ArcAndOffice", MessageBoxButton.OK, MessageBoxImage.Error);
                    Shutdown(-1);
                    return;
                }
            }

            await initializer.InitializeAsync();
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "The database could not be initialized");
            AppLogging.Close();
            MessageBox.Show($"The database could not be initialized:\n\n{ex.Message}\n\nLocation: {AppPaths.DatabasePath}",
                "ArcAndOffice", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(-1);
            return;
        }

        Log.Information("The database is ready");

        if (restored is not null)
        {
            var safety = restored.SafetyBackupPath is null ? "" : $" The data it replaced was saved as {Path.GetFileName(restored.SafetyBackupPath)} in the Backups folder.";
            try
            {
                await _services.GetRequiredService<IAuditService>().LogAsync("Database restored", $"From {restored.SourceName}.{safety}", username: "(system)");
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Could not record the restore in the activity log");
            }
            MessageBox.Show($"Your data was restored from {restored.SourceName}.{safety}",
                "ArcAndOffice", MessageBoxButton.OK, MessageBoxImage.Information);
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
        Log.Information("ArcAndOffice closed (exit code {Code})", e.ApplicationExitCode);
        AppLogging.Close();
        base.OnExit(e);
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        if (e.Exception is PermissionDeniedException denied)
        {
            Log.Information("Refused: {Message}", denied.Message);
            MessageBox.Show(denied.Message, "Not allowed", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        else
        {
            Log.Error(e.Exception, "Unexpected error shown to the user");
            MessageBox.Show($"{e.Exception.Message}\n\nThe details were saved in the log. Company Settings has a button that opens the log folder.",
                "Unexpected error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        e.Handled = true;
    }
}

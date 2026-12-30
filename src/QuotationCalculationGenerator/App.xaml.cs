using System.Windows;
using System.Windows.Threading;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QuestPDF.Infrastructure;
using QuotationCalculationGenerator.Data;
using QuotationCalculationGenerator.Data.Repositories;
using QuotationCalculationGenerator.Services;
using QuotationCalculationGenerator.ViewModels;
using QuotationCalculationGenerator.Views;

namespace QuotationCalculationGenerator;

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
        services.AddSingleton<IDatabaseBackupService>(_ => new DatabaseBackupService(AppPaths.DatabasePath, AppPaths.BackupDirectory));

        // Services
        services.AddSingleton<ICalculationService, CalculationService>();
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
                "Quotation Calculation Generator", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        try
        {
            await _services.GetRequiredService<DbInitializer>().InitializeAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"The database could not be initialized:\n\n{ex.Message}\n\nLocation: {AppPaths.DatabasePath}",
                "Quotation Calculation Generator", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(-1);
            return;
        }

        var window = _services.GetRequiredService<MainWindow>();
        MainWindow = window;
        window.Show();
        ApplyPalette();

        await _services.GetRequiredService<MainViewModel>().InitializeAsync();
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
        _services?.Dispose();
        base.OnExit(e);
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(e.Exception.Message, "Unexpected error", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}

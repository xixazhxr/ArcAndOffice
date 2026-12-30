using System.IO;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using ArcAndOffice.Accounting;
using ArcAndOffice.Data;
using ArcAndOffice.Data.Repositories;
using ArcAndOffice.Files;
using ArcAndOffice.Models;
using ArcAndOffice.Security;
using ArcAndOffice.Services;
using ArcAndOffice.ViewModels;

namespace ArcAndOffice.Tests;

/// <summary>
/// These tests build the application's real service graph (the one App uses) on a throw-away data folder. They catch a
/// missing registration, and prove the activity log is really connected to the repositories, which the unit tests that
/// build repositories by hand cannot show.
/// </summary>
[Collection("Data folder variable")]   // they set a process-wide environment variable, so they never run alongside each other
public sealed class CompositionRootAndAuditTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "arcandoffice-root-tests", Guid.NewGuid().ToString("N"));
    private string? _previous;
    private ServiceProvider _sp = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_dir);
        _previous = Environment.GetEnvironmentVariable(AppPaths.DataDirectoryVariable);
        Environment.SetEnvironmentVariable(AppPaths.DataDirectoryVariable, _dir);
        _sp = App.ConfigureServices();
        await _sp.GetRequiredService<DbInitializer>().InitializeAsync();
        _sp.GetRequiredService<ISessionService>().SignIn(new SessionUser(1, "admin", "The Admin", UserRole.Administrator));
    }

    public Task DisposeAsync()
    {
        _sp.Dispose();
        Environment.SetEnvironmentVariable(AppPaths.DataDirectoryVariable, _previous);
        SqliteConnection.ClearAllPools();
        foreach (var file in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
        return Task.CompletedTask;
    }

    private async Task<List<string>> ActionsAsync() =>
        (await _sp.GetRequiredService<IAuditService>().GetRecentAsync(1000)).Select(e => e.Action).ToList();

    private async Task<string> DetailsAsync(string action) =>
        (await _sp.GetRequiredService<IAuditService>().GetRecentAsync(1000)).First(e => e.Action == action).Details ?? "";

    [Fact]
    public void EveryPageViewModelAndServiceCanBeBuiltFromTheRegistrations()
    {
        foreach (var type in new[]
                 {
                     typeof(MainViewModel), typeof(DashboardViewModel), typeof(QuotationEditorViewModel), typeof(DocumentsViewModel),
                     typeof(DocumentDetailViewModel), typeof(CustomerViewModel), typeof(SuppliersViewModel), typeof(CatalogViewModel),
                     typeof(CompanyDocumentsViewModel), typeof(AccountManagementViewModel), typeof(ReportsViewModel),
                     typeof(SettingsViewModel), typeof(UsersViewModel), typeof(ActivityLogViewModel),
                     typeof(LoginViewModel), typeof(ChangePasswordViewModel)
                 })
            Assert.NotNull(_sp.GetRequiredService(type));

        foreach (var type in new[]
                 {
                     typeof(IQuotationRepository), typeof(IDocumentRepository), typeof(ICustomerRepository), typeof(ISupplierRepository),
                     typeof(ICatalogRepository), typeof(ISettingsRepository), typeof(IAccountingService), typeof(IReportService),
                     typeof(ICompanyFileService), typeof(IAuthService), typeof(IUserService), typeof(IAuditService),
                     typeof(IDatabaseBackupService), typeof(IPdfExportService), typeof(IQuotationExportService)
                 })
            Assert.NotNull(_sp.GetRequiredService(type));
    }

    [Fact]
    public async Task ARealStart_HasNoSampleData()
    {
        Assert.Empty(await _sp.GetRequiredService<ICustomerRepository>().GetAllAsync());
        Assert.Empty(await _sp.GetRequiredService<IQuotationRepository>().GetAllAsync());
        Assert.Empty(await _sp.GetRequiredService<ICatalogRepository>().GetAllAsync());
    }

    [Fact]
    public async Task TheWholeQuotationToPaymentJourney_LeavesATrailInTheActivityLog()
    {
        var customers = _sp.GetRequiredService<ICustomerRepository>();
        var quotations = _sp.GetRequiredService<IQuotationRepository>();
        var documents = _sp.GetRequiredService<IDocumentRepository>();

        var customer = await customers.SaveAsync(new Customer { CompanyName = "ABC Manufacturing" });
        customer.Phone = "012-3456789";
        await customers.SaveAsync(customer);

        var q = await quotations.SaveAsync(new Quotation
        {
            QuotationNumber = "QT-2026-0001", ClientCompanyName = "ABC Manufacturing", CustomerId = customer.Id,
            Items = { new QuotationItem { ItemName = "CCTV Camera", Quantity = 4, UnitPrice = 350m, LineTotal = 1400m } },
            Subtotal = 1400m, GrandTotal = 1400m
        });
        await quotations.UpdateStatusAsync(q.Id, QuotationStatus.Sent);
        await quotations.UpdateStatusAsync(q.Id, QuotationStatus.Approved);

        var invoice = await documents.CreateInvoiceAsync(q.Id);
        var number = await documents.IssueAsync(invoice);
        await documents.RecordPaymentAsync(invoice, 1000m, DateTime.Today, "DuitNow", "REF-1");
        var delivery = await documents.CreateDeliveryOrderAsync(invoice);
        await documents.DeleteDraftAsync(delivery);
        var spare = await quotations.SaveAsync(new Quotation { QuotationNumber = "QT-2026-0002", ClientCompanyName = "ABC Manufacturing" });
        await quotations.DeleteAsync(spare.Id);
        await customers.DeleteAsync(customer.Id);

        var actions = await ActionsAsync();
        foreach (var expected in new[]
                 {
                     "Customer added", "Customer updated", "Quotation created", "Quotation status changed", "Invoice drafted", "Invoice issued",
                     "Payment recorded", "Delivery Order drafted", "Draft delivery order deleted", "Quotation deleted", "Customer deleted"
                 })
            Assert.True(actions.Contains(expected), $"Missing \"{expected}\". The log has: {string.Join("; ", actions.Distinct())}");

        Assert.Equal("QT-2026-0001: Sent to Approved", (await DetailsAsync("Quotation status changed")));
        Assert.Contains(number, await DetailsAsync("Invoice issued"));
        Assert.Contains("1,000.00 on " + number, await DetailsAsync("Payment recorded"));
        Assert.Contains("DuitNow", await DetailsAsync("Payment recorded"));
        Assert.Contains("From quotation QT-2026-0001", await DetailsAsync("Invoice drafted"));
    }

    [Fact]
    public async Task VoidingAnInvoice_IsLoggedWithItsReason()
    {
        var quotations = _sp.GetRequiredService<IQuotationRepository>();
        var documents = _sp.GetRequiredService<IDocumentRepository>();
        var q = await quotations.SaveAsync(new Quotation
        {
            QuotationNumber = "QT-2026-0009", ClientCompanyName = "Client",
            Items = { new QuotationItem { ItemName = "Work", Quantity = 1, UnitPrice = 100m, LineTotal = 100m } }
        });
        await quotations.UpdateStatusAsync(q.Id, QuotationStatus.Sent);
        await quotations.UpdateStatusAsync(q.Id, QuotationStatus.Approved);
        var invoice = await documents.CreateInvoiceAsync(q.Id);
        var number = await documents.IssueAsync(invoice);

        await documents.VoidAsync(invoice, "Customer cancelled the order");

        Assert.Equal($"{number} for Client: Customer cancelled the order", await DetailsAsync("Invoice voided"));
    }

    [Fact]
    public async Task SettingsChanges_LogWhichSettingsChanged_ButNeverTheirValues()
    {
        var settings = _sp.GetRequiredService<ISettingsRepository>();
        var current = await settings.GetAsync();
        current.CompanyName = "Sparrow Networks Sdn Bhd";
        current.BankAccountDetails = "Maybank 5144 1234 5678";
        current.DefaultTaxRate = 6m;
        await settings.SaveAsync(current);
        await settings.SaveAsync(current);   // saving without a change adds nothing

        var entries = (await _sp.GetRequiredService<IAuditService>().GetRecentAsync(100)).Where(e => e.Action == "Company settings changed").ToList();
        var entry = Assert.Single(entries);
        Assert.Contains("CompanyName", entry.Details);
        Assert.Contains("BankAccountDetails", entry.Details);
        Assert.Contains("DefaultTaxRate", entry.Details);
        Assert.DoesNotContain("Maybank", entry.Details);
        Assert.DoesNotContain("5144", entry.Details);
        Assert.DoesNotContain("Sparrow", entry.Details);
    }

    [Fact]
    public async Task ProductsSuppliersAndTemplates_AreLogged()
    {
        var catalog = _sp.GetRequiredService<ICatalogRepository>();
        var suppliers = _sp.GetRequiredService<ISupplierRepository>();
        var settings = _sp.GetRequiredService<ISettingsRepository>();

        var product = await catalog.SaveAsync(new CatalogItem { Code = "CAM-4K", Name = "4K Camera", UnitPrice = 350m });
        await catalog.DeleteAsync(product.Id);
        var supplier = await suppliers.SaveAsync(new Supplier { CompanyName = "Cable Co" });
        await suppliers.DeleteAsync(supplier.Id);
        var template = await settings.SaveTermsTemplateAsync(new TermsTemplate { Name = "Install", Content = "x" });
        await settings.DeleteTermsTemplateAsync(template.Id);

        var actions = await ActionsAsync();
        foreach (var expected in new[] { "Product added", "Product deleted", "Supplier added", "Supplier deleted", "Terms template added", "Terms template deleted" })
            Assert.True(actions.Contains(expected), $"Missing \"{expected}\". The log has: {string.Join("; ", actions.Distinct())}");
        Assert.Contains("350.00", await DetailsAsync("Product added"));
    }

    [Fact]
    public async Task AnActionThatIsRefused_LeavesNoEntry_AndOneThatSucceedsIsAttributedToTheRightPerson()
    {
        var session = _sp.GetRequiredService<ISessionService>();
        session.SignIn(new SessionUser(7, "sara", "Sara Lee", UserRole.Staff));
        var quotations = _sp.GetRequiredService<IQuotationRepository>();

        await Assert.ThrowsAsync<PermissionDeniedException>(() => quotations.SaveAsync(new Quotation { QuotationNumber = "X", Status = QuotationStatus.Approved }));
        var made = await quotations.SaveAsync(new Quotation { QuotationNumber = "QT-2026-0100", ClientCompanyName = "Client" });
        await Assert.ThrowsAsync<PermissionDeniedException>(() => quotations.DeleteAsync(made.Id));

        session.SignIn(new SessionUser(1, "admin", "The Admin", UserRole.Administrator));
        var entries = await _sp.GetRequiredService<IAuditService>().GetRecentAsync(100);
        var created = Assert.Single(entries, e => e.Action == "Quotation created");
        Assert.Equal("sara", created.Username);
        Assert.Equal(7, created.UserId);
        Assert.DoesNotContain(entries, e => e.Action == "Quotation deleted");
    }
}

[CollectionDefinition("Data folder variable", DisableParallelization = true)]
public sealed class DataFolderVariableCollection;

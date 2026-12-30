using System.Diagnostics;
using System.IO;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using ArcAndOffice.Accounting;
using ArcAndOffice.Data;
using ArcAndOffice.Data.Repositories;
using ArcAndOffice.Files;
using ArcAndOffice.Models;
using ArcAndOffice.Security;
using ArcAndOffice.Services;
using Xunit.Abstractions;

namespace ArcAndOffice.Tests;

/// <summary>
/// A few years of a busy small company: thousands of quotations, invoices, receipts, expenses, files and log entries.
/// Each screen's main query is timed and must stay well under a few seconds, so a change that makes the app crawl
/// (typically a query inside a loop) is caught here and not by a customer.
/// </summary>
public sealed class PerformanceTests : IAsyncLifetime
{
    private const int Quotations = 3000, Invoices = 2500, Receipts = 2200, Expenses = 12000, IncomeEntries = 3000, Bills = 500, Files = 2000, LogEntries = 20000;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(3);

    private readonly ITestOutputHelper _output;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "arcandoffice-perf-tests", Guid.NewGuid().ToString("N"));
    private readonly ManualTime _time = new();
    private IDbContextFactory<AppDbContext> _factory = null!;
    private SessionService _session = null!;
    private int _year;

    public PerformanceTests(ITestOutputHelper output) => _output = output;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_dir);
        _factory = new PooledDbContextFactory<AppDbContext>(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_dir, "perf.db")};Pooling=False").Options);
        _session = TestAccess.Admin;
        _year = _time.GetLocalNow().Year;

        await new DbInitializer(_factory, new CalculationService()).InitializeAsync();
        var clock = Stopwatch.StartNew();
        await GenerateAsync();
        _output.WriteLine($"Dataset built in {clock.ElapsedMilliseconds} ms");
    }

    public Task DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        // ARCANDOFFICE_PERF_KEEP=<folder> keeps a copy of the big database, for trying the real app on it by hand.
        if (Environment.GetEnvironmentVariable("ARCANDOFFICE_PERF_KEEP") is { Length: > 0 } keep)
        {
            Directory.CreateDirectory(keep);
            File.Copy(Path.Combine(_dir, "perf.db"), Path.Combine(keep, "quotations.db"), overwrite: true);
        }
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
        return Task.CompletedTask;
    }

    private async Task GenerateAsync()
    {
        var rnd = new Random(42);
        var today = _time.GetLocalNow().Date;
        await using var db = await _factory.CreateDbContextAsync();
        db.ChangeTracker.AutoDetectChangesEnabled = false;

        var customers = Enumerable.Range(1, 800).Select(i => new Customer { CompanyName = $"Customer {i:D4} Sdn Bhd", Email = $"c{i}@example.com" }).ToList();
        var suppliers = Enumerable.Range(1, 200).Select(i => new Supplier { CompanyName = $"Supplier {i:D3} Enterprise" }).ToList();
        db.Customers.AddRange(customers);
        db.Suppliers.AddRange(suppliers);
        await db.SaveChangesAsync();

        QuotationItem Item(int n) => new() { SortOrder = n, ItemName = $"Item {n}", Quantity = 2, Unit = "unit", UnitPrice = 100m + n, LineTotal = 200m + 2 * n };

        for (var i = 1; i <= Quotations; i++)
        {
            var c = customers[rnd.Next(customers.Count)];
            var issue = today.AddDays(-rnd.Next(0, 900));
            db.Quotations.Add(new Quotation
            {
                QuotationNumber = $"QT-{issue.Year}-{i:D5}", IssueDate = issue, ExpiryDate = issue.AddDays(30), CustomerId = c.Id,
                ClientCompanyName = c.CompanyName, Status = (QuotationStatus)(i % 5), Subtotal = 1000m, GrandTotal = 1080m, TaxAmount = 80m,
                ProjectName = i % 3 == 0 ? $"Project {i}" : null,
                Items = { Item(1), Item(2), Item(3), Item(4) }
            });
            if (i % 500 == 0) await db.SaveChangesAsync();
        }
        await db.SaveChangesAsync();

        var invoices = new List<BusinessDocument>();
        for (var i = 1; i <= Invoices; i++)
        {
            var c = customers[rnd.Next(customers.Count)];
            var issue = today.AddDays(-rnd.Next(0, 900));
            invoices.Add(new BusinessDocument
            {
                Type = DocumentType.Invoice, Status = DocumentStatus.Issued, Number = $"INV-{issue.Year}-{i:D5}", IssueDate = issue, SourceQuotationId = i,
                DueDate = issue.AddDays(30), CustomerId = c.Id, ClientCompanyName = c.CompanyName, GrandTotal = 1080m, Subtotal = 1000m, TaxAmount = 80m,
                Items = Enumerable.Range(1, 4).Select(n => new BusinessDocumentItem { SortOrder = n, ItemName = $"Item {n}", Quantity = 2, UnitPrice = 125m, LineTotal = 250m }).ToList()
            });
        }
        db.Documents.AddRange(invoices);
        await db.SaveChangesAsync();

        for (var i = 0; i < Receipts; i++)
        {
            var inv = invoices[i];
            db.Documents.Add(new BusinessDocument
            {
                Type = DocumentType.Receipt, Status = DocumentStatus.Issued, Number = $"OR-{inv.IssueDate.Year}-{i + 1:D5}", ParentDocumentId = inv.Id,
                IssueDate = inv.IssueDate.AddDays(rnd.Next(1, 40)).Date > today ? today : inv.IssueDate.AddDays(rnd.Next(1, 40)).Date,
                CustomerId = inv.CustomerId, ClientCompanyName = inv.ClientCompanyName, GrandTotal = i % 3 == 0 ? 540m : 1080m, PaymentMethod = "DuitNow"
            });
            if (i % 500 == 0) await db.SaveChangesAsync();
        }
        await db.SaveChangesAsync();

        for (var i = 1; i <= Expenses; i++)
            db.Expenses.Add(new Expense
            {
                Date = today.AddDays(-rnd.Next(0, 900)), CategoryId = 1 + i % 8, Amount = 10m + i % 500, Description = $"Expense {i}",
                SupplierId = suppliers[rnd.Next(suppliers.Count)].Id, Reference = $"R-{i}", CreatedBy = "accountant", CreatedUtc = DateTime.UtcNow
            });
        for (var i = 1; i <= IncomeEntries; i++)
            db.IncomeTransactions.Add(new IncomeTransaction
            {
                Date = today.AddDays(-rnd.Next(0, 900)), CategoryId = 9 + i % 5, Amount = 20m + i % 300, Description = $"Income {i}", CreatedBy = "accountant", CreatedUtc = DateTime.UtcNow
            });
        for (var i = 1; i <= Bills; i++)
        {
            var billDate = today.AddDays(-rnd.Next(0, 400));
            db.SupplierBills.Add(new SupplierBill
            {
                SupplierId = suppliers[rnd.Next(suppliers.Count)].Id, Reference = $"BILL-{i}", BillDate = billDate, DueDate = billDate.AddDays(30), Amount = 500m + i,
                CreatedBy = "accountant", CreatedUtc = DateTime.UtcNow
            });
        }
        await db.SaveChangesAsync();

        for (var i = 1; i <= Files; i++)
            db.CompanyFiles.Add(new CompanyFile
            {
                Name = $"Document {i}", Description = $"Scanned paper number {i}", CategoryId = 1 + i % 10, OriginalFileName = $"scan_{i}.pdf",
                StoredFileName = $"{Guid.NewGuid():N}.pdf", Extension = ".pdf", SizeBytes = 50_000 + i, Sha256 = new string('a', 64),
                UploadedByUsername = "staff", UploadedUtc = DateTime.UtcNow.AddMinutes(-i)
            });
        for (var i = 1; i <= LogEntries; i++)
            db.AuditLogs.Add(new AuditLogEntry { TimestampUtc = DateTime.UtcNow.AddMinutes(-i), Username = i % 2 == 0 ? "boss" : "sara", Action = i % 7 == 0 ? "Payment recorded" : "Signed in", Details = $"Entry {i}" });
        await db.SaveChangesAsync();
    }

    private async Task<T> Timed<T>(string name, Func<Task<T>> action, TimeSpan? limit = null)
    {
        await action();   // the first run pays for opening the database and compiling queries; a person meets that once
        var clock = Stopwatch.StartNew();
        var result = await action();
        clock.Stop();
        _output.WriteLine($"{name,-52} {clock.ElapsedMilliseconds,6} ms");
        var max = limit ?? Limit;
        Assert.True(clock.Elapsed < max, $"{name} took {clock.ElapsedMilliseconds} ms (limit {max.TotalMilliseconds} ms)");
        return result;
    }

    private (AccountingService Accounts, ReportService Reports, DocumentRepository Documents, CompanyFileService Files) Services()
    {
        var audit = new AuditService(_factory, _session, _time);
        var documents = new DocumentRepository(_factory, new CalculationService(), _session);
        var accounts = new AccountingService(_factory, documents, new SettingsRepository(_factory, _session), _session, audit, _time);
        // the storage folder comes from the settings table, exactly as in the app, so looking it up is part of what is timed
        var location = new SettingsStorageLocation(new SettingsRepository(_factory, _session), Path.Combine(_dir, "files"));
        var files = new CompanyFileService(_factory, new LocalFileStorage(location), _session, audit, _time);
        return (accounts, new ReportService(accounts, documents, _session, _time), documents, files);
    }

    [Fact]
    public async Task TheMainScreens_StayFastOnAFewYearsOfData()
    {
        var (accounts, reports, documents, files) = Services();
        var quotations = new QuotationRepository(_factory, _session);
        var audit = new AuditService(_factory, _session, _time);

        var all = await Timed("Dashboard: all quotations", () => quotations.GetAllAsync());
        Assert.Equal(Quotations, all.Count);
        Assert.NotEmpty(await Timed("Dashboard: which quotations became invoices", () => quotations.GetInvoicedQuotationIdsAsync()));

        var docs = await Timed("Invoices page: every document with its balance", () => documents.GetAllAsync());
        Assert.Equal(Invoices + Receipts, docs.Count);

        var overview = await Timed("Account overview for the year", () => accounts.GetOverviewAsync(_year));
        Assert.Equal(12, overview.Months.Count);
        await Timed("Income, one month", () => accounts.GetIncomeAsync(new DateTime(_year, 6, 1), new DateTime(_year, 7, 1)));
        await Timed("Income, whole year", () => accounts.GetIncomeAsync(new DateTime(_year, 1, 1), new DateTime(_year + 1, 1, 1)));
        await Timed("Expenses, one month", () => accounts.GetExpensesAsync(new DateTime(_year, 6, 1), new DateTime(_year, 7, 1)));
        await Timed("Expenses, whole year", () => accounts.GetExpensesAsync(new DateTime(_year, 1, 1), new DateTime(_year + 1, 1, 1)));
        await Timed("Payables", () => accounts.GetBillsAsync());
        await Timed("Receivables", () => accounts.GetReceivablesAsync());

        await Timed("Report: annual expense summary", () => reports.BuildAsync(ReportKind.AnnualExpense, _year, 1));
        await Timed("Report: annual income summary", () => reports.BuildAsync(ReportKind.AnnualIncome, _year, 1));
        await Timed("Report: outstanding invoices", () => reports.BuildAsync(ReportKind.OutstandingInvoices, _year, 1));
        await Timed("Report: customer payments", () => reports.BuildAsync(ReportKind.CustomerPayments, _year, 1));

        var found = await Timed("Company Documents: list every document", () => files.SearchAsync(new FileQuery()), TimeSpan.FromMilliseconds(700));
        Assert.Equal(Files, found.Count);
        Assert.Equal(Files, found.Count(f => f.Missing));   // none of the generated files exist on disk, so all are flagged
        await Timed("Company Documents: search for words", () => files.SearchAsync(new FileQuery("scanned paper 17")));

        await Timed("Activity log: newest 500", () => audit.GetRecentAsync(500));
        await Timed("Activity log: search", () => audit.GetRecentAsync(500, "payment"));
    }
}

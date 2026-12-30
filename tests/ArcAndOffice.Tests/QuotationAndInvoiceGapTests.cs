using System.IO;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using QuestPDF.Infrastructure;
using ArcAndOffice.Data;
using ArcAndOffice.Data.Repositories;
using ArcAndOffice.Models;
using ArcAndOffice.Security;
using ArcAndOffice.Services;
using ArcAndOffice.ViewModels;

namespace ArcAndOffice.Tests;

/// <summary>Project fields, the status counts, "converted to invoice", the invoice summary, and printing.</summary>
public sealed class QuotationAndInvoiceGapTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "arcandoffice-gap-tests", Guid.NewGuid().ToString("N"));
    private readonly CalculationService _calc = new();
    private readonly ManualTime _time = new();
    private IDbContextFactory<AppDbContext> _factory = null!;
    private QuotationRepository _quotations = null!;
    private DocumentRepository _documents = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_dir);
        QuestPDF.Settings.License = LicenseType.Community;
        _factory = new PooledDbContextFactory<AppDbContext>(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_dir, "test.db")};Pooling=False").Options);
        await new DbInitializer(_factory, _calc, seedDemoData: true).InitializeAsync();
        _quotations = new QuotationRepository(_factory, TestAccess.Admin);
        _documents = new DocumentRepository(_factory, _calc, TestAccess.Admin);
    }

    public Task DisposeAsync()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
        return Task.CompletedTask;
    }

    private async Task<Quotation> ApprovedAsync() =>
        (await _quotations.GetByIdAsync((await _quotations.GetAllAsync()).First(q => q.Status == QuotationStatus.Approved).Id))!;

    private async Task<Quotation> DraftWithProjectAsync(string name, string description)
    {
        var template = (await _quotations.GetByIdAsync((await _quotations.GetAllAsync()).First(q => q.Status == QuotationStatus.Draft).Id))!;
        template.Id = 0;
        template.QuotationNumber = await _quotations.GenerateNextNumberAsync("QT", DateTime.Today);
        template.ProjectName = name;
        template.ProjectDescription = description;
        return await _quotations.SaveAsync(template);
    }

    // ---- project fields

    [Fact]
    public async Task ProjectName_AndDescription_AreSaved_AndShownOnEveryOutput()
    {
        var saved = await DraftWithProjectAsync("CCTV Installation", "4 cameras and an NVR at the Shah Alam site");
        var loaded = (await _quotations.GetByIdAsync(saved.Id))!;
        Assert.Equal("CCTV Installation", loaded.ProjectName);
        Assert.Equal("4 cameras and an NVR at the Shah Alam site", loaded.ProjectDescription);

        var company = await new SettingsRepository(_factory, TestAccess.Admin).GetAsync();

        // PDF is made without error and the print model carries the project
        var pdf = Path.Combine(_dir, "q.pdf");
        new PdfExportService().Export(loaded, company, pdf);
        Assert.True(new FileInfo(pdf).Length > 1000);
        var model = new PrintModelFactory(company).From(loaded);
        Assert.Equal("CCTV Installation", model.Project);
        Assert.Equal("4 cameras and an NVR at the Shah Alam site", model.ProjectDescription);

        // Excel and CSV
        var xlsx = Path.Combine(_dir, "q.xlsx");
        new SpreadsheetExportService().ExportQuotation(loaded, company, xlsx);
        using (var wb = new XLWorkbook(xlsx))
            Assert.Contains(wb.Worksheet(1).CellsUsed().Select(c => c.GetString()), s => s.Contains("CCTV Installation"));

        var csv = Path.Combine(_dir, "q.csv");
        new SpreadsheetExportService().ExportQuotation(loaded, company, csv);
        var text = File.ReadAllText(csv);
        Assert.Contains("Project,CCTV Installation", text);
        Assert.Contains("Project Description", text);
    }

    [Fact]
    public async Task AQuotationWithoutAProject_PrintsAndExportsAsBefore()
    {
        var q = await ApprovedAsync();
        Assert.Null(q.ProjectName);
        var company = await new SettingsRepository(_factory, TestAccess.Admin).GetAsync();
        Assert.Null(new PrintModelFactory(company).From(q).Project);

        var csv = Path.Combine(_dir, "plain.csv");
        new SpreadsheetExportService().ExportQuotation(q, company, csv);
        Assert.DoesNotContain("Project", File.ReadAllText(csv));
    }

    [Fact]
    public async Task TheProjectName_FollowsTheQuotationIntoTheInvoiceAndItsRelatedDocuments()
    {
        var q = await ApprovedAsync();
        q.ProjectName = "Warehouse network";
        // An issued quotation is locked, so put the project on a copy that is then approved.
        var copy = await DraftWithProjectAsync("Warehouse network", "Cabling");
        await _quotations.UpdateStatusAsync(copy.Id, QuotationStatus.Sent);
        await _quotations.UpdateStatusAsync(copy.Id, QuotationStatus.Approved);

        var invoiceId = await _documents.CreateInvoiceAsync(copy.Id);
        await _documents.IssueAsync(invoiceId);
        var invoice = (await _documents.GetDetailAsync(invoiceId))!;
        Assert.Equal("Warehouse network", invoice.Document.ProjectName);

        var deliveryId = await _documents.CreateDeliveryOrderAsync(invoiceId);
        Assert.Equal("Warehouse network", (await _documents.GetDetailAsync(deliveryId))!.Document.ProjectName);

        var company = await new SettingsRepository(_factory, TestAccess.Admin).GetAsync();
        Assert.Equal("Warehouse network", new PrintModelFactory(company).From(invoice.Summary).Project);
    }

    // ---- converted to invoice

    [Fact]
    public async Task ConvertedQuotations_AreThoseWithALiveInvoice_NotVoidedOnes_AndEveryRoleCanAsk()
    {
        Assert.Empty(await _quotations.GetInvoicedQuotationIdsAsync());

        var q = await ApprovedAsync();
        var invoiceId = await _documents.CreateInvoiceAsync(q.Id);   // a draft invoice already counts as converted
        Assert.Contains(q.Id, await _quotations.GetInvoicedQuotationIdsAsync());

        await _documents.IssueAsync(invoiceId);
        Assert.Contains(q.Id, await new QuotationRepository(_factory, TestAccess.As(UserRole.Staff)).GetInvoicedQuotationIdsAsync());

        await _documents.VoidAsync(invoiceId, "Customer cancelled the order");
        Assert.Empty(await _quotations.GetInvoicedQuotationIdsAsync());   // free to invoice again
    }

    [Fact]
    public async Task TheDashboard_CountsEachStatus_FiltersByThemOnClick_AndFindsAProjectBySearch()
    {
        var q = await ApprovedAsync();
        await _documents.CreateInvoiceAsync(q.Id);
        await DraftWithProjectAsync("Rooftop solar", "Panels");

        var vm = new DashboardViewModel(_quotations, new SettingsRepository(_factory, TestAccess.Admin),
            new NavigationService(new ServiceCollection().BuildServiceProvider()), new FakeDialogs(), null!, new PdfExportService());
        await vm.OnNavigatedToAsync(null);

        var all = await _quotations.GetAllAsync();
        Assert.Equal(all.Count(x => x.Status == QuotationStatus.Draft), vm.DraftCount);
        Assert.Equal(all.Count(x => x.Status == QuotationStatus.Sent), vm.PendingCount);
        Assert.Equal(all.Count(x => x.Status == QuotationStatus.Approved), vm.ApprovedCount);
        Assert.Equal(all.Count(x => x.Status == QuotationStatus.Rejected), vm.RejectedCount);
        Assert.Equal(all.Count(x => x.Status == QuotationStatus.Expired), vm.ExpiredCount);
        Assert.Equal(1, vm.ConvertedCount);

        vm.FilterByStatusCommand.Execute("Converted to invoice");
        Assert.Equal(new[] { q.QuotationNumber }, vm.Quotations.Select(x => x.QuotationNumber));
        vm.FilterByStatusCommand.Execute("Converted to invoice");          // clicking it again clears the filter
        Assert.Equal(all.Count, vm.Quotations.Count);

        vm.FilterByStatusCommand.Execute("Rejected");
        Assert.All(vm.Quotations, x => Assert.Equal(QuotationStatus.Rejected, x.Status));

        vm.FilterByStatusCommand.Execute("Rejected");
        vm.SearchText = "solar";
        Assert.Equal("Rooftop solar", Assert.Single(vm.Quotations).ProjectName);
    }

    // ---- invoice summary

    [Fact]
    public async Task InvoiceSummary_CountsOnlyIssuedInvoices_ByPaidUnpaidAndOverdue()
    {
        var quotations = (await _quotations.GetAllAsync()).Where(x => x.Status == QuotationStatus.Approved).ToList();
        var sources = new List<Quotation>();
        for (var i = 0; i < 4; i++)
        {
            var copy = await DraftWithProjectAsync($"Job {i}", "x");
            await _quotations.UpdateStatusAsync(copy.Id, QuotationStatus.Sent);
            await _quotations.UpdateStatusAsync(copy.Id, QuotationStatus.Approved);
            sources.Add(copy);
        }

        var paidInvoice = await _documents.CreateInvoiceAsync(sources[0].Id); await _documents.IssueAsync(paidInvoice);
        await _documents.RecordPaymentAsync(paidInvoice, (await _documents.GetDetailAsync(paidInvoice))!.Summary.Balance, DateTime.Today, null, null);
        var unpaid = await _documents.CreateInvoiceAsync(sources[1].Id); await _documents.IssueAsync(unpaid);
        var draftOnly = await _documents.CreateInvoiceAsync(sources[2].Id);                    // never issued: not counted
        var voided = await _documents.CreateInvoiceAsync(sources[3].Id); await _documents.IssueAsync(voided);
        await _documents.VoidAsync(voided, "Entered twice");

        // one overdue: an invoice whose due date has passed
        var overdueSource = await DraftWithProjectAsync("Late job", "x");
        await _quotations.UpdateStatusAsync(overdueSource.Id, QuotationStatus.Sent);
        await _quotations.UpdateStatusAsync(overdueSource.Id, QuotationStatus.Approved);
        var overdue = await _documents.CreateInvoiceAsync(overdueSource.Id);
        var d = (await _documents.GetDetailAsync(overdue))!.Document;
        await _documents.SaveDraftAsync(new DocumentDraftEdit(d.Id, DateTime.Today.AddDays(-60), DateTime.Today.AddDays(-30), d.Reference, d.Notes,
            d.ShippingFee, d.OtherFees, d.Items.ToDictionary(i => i.Id, i => i.Quantity)));
        await _documents.IssueAsync(overdue);

        var summary = InvoiceSummary.From(await _documents.GetAllAsync());
        Assert.Equal(3, summary.Invoices);      // paid, unpaid, overdue. Not the draft, not the voided one
        Assert.Equal(1, summary.Paid);
        Assert.Equal(1, summary.Unpaid);
        Assert.Equal(1, summary.Overdue);
        var expected = (await _documents.GetAllAsync()).Where(x => x.Document is { Type: DocumentType.Invoice, Status: DocumentStatus.Issued })
            .Sum(x => x.Document.GrandTotal);
        Assert.Equal(expected, summary.TotalInvoiced);
        Assert.NotNull(quotations);
        Assert.NotEqual(0, draftOnly);
    }

    [Fact]
    public void InvoiceSummary_OfNothing_IsAllZero() =>
        Assert.Equal(new InvoiceSummary(0, 0, 0, 0, 0m), InvoiceSummary.From([]));

    // ---- printing

    [Fact]
    public async Task PrintingAQuotationFromTheList_SendsItsPdfToThePrinter()
    {
        var q = await ApprovedAsync();
        var dialogs = new FakeDialogs();
        var vm = new DashboardViewModel(_quotations, new SettingsRepository(_factory, TestAccess.Admin),
            new NavigationService(new ServiceCollection().BuildServiceProvider()), dialogs, null!, new PdfExportService());
        await vm.OnNavigatedToAsync(null);

        await vm.PrintQuotationCommand.ExecuteAsync(vm.Quotations.First(x => x.Id == q.Id));

        var printed = Assert.Single(dialogs.Printed);
        Assert.EndsWith(".pdf", printed);
        Assert.StartsWith("%PDF-", System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(printed).AsSpan(0, 5)));
        Assert.Empty(dialogs.Infos);
        Assert.Empty(dialogs.Errors);
    }

    [Fact]
    public async Task IfThePdfViewerCannotPrint_ThePersonIsToldWhatHappenedInstead()
    {
        var q = await ApprovedAsync();
        var dialogs = new FakeDialogs { PrintWorks = false };
        var vm = new DashboardViewModel(_quotations, new SettingsRepository(_factory, TestAccess.Admin),
            new NavigationService(new ServiceCollection().BuildServiceProvider()), dialogs, null!, new PdfExportService());
        await vm.OnNavigatedToAsync(null);

        await vm.PrintQuotationCommand.ExecuteAsync(vm.Quotations.First(x => x.Id == q.Id));

        var info = Assert.Single(dialogs.Infos);
        Assert.Equal("Document opened", info.Title);
        Assert.Contains("Ctrl+P", info.Message);
    }

    [Fact]
    public async Task TheInvoiceList_CanDownloadAndPrintAnyDocumentWithoutOpeningIt()
    {
        var q = await ApprovedAsync();
        var invoiceId = await _documents.CreateInvoiceAsync(q.Id);
        await _documents.IssueAsync(invoiceId);

        var dialogs = new FakeDialogs { NextSavePath = Path.Combine(_dir, "invoice.pdf") };
        var vm = new DocumentsViewModel(_documents, new SettingsRepository(_factory, TestAccess.Admin),
            new NavigationService(new ServiceCollection().BuildServiceProvider()), dialogs, new PdfExportService());
        await vm.OnNavigatedToAsync(null);
        var invoice = vm.Documents.Single(d => d.Id == invoiceId);
        Assert.Equal(1, vm.Summary.Invoices);

        await vm.DownloadPdfCommand.ExecuteAsync(invoice);
        Assert.StartsWith("%PDF-", System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(dialogs.NextSavePath!).AsSpan(0, 5)));

        await vm.PrintCommand.ExecuteAsync(invoice);
        Assert.Single(dialogs.Printed);
        Assert.Empty(dialogs.Errors);

        dialogs.NextSavePath = null;   // cancelling the save dialog does nothing and is not an error
        await vm.DownloadPdfCommand.ExecuteAsync(invoice);
        Assert.Empty(dialogs.Errors);
    }
}

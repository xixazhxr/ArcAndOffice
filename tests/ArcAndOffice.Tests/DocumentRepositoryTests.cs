using System.IO;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ArcAndOffice.Data;
using ArcAndOffice.Data.Repositories;
using ArcAndOffice.Models;
using ArcAndOffice.Services;

namespace ArcAndOffice.Tests;

/// <summary>The rules for invoices, delivery orders, receipts and credit notes, against a real SQLite file.</summary>
public sealed class DocumentRepositoryTests : IAsyncLifetime
{
    private static readonly int Year = DateTime.Today.Year;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "arcandoffice-document-tests", Guid.NewGuid().ToString("N"));
    private readonly CalculationService _calc = new();
    private IDbContextFactory<AppDbContext> _factory = null!;
    private DocumentRepository _docs = null!;
    private QuotationRepository _quotations = null!;

    private PooledDbContextFactory<AppDbContext> Open(string file) => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseSqlite($"Data Source={Path.Combine(_dir, file)};Pooling=False").Options);

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_dir);
        _factory = Open("test.db");
        await new DbInitializer(_factory, _calc, seedDemoData: true).InitializeAsync();
        _docs = new DocumentRepository(_factory, _calc, TestAccess.Admin);
        _quotations = new QuotationRepository(_factory, TestAccess.Admin);
    }

    public Task DisposeAsync()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
        return Task.CompletedTask;
    }

    private async Task<Quotation> ApprovedAsync() =>
        (await _quotations.GetByIdAsync((await _quotations.GetAllAsync()).First(q => q.Status == QuotationStatus.Approved).Id))!;

    private async Task<int> IssuedInvoiceAsync(int? quotationId = null)
    {
        var id = await _docs.CreateInvoiceAsync(quotationId ?? (await ApprovedAsync()).Id);
        await _docs.IssueAsync(id);
        return id;
    }

    private async Task<DocumentDetail> DetailAsync(int id) => (await _docs.GetDetailAsync(id))!;

    private async Task SetAsync(int draftId, Func<BusinessDocumentItem, decimal> quantity, decimal? shipping = null, decimal? other = null)
    {
        var d = (await DetailAsync(draftId)).Document;
        await _docs.SaveDraftAsync(new DocumentDraftEdit(d.Id, d.IssueDate, d.DueDate, d.Reference, d.Notes,
            shipping ?? d.ShippingFee, other ?? d.OtherFees, d.Items.ToDictionary(i => i.Id, quantity)));
    }

    private static Task<DocumentRuleException> Refused(Func<Task> action) => Assert.ThrowsAsync<DocumentRuleException>(action);

    [Fact]
    public async Task Invoice_MatchesTheApprovedQuotation()
    {
        var q = await ApprovedAsync();
        var id = await _docs.CreateInvoiceAsync(q.Id);
        var draft = await DetailAsync(id);
        Assert.Null(draft.Document.Number);
        Assert.Equal(DocumentState.Draft, draft.Summary.State);

        Assert.Equal($"INV-{Year}-0001", await _docs.IssueAsync(id));
        var invoice = await DetailAsync(id);
        Assert.Equal(q.GrandTotal, invoice.Document.GrandTotal);
        Assert.Equal(q.TaxAmount, invoice.Document.TaxLines.Sum(t => t.TaxAmount));
        Assert.Equal(q.Items.Count, invoice.Document.Items.Count);
        Assert.Equal(q.QuotationNumber, invoice.Summary.SourceNumber);
        Assert.Equal(DocumentState.Unpaid, invoice.Summary.State);
    }

    [Fact]
    public async Task OnlyApprovedQuotationsCanBeInvoiced()
    {
        foreach (var q in (await _quotations.GetAllAsync()).Where(q => q.Status != QuotationStatus.Approved))
            await Refused(() => _docs.CreateInvoiceAsync(q.Id));
    }

    [Fact]
    public async Task QuotationFamily_IsBilledOnce_UntilTheInvoiceIsVoided()
    {
        var q = await ApprovedAsync();
        var draft = await _docs.CreateInvoiceAsync(q.Id);
        Assert.Equal(draft, await _docs.CreateInvoiceAsync(q.Id)); // reopens the draft

        var (number, revision, root) = await _quotations.GenerateRevisionNumberAsync(q.Id);
        var copy = (await _quotations.GetByIdAsync(q.Id))!;
        (copy.Id, copy.QuotationNumber, copy.RevisionNumber, copy.ParentQuotationId) = (0, number, revision, root);
        var revised = await _quotations.SaveAsync(copy);

        await Refused(() => _docs.CreateInvoiceAsync(revised.Id));
        await _docs.IssueAsync(draft);
        await Refused(() => _docs.CreateInvoiceAsync(q.Id));
        await Refused(() => _docs.CreateInvoiceAsync(revised.Id));

        await _docs.VoidAsync(draft, "Wrong revision");
        await _docs.CreateInvoiceAsync(revised.Id);
        await Refused(() => _docs.CreateInvoiceAsync(q.Id)); // and the other way round
    }

    [Fact]
    public async Task InvoicedQuotation_CannotBeDeleted()
    {
        var q = await ApprovedAsync();
        await _docs.CreateInvoiceAsync(q.Id);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _quotations.DeleteAsync(q.Id));
        Assert.NotNull(await _quotations.GetByIdAsync(q.Id));
    }

    [Fact]
    public async Task PartialDeliveries_StopAtTheInvoicedQuantity()
    {
        var invoice = await IssuedInvoiceAsync();
        var first = await _docs.CreateDeliveryOrderAsync(invoice);
        await SetAsync(first, i => i.SortOrder == 0 ? 4 : 0);
        Assert.Equal($"DO-{Year}-0001", await _docs.IssueAsync(first));
        Assert.Single((await DetailAsync(first)).Document.Items); // zero lines are dropped

        var second = await _docs.CreateDeliveryOrderAsync(invoice);
        var lines = await DetailAsync(second);
        Assert.Equal(6m, lines.Document.Items.Single(i => i.SortOrder == 0).Quantity);
        await Refused(() => SetAsync(second, i => i.SortOrder == 0 ? 7 : 0));
        await Refused(() => SetAsync(second, _ => -1));
        await SetAsync(second, _ => 0);
        await Refused(() => _docs.IssueAsync(second)); // nothing on it

        await SetAsync(second, i => lines.Remaining[i.Id]);
        await _docs.IssueAsync(second);
        await Refused(() => _docs.CreateDeliveryOrderAsync(invoice)); // all delivered

        await _docs.VoidAsync(first, "Not delivered");
        Assert.Equal(4m, (await DetailAsync(await _docs.CreateDeliveryOrderAsync(invoice))).Document.Items.Single().Quantity);
    }

    [Fact]
    public async Task Payments_ReduceTheBalance_AndCannotExceedIt()
    {
        var invoice = await IssuedInvoiceAsync();
        var total = (await DetailAsync(invoice)).Summary.Balance;

        var receipt = await _docs.RecordPaymentAsync(invoice, 100.10m, DateTime.Today, "DuitNow", "REF1");
        Assert.Equal($"OR-{Year}-0001", (await DetailAsync(receipt)).Document.Number);
        var part = (await DetailAsync(invoice)).Summary;
        Assert.Equal((total - 100.10m, DocumentState.PartlyPaid), (part.Balance, part.State));

        await Refused(() => _docs.RecordPaymentAsync(invoice, total - 100.09m, DateTime.Today, null, null));
        await Refused(() => _docs.RecordPaymentAsync(invoice, 0, DateTime.Today, null, null));
        await _docs.RecordPaymentAsync(invoice, total - 100.10m, DateTime.Today, null, null);
        Assert.Equal(DocumentState.Paid, (await DetailAsync(invoice)).Summary.State);

        await _docs.VoidAsync(receipt, "Bounced");
        Assert.Equal(100.10m, (await DetailAsync(invoice)).Summary.Balance);
    }

    [Fact]
    public async Task IssuedDocuments_AreLocked_AndVoidedInOrder()
    {
        var invoice = await IssuedInvoiceAsync();
        await Refused(() => SetAsync(invoice, i => i.Quantity));
        await Refused(() => _docs.IssueAsync(invoice));
        await Refused(() => _docs.DeleteDraftAsync(invoice));
        await Refused(() => _docs.VoidAsync(invoice, " "));

        var delivery = await _docs.CreateDeliveryOrderAsync(invoice);
        await Refused(() => _docs.VoidAsync(invoice, "x")); // open draft
        await _docs.IssueAsync(delivery);
        await Refused(() => _docs.VoidAsync(invoice, "x"));
        await _docs.VoidAsync(delivery, "x");
        await _docs.VoidAsync(invoice, "Duplicate");

        var voided = await DetailAsync(invoice);
        Assert.Equal((DocumentState.Voided, "Duplicate", 0m), (voided.Summary.State, voided.Document.VoidReason, voided.Summary.Balance));
        await Refused(() => _docs.VoidAsync(invoice, "again"));
        await Refused(() => _docs.RecordPaymentAsync(invoice, 1, DateTime.Today, null, null));
        await Refused(() => _docs.CreateCreditNoteAsync(invoice));
    }

    [Fact]
    public async Task Numbers_HaveNoGaps_AreNotReused_AndRestartEachYear()
    {
        var q = await ApprovedAsync();
        await _docs.DeleteDraftAsync(await _docs.CreateInvoiceAsync(q.Id));

        var first = await IssuedInvoiceAsync(q.Id);
        Assert.Equal($"INV-{Year}-0001", (await DetailAsync(first)).Document.Number);
        await _docs.VoidAsync(first, "x");

        var second = await IssuedInvoiceAsync(q.Id);
        Assert.Equal($"INV-{Year}-0002", (await DetailAsync(second)).Document.Number);
        await _docs.VoidAsync(second, "x");

        var next = await _docs.CreateInvoiceAsync(q.Id);
        await _docs.SaveDraftAsync(new DocumentDraftEdit(next, new DateTime(Year + 1, 1, 1), new DateTime(Year + 1, 2, 1),
            null, null, 0, 0, new Dictionary<int, decimal>()));
        Assert.Equal($"INV-{Year + 1}-0001", await _docs.IssueAsync(next));
    }

    /// <summary>However an invoice is split into credit notes, crediting all of it must equal it to the sen.</summary>
    [Fact]
    public async Task PartialCredits_AddUpToTheInvoiceExactly()
    {
        var random = new Random(20261230);
        for (var round = 0; round < 25; round++)
        {
            var q = RandomQuotation(random, round);
            var saved = await _quotations.SaveAsync(q);
            var invoiceId = await IssuedInvoiceAsync(saved.Id);
            var credits = new List<int>();

            for (var part = 0; part < 3; part++)
            {
                var id = await _docs.CreateCreditNoteAsync(invoiceId);
                var remaining = (await DetailAsync(id)).Remaining;
                if (part < 2)
                    await SetAsync(id, i => Math.Floor(remaining[i.Id] * random.Next(1, 8) / 10m * 100) / 100, shipping: part, other: 0);
                await _docs.IssueAsync(id);
                credits.Add(id);
            }

            var invoice = await DetailAsync(invoiceId);
            var notes = new List<BusinessDocument>();
            foreach (var id in credits) notes.Add((await DetailAsync(id)).Document);

            Assert.Equal(invoice.Document.GrandTotal, notes.Sum(n => n.GrandTotal));
            Assert.Equal(invoice.Document.DiscountAmount, notes.Sum(n => n.DiscountAmount));
            Assert.Equal(invoice.Document.TaxAmount, notes.Sum(n => n.TaxAmount));
            foreach (var tax in invoice.Document.TaxLines)
                Assert.Equal((tax.TaxableAmount, tax.TaxAmount), (
                    notes.SelectMany(n => n.TaxLines).Where(t => t.Rate == tax.Rate).Sum(t => t.TaxableAmount),
                    notes.SelectMany(n => n.TaxLines).Where(t => t.Rate == tax.Rate).Sum(t => t.TaxAmount)));
            foreach (var n in notes) // each note adds up by itself
            {
                Assert.Equal(n.Subtotal, n.Items.Sum(i => i.LineTotal));
                Assert.Equal(n.GrandTotal, n.Subtotal - n.DiscountAmount + n.TaxAmount + n.ShippingFee + n.OtherFees);
                Assert.Equal(n.TaxAmount, n.TaxLines.Sum(t => t.TaxAmount));
            }
            Assert.Equal(0m, invoice.Summary.Balance);
            await Refused(() => _docs.CreateCreditNoteAsync(invoiceId));
        }
    }

    private Quotation RandomQuotation(Random random, int n)
    {
        var rates = new[] { 0m, 6m, 8m, 10m };
        var q = new Quotation
        {
            QuotationNumber = $"RND-{n}", Status = QuotationStatus.Approved, ClientCompanyName = "Random",
            DiscountType = (DiscountType)random.Next(2), DiscountValue = random.Next(0, 3000) / 100m,
            ShippingFee = 2 + random.Next(0, 5000) / 100m, OtherFees = random.Next(0, 2000) / 100m,
            ChargesTaxRate = rates[random.Next(4)]
        };
        for (var i = 0; i < random.Next(1, 6); i++)
        {
            var item = new QuotationItem
            {
                SortOrder = i, ItemName = $"Item {i}", Quantity = random.Next(1, 2000) / 100m + 1, UnitPrice = random.Next(100, 99999) / 100m,
                DiscountType = (DiscountType)random.Next(2), DiscountValue = random.Next(0, 1500) / 100m, TaxRate = rates[random.Next(4)]
            };
            item.LineTotal = _calc.CalculateLineTotal(item.Quantity, item.UnitPrice, item.DiscountType, item.DiscountValue);
            q.Items.Add(item);
        }
        var t = _calc.CalculateTotals(q);
        (q.Subtotal, q.DiscountAmount, q.TaxAmount, q.GrandTotal) = (t.Subtotal, t.DiscountAmount, t.TaxAmount, t.GrandTotal);
        return q;
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(30, 1)]
    [InlineData(31, 2)]
    [InlineData(60, 2)]
    [InlineData(61, 3)]
    [InlineData(90, 3)]
    [InlineData(91, 4)]
    public void Aging_PutsEachBalanceInTheRightBucket(int daysOverdue, int bucket)
    {
        var invoice = new BusinessDocument
        {
            Type = DocumentType.Invoice, Status = DocumentStatus.Issued, GrandTotal = 100, DueDate = DateTime.Today.AddDays(-daysOverdue)
        };
        var a = ReceivablesAging.From([new DocumentSummary(invoice, null, 30, 20)]);
        var buckets = new[] { a.Current, a.Days1To30, a.Days31To60, a.Days61To90, a.Over90 };
        Assert.Equal(50m, buckets[bucket]);
        Assert.Equal(50m, a.Total);
    }

    [Fact]
    public async Task Upgrade_KeepsQuotations_AndFillsTheNewSettings()
    {
        var old = Open("old.db");
        await using (var db = await old.CreateDbContextAsync())
        {
            await db.GetService<IMigrator>().MigrateAsync("20261214080841_PerLineTax");
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO CompanySettings (Id, CompanyName, DefaultTaxRate, TaxLabel, CurrencySymbol, QuotationPrefix, DefaultValidityDays)
                VALUES (1, 'Old Co', '8.0', 'SST', 'RM', 'QT', 30);
                INSERT INTO Quotations (Id, QuotationNumber, RevisionNumber, IssueDate, ValidityDays, ExpiryDate, Status, ClientCompanyName,
                    DiscountType, DiscountValue, TaxRate, ShippingFee, OtherFees, ChargesTaxRate, Subtotal, DiscountAmount, TaxAmount, GrandTotal, CreatedAt, UpdatedAt)
                VALUES (1, 'QT-2026-0001', 0, '2026-11-01', 30, '2026-12-01', 'Approved', 'Client',
                    'Percentage', '0.0', '8.0', '0.0', '0.0', '0.0', '100.0', '0.0', '8.0', '108.0', '2026-11-01', '2026-11-01');
                INSERT INTO QuotationItems (QuotationId, SortOrder, ItemName, Quantity, Unit, UnitPrice, DiscountType, DiscountValue, TaxRate, LineTotal)
                VALUES (1, 0, 'A', '1.0', 'pcs', '100.0', 'Percentage', '0.0', '8.0', '100.0');
                """);
            await db.Database.MigrateAsync();
        }

        Assert.Equal(108m, (await new QuotationRepository(old, TestAccess.Admin).GetByIdAsync(1))!.GrandTotal);
        var s = await new SettingsRepository(old, TestAccess.Admin).GetAsync();
        Assert.Equal(("INV", "DO", "OR", "CN", 30), (s.InvoicePrefix, s.DeliveryOrderPrefix, s.ReceiptPrefix, s.CreditNotePrefix, s.DefaultPaymentTermDays));
        var docs = new DocumentRepository(old, _calc, TestAccess.Admin);
        var invoice = await docs.CreateInvoiceAsync(1);
        await docs.IssueAsync(invoice);
        Assert.Equal(108m, (await docs.GetDetailAsync(invoice))!.Summary.Balance);
    }
}

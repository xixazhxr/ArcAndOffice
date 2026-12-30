using System.IO;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using QuestPDF.Infrastructure;
using ArcAndOffice.Data;
using ArcAndOffice.Data.Repositories;
using ArcAndOffice.Models;
using ArcAndOffice.Services;

namespace ArcAndOffice.Tests;

/// <summary>Integration tests against a throw-away SQLite file using the real migrations.</summary>
public sealed class DataAndPdfTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "arcandoffice-tests", Guid.NewGuid().ToString("N"));
    private IDbContextFactory<AppDbContext> _factory = null!;
    private readonly CalculationService _calc = new();

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_dir);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_dir, "test.db")};Pooling=False")
            .Options;
        _factory = new PooledDbContextFactory<AppDbContext>(options);
        await new DbInitializer(_factory, _calc, seedDemoData: true).InitializeAsync();
    }

    public Task DisposeAsync()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Initializer_SeedsSampleData()
    {
        await using var db = await _factory.CreateDbContextAsync();
        Assert.Equal(1, await db.CompanySettings.CountAsync());
        Assert.True(await db.Customers.CountAsync() >= 4);
        Assert.True(await db.CatalogItems.CountAsync() >= 5);
        Assert.Equal(5, await db.Quotations.CountAsync());
        Assert.True(await db.TermsTemplates.AnyAsync());
    }

    [Fact]
    public async Task NextNumber_FollowsPrefixYearSequence()
    {
        var repo = new QuotationRepository(_factory, TestAccess.Admin);
        var year = DateTime.Today.Year;
        Assert.Equal($"QT-{year}-0006", await repo.GenerateNextNumberAsync("QT", DateTime.Today));
        Assert.Equal($"INV-{year}-0001", await repo.GenerateNextNumberAsync("INV", DateTime.Today));
    }

    [Fact]
    public async Task Revisions_AreNumberedPerFamily()
    {
        var repo = new QuotationRepository(_factory, TestAccess.Admin);
        var original = (await repo.GetAllAsync()).Single(q => q.QuotationNumber.EndsWith("-0001"));

        var (number1, rev1, root1) = await repo.GenerateRevisionNumberAsync(original.Id);
        Assert.Equal($"{original.QuotationNumber}-R1", number1);
        Assert.Equal(1, rev1);
        Assert.Equal(original.Id, root1);

        var full = (await repo.GetByIdAsync(original.Id))!;
        full.Id = 0;
        full.QuotationNumber = number1;
        full.RevisionNumber = rev1;
        full.ParentQuotationId = root1;
        var saved = await repo.SaveAsync(full);

        // Revising the revision continues the same family: -R2.
        var (number2, rev2, _) = await repo.GenerateRevisionNumberAsync(saved.Id);
        Assert.Equal($"{original.QuotationNumber}-R2", number2);
        Assert.Equal(2, rev2);
    }

    [Fact]
    public async Task Save_UpdatesItemsAndTotals()
    {
        var repo = new QuotationRepository(_factory, TestAccess.Admin);
        var q = (await repo.GetByIdAsync((await repo.GetAllAsync()).First(x => x.Status == QuotationStatus.Draft).Id))!;
        var originalCount = q.Items.Count;

        q.Items.Add(new QuotationItem { ItemName = "Extra", Quantity = 2, UnitPrice = 10, LineTotal = 20, SortOrder = 99 });
        q.Notes = "updated";
        await repo.SaveAsync(q);

        var reloaded = (await repo.GetByIdAsync(q.Id))!;
        Assert.Equal(originalCount + 1, reloaded.Items.Count);
        Assert.Equal("updated", reloaded.Notes);
        Assert.Equal("Extra", reloaded.Items.Last().ItemName);
    }

    [Fact]
    public async Task IssuedQuotation_ContentIsLocked_ButStatusCanMoveOn()
    {
        var repo = new QuotationRepository(_factory, TestAccess.Admin);
        var sent = (await repo.GetAllAsync()).First(q => q.Status == QuotationStatus.Sent);
        var before = (await repo.GetByIdAsync(sent.Id))!;

        var edited = (await repo.GetByIdAsync(sent.Id))!;
        edited.Notes = "sneaky change";
        edited.Items[0].UnitPrice = 1m;
        edited.GrandTotal = 1m;
        edited.Status = QuotationStatus.Approved;
        await repo.SaveAsync(edited);

        var after = (await repo.GetByIdAsync(sent.Id))!;
        Assert.Equal(QuotationStatus.Approved, after.Status);
        Assert.Equal(before.Notes, after.Notes);
        Assert.Equal(before.GrandTotal, after.GrandTotal);
        Assert.Equal(before.Items[0].UnitPrice, after.Items[0].UnitPrice);
    }

    [Fact]
    public async Task IssuedQuotation_CannotGoBackToDraft()
    {
        var repo = new QuotationRepository(_factory, TestAccess.Admin);
        var sent = (await repo.GetAllAsync()).First(q => q.Status == QuotationStatus.Sent);
        var q = (await repo.GetByIdAsync(sent.Id))!;
        q.Status = QuotationStatus.Draft;

        await Assert.ThrowsAsync<InvalidOperationException>(() => repo.SaveAsync(q));
        Assert.Equal(QuotationStatus.Sent, (await repo.GetByIdAsync(sent.Id))!.Status);
    }

    [Fact]
    public async Task MarkExpired_FlagsOnlyLapsedSentQuotations()
    {
        var repo = new QuotationRepository(_factory, TestAccess.Admin);
        var sent = (await repo.GetAllAsync()).First(q => q.Status == QuotationStatus.Sent);
        // Issued quotations are locked against edits, so back-date the expiry directly in the database.
        await using (var db = await _factory.CreateDbContextAsync())
            await db.Quotations.Where(q => q.Id == sent.Id)
                .ExecuteUpdateAsync(x => x.SetProperty(q => q.ExpiryDate, DateTime.Today.AddDays(-1)));

        Assert.Equal(1, await repo.MarkExpiredAsync());
        Assert.Equal(QuotationStatus.Expired, (await repo.GetByIdAsync(sent.Id))!.Status);
    }

    [Fact]
    public async Task PdfExport_ProducesValidPdf()
    {
        QuestPDF.Settings.License = LicenseType.Community;
        var repo = new QuotationRepository(_factory, TestAccess.Admin);
        var settings = await new SettingsRepository(_factory, TestAccess.Admin).GetAsync();
        var q = (await repo.GetByIdAsync((await repo.GetAllAsync()).First().Id))!;
        q.Notes = "Delivery to the main office.";

        var path = Path.Combine(_dir, "out.pdf");
        new PdfExportService().Export(q, settings, path);

        var bytes = await File.ReadAllBytesAsync(path);
        Assert.True(bytes.Length > 5_000);
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
    }
}

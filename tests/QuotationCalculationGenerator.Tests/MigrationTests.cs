using System.IO;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using QuotationCalculationGenerator.Data;
using QuotationCalculationGenerator.Data.Repositories;
using QuotationCalculationGenerator.Services;

namespace QuotationCalculationGenerator.Tests;

/// <summary>Upgrading a database made before per-line tax must not change any existing quotation's totals.</summary>
public sealed class MigrationTests : IDisposable
{
    private const string BeforePerLineTax = "20261116153914_SetCurrencyToRinggit";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "qcg-migration-tests", Guid.NewGuid().ToString("N"));

    public MigrationTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public async Task PerLineTax_BackfillsLineRates_AndKeepsTotals()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_dir, "old.db")};Pooling=False")
            .Options;
        var factory = new PooledDbContextFactory<AppDbContext>(options);

        // A database as the previous version left it: one 7% quotation of 1000 + 500, 10% discount, 50 shipping.
        // Old formula: net 1350, tax 94.50, grand 1494.50.
        await using (var db = await factory.CreateDbContextAsync())
        {
            await db.GetService<IMigrator>().MigrateAsync(BeforePerLineTax);
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO CompanySettings (Id, CompanyName, DefaultTaxRate, CurrencySymbol, QuotationPrefix, DefaultValidityDays)
                VALUES (1, 'Old Co', '7.0', 'RM', 'QT', 30);
                INSERT INTO CatalogItems (Id, Code, Name, Unit, UnitPrice, CostPrice, IsActive)
                VALUES (1, 'X', 'Widget', 'pcs', '10.0', '5.0', 1);
                INSERT INTO Quotations (Id, QuotationNumber, RevisionNumber, IssueDate, ValidityDays, ExpiryDate, Status,
                    ClientCompanyName, DiscountType, DiscountValue, TaxRate, ShippingFee, OtherFees,
                    Subtotal, DiscountAmount, TaxAmount, GrandTotal, CreatedAt, UpdatedAt)
                VALUES (1, 'QT-2026-0001', 0, '2026-11-01', 30, '2026-12-01', 'Sent',
                    'Client', 'Percentage', '10.0', '7.0', '50.0', '0.0',
                    '1500.0', '150.0', '94.5', '1494.5', '2026-11-01', '2026-11-01');
                INSERT INTO QuotationItems (QuotationId, SortOrder, ItemName, Quantity, Unit, UnitPrice, DiscountType, DiscountValue, LineTotal)
                VALUES (1, 0, 'A', '1.0', 'pcs', '1000.0', 'Percentage', '0.0', '1000.0'),
                       (1, 1, 'B', '1.0', 'pcs', '500.0', 'Percentage', '0.0', '500.0');
                """);
        }

        await using (var db = await factory.CreateDbContextAsync())
            await db.Database.MigrateAsync();

        var q = (await new QuotationRepository(factory).GetByIdAsync(1))!;
        Assert.All(q.Items, i => Assert.Equal(7m, i.TaxRate));
        Assert.Equal(0m, q.ChargesTaxRate);

        var recalculated = new CalculationService().CalculateTotals(q);
        Assert.Equal(q.TaxAmount, recalculated.TaxAmount);
        Assert.Equal(q.GrandTotal, recalculated.GrandTotal);
        Assert.Equal(1494.50m, recalculated.GrandTotal);

        await using (var db = await factory.CreateDbContextAsync())
        {
            Assert.Equal(7m, (await db.CatalogItems.SingleAsync()).TaxRate);
            Assert.Equal("SST", (await db.CompanySettings.SingleAsync()).TaxLabel);
        }
    }
}

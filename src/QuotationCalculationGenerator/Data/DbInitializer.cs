using Microsoft.EntityFrameworkCore;
using QuotationCalculationGenerator.Models;
using QuotationCalculationGenerator.Services;

namespace QuotationCalculationGenerator.Data;

/// <summary>Applies pending migrations and seeds sample data on first run.</summary>
public class DbInitializer
{
    private readonly IDbContextFactory<AppDbContext> _factory;
    private readonly ICalculationService _calc;

    public DbInitializer(IDbContextFactory<AppDbContext> factory, ICalculationService calc)
    {
        _factory = factory;
        _calc = calc;
    }

    public async Task InitializeAsync()
    {
        await using var db = await _factory.CreateDbContextAsync();
        await db.Database.MigrateAsync();

        if (!await db.CompanySettings.AnyAsync())
        {
            db.CompanySettings.Add(new CompanySettings
            {
                CompanyName = "Acme Solutions Co., Ltd.",
                Address = "123 Business Park, Suite 400\nMetro City, 10110",
                Phone = "+1 (555) 010-2000",
                Email = "sales@acme-solutions.example",
                Website = "www.acme-solutions.example",
                TaxId = "TAX-0105559999999",
                BankAccountDetails = "Bank: First National Bank\nAccount Name: Acme Solutions Co., Ltd.\nAccount No: 123-4-56789-0\nSWIFT: FNBKUS33",
                DefaultTaxRate = 8m,
                TaxLabel = CompanySettings.DefaultTaxLabel,
                CurrencySymbol = CompanySettings.DefaultCurrencySymbol,
                QuotationPrefix = "QT",
                DefaultValidityDays = 30,
                DefaultTerms = StandardTerms
            });
        }

        if (!await db.TermsTemplates.AnyAsync())
        {
            db.TermsTemplates.AddRange(
                new TermsTemplate { Name = "Standard Terms", Content = StandardTerms },
                new TermsTemplate
                {
                    Name = "Services / Project Work",
                    Content = "1. 50% deposit required before project kick-off; balance due on delivery.\n" +
                              "2. Scope changes will be quoted separately.\n" +
                              "3. Includes 30 days of post-delivery support.\n" +
                              "4. Prices exclude travel expenses unless stated."
                },
                new TermsTemplate
                {
                    Name = "Hardware Supply",
                    Content = "1. Delivery within 7-14 business days after PO confirmation.\n" +
                              "2. Manufacturer warranty applies (12 months unless stated).\n" +
                              "3. Goods remain our property until paid in full.\n" +
                              "4. Payment due within 30 days of invoice date."
                });
        }

        if (!await db.Customers.AnyAsync())
        {
            db.Customers.AddRange(
                new Customer { CompanyName = "Globex Corporation", ContactPerson = "Hank Scorpio", Email = "procurement@globex.example", Phone = "+1 555 0101", Address = "1 Globex Way\nCypress Creek", TaxId = "GLX-778899" },
                new Customer { CompanyName = "Initech LLC", ContactPerson = "Bill Lumbergh", Email = "bill@initech.example", Phone = "+1 555 0102", Address = "4120 Freidrich Ln\nAustin, TX", TaxId = "INT-112233" },
                new Customer { CompanyName = "Umbrella Health Group", ContactPerson = "Alice Abernathy", Email = "purchasing@umbrella.example", Phone = "+1 555 0103", Address = "88 Raccoon Ave\nRaccoon City", TaxId = "UMB-445566" },
                new Customer { CompanyName = "Stark Industrial", ContactPerson = "Pepper Potts", Email = "orders@stark.example", Phone = "+1 555 0104", Address = "200 Park Avenue\nNew York, NY", TaxId = "STK-998877" });
        }

        if (!await db.CatalogItems.AnyAsync())
        {
            db.CatalogItems.AddRange(
                new CatalogItem { Code = "HW-LAP-01", Name = "Business Laptop 14in", Description = "Intel Core Ultra 7, 32GB RAM, 1TB SSD", Unit = "unit", UnitPrice = 1450m, CostPrice = 1180m, TaxRate = 0m },
                new CatalogItem { Code = "HW-MON-27", Name = "27in 4K Monitor", Description = "IPS, USB-C 90W, height adjustable", Unit = "unit", UnitPrice = 420m, CostPrice = 310m, TaxRate = 0m },
                new CatalogItem { Code = "HW-DOCK", Name = "USB-C Docking Station", Description = "Dual display, 100W PD", Unit = "unit", UnitPrice = 189m, CostPrice = 120m, TaxRate = 0m },
                new CatalogItem { Code = "SV-CONS", Name = "IT Consulting", Description = "Senior consultant", Unit = "day", UnitPrice = 950m, CostPrice = 500m, TaxRate = 8m },
                new CatalogItem { Code = "SV-INST", Name = "On-site Installation", Description = "Setup, imaging and configuration", Unit = "hour", UnitPrice = 85m, CostPrice = 40m, TaxRate = 8m },
                new CatalogItem { Code = "SV-SUP", Name = "Managed Support Plan", Description = "Helpdesk and monitoring", Unit = "month", UnitPrice = 650m, CostPrice = 300m, TaxRate = 8m },
                new CatalogItem { Code = "SW-OFFICE", Name = "Office Suite License", Description = "Annual subscription per user", Unit = "user/yr", UnitPrice = 264m, CostPrice = 220m, TaxRate = 8m });
        }

        await db.SaveChangesAsync();

        if (!await db.Quotations.AnyAsync())
        {
            await SeedQuotationsAsync(db);
        }
    }

    private async Task SeedQuotationsAsync(AppDbContext db)
    {
        var settings = await db.CompanySettings.FirstAsync();
        var customers = await db.Customers.OrderBy(c => c.Id).ToListAsync();
        var catalog = await db.CatalogItems.OrderBy(c => c.Id).ToListAsync();
        var year = DateTime.Today.Year;

        var specs = new (int Customer, QuotationStatus Status, int DaysAgo, (int Item, decimal Qty, decimal Disc)[] Lines)[]
        {
            (0, QuotationStatus.Approved, 40, new[] { (0, 10m, 5m), (1, 10m, 0m), (4, 16m, 0m) }),
            (1, QuotationStatus.Sent, 12, new[] { (6, 25m, 0m), (5, 12m, 10m) }),
            (2, QuotationStatus.Draft, 2, new[] { (3, 5m, 0m), (4, 8m, 0m) }),
            (3, QuotationStatus.Rejected, 25, new[] { (0, 4m, 0m), (2, 4m, 0m) }),
            (0, QuotationStatus.Sent, 5, new[] { (5, 12m, 0m), (6, 40m, 5m) }),
        };

        var seq = 1;
        foreach (var spec in specs)
        {
            var customer = customers[spec.Customer];
            var issue = DateTime.Today.AddDays(-spec.DaysAgo);
            var q = new Quotation
            {
                QuotationNumber = $"{settings.QuotationPrefix}-{year}-{seq++:D4}",
                IssueDate = issue,
                ValidityDays = settings.DefaultValidityDays,
                ExpiryDate = issue.AddDays(settings.DefaultValidityDays),
                Status = spec.Status,
                CustomerId = customer.Id,
                ClientCompanyName = customer.CompanyName,
                ClientContactPerson = customer.ContactPerson,
                ClientEmail = customer.Email,
                ClientPhone = customer.Phone,
                ClientAddress = customer.Address,
                ClientTaxId = customer.TaxId,
                TaxRate = settings.DefaultTaxRate,
                ShippingFee = 50m,
                TermsAndConditions = settings.DefaultTerms,
                CreatedAt = issue,
                UpdatedAt = issue
            };

            var order = 0;
            foreach (var (itemIdx, qty, disc) in spec.Lines)
            {
                var c = catalog[itemIdx];
                q.Items.Add(new QuotationItem
                {
                    SortOrder = order++,
                    CatalogItemId = c.Id,
                    ItemName = c.Name,
                    Description = c.Description,
                    Unit = c.Unit,
                    Quantity = qty,
                    UnitPrice = c.UnitPrice,
                    DiscountType = DiscountType.Percentage,
                    DiscountValue = disc,
                    TaxRate = c.TaxRate,
                    LineTotal = _calc.CalculateLineTotal(qty, c.UnitPrice, DiscountType.Percentage, disc)
                });
            }

            var totals = _calc.CalculateTotals(q);
            q.Subtotal = totals.Subtotal;
            q.DiscountAmount = totals.DiscountAmount;
            q.TaxAmount = totals.TaxAmount;
            q.GrandTotal = totals.GrandTotal;
            db.Quotations.Add(q);
        }

        await db.SaveChangesAsync();
    }

    private const string StandardTerms =
        "1. Prices are quoted in the currency shown and are valid until the expiry date.\n" +
        "2. Payment terms: 30 days from invoice date.\n" +
        "3. Delivery lead time will be confirmed upon order.\n" +
        "4. This quotation is subject to our standard terms of sale.";
}

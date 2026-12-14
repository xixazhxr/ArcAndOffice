using QuotationCalculationGenerator.Models;
using QuotationCalculationGenerator.Services;

namespace QuotationCalculationGenerator.Tests;

public class CalculationServiceTests
{
    private readonly CalculationService _calc = new();

    [Theory]
    [InlineData(10, 1450, DiscountType.Percentage, 5, 13775)]
    [InlineData(3, 19.99, DiscountType.Percentage, 0, 59.97)]
    [InlineData(2, 100, DiscountType.Fixed, 30, 170)]
    [InlineData(2, 100, DiscountType.Fixed, 500, 0)]          // fixed discount capped at gross
    [InlineData(1, 100, DiscountType.Percentage, 150, 0)]     // percentage capped at 100%
    [InlineData(1, 100, DiscountType.Percentage, -10, 100)]   // negative discount ignored
    [InlineData(3, 33.335, DiscountType.Percentage, 0, 100.01)] // rounding half away from zero
    public void LineTotal_IsCalculatedCorrectly(decimal qty, decimal price, DiscountType type, decimal discount, decimal expected)
    {
        Assert.Equal(expected, _calc.CalculateLineTotal(qty, price, type, discount));
    }

    [Fact]
    public void Totals_ApplyDiscountThenTaxThenFees()
    {
        var totals = _calc.CalculateTotals(new[] { 1000m, 500m }, DiscountType.Percentage, 10m, 7m, 50m, 25m);

        Assert.Equal(1500m, totals.Subtotal);
        Assert.Equal(150m, totals.DiscountAmount);
        Assert.Equal(1350m, totals.TaxableAmount);
        Assert.Equal(94.50m, totals.TaxAmount);
        Assert.Equal(1350m + 94.50m + 50m + 25m, totals.GrandTotal);
    }

    [Fact]
    public void Totals_FixedOverallDiscount()
    {
        var totals = _calc.CalculateTotals(new[] { 200m }, DiscountType.Fixed, 20m, 10m, 0m, 0m);
        Assert.Equal(20m, totals.DiscountAmount);
        Assert.Equal(18m, totals.TaxAmount);
        Assert.Equal(198m, totals.GrandTotal);
    }

    [Fact]
    public void Totals_EmptyQuotation_IsZero()
    {
        var totals = _calc.CalculateTotals(Array.Empty<decimal>(), DiscountType.Percentage, 10m, 7m, 0m, 0m);
        Assert.Equal(0m, totals.GrandTotal);
    }

    [Fact]
    public void Totals_MatchSeededSampleQuotation()
    {
        // Same numbers as the seeded QT-xxxx-0001 shown in the editor.
        var lines = new[]
        {
            _calc.CalculateLineTotal(10, 1450, DiscountType.Percentage, 5),
            _calc.CalculateLineTotal(10, 420, DiscountType.Percentage, 0),
            _calc.CalculateLineTotal(16, 85, DiscountType.Percentage, 0),
        };
        var totals = _calc.CalculateTotals(lines, DiscountType.Percentage, 0, 7, 50, 0);
        Assert.Equal(19335m, totals.Subtotal);
        Assert.Equal(1353.45m, totals.TaxAmount);
        Assert.Equal(20738.45m, totals.GrandTotal);
    }

    // ---- Tax per line ------------------------------------------------------------------------------------------

    private static TaxedAmount L(decimal amount, decimal rate) => new(amount, rate);

    [Fact]
    public void MixedRates_DiscountSharedProportionally()
    {
        // 1000 @ 8% + 500 @ 0%, 10% overall discount = 150, shared 100 / 50.
        // Taxable at 8% = 1000 - 100 = 900 -> tax 72.00. Grand = 1350 + 72 = 1422.
        var t = _calc.CalculateTotals(new[] { L(1000m, 8m), L(500m, 0m) }, DiscountType.Percentage, 10m, 0m, 0m, 0m);

        Assert.Equal(1500m, t.Subtotal);
        Assert.Equal(150m, t.DiscountAmount);
        Assert.Equal(1350m, t.TaxableAmount);
        var line = Assert.Single(t.TaxBreakdown);
        Assert.Equal(new TaxLine(8m, 900m, 72m), line);
        Assert.Equal(72m, t.TaxAmount);
        Assert.Equal(1422m, t.GrandTotal);
    }

    [Fact]
    public void TwoTaxedRates_AreListedSeparately()
    {
        // 2000 @ 8% -> 160.00 ; 300 @ 6% -> 18.00 ; total tax 178.00 ; grand 2478.00
        var t = _calc.CalculateTotals(new[] { L(2000m, 8m), L(300m, 6m) }, DiscountType.Percentage, 0m, 0m, 0m, 0m);

        Assert.Equal(new[] { new TaxLine(6m, 300m, 18m), new TaxLine(8m, 2000m, 160m) }, t.TaxBreakdown);
        Assert.Equal(178m, t.TaxAmount);
        Assert.Equal(2478m, t.GrandTotal);
    }

    [Fact]
    public void ShippingAndFees_TaxedOnlyWhenAChargesRateIsSet()
    {
        // 1000 @ 8%, shipping 50, fees 25.
        var untaxed = _calc.CalculateTotals(new[] { L(1000m, 8m) }, DiscountType.Percentage, 0m, 50m, 25m, 0m);
        Assert.Equal(80m, untaxed.TaxAmount);                 // 8% of 1000
        Assert.Equal(1155m, untaxed.GrandTotal);              // 1000 + 80 + 50 + 25

        var taxed = _calc.CalculateTotals(new[] { L(1000m, 8m) }, DiscountType.Percentage, 0m, 50m, 25m, 8m);
        Assert.Equal(new TaxLine(8m, 1075m, 86m), Assert.Single(taxed.TaxBreakdown)); // 8% of 1075
        Assert.Equal(1161m, taxed.GrandTotal);
    }

    [Fact]
    public void Charges_AtTheirOwnRate_FormASeparateGroup()
    {
        // Goods exempt, delivery at 6%: 100 shipping -> 6.00 tax.
        var t = _calc.CalculateTotals(new[] { L(500m, 0m) }, DiscountType.Percentage, 0m, 100m, 0m, 6m);
        Assert.Equal(new TaxLine(6m, 100m, 6m), Assert.Single(t.TaxBreakdown));
        Assert.Equal(606m, t.GrandTotal);
    }

    [Fact]
    public void DiscountSharing_RoundsToWholeSen_AndAddsUpExactly()
    {
        // 100.00 split over three rates, fixed discount 10.00: exact shares 3.333.. each -> 3.34 / 3.33 / 3.33.
        var t = _calc.CalculateTotals(new[] { L(33.33m, 6m), L(33.33m, 8m), L(33.34m, 10m) },
            DiscountType.Fixed, 10m, 0m, 0m, 0m);

        Assert.Equal(90m, t.TaxBreakdown.Sum(x => x.TaxableAmount));
        Assert.All(t.TaxBreakdown, x => Assert.True(x.TaxableAmount >= 0));
    }

    [Fact]
    public void FullDiscount_LeavesNoTax()
    {
        var t = _calc.CalculateTotals(new[] { L(10m, 8m), L(0.01m, 6m), L(0.01m, 10m) }, DiscountType.Percentage, 100m, 0m, 0m, 0m);
        Assert.Equal(0m, t.TaxAmount);
        Assert.Equal(0m, t.GrandTotal);
    }

    [Fact]
    public void NegativeFees_AreIgnored()
    {
        var t = _calc.CalculateTotals(new[] { L(100m, 0m) }, DiscountType.Percentage, 0m, -20m, -5m, 0m);
        Assert.Equal(0m, t.ShippingFee);
        Assert.Equal(0m, t.OtherFees);
        Assert.Equal(100m, t.GrandTotal);
    }

    [Fact]
    public void QuotationOverload_UsesEachItemsRate()
    {
        var q = new Quotation
        {
            Items =
            {
                new QuotationItem { LineTotal = 1000m, TaxRate = 8m },
                new QuotationItem { LineTotal = 200m, TaxRate = 0m },
            },
            ShippingFee = 30m, ChargesTaxRate = 8m
        };
        var t = _calc.CalculateTotals(q);
        Assert.Equal(new TaxLine(8m, 1030m, 82.40m), Assert.Single(t.TaxBreakdown));
        Assert.Equal(1312.40m, t.GrandTotal); // 1200 + 82.40 + 30
    }
}

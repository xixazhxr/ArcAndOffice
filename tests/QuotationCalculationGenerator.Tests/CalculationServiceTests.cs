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
}

using QuotationCalculationGenerator.Models;

namespace QuotationCalculationGenerator.Services;

public interface ICalculationService
{
    /// <summary>Discount amount for <paramref name="amount"/>; clamped to 0..amount.</summary>
    decimal CalculateDiscount(decimal amount, DiscountType type, decimal value);

    /// <summary>(Quantity × Unit price) − item discount, rounded to 2 decimals.</summary>
    decimal CalculateLineTotal(decimal quantity, decimal unitPrice, DiscountType discountType, decimal discountValue);

    /// <summary>
    /// Subtotal = Σ line totals; Discount on subtotal; Tax on (Subtotal − Discount);
    /// Grand total = taxable + tax + shipping + other fees.
    /// </summary>
    QuotationTotals CalculateTotals(IEnumerable<decimal> lineTotals, DiscountType discountType, decimal discountValue,
        decimal taxRatePercent, decimal shippingFee, decimal otherFees);
}

public class CalculationService : ICalculationService
{
    private static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    public decimal CalculateDiscount(decimal amount, DiscountType type, decimal value)
    {
        if (amount <= 0 || value <= 0) return 0m;

        var discount = type switch
        {
            DiscountType.Percentage => amount * Math.Min(value, 100m) / 100m,
            DiscountType.Fixed => Math.Min(value, amount),
            _ => 0m
        };
        return Round(discount);
    }

    public decimal CalculateLineTotal(decimal quantity, decimal unitPrice, DiscountType discountType, decimal discountValue)
    {
        var gross = Round(quantity * unitPrice);
        return Round(gross - CalculateDiscount(gross, discountType, discountValue));
    }

    public QuotationTotals CalculateTotals(IEnumerable<decimal> lineTotals, DiscountType discountType, decimal discountValue,
        decimal taxRatePercent, decimal shippingFee, decimal otherFees)
    {
        var subtotal = Round(lineTotals.Sum());
        var discount = CalculateDiscount(subtotal, discountType, discountValue);
        var taxable = Round(subtotal - discount);
        var tax = taxRatePercent > 0 ? Round(taxable * taxRatePercent / 100m) : 0m;
        var shipping = Round(Math.Max(0, shippingFee));
        var other = Round(otherFees);
        var grand = Round(taxable + tax + shipping + other);

        return new QuotationTotals(subtotal, discount, taxable, tax, shipping, other, grand);
    }
}

using QuotationCalculationGenerator.Models;

namespace QuotationCalculationGenerator.Services;

public interface ICalculationService
{
    /// <summary>Discount amount for <paramref name="amount"/>; clamped to 0..amount.</summary>
    decimal CalculateDiscount(decimal amount, DiscountType type, decimal value);

    /// <summary>(Quantity × Unit price) − item discount, rounded to 2 decimals.</summary>
    decimal CalculateLineTotal(decimal quantity, decimal unitPrice, DiscountType discountType, decimal discountValue);

    /// <summary>
    /// Totals with tax calculated per rate:
    /// Subtotal = Σ line totals; the overall discount is shared across rates in proportion to their amounts;
    /// tax per rate = rate × (its lines − its share of the discount [+ shipping and fees when they are taxed at that rate]);
    /// Grand total = (Subtotal − Discount) + Σ tax + Shipping + Other fees.
    /// </summary>
    QuotationTotals CalculateTotals(IEnumerable<TaxedAmount> lines, DiscountType discountType, decimal discountValue,
        decimal shippingFee, decimal otherFees, decimal chargesTaxRate);

    /// <summary>Single-rate form: every line taxed at <paramref name="taxRatePercent"/>, shipping and fees untaxed.</summary>
    QuotationTotals CalculateTotals(IEnumerable<decimal> lineTotals, DiscountType discountType, decimal discountValue,
        decimal taxRatePercent, decimal shippingFee, decimal otherFees);

    /// <summary>Recalculates a quotation from its stored inputs (line totals, line tax rates, discount, fees).</summary>
    QuotationTotals CalculateTotals(Quotation quotation);
}

public class CalculationService : ICalculationService
{
    private static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    private static decimal ClampRate(decimal rate) => Math.Clamp(rate, 0m, 100m);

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
        => CalculateTotals(lineTotals.Select(t => new TaxedAmount(t, taxRatePercent)), discountType, discountValue,
            shippingFee, otherFees, chargesTaxRate: 0m);

    public QuotationTotals CalculateTotals(Quotation q)
        => CalculateTotals(q.Items.Select(i => new TaxedAmount(i.LineTotal, i.TaxRate)), q.DiscountType, q.DiscountValue,
            q.ShippingFee, q.OtherFees, q.ChargesTaxRate);

    public QuotationTotals CalculateTotals(IEnumerable<TaxedAmount> lines, DiscountType discountType, decimal discountValue,
        decimal shippingFee, decimal otherFees, decimal chargesTaxRate)
    {
        // Net amount per tax rate.
        var groups = new SortedDictionary<decimal, decimal>();
        foreach (var line in lines)
        {
            var rate = ClampRate(line.TaxRate);
            groups[rate] = groups.GetValueOrDefault(rate) + Round(line.Amount);
        }

        var subtotal = Round(groups.Values.Sum());
        var discount = CalculateDiscount(subtotal, discountType, discountValue);
        var net = Round(subtotal - discount);

        var taxable = new SortedDictionary<decimal, decimal>(groups);
        foreach (var (rate, share) in AllocateDiscount(groups, discount, subtotal))
            taxable[rate] -= share;

        var shipping = Round(Math.Max(0m, shippingFee));
        var other = Round(Math.Max(0m, otherFees));
        var chargesRate = ClampRate(chargesTaxRate);
        if (chargesRate > 0 && shipping + other > 0)
            taxable[chargesRate] = taxable.GetValueOrDefault(chargesRate) + shipping + other;

        var breakdown = taxable
            .Where(t => t.Key > 0)
            .Select(t =>
            {
                var baseAmount = Math.Max(0m, t.Value);
                return new TaxLine(t.Key, baseAmount, Round(baseAmount * t.Key / 100m));
            })
            .Where(t => t.TaxableAmount > 0)
            .ToList();

        var tax = breakdown.Sum(t => t.TaxAmount);
        var grand = Round(net + tax + shipping + other);

        return new QuotationTotals(subtotal, discount, net, tax, shipping, other, grand, breakdown);
    }

    /// <summary>
    /// Shares <paramref name="discount"/> across the rate groups in proportion to their amounts, in whole sen
    /// (largest-remainder method): each share is rounded down, then the sen left over go to the groups with the
    /// largest fractions. The shares add up to the discount exactly and no share exceeds its group's amount.
    /// </summary>
    private static Dictionary<decimal, decimal> AllocateDiscount(
        IReadOnlyDictionary<decimal, decimal> groups, decimal discount, decimal subtotal)
    {
        var shares = groups.Keys.ToDictionary(k => k, _ => 0m);
        if (discount <= 0 || subtotal <= 0) return shares;

        var exact = groups.ToDictionary(g => g.Key, g => discount * g.Value / subtotal);
        foreach (var (rate, value) in exact)
            shares[rate] = Math.Floor(value * 100m) / 100m;

        var leftoverSen = (int)Math.Round((discount - shares.Values.Sum()) * 100m);
        foreach (var rate in exact
                     .OrderByDescending(e => e.Value - shares[e.Key])
                     .ThenByDescending(e => groups[e.Key])
                     .ThenBy(e => e.Key)
                     .Take(leftoverSen)
                     .Select(e => e.Key))
        {
            shares[rate] += 0.01m;
        }
        return shares;
    }
}

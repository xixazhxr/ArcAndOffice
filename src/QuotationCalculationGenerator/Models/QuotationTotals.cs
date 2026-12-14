namespace QuotationCalculationGenerator.Models;

/// <summary>Result of a quotation summary calculation.</summary>
/// <param name="TaxableAmount">Subtotal − discount (the net value of the goods and services).</param>
/// <param name="TaxBreakdown">Tax per rate, in ascending rate order; only rates above zero are listed.</param>
public sealed record QuotationTotals(
    decimal Subtotal,
    decimal DiscountAmount,
    decimal TaxableAmount,
    decimal TaxAmount,
    decimal ShippingFee,
    decimal OtherFees,
    decimal GrandTotal,
    IReadOnlyList<TaxLine> TaxBreakdown);

/// <summary>Tax charged at one rate: the amount it applies to (after its share of the discount) and the tax.</summary>
public sealed record TaxLine(decimal Rate, decimal TaxableAmount, decimal TaxAmount);

/// <summary>A line's net amount and the tax rate (%) that applies to it.</summary>
public readonly record struct TaxedAmount(decimal Amount, decimal TaxRate);

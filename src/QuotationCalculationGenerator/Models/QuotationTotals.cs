namespace QuotationCalculationGenerator.Models;

/// <summary>Result of a quotation summary calculation.</summary>
public sealed record QuotationTotals(
    decimal Subtotal,
    decimal DiscountAmount,
    decimal TaxableAmount,
    decimal TaxAmount,
    decimal ShippingFee,
    decimal OtherFees,
    decimal GrandTotal);

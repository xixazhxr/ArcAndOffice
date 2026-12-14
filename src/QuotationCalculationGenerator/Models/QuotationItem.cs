namespace QuotationCalculationGenerator.Models;

public class QuotationItem
{
    public int Id { get; set; }
    public int QuotationId { get; set; }
    public Quotation? Quotation { get; set; }

    public int SortOrder { get; set; }
    public int? CatalogItemId { get; set; }
    public string ItemName { get; set; } = string.Empty;
    public string? Description { get; set; }
    public decimal Quantity { get; set; } = 1;
    public string Unit { get; set; } = "pcs";
    public decimal UnitPrice { get; set; }
    public DiscountType DiscountType { get; set; } = DiscountType.Percentage;
    public decimal DiscountValue { get; set; }

    /// <summary>Tax rate (%) for this line, e.g. 8 for service tax, 0 for exempt items.</summary>
    public decimal TaxRate { get; set; }
    public decimal LineTotal { get; set; }
}

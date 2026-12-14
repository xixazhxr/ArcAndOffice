namespace QuotationCalculationGenerator.Models;

/// <summary>A product or service that can be quick-picked into a quotation.</summary>
public class CatalogItem
{
    public int Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string Unit { get; set; } = "pcs";
    public decimal UnitPrice { get; set; }
    public decimal CostPrice { get; set; }

    /// <summary>Tax rate (%) applied when this item is added to a quotation.</summary>
    public decimal TaxRate { get; set; }
    public bool IsActive { get; set; } = true;

    public string DisplayName => string.IsNullOrWhiteSpace(Code) ? Name : $"{Code} — {Name}";

    public decimal Margin => UnitPrice - CostPrice;

    public decimal MarginPercent => UnitPrice == 0 ? 0 : Math.Round(Margin / UnitPrice * 100m, 1);

    public CatalogItem Clone() => (CatalogItem)MemberwiseClone();
}

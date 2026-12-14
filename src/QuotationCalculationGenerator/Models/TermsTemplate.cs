namespace QuotationCalculationGenerator.Models;

/// <summary>Saved preset text for the Terms &amp; Conditions / Notes section.</summary>
public class TermsTemplate
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
}

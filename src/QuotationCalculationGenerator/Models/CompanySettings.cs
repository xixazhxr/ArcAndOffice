namespace QuotationCalculationGenerator.Models;

/// <summary>Single-row table holding the issuing company's profile and defaults.</summary>
public class CompanySettings
{
    public const int SingletonId = 1;
    public const string DefaultCurrencySymbol = "RM";

    public int Id { get; set; } = SingletonId;
    public string CompanyName { get; set; } = "My Company Ltd.";
    public string? LogoPath { get; set; }
    public string? Address { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public string? Website { get; set; }
    public string? TaxId { get; set; }
    public string? BankAccountDetails { get; set; }
    public decimal DefaultTaxRate { get; set; } = 10m;
    public string CurrencySymbol { get; set; } = DefaultCurrencySymbol;
    public string QuotationPrefix { get; set; } = "QT";
    public int DefaultValidityDays { get; set; } = 30;
    public string? DefaultTerms { get; set; }
}

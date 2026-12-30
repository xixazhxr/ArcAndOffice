namespace ArcAndOffice.Models;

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
    public decimal DefaultTaxRate { get; set; } = 8m;

    /// <summary>Name of the tax printed on documents, e.g. "SST".</summary>
    public string TaxLabel { get; set; } = DefaultTaxLabel;
    public const string DefaultTaxLabel = "SST";

    /// <summary>The tax name to print: <see cref="TaxLabel"/>, or "Tax" when it is blank.</summary>
    public string GetTaxLabel() => string.IsNullOrWhiteSpace(TaxLabel) ? "Tax" : TaxLabel.Trim();
    public string CurrencySymbol { get; set; } = DefaultCurrencySymbol;
    public string QuotationPrefix { get; set; } = "QT";
    public string InvoicePrefix { get; set; } = "INV";
    public string DeliveryOrderPrefix { get; set; } = "DO";
    public string ReceiptPrefix { get; set; } = "OR";
    public string CreditNotePrefix { get; set; } = "CN";

    /// <summary>Days from the invoice date until payment is due.</summary>
    public int DefaultPaymentTermDays { get; set; } = 30;

    public string GetPrefix(DocumentType type) => type switch
    {
        DocumentType.Invoice => InvoicePrefix,
        DocumentType.DeliveryOrder => DeliveryOrderPrefix,
        DocumentType.Receipt => ReceiptPrefix,
        DocumentType.CreditNote => CreditNotePrefix,
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    /// <summary>Where Company Documents are stored. Blank means the "Files" folder inside the data folder.</summary>
    public string? DocumentStoragePath { get; set; }

    public int DefaultValidityDays { get; set; } = 30;
    public string? DefaultTerms { get; set; }
}

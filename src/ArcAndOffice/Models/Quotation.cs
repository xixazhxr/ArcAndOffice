namespace ArcAndOffice.Models;

public class Quotation
{
    public int Id { get; set; }

    /// <summary>Human readable number, e.g. QT-2026-0001 or QT-2026-0001-R1 for revisions.</summary>
    public string QuotationNumber { get; set; } = string.Empty;

    /// <summary>0 for the original quotation, 1..n for revisions.</summary>
    public int RevisionNumber { get; set; }

    /// <summary>Id of the original quotation this one is a revision of.</summary>
    public int? ParentQuotationId { get; set; }

    public DateTime IssueDate { get; set; } = DateTime.Today;
    public int ValidityDays { get; set; } = 30;
    public DateTime ExpiryDate { get; set; } = DateTime.Today.AddDays(30);
    public QuotationStatus Status { get; set; } = QuotationStatus.Draft;

    // Client: optional link to the address book plus a snapshot of the details
    // so that the quotation stays historically accurate if the customer changes.
    public int? CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public string ClientCompanyName { get; set; } = string.Empty;
    public string? ClientContactPerson { get; set; }
    public string? ClientEmail { get; set; }
    public string? ClientPhone { get; set; }
    public string? ClientAddress { get; set; }
    public string? ClientTaxId { get; set; }

    /// <summary>What the work is for (e.g. "CCTV Installation"), printed under the client box.</summary>
    public string? ProjectName { get; set; }
    public string? ProjectDescription { get; set; }

    public List<QuotationItem> Items { get; set; } = new();

    // Pricing inputs
    public DiscountType DiscountType { get; set; } = DiscountType.Percentage;
    public decimal DiscountValue { get; set; }
    /// <summary>Default tax rate (%) for new lines. The tax itself is calculated per line (see <see cref="QuotationItem.TaxRate"/>).</summary>
    public decimal TaxRate { get; set; }
    public decimal ShippingFee { get; set; }
    public decimal OtherFees { get; set; }

    /// <summary>Tax rate (%) charged on shipping and other fees; 0 when they are not taxable.</summary>
    public decimal ChargesTaxRate { get; set; }

    // Calculated totals (persisted for reporting / dashboard)
    public decimal Subtotal { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal TaxAmount { get; set; }
    public decimal GrandTotal { get; set; }

    public string? TermsAndConditions { get; set; }
    public string? Notes { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
}

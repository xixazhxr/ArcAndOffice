namespace ArcAndOffice.Models;

public enum DocumentType
{
    Invoice = 0,
    DeliveryOrder = 1,
    Receipt = 2,
    CreditNote = 3
}

/// <summary>Stored lifecycle state. A draft can be edited or deleted; an issued document can only be voided.</summary>
public enum DocumentStatus
{
    Draft = 0,
    Issued = 1,
    Voided = 2
}

/// <summary>What the user sees: the stored status, refined for invoices by what has been paid and when it is due.</summary>
public enum DocumentState
{
    Draft,
    Issued,
    Unpaid,
    PartlyPaid,
    Overdue,
    Paid,
    Voided
}

/// <summary>
/// An invoice, delivery order, receipt or credit note. All four share this header + lines shape and are linked
/// into a chain: quotation → invoice → delivery orders, receipts and credit notes.
/// </summary>
public class BusinessDocument
{
    public int Id { get; set; }
    public DocumentType Type { get; set; }
    public DocumentStatus Status { get; set; } = DocumentStatus.Draft;

    /// <summary>Given when the document is issued, so deleted drafts leave no gaps. Null for drafts.</summary>
    public string? Number { get; set; }

    /// <summary>The quotation an invoice was made from.</summary>
    public int? SourceQuotationId { get; set; }
    public Quotation? SourceQuotation { get; set; }

    /// <summary>The invoice a delivery order, receipt or credit note belongs to.</summary>
    public int? ParentDocumentId { get; set; }
    public BusinessDocument? ParentDocument { get; set; }

    public DateTime IssueDate { get; set; } = DateTime.Today;

    /// <summary>Payment due date (invoices only).</summary>
    public DateTime? DueDate { get; set; }

    /// <summary>Customer PO number, bank / DuitNow reference, or vehicle number, depending on the type.</summary>
    public string? Reference { get; set; }

    /// <summary>How the customer paid (receipts only).</summary>
    public string? PaymentMethod { get; set; }

    // Client snapshot, so an issued document never changes when the address book does.
    public int? CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public string ClientCompanyName { get; set; } = string.Empty;
    public string? ClientContactPerson { get; set; }
    public string? ClientEmail { get; set; }
    public string? ClientPhone { get; set; }
    public string? ClientAddress { get; set; }
    public string? ClientTaxId { get; set; }

    /// <summary>Copied from the quotation the invoice was made from.</summary>
    public string? ProjectName { get; set; }

    public List<BusinessDocumentItem> Items { get; set; } = new();
    public List<DocumentTaxLine> TaxLines { get; set; } = new();

    public decimal Subtotal { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal ShippingFee { get; set; }
    public decimal OtherFees { get; set; }

    /// <summary>Tax rate (%) charged on shipping and other fees.</summary>
    public decimal ChargesTaxRate { get; set; }
    public decimal TaxAmount { get; set; }

    /// <summary>Invoice total, amount credited, or amount received. 0 for delivery orders.</summary>
    public decimal GrandTotal { get; set; }

    public string? TermsAndConditions { get; set; }
    public string? Notes { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
    public DateTime? IssuedAt { get; set; }
    public DateTime? VoidedAt { get; set; }
    public string? VoidReason { get; set; }
}

public class BusinessDocumentItem
{
    public int Id { get; set; }
    public int DocumentId { get; set; }
    public BusinessDocument? Document { get; set; }

    /// <summary>The invoice line that this delivery order or credit note line is for.</summary>
    public int? SourceItemId { get; set; }

    public int SortOrder { get; set; }
    public string ItemName { get; set; } = string.Empty;
    public string? Description { get; set; }
    public decimal Quantity { get; set; }
    public string Unit { get; set; } = "pcs";
    public decimal UnitPrice { get; set; }
    public DiscountType DiscountType { get; set; } = DiscountType.Percentage;
    public decimal DiscountValue { get; set; }
    public decimal TaxRate { get; set; }
    public decimal LineTotal { get; set; }
}

/// <summary>Tax charged (or credited) at one rate, stored as issued so tax summaries never need recalculating.</summary>
public class DocumentTaxLine
{
    public int Id { get; set; }
    public int DocumentId { get; set; }
    public decimal Rate { get; set; }
    public decimal TaxableAmount { get; set; }
    public decimal TaxAmount { get; set; }
}

public static class DocumentTypeExtensions
{
    public static string Label(this DocumentType type) => type switch
    {
        DocumentType.Invoice => "Invoice",
        DocumentType.DeliveryOrder => "Delivery Order",
        DocumentType.Receipt => "Official Receipt",
        DocumentType.CreditNote => "Credit Note",
        _ => type.ToString()
    };

    public static string Label(this DocumentState state) => state == DocumentState.PartlyPaid ? "Partly paid" : state.ToString();
}

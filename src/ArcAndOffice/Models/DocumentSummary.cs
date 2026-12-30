namespace ArcAndOffice.Models;

/// <summary>A document plus the figures that depend on other documents.</summary>
/// <param name="Paid">Issued receipts against this invoice.</param>
/// <param name="Credited">Issued credit notes against this invoice.</param>
public sealed record DocumentSummary(BusinessDocument Document, string? SourceNumber, decimal Paid, decimal Credited)
{
    public int Id => Document.Id;
    public string NumberText => Document.Number ?? "(draft)";
    public string TypeLabel => Document.Type.Label();

    private bool IsIssuedInvoice => Document is { Type: DocumentType.Invoice, Status: DocumentStatus.Issued };

    /// <summary>Still owed on an issued invoice. Negative when the customer has overpaid because of a later credit note.</summary>
    public decimal Balance => IsIssuedInvoice ? Document.GrandTotal - Paid - Credited : 0m;

    public int DaysOverdue => Balance > 0 && Document.DueDate is { } due ? Math.Max(0, (DateTime.Today - due.Date).Days) : 0;

    public DocumentState State => Document.Status switch
    {
        DocumentStatus.Draft => DocumentState.Draft,
        DocumentStatus.Voided => DocumentState.Voided,
        _ when !IsIssuedInvoice => DocumentState.Issued,
        _ when Balance <= 0 => DocumentState.Paid,
        _ when DaysOverdue > 0 => DocumentState.Overdue,
        _ when Paid + Credited > 0 => DocumentState.PartlyPaid,
        _ => DocumentState.Unpaid
    };

    public string StateLabel => State.Label();

    /// <summary>For lists: null where the figure has no meaning, so the cell stays empty instead of showing 0.00.</summary>
    public decimal? DisplayAmount => Document.Type == DocumentType.DeliveryOrder ? null : Document.GrandTotal;
    public decimal? DisplayBalance => IsIssuedInvoice ? Balance : null;
}

/// <summary>Unpaid invoice balances grouped by how many days they are past due.</summary>
public sealed record ReceivablesAging(decimal Current, decimal Days1To30, decimal Days31To60, decimal Days61To90, decimal Over90)
{
    public decimal Total => Current + Days1To30 + Days31To60 + Days61To90 + Over90;
    public decimal Overdue => Total - Current;

    public static ReceivablesAging From(IEnumerable<DocumentSummary> documents)
    {
        decimal current = 0, d30 = 0, d60 = 0, d90 = 0, over = 0;
        foreach (var d in documents.Where(d => d.Balance > 0))
        {
            switch (d.DaysOverdue)
            {
                case 0: current += d.Balance; break;
                case <= 30: d30 += d.Balance; break;
                case <= 60: d60 += d.Balance; break;
                case <= 90: d90 += d.Balance; break;
                default: over += d.Balance; break;
            }
        }
        return new ReceivablesAging(current, d30, d60, d90, over);
    }
}

/// <summary>Everything the document page shows.</summary>
/// <param name="Remaining">For delivery order and credit note drafts: most that may be entered, per line id.</param>
/// <param name="Related">The invoice this belongs to, or the documents raised against this invoice.</param>
public sealed record DocumentDetail(
    DocumentSummary Summary,
    IReadOnlyDictionary<int, decimal> Remaining,
    IReadOnlyList<DocumentSummary> Related)
{
    public BusinessDocument Document => Summary.Document;
}

/// <summary>The parts of a draft the user may change.</summary>
/// <param name="Quantities">New quantity per line id (delivery orders and credit notes; ignored for invoices).</param>
public sealed record DocumentDraftEdit(
    int Id,
    DateTime IssueDate,
    DateTime? DueDate,
    string? Reference,
    string? Notes,
    decimal ShippingFee,
    decimal OtherFees,
    IReadOnlyDictionary<int, decimal> Quantities);

/// <summary>
/// The headline numbers for the invoice list. Only issued invoices count (not drafts, not voided ones).
/// "Unpaid" means owing but not yet late; "Overdue" means owing and past the due date; a part-paid invoice is Unpaid or
/// Overdue depending on its due date. "Total invoiced" is the invoices' totals before any credit notes.
/// </summary>
public sealed record InvoiceSummary(int Invoices, int Paid, int Unpaid, int Overdue, decimal TotalInvoiced)
{
    public static InvoiceSummary From(IEnumerable<DocumentSummary> documents)
    {
        var issued = documents.Where(d => d.Document is { Type: DocumentType.Invoice, Status: DocumentStatus.Issued }).ToList();
        return new InvoiceSummary(
            issued.Count,
            issued.Count(d => d.State == DocumentState.Paid),
            issued.Count(d => d.State is DocumentState.Unpaid or DocumentState.PartlyPaid),
            issued.Count(d => d.State == DocumentState.Overdue),
            issued.Sum(d => d.Document.GrandTotal));
    }
}

using System.Globalization;
using ArcAndOffice.Models;

namespace ArcAndOffice.Services;

/// <summary>What the PDF layout prints, independent of which kind of document it came from.</summary>
internal sealed record PrintModel
{
    public required string Title { get; init; }
    public required string Number { get; init; }

    /// <summary>Set for documents that must not be mistaken for a valid one, e.g. DRAFT or VOID.</summary>
    public string? Stamp { get; init; }
    public required IReadOnlyList<(string Label, string Value)> Meta { get; init; }

    public required string PartyCaption { get; init; }
    public required string ClientName { get; init; }
    public string? ClientContact { get; init; }
    public string? ClientAddress { get; init; }
    public string? ClientPhone { get; init; }
    public string? ClientEmail { get; init; }
    public string? ClientTaxId { get; init; }

    /// <summary>Printed under the client box when set.</summary>
    public string? Project { get; init; }
    public string? ProjectDescription { get; init; }

    public IReadOnlyList<PrintLine> Lines { get; init; } = [];
    public bool ShowPrices { get; init; } = true;

    /// <summary>Label/value rows printed instead of a line table (receipts).</summary>
    public IReadOnlyList<(string Label, string Value)> Details { get; init; } = [];

    public IReadOnlyList<(string Label, string Value)> Totals { get; init; } = [];
    public (string Label, string Value)? GrandTotal { get; init; }

    public string NotesCaption { get; init; } = "Notes";
    public string? Notes { get; init; }
    public string? Terms { get; init; }
    public bool ShowBankDetails { get; init; }
    public required string SignatureLeft { get; init; }
    public string? SignatureRight { get; init; }
}

internal sealed record PrintLine(string Name, string? Description, decimal Quantity, string Unit, decimal UnitPrice,
    DiscountType DiscountType, decimal DiscountValue, decimal TaxRate, decimal Total);

/// <summary>Turns quotations and business documents into a <see cref="PrintModel"/>.</summary>
internal sealed class PrintModelFactory(CompanySettings company)
{
    private readonly CultureInfo _culture = CultureInfo.CurrentCulture;

    public string Money(decimal value) => $"{company.CurrencySymbol}{value.ToString("N2", _culture)}";
    public string Number(decimal value) => value.ToString("0.##", _culture);
    private string Date(DateTime d) => d.ToString("dd MMM yyyy", _culture);

    public PrintModel From(Quotation q)
    {
        // Recalculated from the line data so the PDF can show tax per rate.
        var totals = new CalculationService().CalculateTotals(q);
        return new PrintModel
        {
            Title = "QUOTATION",
            Number = q.QuotationNumber,
            Meta =
            [
                ("Quotation #", q.QuotationNumber), ("Issue date", Date(q.IssueDate)),
                ("Valid until", Date(q.ExpiryDate)), ("Status", q.Status.ToString())
            ],
            PartyCaption = "QUOTATION FOR",
            ClientName = q.ClientCompanyName,
            ClientContact = q.ClientContactPerson,
            ClientAddress = q.ClientAddress,
            ClientPhone = q.ClientPhone,
            ClientEmail = q.ClientEmail,
            ClientTaxId = q.ClientTaxId,
            Project = q.ProjectName,
            ProjectDescription = q.ProjectDescription,
            Lines = q.Items.OrderBy(i => i.SortOrder).Select(i => new PrintLine(i.ItemName, i.Description, i.Quantity, i.Unit,
                i.UnitPrice, i.DiscountType, i.DiscountValue, i.TaxRate, i.LineTotal)).ToList(),
            Totals = TotalRows(q.Subtotal, q.DiscountAmount,
                q.DiscountType == DiscountType.Percentage ? $"Discount ({Number(q.DiscountValue)}%)" : "Discount",
                q.ShippingFee, q.OtherFees, totals.TaxBreakdown),
            GrandTotal = ("GRAND TOTAL", Money(q.GrandTotal)),
            Notes = q.Notes,
            Terms = q.TermsAndConditions,
            ShowBankDetails = true,
            SignatureLeft = $"For {company.CompanyName}",
            SignatureRight = "Accepted by (signature, name & date)"
        };
    }

    public PrintModel From(DocumentSummary summary)
    {
        var d = summary.Document;
        var number = d.Number ?? "Not issued";
        var meta = new List<(string, string)> { ("Number", number), ("Date", Date(d.IssueDate)) };
        if (d.DueDate is { } due) meta.Add(("Due date", Date(due)));
        if (!string.IsNullOrWhiteSpace(summary.SourceNumber))
            meta.Add((d.Type == DocumentType.Invoice ? "Quotation" : "Invoice", summary.SourceNumber));
        if (!string.IsNullOrWhiteSpace(d.Reference) && d.Type != DocumentType.Receipt)
            meta.Add((ReferenceLabel(d.Type), d.Reference));

        var isReceipt = d.Type == DocumentType.Receipt;
        var hasMoney = d.Type is DocumentType.Invoice or DocumentType.CreditNote;
        var details = new List<(string, string)>();
        if (isReceipt)
        {
            details.Add(("Payment for", $"Invoice {summary.SourceNumber}"));
            if (!string.IsNullOrWhiteSpace(d.PaymentMethod)) details.Add(("Payment method", d.PaymentMethod));
            if (!string.IsNullOrWhiteSpace(d.Reference)) details.Add((ReferenceLabel(d.Type), d.Reference));
        }

        return new PrintModel
        {
            Title = d.Type.Label().ToUpperInvariant(),
            Number = number,
            Stamp = d.Status switch
            {
                DocumentStatus.Draft => "DRAFT - not a valid document",
                DocumentStatus.Voided => "VOID",
                _ => null
            },
            Meta = meta,
            PartyCaption = d.Type switch
            {
                DocumentType.DeliveryOrder => "DELIVER TO",
                DocumentType.Receipt => "RECEIVED FROM",
                DocumentType.CreditNote => "CREDIT TO",
                _ => "BILL TO"
            },
            ClientName = d.ClientCompanyName,
            ClientContact = d.ClientContactPerson,
            ClientAddress = d.ClientAddress,
            ClientPhone = d.ClientPhone,
            ClientEmail = d.ClientEmail,
            ClientTaxId = d.ClientTaxId,
            Project = d.ProjectName,
            Lines = d.Items.Where(i => i.Quantity > 0).OrderBy(i => i.SortOrder).Select(i => new PrintLine(i.ItemName, i.Description,
                i.Quantity, i.Unit, i.UnitPrice, i.DiscountType, i.DiscountValue, i.TaxRate, i.LineTotal)).ToList(),
            ShowPrices = hasMoney,
            Details = details,
            Totals = hasMoney
                ? TotalRows(d.Subtotal, d.DiscountAmount, "Discount", d.ShippingFee, d.OtherFees,
                    d.TaxLines.OrderBy(t => t.Rate).Select(t => new TaxLine(t.Rate, t.TaxableAmount, t.TaxAmount)))
                : [],
            GrandTotal = d.Type switch
            {
                DocumentType.Invoice => ("TOTAL DUE", Money(d.GrandTotal)),
                DocumentType.CreditNote => ("TOTAL CREDIT", Money(d.GrandTotal)),
                DocumentType.Receipt => ("AMOUNT RECEIVED", Money(d.GrandTotal)),
                _ => null
            },
            NotesCaption = d.Type == DocumentType.CreditNote ? "Reason" : "Notes",
            Notes = d.Notes,
            Terms = d.TermsAndConditions,
            ShowBankDetails = d.Type == DocumentType.Invoice,
            SignatureLeft = $"For {company.CompanyName}",
            SignatureRight = d.Type == DocumentType.DeliveryOrder ? "Received in good order (signature, name & date)" : null
        };
    }

    public static string ReferenceLabel(DocumentType type) => type switch
    {
        DocumentType.Invoice => "Your PO no.",
        DocumentType.DeliveryOrder => "Vehicle / driver",
        DocumentType.Receipt => "Payment reference",
        _ => "Reference"
    };

    private List<(string, string)> TotalRows(decimal subtotal, decimal discount, string discountLabel,
        decimal shipping, decimal other, IEnumerable<TaxLine> tax)
    {
        var rows = new List<(string, string)> { ("Subtotal", Money(subtotal)) };
        if (discount > 0) rows.Add((discountLabel, "-" + Money(discount)));
        if (shipping != 0) rows.Add(("Shipping", Money(shipping)));
        if (other != 0) rows.Add(("Other fees", Money(other)));
        rows.AddRange(tax.Select(t =>
            ($"{company.GetTaxLabel()} {Number(t.Rate)}% on {Money(t.TaxableAmount)}", Money(t.TaxAmount))));
        return rows;
    }
}

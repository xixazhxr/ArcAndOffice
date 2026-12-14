using System.Globalization;
using System.IO;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using QuotationCalculationGenerator.Models;

namespace QuotationCalculationGenerator.Services;

public interface IPdfExportService
{
    /// <summary>Renders the quotation to an A4 PDF at <paramref name="filePath"/>.</summary>
    void Export(Quotation quotation, CompanySettings company, string filePath);

    /// <summary>Renders the quotation to a temporary file and returns its path.</summary>
    string CreatePreview(Quotation quotation, CompanySettings company);
}

public class PdfExportService : IPdfExportService
{
    public void Export(Quotation quotation, CompanySettings company, string filePath)
    {
        new QuotationDocument(quotation, company).GeneratePdf(filePath);
    }

    public string CreatePreview(Quotation quotation, CompanySettings company)
    {
        var dir = Path.Combine(Path.GetTempPath(), "QuotationCalculationGenerator", "Preview");
        Directory.CreateDirectory(dir);

        // Best-effort cleanup of old previews (files may still be open in a viewer).
        foreach (var old in Directory.GetFiles(dir, "*.pdf").Where(f => File.GetCreationTime(f) < DateTime.Now.AddDays(-1)))
        {
            try { File.Delete(old); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        var safeName = string.Concat(quotation.QuotationNumber.Split(Path.GetInvalidFileNameChars()));
        var path = Path.Combine(dir, $"{safeName}_preview_{DateTime.Now:HHmmss}.pdf");
        Export(quotation, company, path);
        return path;
    }
}

/// <summary>QuestPDF layout for a quotation.</summary>
internal sealed class QuotationDocument : IDocument
{
    private const string Accent = "#1F4E79";
    private const string AccentLight = "#EAF1F8";
    private const string Muted = "#6B7280";
    private const string Border = "#D1D5DB";

    private readonly Quotation _q;
    private readonly CompanySettings _c;
    private readonly QuotationTotals _totals;
    private readonly CultureInfo _culture = CultureInfo.CurrentCulture;

    public QuotationDocument(Quotation quotation, CompanySettings company)
    {
        _q = quotation;
        _c = company;
        // Recalculated from the line data so the PDF can show tax per rate.
        _totals = new CalculationService().CalculateTotals(quotation);
    }

    public DocumentMetadata GetMetadata() => new()
    {
        Title = $"Quotation {_q.QuotationNumber}",
        Author = _c.CompanyName,
        Creator = "Quotation Calculation Generator"
    };

    private string Money(decimal value) => $"{_c.CurrencySymbol}{value.ToString("N2", _culture)}";
    private string Num(decimal value) => value.ToString("0.##", _culture);
    private string Date(DateTime d) => d.ToString("dd MMM yyyy", _culture);

    public void Compose(IDocumentContainer container)
    {
        container.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(36);
            page.PageColor(Colors.White);
            page.DefaultTextStyle(x => x.FontSize(9.5f).FontFamily("Lato") /* bundled with QuestPDF: identical output on every machine */.FontColor("#111827"));

            page.Header().Element(ComposeHeader);
            page.Content().PaddingVertical(14).Element(ComposeContent);
            page.Footer().Element(ComposeFooter);
        });
    }

    private void ComposeHeader(IContainer container)
    {
        container.Column(col =>
        {
            col.Item().Row(row =>
            {
                // Company block
                row.RelativeItem().Row(inner =>
                {
                    if (!string.IsNullOrWhiteSpace(_c.LogoPath) && File.Exists(_c.LogoPath))
                    {
                        inner.ConstantItem(70).Height(60).AlignMiddle().Image(_c.LogoPath).FitArea();
                        inner.ConstantItem(10);
                    }

                    inner.RelativeItem().Column(c =>
                    {
                        c.Item().Text(_c.CompanyName).FontSize(14).Bold().FontColor(Accent);
                        if (!string.IsNullOrWhiteSpace(_c.Address)) c.Item().Text(_c.Address).FontColor(Muted);
                        var contact = string.Join("  |  ", new[] { _c.Phone, _c.Email, _c.Website }.Where(s => !string.IsNullOrWhiteSpace(s)));
                        if (contact.Length > 0) c.Item().Text(contact).FontColor(Muted);
                        if (!string.IsNullOrWhiteSpace(_c.TaxId)) c.Item().Text($"Tax ID: {_c.TaxId}").FontColor(Muted);
                    });
                });

                // Quotation meta block
                row.ConstantItem(190).Column(c =>
                {
                    c.Item().AlignRight().Text("QUOTATION").FontSize(22).Bold().FontColor(Accent);
                    c.Item().PaddingTop(4).AlignRight().Table(t =>
                    {
                        t.ColumnsDefinition(cd => { cd.RelativeColumn(); cd.RelativeColumn(1.3f); });
                        void Meta(string label, string value)
                        {
                            t.Cell().AlignRight().PaddingRight(6).Text(label).FontColor(Muted);
                            t.Cell().AlignRight().Text(value).SemiBold();
                        }
                        Meta("Quotation #", _q.QuotationNumber);
                        Meta("Issue date", Date(_q.IssueDate));
                        Meta("Valid until", Date(_q.ExpiryDate));
                        Meta("Status", _q.Status.ToString());
                    });
                });
            });

            col.Item().PaddingTop(10).LineHorizontal(1.5f).LineColor(Accent);
        });
    }

    private void ComposeContent(IContainer container)
    {
        container.Column(col =>
        {
            col.Spacing(14);

            // Bill to
            col.Item().Background(AccentLight).Padding(10).Column(c =>
            {
                c.Item().Text("QUOTATION FOR").FontSize(8).Bold().FontColor(Accent);
                c.Item().PaddingTop(2).Text(string.IsNullOrWhiteSpace(_q.ClientCompanyName) ? "-" : _q.ClientCompanyName).FontSize(11).Bold();
                if (!string.IsNullOrWhiteSpace(_q.ClientContactPerson)) c.Item().Text($"Attn: {_q.ClientContactPerson}");
                if (!string.IsNullOrWhiteSpace(_q.ClientAddress)) c.Item().Text(_q.ClientAddress);
                var contact = string.Join("  |  ", new[] { _q.ClientPhone, _q.ClientEmail }.Where(s => !string.IsNullOrWhiteSpace(s)));
                if (contact.Length > 0) c.Item().Text(contact).FontColor(Muted);
                if (!string.IsNullOrWhiteSpace(_q.ClientTaxId)) c.Item().Text($"Tax ID: {_q.ClientTaxId}").FontColor(Muted);
            });

            col.Item().Element(ComposeItemsTable);
            col.Item().Element(ComposeTotals);

            if (!string.IsNullOrWhiteSpace(_q.Notes))
            {
                col.Item().Column(c =>
                {
                    c.Item().Text("Notes").Bold().FontColor(Accent);
                    c.Item().PaddingTop(3).Text(_q.Notes);
                });
            }

            if (!string.IsNullOrWhiteSpace(_q.TermsAndConditions))
            {
                col.Item().Column(c =>
                {
                    c.Item().Text("Terms & Conditions").Bold().FontColor(Accent);
                    c.Item().PaddingTop(3).Text(_q.TermsAndConditions).FontSize(8.5f);
                });
            }

            if (!string.IsNullOrWhiteSpace(_c.BankAccountDetails))
            {
                col.Item().ShowEntire().Border(0.75f).BorderColor(Border).Padding(8).Column(c =>
                {
                    c.Item().Text("Payment / Bank Details").Bold().FontColor(Accent);
                    c.Item().PaddingTop(3).Text(_c.BankAccountDetails).FontSize(8.5f);
                });
            }

            col.Item().PaddingTop(20).ShowEntire().Row(row =>
            {
                row.RelativeItem().Element(c => Signature(c, $"For {_c.CompanyName}"));
                row.ConstantItem(40);
                row.RelativeItem().Element(c => Signature(c, "Accepted by (signature, name & date)"));
            });
        });
    }

    private static void Signature(IContainer container, string caption)
    {
        container.Column(c =>
        {
            c.Item().Height(36);
            c.Item().LineHorizontal(0.75f).LineColor(Border);
            c.Item().PaddingTop(3).Text(caption).FontSize(8).FontColor(Muted);
        });
    }

    private void ComposeItemsTable(IContainer container)
    {
        var hasDiscounts = _q.Items.Any(i => i.DiscountValue > 0);
        var hasTax = _q.Items.Any(i => i.TaxRate > 0);

        container.Table(table =>
        {
            table.ColumnsDefinition(cd =>
            {
                cd.ConstantColumn(24);      // #
                cd.RelativeColumn(4);       // item
                cd.RelativeColumn(1.1f);    // qty
                cd.RelativeColumn(1.1f);    // unit
                cd.RelativeColumn(1.6f);    // unit price
                if (hasDiscounts) cd.RelativeColumn(1.3f); // discount
                if (hasTax) cd.RelativeColumn(1f);         // tax %
                cd.RelativeColumn(1.8f);    // total
            });

            table.Header(h =>
            {
                IContainer Head(IContainer c) => c.Background(Accent).PaddingVertical(5).PaddingHorizontal(4);
                h.Cell().Element(Head).Text("#").FontColor(Colors.White).Bold();
                h.Cell().Element(Head).Text("Item / Description").FontColor(Colors.White).Bold();
                h.Cell().Element(Head).AlignRight().Text("Qty").FontColor(Colors.White).Bold();
                h.Cell().Element(Head).Text("Unit").FontColor(Colors.White).Bold();
                h.Cell().Element(Head).AlignRight().Text("Unit Price").FontColor(Colors.White).Bold();
                if (hasDiscounts) h.Cell().Element(Head).AlignRight().Text("Discount").FontColor(Colors.White).Bold();
                if (hasTax) h.Cell().Element(Head).AlignRight().Text($"{_c.GetTaxLabel()} %").FontColor(Colors.White).Bold();
                h.Cell().Element(Head).AlignRight().Text("Amount").FontColor(Colors.White).Bold();
            });

            var index = 1;
            foreach (var item in _q.Items.OrderBy(i => i.SortOrder))
            {
                var zebra = index % 2 == 0 ? "#F9FAFB" : "#FFFFFF";
                IContainer Cell(IContainer c) => c.Background(zebra).BorderBottom(0.5f).BorderColor(Border).PaddingVertical(5).PaddingHorizontal(4);

                table.Cell().Element(Cell).Text(index.ToString(_culture));
                table.Cell().Element(Cell).Column(c =>
                {
                    c.Item().Text(item.ItemName).SemiBold();
                    if (!string.IsNullOrWhiteSpace(item.Description))
                        c.Item().Text(item.Description).FontSize(8).FontColor(Muted);
                });
                table.Cell().Element(Cell).AlignRight().Text(Num(item.Quantity));
                table.Cell().Element(Cell).Text(item.Unit);
                table.Cell().Element(Cell).AlignRight().Text(Money(item.UnitPrice));
                if (hasDiscounts)
                {
                    var disc = item.DiscountValue <= 0 ? "-"
                        : item.DiscountType == DiscountType.Percentage ? $"{Num(item.DiscountValue)}%" : Money(item.DiscountValue);
                    table.Cell().Element(Cell).AlignRight().Text(disc);
                }
                if (hasTax)
                    table.Cell().Element(Cell).AlignRight().Text(item.TaxRate > 0 ? $"{Num(item.TaxRate)}%" : "-");
                table.Cell().Element(Cell).AlignRight().Text(Money(item.LineTotal)).SemiBold();
                index++;
            }
        });
    }

    private void ComposeTotals(IContainer container)
    {
        container.ShowEntire().AlignRight().Width(300).Column(col =>
        {
            void Line(string label, string value, bool emphasise = false)
            {
                col.Item().PaddingVertical(2).Row(r =>
                {
                    var l = r.RelativeItem().Text(label);
                    var v = r.ConstantItem(110).AlignRight().Text(value);
                    if (emphasise) { l.Bold(); v.Bold(); }
                    else l.FontColor(Muted);
                });
            }

            Line("Subtotal", Money(_q.Subtotal));
            if (_q.DiscountAmount > 0)
            {
                var label = _q.DiscountType == DiscountType.Percentage ? $"Discount ({Num(_q.DiscountValue)}%)" : "Discount";
                Line(label, "-" + Money(_q.DiscountAmount));
            }
            if (_q.ShippingFee != 0) Line("Shipping", Money(_q.ShippingFee));
            if (_q.OtherFees != 0) Line("Other fees", Money(_q.OtherFees));
            foreach (var t in _totals.TaxBreakdown)
                Line($"{_c.GetTaxLabel()} {Num(t.Rate)}% on {Money(t.TaxableAmount)}", Money(t.TaxAmount));

            col.Item().PaddingTop(4).Background(Accent).Padding(6).Row(r =>
            {
                r.RelativeItem().Text("GRAND TOTAL").FontColor(Colors.White).Bold();
                r.ConstantItem(120).AlignRight().Text(Money(_q.GrandTotal)).FontColor(Colors.White).Bold().FontSize(11);
            });
        });
    }

    private void ComposeFooter(IContainer container)
    {
        container.BorderTop(0.5f).BorderColor(Border).PaddingTop(4).Row(row =>
        {
            row.RelativeItem().Text($"{_c.CompanyName}  ·  {_q.QuotationNumber}").FontSize(8).FontColor(Muted);
            row.RelativeItem().AlignRight().Text(t =>
            {
                t.DefaultTextStyle(s => s.FontSize(8).FontColor(Muted));
                t.Span("Page ");
                t.CurrentPageNumber();
                t.Span(" of ");
                t.TotalPages();
            });
        });
    }
}

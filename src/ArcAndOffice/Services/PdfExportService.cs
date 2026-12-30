using System.Globalization;
using System.IO;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using ArcAndOffice.Models;

namespace ArcAndOffice.Services;

public interface IPdfExportService
{
    /// <summary>Renders the quotation to an A4 PDF at <paramref name="filePath"/>.</summary>
    void Export(Quotation quotation, CompanySettings company, string filePath);

    /// <summary>Renders the quotation to a temporary file and returns its path.</summary>
    string CreatePreview(Quotation quotation, CompanySettings company);

    /// <summary>Renders an invoice, delivery order, receipt or credit note (with its lines loaded).</summary>
    void Export(DocumentSummary document, CompanySettings company, string filePath);
    string CreatePreview(DocumentSummary document, CompanySettings company);
}

public class PdfExportService : IPdfExportService
{
    public void Export(Quotation quotation, CompanySettings company, string filePath)
    {
        new DocumentLayout(new PrintModelFactory(company).From(quotation), company).GeneratePdf(filePath);
    }

    public void Export(DocumentSummary document, CompanySettings company, string filePath)
    {
        new DocumentLayout(new PrintModelFactory(company).From(document), company).GeneratePdf(filePath);
    }

    public string CreatePreview(Quotation quotation, CompanySettings company)
    {
        var path = PreviewPath(quotation.QuotationNumber);
        Export(quotation, company, path);
        return path;
    }

    public string CreatePreview(DocumentSummary document, CompanySettings company)
    {
        var path = PreviewPath(document.Document.Number ?? $"{document.TypeLabel} draft");
        Export(document, company, path);
        return path;
    }

    private static string PreviewPath(string name)
    {
        var dir = Path.Combine(Path.GetTempPath(), "ArcAndOffice", "Preview");
        Directory.CreateDirectory(dir);

        // Best-effort cleanup of old previews (files may still be open in a viewer).
        foreach (var old in Directory.GetFiles(dir, "*.pdf").Where(f => File.GetCreationTime(f) < DateTime.Now.AddDays(-1)))
        {
            try { File.Delete(old); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        var safeName = string.Concat(name.Split(Path.GetInvalidFileNameChars()));
        return Path.Combine(dir, $"{safeName}_preview_{DateTime.Now:HHmmss}.pdf");
    }
}

/// <summary>QuestPDF layout shared by every document type. White paper and black ink; orange is only a thin rule.</summary>
internal sealed class DocumentLayout : IDocument
{
    private const string Ink = "#141312";
    private const string Rule = "#E35205";
    private const string Tint = "#F7F5F1";
    private const string Muted = "#5C5750";
    private const string Border = "#D6D1C8";
    private const string StampColor = "#B3261E";

    private readonly PrintModel _m;
    private readonly CompanySettings _c;
    private readonly PrintModelFactory _format;
    private readonly CultureInfo _culture = CultureInfo.CurrentCulture;

    public DocumentLayout(PrintModel model, CompanySettings company)
    {
        _m = model;
        _c = company;
        _format = new PrintModelFactory(company);
    }

    public DocumentMetadata GetMetadata() => new()
    {
        Title = $"{_m.Title} {_m.Number}",
        Author = _c.CompanyName,
        Creator = "ArcAndOffice"
    };

    private string Money(decimal value) => _format.Money(value);
    private string Num(decimal value) => _format.Number(value);

    public void Compose(IDocumentContainer container)
    {
        container.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(36);
            page.PageColor(Colors.White);
            page.DefaultTextStyle(x => x.FontSize(9.5f).FontFamily("Lato") /* bundled with QuestPDF: identical output on every machine */.FontColor(Ink));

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
                        c.Item().Text(_c.CompanyName).FontSize(14).Bold().FontColor(Ink);
                        if (!string.IsNullOrWhiteSpace(_c.Address)) c.Item().Text(_c.Address).FontColor(Muted);
                        var contact = string.Join("  |  ", new[] { _c.Phone, _c.Email, _c.Website }.Where(s => !string.IsNullOrWhiteSpace(s)));
                        if (contact.Length > 0) c.Item().Text(contact).FontColor(Muted);
                        if (!string.IsNullOrWhiteSpace(_c.TaxId)) c.Item().Text($"Tax ID: {_c.TaxId}").FontColor(Muted);
                    });
                });

                // Document meta block
                row.ConstantItem(190).Column(c =>
                {
                    c.Item().AlignRight().Text(_m.Title).FontSize(_m.Title.Length > 10 ? 16 : 22).Bold();
                    if (_m.Stamp is not null) c.Item().AlignRight().Text(_m.Stamp).Bold().FontColor(StampColor);
                    c.Item().PaddingTop(4).AlignRight().Table(t =>
                    {
                        t.ColumnsDefinition(cd => { cd.RelativeColumn(); cd.RelativeColumn(1.3f); });
                        void Meta(string label, string value)
                        {
                            t.Cell().AlignRight().PaddingRight(6).Text(label).FontColor(Muted);
                            t.Cell().AlignRight().Text(value).SemiBold();
                        }
                        foreach (var (label, value) in _m.Meta) Meta(label, value);
                    });
                });
            });

            col.Item().PaddingTop(10).LineHorizontal(1.5f).LineColor(Rule);
        });
    }

    private void ComposeContent(IContainer container)
    {
        container.Column(col =>
        {
            col.Spacing(14);

            // Bill to
            col.Item().Background(Tint).Padding(10).Column(c =>
            {
                c.Item().Text(_m.PartyCaption).FontSize(8).Bold().FontColor(Ink);
                c.Item().PaddingTop(2).Text(string.IsNullOrWhiteSpace(_m.ClientName) ? "-" : _m.ClientName).FontSize(11).Bold();
                if (!string.IsNullOrWhiteSpace(_m.ClientContact)) c.Item().Text($"Attn: {_m.ClientContact}");
                if (!string.IsNullOrWhiteSpace(_m.ClientAddress)) c.Item().Text(_m.ClientAddress);
                var contact = string.Join("  |  ", new[] { _m.ClientPhone, _m.ClientEmail }.Where(s => !string.IsNullOrWhiteSpace(s)));
                if (contact.Length > 0) c.Item().Text(contact).FontColor(Muted);
                if (!string.IsNullOrWhiteSpace(_m.ClientTaxId)) c.Item().Text($"Tax ID: {_m.ClientTaxId}").FontColor(Muted);
            });

            if (!string.IsNullOrWhiteSpace(_m.Project) || !string.IsNullOrWhiteSpace(_m.ProjectDescription))
            {
                col.Item().Column(c =>
                {
                    if (!string.IsNullOrWhiteSpace(_m.Project))
                        c.Item().Text(t => { t.Span("Project: ").FontColor(Muted); t.Span(_m.Project).Bold(); });
                    if (!string.IsNullOrWhiteSpace(_m.ProjectDescription))
                        c.Item().PaddingTop(2).Text(_m.ProjectDescription);
                });
            }

            if (_m.Details.Count > 0) col.Item().Element(ComposeDetails);
            if (_m.Lines.Count > 0) col.Item().Element(ComposeItemsTable);
            if (_m.GrandTotal is not null) col.Item().Element(ComposeTotals);

            if (!string.IsNullOrWhiteSpace(_m.Notes))
            {
                col.Item().Column(c =>
                {
                    c.Item().Text(_m.NotesCaption).Bold().FontColor(Ink);
                    c.Item().PaddingTop(3).Text(_m.Notes);
                });
            }

            if (!string.IsNullOrWhiteSpace(_m.Terms))
            {
                col.Item().Column(c =>
                {
                    c.Item().Text("Terms & Conditions").Bold().FontColor(Ink);
                    c.Item().PaddingTop(3).Text(_m.Terms).FontSize(8.5f);
                });
            }

            if (_m.ShowBankDetails && !string.IsNullOrWhiteSpace(_c.BankAccountDetails))
            {
                col.Item().ShowEntire().Border(0.75f).BorderColor(Border).Padding(8).Column(c =>
                {
                    c.Item().Text("Payment / Bank Details").Bold().FontColor(Ink);
                    c.Item().PaddingTop(3).Text(_c.BankAccountDetails).FontSize(8.5f);
                });
            }

            col.Item().PaddingTop(20).ShowEntire().Row(row =>
            {
                row.RelativeItem().Element(c => Signature(c, _m.SignatureLeft));
                row.ConstantItem(40);
                if (_m.SignatureRight is { } right) row.RelativeItem().Element(c => Signature(c, right));
                else row.RelativeItem();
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

    private void ComposeDetails(IContainer container)
    {
        container.Column(col =>
        {
            foreach (var (label, value) in _m.Details)
                col.Item().BorderBottom(0.5f).BorderColor(Border).PaddingVertical(6).Row(r =>
                {
                    r.ConstantItem(130).Text(label).FontColor(Muted);
                    r.RelativeItem().Text(value).SemiBold();
                });
        });
    }

    private void ComposeItemsTable(IContainer container)
    {
        var prices = _m.ShowPrices;
        var hasDiscounts = prices && _m.Lines.Any(i => i.DiscountValue > 0);
        var hasTax = prices && _m.Lines.Any(i => i.TaxRate > 0);

        container.Table(table =>
        {
            table.ColumnsDefinition(cd =>
            {
                cd.ConstantColumn(24);      // #
                cd.RelativeColumn(4);       // item
                cd.RelativeColumn(1.1f);    // qty
                cd.RelativeColumn(1.1f);    // unit
                if (prices) cd.RelativeColumn(1.6f); // unit price
                if (hasDiscounts) cd.RelativeColumn(1.3f); // discount
                if (hasTax) cd.RelativeColumn(1f);         // tax %
                if (prices) cd.RelativeColumn(1.8f); // total
            });

            table.Header(h =>
            {
                IContainer Head(IContainer c) => c.Background(Ink).PaddingVertical(5).PaddingHorizontal(4);
                h.Cell().Element(Head).Text("#").FontColor(Colors.White).Bold();
                h.Cell().Element(Head).Text("Item / Description").FontColor(Colors.White).Bold();
                h.Cell().Element(Head).AlignRight().Text("Qty").FontColor(Colors.White).Bold();
                h.Cell().Element(Head).Text("Unit").FontColor(Colors.White).Bold();
                if (prices) h.Cell().Element(Head).AlignRight().Text("Unit Price").FontColor(Colors.White).Bold();
                if (hasDiscounts) h.Cell().Element(Head).AlignRight().Text("Discount").FontColor(Colors.White).Bold();
                if (hasTax) h.Cell().Element(Head).AlignRight().Text($"{_c.GetTaxLabel()} %").FontColor(Colors.White).Bold();
                if (prices) h.Cell().Element(Head).AlignRight().Text("Amount").FontColor(Colors.White).Bold();
            });

            var index = 1;
            foreach (var item in _m.Lines)
            {
                var zebra = index % 2 == 0 ? "#FBFAF8" : "#FFFFFF";
                IContainer Cell(IContainer c) => c.Background(zebra).BorderBottom(0.5f).BorderColor(Border).PaddingVertical(5).PaddingHorizontal(4);

                table.Cell().Element(Cell).Text(index.ToString(_culture));
                table.Cell().Element(Cell).Column(c =>
                {
                    c.Item().Text(item.Name).SemiBold();
                    if (!string.IsNullOrWhiteSpace(item.Description))
                        c.Item().Text(item.Description).FontSize(8).FontColor(Muted);
                });
                table.Cell().Element(Cell).AlignRight().Text(Num(item.Quantity));
                table.Cell().Element(Cell).Text(item.Unit);
                if (prices) table.Cell().Element(Cell).AlignRight().Text(Money(item.UnitPrice));
                if (hasDiscounts)
                {
                    var disc = item.DiscountValue <= 0 ? "-"
                        : item.DiscountType == DiscountType.Percentage ? $"{Num(item.DiscountValue)}%" : Money(item.DiscountValue);
                    table.Cell().Element(Cell).AlignRight().Text(disc);
                }
                if (hasTax)
                    table.Cell().Element(Cell).AlignRight().Text(item.TaxRate > 0 ? $"{Num(item.TaxRate)}%" : "-");
                if (prices) table.Cell().Element(Cell).AlignRight().Text(Money(item.Total)).SemiBold();
                index++;
            }
        });
    }

    private void ComposeTotals(IContainer container)
    {
        container.ShowEntire().AlignRight().Width(300).Column(col =>
        {
            foreach (var (label, value) in _m.Totals)
                col.Item().PaddingVertical(2).Row(r =>
                {
                    r.RelativeItem().Text(label).FontColor(Muted);
                    r.ConstantItem(110).AlignRight().Text(value);
                });

            var (totalLabel, total) = _m.GrandTotal!.Value;
            col.Item().PaddingTop(4).Background(Ink).Padding(6).Row(r =>
            {
                r.RelativeItem().Text(totalLabel).FontColor(Colors.White).Bold();
                r.ConstantItem(120).AlignRight().Text(total).FontColor(Colors.White).Bold().FontSize(11);
            });
        });
    }

    private void ComposeFooter(IContainer container)
    {
        container.BorderTop(0.5f).BorderColor(Border).PaddingTop(4).Row(row =>
        {
            row.RelativeItem().Text($"{_c.CompanyName}  ·  {_m.Number}").FontSize(8).FontColor(Muted);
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

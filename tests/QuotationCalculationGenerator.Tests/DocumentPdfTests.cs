using System.IO;
using QuestPDF.Infrastructure;
using QuotationCalculationGenerator.Models;
using QuotationCalculationGenerator.Services;

namespace QuotationCalculationGenerator.Tests;

public sealed class DocumentPdfTests
{
    /// <summary>Set to a folder to keep the PDFs for checking by eye.</summary>
    private static readonly string? KeepIn = Environment.GetEnvironmentVariable("QCG_PDF_OUT");

    [Theory]
    [InlineData(DocumentType.Invoice, DocumentStatus.Issued)]
    [InlineData(DocumentType.Invoice, DocumentStatus.Draft)]
    [InlineData(DocumentType.DeliveryOrder, DocumentStatus.Issued)]
    [InlineData(DocumentType.Receipt, DocumentStatus.Issued)]
    [InlineData(DocumentType.CreditNote, DocumentStatus.Voided)]
    public void EveryDocumentType_ProducesAPdf(DocumentType type, DocumentStatus status)
    {
        QuestPDF.Settings.License = LicenseType.Community;
        var path = Path.Combine(KeepIn ?? Path.GetTempPath(), $"{type}-{status}{(KeepIn is null ? Guid.NewGuid().ToString("N") : "")}.pdf");
        new PdfExportService().Export(Sample(type, status), new CompanySettings { BankAccountDetails = "Bank 123" }, path);
        try
        {
            Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(path), 0, 4));
        }
        finally
        {
            if (KeepIn is null) File.Delete(path);
        }
    }

    [Fact]
    public void DeliveryOrder_HasNoPrices()
    {
        var m = new PrintModelFactory(new CompanySettings()).From(Sample(DocumentType.DeliveryOrder, DocumentStatus.Issued));
        Assert.False(m.ShowPrices);
        Assert.Empty(m.Totals);
        Assert.Null(m.GrandTotal);
        Assert.False(m.ShowBankDetails);
    }

    [Fact]
    public void DraftAndVoid_AreStamped()
    {
        var f = new PrintModelFactory(new CompanySettings());
        Assert.StartsWith("DRAFT", f.From(Sample(DocumentType.Invoice, DocumentStatus.Draft)).Stamp);
        Assert.Equal("VOID", f.From(Sample(DocumentType.Invoice, DocumentStatus.Voided)).Stamp);
        Assert.Null(f.From(Sample(DocumentType.Invoice, DocumentStatus.Issued)).Stamp);
    }

    private static DocumentSummary Sample(DocumentType type, DocumentStatus status)
    {
        var d = new BusinessDocument
        {
            Type = type, Status = status, Number = status == DocumentStatus.Draft ? null : "XX-2026-0001",
            DueDate = type == DocumentType.Invoice ? DateTime.Today.AddDays(30) : null,
            ClientCompanyName = "Kedai Contoh Sdn Bhd", ClientAddress = "1 Jalan Contoh\n50000 Kuala Lumpur",
            Reference = "REF-9", PaymentMethod = "DuitNow", GrandTotal = 1080m, Notes = "Sample"
        };
        if (type != DocumentType.Receipt)
        {
            d.Subtotal = 1000m; d.TaxAmount = 80m;
            d.Items.Add(new BusinessDocumentItem { ItemName = "IT Consulting", Description = "Senior consultant", Quantity = 2, Unit = "day", UnitPrice = 500m, TaxRate = 8m, LineTotal = 1000m });
            d.TaxLines.Add(new DocumentTaxLine { Rate = 8m, TaxableAmount = 1000m, TaxAmount = 80m });
        }
        return new DocumentSummary(d, type == DocumentType.Invoice ? "QT-2026-0001" : "INV-2026-0001", 0, 0);
    }
}

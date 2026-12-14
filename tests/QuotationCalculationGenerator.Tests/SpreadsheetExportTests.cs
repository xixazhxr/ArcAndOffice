using System.IO;
using System.Text;
using ClosedXML.Excel;
using QuotationCalculationGenerator.Models;
using QuotationCalculationGenerator.Services;

namespace QuotationCalculationGenerator.Tests;

public sealed class SpreadsheetExportTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "qcg-xlsx-tests", Guid.NewGuid().ToString("N"));
    private readonly SpreadsheetExportService _sheets = new();
    private readonly CompanySettings _company = new() { CompanyName = "Syarikat Contoh Sdn. Bhd.", BankAccountDetails = "Maybank 1234" };

    public SpreadsheetExportTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static Quotation Sample() => new()
    {
        QuotationNumber = "QT-2026-0042",
        IssueDate = new DateTime(2026, 11, 16),
        ExpiryDate = new DateTime(2026, 12, 16),
        Status = QuotationStatus.Sent,
        ClientCompanyName = "Client, \"Quoted\" Bhd.",
        ClientAddress = "Lot 1\nKuala Lumpur",
        Items =
        {
            new QuotationItem { SortOrder = 0, ItemName = "Laptop", Description = "=cmd|' /C calc'!A0", Quantity = 2, Unit = "unit", UnitPrice = 4500m, DiscountType = DiscountType.Percentage, DiscountValue = 10, TaxRate = 8m, LineTotal = 8100m },
            new QuotationItem { SortOrder = 1, ItemName = "Setup", Quantity = 3, Unit = "hour", UnitPrice = 150m, TaxRate = 8m, LineTotal = 450m },
        },
        Subtotal = 8550m, TaxRate = 8m, TaxAmount = 684m, ShippingFee = 20m, GrandTotal = 9254m,
        Notes = "Line one\nLine two"
    };

    [Fact]
    public void CompanySettings_DefaultsToRinggit()
    {
        Assert.Equal("RM", new CompanySettings().CurrencySymbol);
    }

    [Fact]
    public void Quotation_Xlsx_ContainsItemsTotalsAndRmFormat()
    {
        var path = Path.Combine(_dir, "q.xlsx");
        _sheets.ExportQuotation(Sample(), _company, path);

        using var wb = new XLWorkbook(path);
        var ws = wb.Worksheet("Quotation");
        var cells = ws.CellsUsed().ToList();

        Assert.Contains(cells, c => c.GetString() == "QT-2026-0042");
        Assert.Contains(cells, c => c.GetString() == "Laptop");
        var grand = cells.Single(c => c.GetString() == "GRAND TOTAL").CellRight();
        Assert.Equal(9254m, (decimal)grand.GetDouble());
        Assert.Contains("RM", grand.Style.NumberFormat.Format);
    }

    [Fact]
    public void Quotation_Csv_IsEscapedAndUsesInvariantNumbers()
    {
        var path = Path.Combine(_dir, "q.csv");
        _sheets.ExportQuotation(Sample(), _company, path);

        var bytes = File.ReadAllBytes(path);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes.Take(3)); // UTF-8 BOM for Excel
        var text = Encoding.UTF8.GetString(bytes);

        Assert.Contains("Currency,RM", text);
        Assert.Contains("\"Client, \"\"Quoted\"\" Bhd.\"", text);           // comma + quote escaping
        Assert.Contains("1,Laptop,'=cmd", text);                             // formula injection neutralised
        Assert.Contains("4500.00", text);
        Assert.Contains("Grand Total (RM),9254.00", text);
        Assert.Contains("\"Line one\nLine two\"", text.Replace("\r\n", "\n")); // multi-line kept in one field
    }

    [Fact]
    public void List_Xlsx_HasTableWithTotalsRow()
    {
        var a = Sample();
        var b = Sample(); b.QuotationNumber = "QT-2026-0043"; b.GrandTotal = 100m;
        var path = Path.Combine(_dir, "list.xlsx");
        _sheets.ExportQuotationList(new[] { a, b }, _company, path);

        using var wb = new XLWorkbook(path);
        var ws = wb.Worksheet("Quotations");
        var table = ws.Table("Quotations");
        Assert.Equal(2, table.DataRange.RowCount());
        Assert.True(table.ShowTotalsRow);
        Assert.Equal("QT-2026-0043", ws.Cell(3, 1).GetString());
    }

    [Fact]
    public void List_Csv_HasHeaderAndOneRowPerQuotation()
    {
        var path = Path.Combine(_dir, "list.csv");
        _sheets.ExportQuotationList(new[] { Sample(), Sample() }, _company, path);

        var lines = File.ReadAllText(path).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, lines.Length);
        Assert.StartsWith("Quotation #,Revision,Issue Date", lines[0]);
        Assert.Contains("Grand Total (RM)", lines[0]);
        Assert.Contains("2026-11-16", lines[1]);
    }

    [Theory]
    [InlineData("q.pdf")]
    [InlineData("q.xlsx")]
    [InlineData("q.csv")]
    public void ExportService_RoutesByExtension(string fileName)
    {
        QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;
        var export = new QuotationExportService(new PdfExportService(), _sheets);
        var path = Path.Combine(_dir, fileName);
        export.ExportQuotation(Sample(), _company, path);
        Assert.True(new FileInfo(path).Length > 0);
    }

    [Fact]
    public void ExportService_RejectsUnknownExtension()
    {
        var export = new QuotationExportService(new PdfExportService(), _sheets);
        Assert.Throws<NotSupportedException>(() => export.ExportQuotation(Sample(), _company, Path.Combine(_dir, "q.txt")));
    }
}

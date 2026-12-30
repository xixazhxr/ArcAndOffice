using System.Globalization;
using System.IO;
using System.Text;
using ClosedXML.Excel;
using ArcAndOffice.Models;

namespace ArcAndOffice.Services;

public interface ISpreadsheetExportService
{
    /// <summary>Exports one quotation (header, client, line items, totals, terms). Format chosen by extension: .xlsx or .csv.</summary>
    void ExportQuotation(Quotation quotation, CompanySettings company, string filePath);

    /// <summary>Exports a list of quotations as a flat table. Format chosen by extension: .xlsx or .csv.</summary>
    void ExportQuotationList(IEnumerable<Quotation> quotations, CompanySettings company, string filePath);
}

public class SpreadsheetExportService : ISpreadsheetExportService
{
    private const string HeaderFill = "#141312";
    private const string LightFill = "#F7F5F1";

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly CalculationService Calc = new();

    public void ExportQuotation(Quotation quotation, CompanySettings company, string filePath)
    {
        if (IsCsv(filePath)) WriteQuotationCsv(quotation, company, filePath);
        else WriteQuotationXlsx(quotation, company, filePath);
    }

    public void ExportQuotationList(IEnumerable<Quotation> quotations, CompanySettings company, string filePath)
    {
        var list = quotations.ToList();
        if (IsCsv(filePath)) WriteListCsv(list, company, filePath);
        else WriteListXlsx(list, company, filePath);
    }

    private static bool IsCsv(string path) => string.Equals(Path.GetExtension(path), ".csv", StringComparison.OrdinalIgnoreCase);

    /// <summary>Excel number format that shows the currency symbol, e.g. "RM"#,##0.00.</summary>
    private static string MoneyFormat(CompanySettings c) => $"\"{c.CurrencySymbol.Replace("\"", "")}\"#,##0.00";

    private static string DiscountLabel(DiscountType type, decimal value, string currency) =>
        value <= 0 ? "" : type == DiscountType.Percentage ? $"{value.ToString("0.##", Inv)}%" : $"{currency}{value.ToString("N2", Inv)}";

    #region Single quotation – XLSX

    private static void WriteQuotationXlsx(Quotation q, CompanySettings c, string path)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Quotation");
        var money = MoneyFormat(c);
        ws.Style.Font.FontName = "Calibri";
        ws.Style.Font.FontSize = 10;

        // Company header
        ws.Cell(1, 1).Value = c.CompanyName;
        ws.Cell(1, 1).Style.Font.SetBold().Font.SetFontSize(16).Font.SetFontColor(XLColor.FromHtml(HeaderFill));
        var row = 2;
        foreach (var line in new[] { Flatten(c.Address), JoinNonEmpty("  |  ", c.Phone, c.Email, c.Website), Prefix("Tax ID: ", c.TaxId) })
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            ws.Cell(row++, 1).Value = line;
        }

        ws.Cell(1, 8).Value = "QUOTATION";
        ws.Range(1, 8, 1, 10).Merge().Style.Font.SetBold().Font.SetFontSize(18)
            .Font.SetFontColor(XLColor.FromHtml(HeaderFill)).Alignment.SetHorizontal(XLAlignmentHorizontalValues.Right);
        var metaRow = 2;
        void Meta(string label, object value, string? format = null)
        {
            ws.Cell(metaRow, 9).Value = label;
            ws.Cell(metaRow, 9).Style.Font.SetFontColor(XLColor.Gray).Alignment.SetHorizontal(XLAlignmentHorizontalValues.Right);
            var cell = ws.Cell(metaRow, 10);
            cell.Value = XLCellValue.FromObject(value);
            cell.Style.Font.SetBold().Alignment.SetHorizontal(XLAlignmentHorizontalValues.Right);
            if (format is not null) cell.Style.DateFormat.Format = format;
            metaRow++;
        }
        Meta("Quotation #", q.QuotationNumber);
        Meta("Issue date", q.IssueDate, "dd mmm yyyy");
        Meta("Valid until", q.ExpiryDate, "dd mmm yyyy");
        Meta("Status", q.Status.ToString());
        Meta("Currency", c.CurrencySymbol);

        // Client block
        row = Math.Max(row, metaRow) + 1;
        ws.Cell(row, 1).Value = "QUOTATION FOR";
        ws.Cell(row, 1).Style.Font.SetBold().Font.SetFontColor(XLColor.FromHtml(HeaderFill));
        var clientStart = row;
        row++;
        ws.Cell(row, 1).Value = q.ClientCompanyName;
        ws.Cell(row++, 1).Style.Font.SetBold().Font.SetFontSize(12);
        foreach (var line in new[] { Prefix("Attn: ", q.ClientContactPerson), Flatten(q.ClientAddress),
                     JoinNonEmpty("  |  ", q.ClientPhone, q.ClientEmail), Prefix("Tax ID: ", q.ClientTaxId) })
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            ws.Cell(row++, 1).Value = line;
        }
        ws.Range(clientStart, 1, row - 1, 10).Style.Fill.SetBackgroundColor(XLColor.FromHtml(LightFill));

        // Line items
        row++;
        var headerRow = row;
        var taxLabel = c.GetTaxLabel();
        string[] headers = { "#", "Item", "Description", "Qty", "Unit", "Unit Price", "Discount", "Discount Type", $"{taxLabel} %", "Amount" };
        for (var i = 0; i < headers.Length; i++) ws.Cell(row, i + 1).Value = headers[i];
        var header = ws.Range(row, 1, row, headers.Length);
        header.Style.Font.SetBold().Font.SetFontColor(XLColor.White).Fill.SetBackgroundColor(XLColor.FromHtml(HeaderFill));
        row++;

        var n = 1;
        foreach (var item in q.Items.OrderBy(i => i.SortOrder))
        {
            ws.Cell(row, 1).Value = n++;
            ws.Cell(row, 2).Value = item.ItemName;
            ws.Cell(row, 3).Value = item.Description ?? "";
            ws.Cell(row, 4).Value = item.Quantity;
            ws.Cell(row, 5).Value = item.Unit;
            ws.Cell(row, 6).Value = item.UnitPrice;
            ws.Cell(row, 7).Value = item.DiscountValue;
            ws.Cell(row, 8).Value = item.DiscountValue > 0 ? (item.DiscountType == DiscountType.Percentage ? "%" : "Fixed") : "";
            ws.Cell(row, 9).Value = item.TaxRate;
            ws.Cell(row, 10).Value = item.LineTotal;
            ws.Cell(row, 4).Style.NumberFormat.Format = "#,##0.##";
            ws.Cell(row, 6).Style.NumberFormat.Format = money;
            ws.Cell(row, 7).Style.NumberFormat.Format = item.DiscountType == DiscountType.Percentage ? "0.##\"%\"" : money;
            ws.Cell(row, 9).Style.NumberFormat.Format = "0.##\"%\"";
            ws.Cell(row, 10).Style.NumberFormat.Format = money;
            ws.Cell(row, 3).Style.Alignment.SetWrapText();
            row++;
        }
        if (row > headerRow + 1)
            ws.Range(headerRow + 1, 1, row - 1, 10).Style.Border.SetBottomBorder(XLBorderStyleValues.Hair)
                .Border.SetBottomBorderColor(XLColor.LightGray);

        // Totals
        row++;
        void Total(string label, decimal value, bool grand = false)
        {
            ws.Cell(row, 9).Value = label;
            ws.Cell(row, 10).Value = value;
            ws.Cell(row, 10).Style.NumberFormat.Format = money;
            ws.Cell(row, 9).Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Right);
            if (grand)
            {
                var r = ws.Range(row, 9, row, 10);
                r.Style.Font.SetBold().Font.SetFontColor(XLColor.White).Fill.SetBackgroundColor(XLColor.FromHtml(HeaderFill));
                ws.Cell(row, 10).Style.Font.SetFontSize(12);
            }
            row++;
        }
        Total("Subtotal", q.Subtotal);
        if (q.DiscountAmount > 0)
            Total(q.DiscountType == DiscountType.Percentage ? $"Discount ({q.DiscountValue.ToString("0.##", Inv)}%)" : "Discount", -q.DiscountAmount);
        if (q.ShippingFee != 0) Total("Shipping", q.ShippingFee);
        if (q.OtherFees != 0) Total("Other fees", q.OtherFees);
        foreach (var t in Calc.CalculateTotals(q).TaxBreakdown)
            Total($"{taxLabel} {t.Rate.ToString("0.##", Inv)}% on {c.CurrencySymbol}{t.TaxableAmount.ToString("N2", Inv)}", t.TaxAmount);
        Total("GRAND TOTAL", q.GrandTotal, grand: true);

        // Notes, terms, bank details
        row++;
        if (!string.IsNullOrWhiteSpace(q.ProjectName) || !string.IsNullOrWhiteSpace(q.ProjectDescription))
            row = TextBlock(ws, row, "Project", string.Join(Environment.NewLine, new[] { q.ProjectName, q.ProjectDescription }.Where(s => !string.IsNullOrWhiteSpace(s))));
        row = TextBlock(ws, row, "Notes", q.Notes);
        row = TextBlock(ws, row, "Terms & Conditions", q.TermsAndConditions);
        TextBlock(ws, row, "Payment / Bank Details", c.BankAccountDetails);

        // Layout
        ws.Column(1).Width = 5;
        ws.Column(2).Width = 30;
        ws.Column(3).Width = 38;
        ws.Column(4).Width = 8;
        ws.Column(5).Width = 9;
        ws.Column(6).Width = 14;
        ws.Column(7).Width = 11;
        ws.Column(8).Width = 13;
        ws.Column(9).Width = 26;
        ws.Column(10).Width = 16;
        ws.PageSetup.PaperSize = XLPaperSize.A4Paper;
        ws.PageSetup.FitToPages(1, 0);
        ws.PageSetup.Margins.SetLeft(0.5).SetRight(0.5);

        wb.SaveAs(path);
    }

    private static int TextBlock(IXLWorksheet ws, int row, string title, string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return row;
        ws.Cell(row, 1).Value = title;
        ws.Cell(row, 1).Style.Font.SetBold().Font.SetFontColor(XLColor.FromHtml(HeaderFill));
        row++;
        foreach (var line in text.Replace("\r", "").Split('\n'))
            ws.Cell(row++, 1).Value = line;
        return row + 1;
    }

    #endregion

    #region Single quotation – CSV

    private static void WriteQuotationCsv(Quotation q, CompanySettings c, string path)
    {
        var csv = new CsvWriter();
        csv.Row("Quotation Number", q.QuotationNumber);
        csv.Row("Revision", q.RevisionNumber.ToString(Inv));
        csv.Row("Issue Date", q.IssueDate.ToString("yyyy-MM-dd", Inv));
        csv.Row("Valid Until", q.ExpiryDate.ToString("yyyy-MM-dd", Inv));
        csv.Row("Status", q.Status.ToString());
        csv.Row("Currency", c.CurrencySymbol);
        csv.Row("Company", c.CompanyName);
        csv.Row("Client", q.ClientCompanyName);
        csv.Row("Contact Person", q.ClientContactPerson);
        csv.Row("Client Email", q.ClientEmail);
        csv.Row("Client Phone", q.ClientPhone);
        csv.Row("Client Address", Flatten(q.ClientAddress));
        csv.Row("Client Tax ID", q.ClientTaxId);
        if (!string.IsNullOrWhiteSpace(q.ProjectName)) csv.Row("Project", q.ProjectName);
        if (!string.IsNullOrWhiteSpace(q.ProjectDescription)) csv.Row("Project Description", Flatten(q.ProjectDescription));
        csv.Blank();

        csv.Row("No", "Item", "Description", "Quantity", "Unit", $"Unit Price ({c.CurrencySymbol})",
            "Discount", "Discount Type", "Tax Rate (%)", $"Line Total ({c.CurrencySymbol})");
        var n = 1;
        foreach (var i in q.Items.OrderBy(i => i.SortOrder))
        {
            csv.Row((n++).ToString(Inv), i.ItemName, i.Description, Num(i.Quantity), i.Unit, Money(i.UnitPrice),
                Num(i.DiscountValue), i.DiscountType == DiscountType.Percentage ? "Percentage" : "Fixed", Num(i.TaxRate), Money(i.LineTotal));
        }
        csv.Blank();

        csv.Row($"Subtotal ({c.CurrencySymbol})", Money(q.Subtotal));
        csv.Row($"Discount ({c.CurrencySymbol})", Money(q.DiscountAmount));
        csv.Row($"Shipping ({c.CurrencySymbol})", Money(q.ShippingFee));
        csv.Row($"Other Fees ({c.CurrencySymbol})", Money(q.OtherFees));
        csv.Row("Tax Rate on Shipping & Fees (%)", Num(q.ChargesTaxRate));
        foreach (var t in Calc.CalculateTotals(q).TaxBreakdown)
            csv.Row($"{c.GetTaxLabel()} {Num(t.Rate)}% on {Money(t.TaxableAmount)} ({c.CurrencySymbol})", Money(t.TaxAmount));
        csv.Row($"{c.GetTaxLabel()} Total ({c.CurrencySymbol})", Money(q.TaxAmount));
        csv.Row($"Grand Total ({c.CurrencySymbol})", Money(q.GrandTotal));

        if (!string.IsNullOrWhiteSpace(q.Notes)) { csv.Blank(); csv.Row("Notes", q.Notes); }
        if (!string.IsNullOrWhiteSpace(q.TermsAndConditions)) { csv.Blank(); csv.Row("Terms & Conditions", q.TermsAndConditions); }

        csv.Save(path);
    }

    #endregion

    #region Quotation list

    private static readonly string[] ListHeaders =
    {
        "Quotation #", "Revision", "Issue Date", "Valid Until", "Status", "Client", "Contact Person", "Client Email",
        "Subtotal", "Discount", "Tax", "Shipping", "Other Fees", "Grand Total"
    };

    private static void WriteListXlsx(List<Quotation> list, CompanySettings c, string path)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Quotations");
        var money = MoneyFormat(c);

        for (var i = 0; i < ListHeaders.Length; i++) ws.Cell(1, i + 1).Value = ListHeaders[i];

        var row = 2;
        foreach (var q in list)
        {
            ws.Cell(row, 1).Value = q.QuotationNumber;
            ws.Cell(row, 2).Value = q.RevisionNumber;
            ws.Cell(row, 3).Value = q.IssueDate;
            ws.Cell(row, 4).Value = q.ExpiryDate;
            ws.Cell(row, 5).Value = q.Status.ToString();
            ws.Cell(row, 6).Value = q.ClientCompanyName;
            ws.Cell(row, 7).Value = q.ClientContactPerson ?? "";
            ws.Cell(row, 8).Value = q.ClientEmail ?? "";
            ws.Cell(row, 9).Value = q.Subtotal;
            ws.Cell(row, 10).Value = q.DiscountAmount;
            ws.Cell(row, 11).Value = q.TaxAmount;
            ws.Cell(row, 12).Value = q.ShippingFee;
            ws.Cell(row, 13).Value = q.OtherFees;
            ws.Cell(row, 14).Value = q.GrandTotal;
            row++;
        }

        var lastRow = Math.Max(row - 1, 2); // a table needs at least one data row
        var table = ws.Range(1, 1, lastRow, ListHeaders.Length).CreateTable("Quotations");
        table.Theme = XLTableTheme.TableStyleMedium2;
        table.ShowTotalsRow = true;
        table.Field("Quotation #").TotalsRowLabel = $"Total ({list.Count})";
        foreach (var f in new[] { "Subtotal", "Discount", "Tax", "Shipping", "Other Fees", "Grand Total" })
            table.Field(f).TotalsRowFunction = XLTotalsRowFunction.Sum;

        ws.Range(2, 3, lastRow + 1, 4).Style.DateFormat.Format = "dd mmm yyyy";
        ws.Range(2, 9, lastRow + 1, 14).Style.NumberFormat.Format = money;
        ws.SheetView.FreezeRows(1);
        ws.Columns().AdjustToContents();
        ws.Column(6).Width = Math.Min(Math.Max(ws.Column(6).Width, 24), 45);

        wb.SaveAs(path);
    }

    private static void WriteListCsv(List<Quotation> list, CompanySettings c, string path)
    {
        var csv = new CsvWriter();
        csv.Row(ListHeaders.Take(8).Concat(ListHeaders.Skip(8).Select(h => $"{h} ({c.CurrencySymbol})")).ToArray());
        foreach (var q in list)
        {
            csv.Row(q.QuotationNumber, q.RevisionNumber.ToString(Inv), q.IssueDate.ToString("yyyy-MM-dd", Inv),
                q.ExpiryDate.ToString("yyyy-MM-dd", Inv), q.Status.ToString(), q.ClientCompanyName, q.ClientContactPerson,
                q.ClientEmail, Money(q.Subtotal), Money(q.DiscountAmount), Money(q.TaxAmount), Money(q.ShippingFee),
                Money(q.OtherFees), Money(q.GrandTotal));
        }
        csv.Save(path);
    }

    #endregion

    #region Helpers

    // CSV numbers use invariant culture and no currency symbol so they import cleanly into other tools.
    private static string Money(decimal v) => v.ToString("0.00", Inv);
    private static string Num(decimal v) => v.ToString("0.##", Inv);

    private static string Flatten(string? text) =>
        string.Join(", ", (text ?? "").Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    private static string JoinNonEmpty(string separator, params string?[] parts) =>
        string.Join(separator, parts.Where(p => !string.IsNullOrWhiteSpace(p)));

    private static string Prefix(string prefix, string? value) => string.IsNullOrWhiteSpace(value) ? "" : prefix + value;

    /// <summary>Minimal RFC 4180 CSV builder (UTF-8 with BOM so Excel detects the encoding).</summary>
    private sealed class CsvWriter
    {
        private readonly StringBuilder _sb = new();

        public void Row(params string?[] fields)
        {
            _sb.AppendJoin(',', fields.Select(Escape));
            _sb.Append("\r\n");
        }

        public void Blank() => _sb.Append("\r\n");

        public void Save(string path) => File.WriteAllText(path, _sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        private static string Escape(string? value)
        {
            value ??= "";
            // Neutralise spreadsheet formula injection (=, +, -, @ at the start of a text field).
            if (value.Length > 0 && "=+@".Contains(value[0])) value = "'" + value;
            return value.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0
                ? "\"" + value.Replace("\"", "\"\"") + "\""
                : value;
        }
    }

    #endregion
}

/// <summary>Single entry point that routes a quotation export to PDF, XLSX or CSV based on the file extension.</summary>
public interface IQuotationExportService
{
    const string QuotationFileFilter =
        "PDF document (*.pdf)|*.pdf|Excel workbook (*.xlsx)|*.xlsx|CSV file (*.csv)|*.csv";

    const string ListFileFilter =
        "Excel workbook (*.xlsx)|*.xlsx|CSV file (*.csv)|*.csv";

    void ExportQuotation(Quotation quotation, CompanySettings company, string filePath);
    void ExportQuotationList(IEnumerable<Quotation> quotations, CompanySettings company, string filePath);
}

public class QuotationExportService : IQuotationExportService
{
    private readonly IPdfExportService _pdf;
    private readonly ISpreadsheetExportService _spreadsheet;

    public QuotationExportService(IPdfExportService pdf, ISpreadsheetExportService spreadsheet)
    {
        _pdf = pdf;
        _spreadsheet = spreadsheet;
    }

    public void ExportQuotation(Quotation quotation, CompanySettings company, string filePath)
    {
        switch (Path.GetExtension(filePath).ToLowerInvariant())
        {
            case ".pdf": _pdf.Export(quotation, company, filePath); break;
            case ".xlsx":
            case ".csv": _spreadsheet.ExportQuotation(quotation, company, filePath); break;
            default: throw new NotSupportedException($"Unsupported export format '{Path.GetExtension(filePath)}'. Use .pdf, .xlsx or .csv.");
        }
    }

    public void ExportQuotationList(IEnumerable<Quotation> quotations, CompanySettings company, string filePath)
    {
        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        if (ext is not (".xlsx" or ".csv"))
            throw new NotSupportedException($"Unsupported export format '{ext}'. Use .xlsx or .csv.");
        _spreadsheet.ExportQuotationList(quotations, company, filePath);
    }
}

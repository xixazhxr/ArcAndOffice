using System.Globalization;
using System.IO;
using ClosedXML.Excel;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using ArcAndOffice.Models;

namespace ArcAndOffice.Accounting;

public interface IReportExportService
{
    void ExportPdf(ReportTable table, CompanySettings company, string path);
    void ExportXlsx(ReportTable table, CompanySettings company, string path);
}

/// <summary>Writes a <see cref="ReportTable"/> as a printable PDF or an Excel sheet with real numbers and dates.</summary>
public sealed class ReportExportService : IReportExportService
{
    private const string Ink = "#141312";
    private const string Rule = "#E35205";
    private const string Muted = "#5C5750";
    private const string Border = "#D6D1C8";
    private const string Tint = "#F7F5F1";

    public const string FileFilter = "PDF document (*.pdf)|*.pdf|Excel workbook (*.xlsx)|*.xlsx";

    // ------------------------------------------------------------------ PDF

    public void ExportPdf(ReportTable table, CompanySettings company, string path)
    {
        var wide = table.Columns.Count > 8;   // the twelve-month summaries need the width
        var culture = CultureInfo.CurrentCulture;

        Document.Create(document => document.Page(page =>
        {
            page.Size(wide ? PageSizes.A4.Landscape() : PageSizes.A4);
            page.Margin(28);
            page.DefaultTextStyle(x => x.FontSize(wide ? 7.5f : 9).FontFamily("Lato").FontColor(Ink));

            page.Header().Column(c =>
            {
                c.Item().Text(company.CompanyName).FontSize(10).Bold().FontColor(Muted);
                c.Item().Text(table.Title).FontSize(18).Bold();
                c.Item().Text($"{table.Subtitle}   ·   amounts in {company.CurrencySymbol}").FontColor(Muted);
                c.Item().PaddingTop(6).LineHorizontal(1.5f).LineColor(Rule);
                c.Item().Height(8);
            });

            page.Content().Column(c =>
            {
                if (table.IsEmpty)
                {
                    c.Item().PaddingTop(12).Text("Nothing to report for this period.").FontColor(Muted);
                    return;
                }

                c.Item().Table(t =>
                {
                    t.ColumnsDefinition(cd => { foreach (var col in table.Columns) cd.RelativeColumn(col.Weight); });
                    t.Header(h =>
                    {
                        foreach (var col in table.Columns)
                        {
                            var cell = h.Cell().Background(Ink).Padding(4);
                            (IsRight(col.Kind) ? cell.AlignRight() : cell.AlignLeft()).Text(col.Header).Bold().FontColor(Colors.White);
                        }
                    });

                    var index = 0;
                    foreach (var row in table.Rows)
                    {
                        var shade = row.IsTotal ? Tint : index++ % 2 == 0 ? "#FFFFFF" : "#FBFAF8";
                        for (var i = 0; i < table.Columns.Count; i++)
                        {
                            var col = table.Columns[i];
                            var text = Format(i < row.Cells.Count ? row.Cells[i] : null, col.Kind, culture);
                            var cell = t.Cell().Background(shade).BorderBottom(0.5f).BorderColor(Border).Padding(4);
                            if (row.IsTotal) cell = cell.BorderTop(0.75f).BorderColor(Ink);
                            var aligned = IsRight(col.Kind) ? cell.AlignRight() : cell.AlignLeft();
                            var span = aligned.Text(text);
                            if (row.IsTotal) span.Bold();
                        }
                    }
                });

                if (!string.IsNullOrWhiteSpace(table.Footnote))
                    c.Item().PaddingTop(10).Text(table.Footnote).FontSize(8).FontColor(Muted);
            });

            page.Footer().Row(r =>
            {
                r.RelativeItem().Text($"Generated {DateTime.Now:d MMM yyyy HH:mm}").FontSize(8).FontColor(Muted);
                r.RelativeItem().AlignRight().Text(t =>
                {
                    t.Span("Page ").FontSize(8).FontColor(Muted);
                    t.CurrentPageNumber().FontSize(8).FontColor(Muted);
                    t.Span(" of ").FontSize(8).FontColor(Muted);
                    t.TotalPages().FontSize(8).FontColor(Muted);
                });
            });
        })).GeneratePdf(path);
    }

    // ------------------------------------------------------------------ Excel

    public void ExportXlsx(ReportTable table, CompanySettings company, string path)
    {
        using var workbook = new XLWorkbook();
        var ws = workbook.Worksheets.Add(SheetName(table.Title));

        ws.Cell(1, 1).Value = company.CompanyName;
        ws.Cell(1, 1).Style.Font.SetBold().Font.SetFontColor(XLColor.FromHtml(Muted));
        ws.Cell(2, 1).Value = table.Title;
        ws.Cell(2, 1).Style.Font.SetBold().Font.SetFontSize(14);
        ws.Cell(3, 1).Value = $"{table.Subtitle}  ({company.CurrencySymbol})";
        ws.Cell(3, 1).Style.Font.SetFontColor(XLColor.FromHtml(Muted));

        const int headerRow = 5;
        var money = $"\"{company.CurrencySymbol}\"#,##0.00;-\"{company.CurrencySymbol}\"#,##0.00";

        for (var i = 0; i < table.Columns.Count; i++)
        {
            var cell = ws.Cell(headerRow, i + 1);
            cell.Value = table.Columns[i].Header;
            cell.Style.Font.SetBold().Font.SetFontColor(XLColor.White).Fill.SetBackgroundColor(XLColor.FromHtml(Ink));
            if (IsRight(table.Columns[i].Kind)) cell.Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Right);
        }

        var r = headerRow + 1;
        foreach (var row in table.Rows)
        {
            for (var i = 0; i < table.Columns.Count; i++)
            {
                var value = i < row.Cells.Count ? row.Cells[i] : null;
                var cell = ws.Cell(r, i + 1);
                switch (value)
                {
                    case null: break;
                    case decimal d: cell.Value = d; cell.Style.NumberFormat.Format = table.Columns[i].Kind == ReportColumnKind.Money ? money : "0"; break;
                    case int n: cell.Value = n; cell.Style.NumberFormat.Format = "0"; break;
                    case DateTime dt: cell.Value = dt; cell.Style.DateFormat.Format = "dd mmm yyyy"; break;
                    default: cell.Value = value.ToString(); break;
                }
                if (row.IsTotal) cell.Style.Font.SetBold().Border.SetTopBorder(XLBorderStyleValues.Thin);
            }
            r++;
        }

        if (!string.IsNullOrWhiteSpace(table.Footnote))
        {
            ws.Cell(r + 1, 1).Value = table.Footnote;
            ws.Cell(r + 1, 1).Style.Font.SetItalic().Font.SetFontColor(XLColor.FromHtml(Muted));
        }

        ws.SheetView.FreezeRows(headerRow);
        ws.Columns(1, table.Columns.Count).AdjustToContents(headerRow, Math.Max(headerRow, r - 1));
        workbook.SaveAs(path);
    }

    // ------------------------------------------------------------------ helpers

    private static bool IsRight(ReportColumnKind kind) => kind is ReportColumnKind.Money or ReportColumnKind.Integer;

    /// <summary>The text shown for a value, as the PDF and the on-screen grid print it.</summary>
    public static string Format(object? value, ReportColumnKind kind, CultureInfo culture) => value switch
    {
        null => string.Empty,
        decimal d when kind == ReportColumnKind.Money => d.ToString("N2", culture),
        decimal d => d.ToString("0", culture),
        int n => n.ToString(culture),
        DateTime dt => dt.ToString("dd MMM yyyy", culture),
        _ => value.ToString() ?? string.Empty
    };

    /// <summary>An Excel sheet name: at most 31 characters and none of  \ / ? * [ ] :</summary>
    private static string SheetName(string title)
    {
        var cleaned = new string(title.Where(c => !"\\/?*[]:".Contains(c)).ToArray()).Trim();
        return cleaned.Length == 0 ? "Report" : cleaned[..Math.Min(31, cleaned.Length)];
    }
}

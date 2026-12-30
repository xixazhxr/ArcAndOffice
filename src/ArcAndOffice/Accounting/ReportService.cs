using System.Globalization;
using ArcAndOffice.Data.Repositories;
using ArcAndOffice.Models;
using ArcAndOffice.Security;

namespace ArcAndOffice.Accounting;

public enum ReportKind
{
    MonthlyIncome,
    MonthlyExpense,
    AnnualIncome,
    AnnualExpense,
    OutstandingInvoices,
    CustomerPayments
}

public static class ReportKinds
{
    public static string Label(this ReportKind kind) => kind switch
    {
        ReportKind.MonthlyIncome => "Monthly Income Report",
        ReportKind.MonthlyExpense => "Monthly Expense Report",
        ReportKind.AnnualIncome => "Annual Income Summary",
        ReportKind.AnnualExpense => "Annual Expense Summary",
        ReportKind.OutstandingInvoices => "Outstanding Invoice Report",
        ReportKind.CustomerPayments => "Customer Payment Report",
        _ => kind.ToString()
    };

    /// <summary>Whether the report is for one month (needs a month) rather than a whole year or today.</summary>
    public static bool NeedsMonth(this ReportKind kind) => kind is ReportKind.MonthlyIncome or ReportKind.MonthlyExpense;

    /// <summary>Outstanding invoices are as of today, so they need no period.</summary>
    public static bool NeedsYear(this ReportKind kind) => kind != ReportKind.OutstandingInvoices;
}

public enum ReportColumnKind { Text, Date, Money, Integer }

public sealed record ReportColumn(string Header, ReportColumnKind Kind = ReportColumnKind.Text, float Weight = 1f);

/// <summary>A row of values in column order: text, <see cref="DateTime"/>, or decimal / int. A total row is drawn in bold.</summary>
public sealed record ReportRow(IReadOnlyList<object?> Cells, bool IsTotal = false);

/// <summary>A finished report: what the screen shows and what the PDF and Excel files contain.</summary>
public sealed record ReportTable(string Title, string Subtitle, IReadOnlyList<ReportColumn> Columns, IReadOnlyList<ReportRow> Rows,
    string? Footnote = null)
{
    public bool IsEmpty => Rows.Count == 0;
}

public interface IReportService
{
    Task<ReportTable> BuildAsync(ReportKind kind, int year, int month);
}

/// <summary>Builds the reports from the same figures the Accounts pages show, so the totals always agree.</summary>
public sealed class ReportService : IReportService
{
    private readonly IAccountingService _accounts;
    private readonly IDocumentRepository _documents;
    private readonly ICurrentUser _user;
    private readonly TimeProvider _time;

    public ReportService(IAccountingService accounts, IDocumentRepository documents, ICurrentUser user, TimeProvider time)
    {
        _accounts = accounts;
        _documents = documents;
        _user = user;
        _time = time;
    }

    private static readonly string[] MonthNames = CultureInfo.InvariantCulture.DateTimeFormat.AbbreviatedMonthNames[..12];

    public async Task<ReportTable> BuildAsync(ReportKind kind, int year, int month)
    {
        _user.Require(Permission.ViewAccounts);
        if (year is < 2000 or > 2100) throw new AccountingRuleException("Choose a valid year.");
        if (kind.NeedsMonth() && month is < 1 or > 12) throw new AccountingRuleException("Choose a month.");

        return kind switch
        {
            ReportKind.MonthlyIncome => await MonthlyIncomeAsync(year, month),
            ReportKind.MonthlyExpense => await MonthlyExpenseAsync(year, month),
            ReportKind.AnnualIncome => await AnnualIncomeAsync(year),
            ReportKind.AnnualExpense => await AnnualExpenseAsync(year),
            ReportKind.OutstandingInvoices => await OutstandingAsync(),
            ReportKind.CustomerPayments => await CustomerPaymentsAsync(year),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
    }

    private static string MonthTitle(int year, int month) => $"{CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(month)} {year}";

    // ------------------------------------------------------------------ monthly

    private async Task<ReportTable> MonthlyIncomeAsync(int year, int month)
    {
        var from = new DateTime(year, month, 1);
        var lines = (await _accounts.GetIncomeAsync(from, from.AddMonths(1))).OrderBy(l => l.Date).ThenBy(l => l.Reference).ToList();

        var rows = lines.Select(l => new ReportRow(new object?[]
            { l.Date, l.Source, l.Reference, l.Party, l.Description, l.Status, l.Amount })).ToList();
        var payments = lines.Where(l => l.IsCustomerPayment).Sum(l => l.Amount);
        var other = lines.Where(l => !l.IsCustomerPayment).Sum(l => l.Amount);
        if (rows.Count > 0)
        {
            rows.Add(Total("Customer payments", 5, payments, 7));
            rows.Add(Total("Other income", 5, other, 7));
            rows.Add(Total("Total income", 5, payments + other, 7));
        }

        return new ReportTable("Monthly Income Report", MonthTitle(year, month),
            [new("Date", ReportColumnKind.Date, 1f), new("Source", Weight: 1.4f), new("Reference", Weight: 1.2f), new("Customer", Weight: 1.6f),
             new("Details", Weight: 2f), new("Note", Weight: 1.1f), new("Amount", ReportColumnKind.Money, 1.2f)],
            rows,
            "Money received in the month: customer payments (from the receipts issued on invoices) and other income. " +
            "A reversed entry and its reversal both appear, and cancel out in the total.");
    }

    private async Task<ReportTable> MonthlyExpenseAsync(int year, int month)
    {
        var from = new DateTime(year, month, 1);
        var lines = (await _accounts.GetExpensesAsync(from, from.AddMonths(1))).OrderBy(l => l.Date).ThenBy(l => l.Id).ToList();

        var rows = lines.Select(l => new ReportRow(new object?[]
            { l.Date, l.Category, l.Supplier, l.Reference, l.Description, l.Status, l.Amount })).ToList();
        if (rows.Count > 0)
        {
            foreach (var group in lines.GroupBy(l => l.Category).OrderBy(g => g.Key))
                rows.Add(Total($"Subtotal: {group.Key}", 5, group.Sum(l => l.Amount), 7));
            rows.Add(Total("Total expenses", 5, lines.Sum(l => l.Amount), 7));
        }

        return new ReportTable("Monthly Expense Report", MonthTitle(year, month),
            [new("Date", ReportColumnKind.Date, 1f), new("Category", Weight: 1.4f), new("Supplier", Weight: 1.6f), new("Reference", Weight: 1.2f),
             new("Details", Weight: 2f), new("Note", Weight: 1.1f), new("Amount", ReportColumnKind.Money, 1.2f)],
            rows, "Money paid out in the month, with a subtotal for each category.");
    }

    // ------------------------------------------------------------------ annual

    private async Task<ReportTable> AnnualIncomeAsync(int year)
    {
        var from = new DateTime(year, 1, 1);
        var lines = await _accounts.GetIncomeAsync(from, from.AddYears(1));
        return MatrixByMonth("Annual Income Summary", year, "Source", lines.Select(l => (l.Source, l.Date.Month, l.Amount)),
            firstRow: "Customer payments",
            "Received per month, by source. Customer payments come from issued receipts.");
    }

    private async Task<ReportTable> AnnualExpenseAsync(int year)
    {
        var from = new DateTime(year, 1, 1);
        var lines = await _accounts.GetExpensesAsync(from, from.AddYears(1));
        return MatrixByMonth("Annual Expense Summary", year, "Category", lines.Select(l => (l.Category, l.Date.Month, l.Amount)),
            firstRow: null, "Paid out per month, by category.");
    }

    /// <summary>Rows are names, columns are the twelve months and a total.</summary>
    private static ReportTable MatrixByMonth(string title, int year, string firstHeader, IEnumerable<(string Name, int Month, decimal Amount)> data,
        string? firstRow, string footnote)
    {
        var byName = data.GroupBy(d => d.Name).ToDictionary(g => g.Key, g => g.ToList());
        var names = byName.Keys.OrderBy(n => n == firstRow ? 0 : 1).ThenBy(n => n).ToList();

        var columns = new List<ReportColumn> { new(firstHeader, Weight: 2.2f) };
        columns.AddRange(MonthNames.Select(m => new ReportColumn(m, ReportColumnKind.Money, 1f)));
        columns.Add(new ReportColumn("Total", ReportColumnKind.Money, 1.3f));

        var rows = new List<ReportRow>();
        var monthTotals = new decimal[12];
        foreach (var name in names)
        {
            var cells = new List<object?> { name };
            decimal rowTotal = 0;
            for (var m = 1; m <= 12; m++)
            {
                var sum = byName[name].Where(d => d.Month == m).Sum(d => d.Amount);
                cells.Add(sum == 0 ? null : sum);
                monthTotals[m - 1] += sum;
                rowTotal += sum;
            }
            cells.Add(rowTotal);
            rows.Add(new ReportRow(cells));
        }

        if (rows.Count > 0)
        {
            var totals = new List<object?> { "Total" };
            totals.AddRange(monthTotals.Select(t => (object?)(t == 0 ? null : t)));
            totals.Add(monthTotals.Sum());
            rows.Add(new ReportRow(totals, IsTotal: true));
        }

        return new ReportTable(title, year.ToString(CultureInfo.InvariantCulture), columns, rows, footnote);
    }

    // ------------------------------------------------------------------ receivables

    private async Task<ReportTable> OutstandingAsync()
    {
        var today = _time.GetLocalNow().Date;
        var rows = (await _accounts.GetReceivablesAsync())
            .OrderBy(r => r.Customer).ThenBy(r => r.DueDate ?? DateTime.MaxValue)
            .Select(r => new ReportRow(new object?[]
                { r.Customer, r.InvoiceNumber, r.InvoiceDate, r.DueDate, r.Amount, r.Paid, r.Credited, r.Outstanding, r.DaysOverdue })).ToList();
        if (rows.Count > 0)
            rows.Add(new ReportRow(new object?[] { "Total outstanding", null, null, null,
                rows.Sum(r => (decimal)r.Cells[4]!), rows.Sum(r => (decimal)r.Cells[5]!), rows.Sum(r => (decimal)r.Cells[6]!),
                rows.Sum(r => (decimal)r.Cells[7]!), null }, IsTotal: true));

        return new ReportTable("Outstanding Invoice Report", $"As at {today:d MMMM yyyy}",
            [new("Customer", Weight: 2f), new("Invoice", Weight: 1.2f), new("Invoice date", ReportColumnKind.Date, 1.1f),
             new("Due date", ReportColumnKind.Date, 1.1f), new("Amount", ReportColumnKind.Money, 1.2f), new("Paid", ReportColumnKind.Money, 1.2f),
             new("Credited", ReportColumnKind.Money, 1.2f), new("Outstanding", ReportColumnKind.Money, 1.3f), new("Days late", ReportColumnKind.Integer, 0.8f)],
            rows, "Issued invoices that still have a balance, grouped by customer.");
    }

    private async Task<ReportTable> CustomerPaymentsAsync(int year)
    {
        var from = new DateTime(year, 1, 1);
        var until = from.AddYears(1);
        var all = await _documents.GetAllAsync();

        var perCustomer = new Dictionary<string, (int Invoices, decimal Invoiced, decimal Credited, decimal Paid, decimal Outstanding)>(StringComparer.OrdinalIgnoreCase);
        void Add(string customer, int invoices = 0, decimal invoiced = 0, decimal credited = 0, decimal paid = 0, decimal outstanding = 0)
        {
            var c = perCustomer.GetValueOrDefault(customer);
            perCustomer[customer] = (c.Invoices + invoices, c.Invoiced + invoiced, c.Credited + credited, c.Paid + paid, c.Outstanding + outstanding);
        }

        foreach (var d in all.Where(d => d.Document.Status == DocumentStatus.Issued))
        {
            var doc = d.Document;
            var name = string.IsNullOrWhiteSpace(doc.ClientCompanyName) ? "(no name)" : doc.ClientCompanyName;
            var inYear = doc.IssueDate >= from && doc.IssueDate < until;
            switch (doc.Type)
            {
                case DocumentType.Invoice:
                    if (inYear) Add(name, invoices: 1, invoiced: doc.GrandTotal);
                    if (d.Balance > 0) Add(name, outstanding: d.Balance);   // what is owed now, whenever it was invoiced
                    break;
                case DocumentType.CreditNote when inYear: Add(name, credited: doc.GrandTotal); break;
                case DocumentType.Receipt when inYear: Add(name, paid: doc.GrandTotal); break;
            }
        }

        var rows = perCustomer.OrderBy(kv => kv.Key).Select(kv => new ReportRow(new object?[]
            { kv.Key, kv.Value.Invoices, kv.Value.Invoiced, kv.Value.Credited, kv.Value.Paid, kv.Value.Outstanding })).ToList();
        if (rows.Count > 0)
            rows.Add(new ReportRow(new object?[] { "Total", perCustomer.Values.Sum(v => v.Invoices), perCustomer.Values.Sum(v => v.Invoiced),
                perCustomer.Values.Sum(v => v.Credited), perCustomer.Values.Sum(v => v.Paid), perCustomer.Values.Sum(v => v.Outstanding) }, IsTotal: true));

        return new ReportTable("Customer Payment Report", year.ToString(CultureInfo.InvariantCulture),
            [new("Customer", Weight: 2.4f), new("Invoices", ReportColumnKind.Integer, 0.9f), new("Invoiced", ReportColumnKind.Money, 1.3f),
             new("Credit notes", ReportColumnKind.Money, 1.3f), new("Paid", ReportColumnKind.Money, 1.3f), new("Owed now", ReportColumnKind.Money, 1.3f)],
            rows, $"Invoiced, credited and paid are for {year}. \"Owed now\" is the balance on issued invoices today, whenever they were issued.");
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>A bold line with a label in column <paramref name="labelColumn"/> and an amount in column <paramref name="amountColumn"/> (both 1-based).</summary>
    private static ReportRow Total(string label, int labelColumn, decimal amount, int amountColumn)
    {
        var cells = new object?[amountColumn];
        cells[labelColumn - 1] = label;
        cells[amountColumn - 1] = amount;
        return new ReportRow(cells, IsTotal: true);
    }
}

namespace ArcAndOffice.Models;

public enum AccountKind
{
    Income,
    Expense
}

/// <summary>A heading entries are filed under, e.g. "Utilities" (expense) or "Interest Received" (income).</summary>
public class AccountCategory
{
    public int Id { get; set; }
    public AccountKind Kind { get; set; }
    public string Name { get; set; } = string.Empty;
    public int SortOrder { get; set; }
    public bool IsArchived { get; set; }
}

/// <summary>
/// Fields every posted money entry has. An entry can be edited or deleted (each change is logged), or, to keep the original, corrected by
/// reversing it (a new entry with the opposite amount, linked to the original, with a reason) and entering it again.
/// </summary>
public abstract class PostedEntry
{
    public int Id { get; set; }
    public DateTime Date { get; set; }
    public int CategoryId { get; set; }
    public AccountCategory? Category { get; set; }

    /// <summary>Positive for an ordinary entry, negative for a reversal.</summary>
    public decimal Amount { get; set; }
    public string? Description { get; set; }

    /// <summary>An optional supporting document (receipt, bank slip) held in Company Documents.</summary>
    public int? FileId { get; set; }

    public int? CreatedByUserId { get; set; }
    public string CreatedBy { get; set; } = string.Empty;
    public DateTime CreatedUtc { get; set; }

    /// <summary>For a reversal: the entry it cancels.</summary>
    public int? ReversalOfId { get; set; }
    public string? ReversalReason { get; set; }

    /// <summary>True once a reversal has been made against this entry.</summary>
    public bool IsReversed { get; set; }

    public bool IsReversal => ReversalOfId is not null;

    /// <summary>Said in words for lists, not only shown by sign or colour.</summary>
    public string StatusLabel => IsReversal ? $"Reversal of #{ReversalOfId}" : IsReversed ? "Reversed" : string.Empty;
}

/// <summary>
/// Money received other than customer payments. Customer payments are recorded on the invoice (Record payment) and
/// reach the accounts through their receipts, so they are not entered a second time here.
/// </summary>
public class IncomeTransaction : PostedEntry
{
    public int? CustomerId { get; set; }
}

/// <summary>Money paid out. A payment of a supplier bill is an expense linked to that bill.</summary>
public class Expense : PostedEntry
{
    public int? SupplierId { get; set; }
    public string? Reference { get; set; }
    public int? SupplierBillId { get; set; }
}

/// <summary>What the company owes a supplier. Paid by recording payments (expenses) against it.</summary>
public class SupplierBill
{
    public int Id { get; set; }
    public int SupplierId { get; set; }
    public Supplier? Supplier { get; set; }

    /// <summary>The supplier's invoice number.</summary>
    public string Reference { get; set; } = string.Empty;
    public DateTime BillDate { get; set; }
    public DateTime DueDate { get; set; }
    public decimal Amount { get; set; }
    public string? Description { get; set; }
    public int? FileId { get; set; }

    public int? CreatedByUserId { get; set; }
    public string CreatedBy { get; set; } = string.Empty;
    public DateTime CreatedUtc { get; set; }

    /// <summary>A bill entered by mistake is cancelled (with a reason), not deleted.</summary>
    public bool IsCancelled { get; set; }
    public string? CancelReason { get; set; }
}

public enum BillState
{
    Unpaid,
    PartlyPaid,
    Overdue,
    Paid,
    Cancelled
}

/// <summary>A bill with what has been paid against it. The state is worked out, never stored.</summary>
public sealed record BillSummary(SupplierBill Bill, string SupplierName, decimal Paid)
{
    public int Id => Bill.Id;
    public decimal Outstanding => Bill.IsCancelled ? 0m : Math.Max(0m, Bill.Amount - Paid);

    public int DaysOverdue => Outstanding > 0 && Bill.DueDate.Date < DateTime.Today ? (DateTime.Today - Bill.DueDate.Date).Days : 0;

    public BillState State => Bill switch
    {
        { IsCancelled: true } => BillState.Cancelled,
        _ when Outstanding <= 0 => BillState.Paid,
        _ when DaysOverdue > 0 => BillState.Overdue,
        _ when Paid > 0 => BillState.PartlyPaid,
        _ => BillState.Unpaid
    };

    public string StateLabel => State switch
    {
        BillState.PartlyPaid => "Partly paid",
        var s => s.ToString()
    };
}

/// <summary>One invoice that a customer still owes money on.</summary>
public sealed record ReceivableRow(int DocumentId, string Customer, string InvoiceNumber, DateTime InvoiceDate, DateTime? DueDate,
    decimal Amount, decimal Paid, decimal Credited, decimal Outstanding, int DaysOverdue);

public sealed record MonthFigures(int Month, decimal Invoiced, decimal Received, decimal Spent)
{
    public decimal Net => Received - Spent;
}

/// <summary>
/// The headline figures for a year. Definitions: <b>Invoiced</b> = issued invoices minus issued credit notes (by issue date).
/// <b>Received</b> = customer payments (issued receipts) plus other income. <b>Spent</b> = expenses paid.
/// <b>Net result</b> = Received minus Spent, so it counts money that actually moved, not what was billed.
/// <b>Receivable</b> and <b>Payable</b> are what is owed to us and by us right now.
/// </summary>
public sealed record AccountOverview(int Year, decimal Invoiced, decimal CustomerPayments, decimal OtherIncome, decimal Spent,
    decimal Receivable, decimal Payable, IReadOnlyList<MonthFigures> Months)
{
    public decimal Received => CustomerPayments + OtherIncome;
    public decimal Net => Received - Spent;
}

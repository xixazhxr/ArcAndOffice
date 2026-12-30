using System.Globalization;
using Microsoft.EntityFrameworkCore;
using ArcAndOffice.Data;
using ArcAndOffice.Data.Repositories;
using ArcAndOffice.Models;
using ArcAndOffice.Security;

namespace ArcAndOffice.Accounting;

/// <summary>Raised for things the person can fix (a bad amount, a bill already paid). The message is written for them.</summary>
public sealed class AccountingRuleException : InvalidOperationException
{
    public AccountingRuleException(string message) : base(message) { }
}

public sealed record IncomeRequest(DateTime Date, int CategoryId, decimal Amount, string? Description,
    int? CustomerId = null, int? FileId = null);

public sealed record ExpenseRequest(DateTime Date, int CategoryId, decimal Amount, string? Description,
    int? SupplierId = null, string? Reference = null, int? FileId = null);

public sealed record BillRequest(int SupplierId, string Reference, DateTime BillDate, DateTime DueDate, decimal Amount,
    string? Description = null, int? FileId = null);

public sealed record BillPaymentRequest(int BillId, DateTime Date, decimal Amount, int CategoryId, int? FileId = null);

/// <summary>One line of the income list: a customer payment (from its receipt) or an income entry.</summary>
public sealed record IncomeLine(DateTime Date, string Source, string Reference, string? Party, string? Description,
    decimal Amount, string Status, int? EntryId, int? DocumentId, int? FileId,
    int? CategoryId = null, int? CustomerId = null)
{
    /// <summary>Only entries made here can be reversed here. A payment is cancelled by voiding its receipt on the invoice.</summary>
    public bool CanReverse => EntryId is not null && Status.Length == 0;

    /// <summary>Same rule for editing and deleting: entries made here, not reversed, not a reversal.</summary>
    public bool CanChange => CanReverse;
    public bool IsCustomerPayment => DocumentId is not null;
}

public sealed record ExpenseLine(int Id, DateTime Date, string Category, string? Supplier, string? Reference, string? Description,
    decimal Amount, string Status, int? FileId, int? BillId,
    int? CategoryId = null, int? SupplierId = null)
{
    public bool CanReverse => Status.Length == 0;
    public bool CanChange => Status.Length == 0;
}

public interface IAccountingService
{
    Task<List<AccountCategory>> GetCategoriesAsync(AccountKind kind);

    /// <summary><paramref name="from"/> is included, <paramref name="until"/> is not. Newest first.</summary>
    Task<List<IncomeLine>> GetIncomeAsync(DateTime from, DateTime until);
    Task<IncomeTransaction> AddIncomeAsync(IncomeRequest request);
    Task ReverseIncomeAsync(int id, string reason);

    /// <summary>Changes an income entry made here. A reversed entry and a reversal are locked. The change is logged.</summary>
    Task UpdateIncomeAsync(int id, IncomeRequest request);
    Task DeleteIncomeAsync(int id);


    Task<List<ExpenseLine>> GetExpensesAsync(DateTime from, DateTime until);
    Task<Expense> AddExpenseAsync(ExpenseRequest request);
    Task ReverseExpenseAsync(int id, string reason);

    /// <summary>Changes an expense. A bill payment keeps its supplier and reference and cannot push the bill past its amount.</summary>
    Task UpdateExpenseAsync(int id, ExpenseRequest request);
    Task DeleteExpenseAsync(int id);


    Task<List<BillSummary>> GetBillsAsync();
    Task<SupplierBill> AddBillAsync(BillRequest request);
    Task CancelBillAsync(int id, string reason);

    /// <summary>Changes a bill that is not cancelled. The amount cannot go below what has been paid.</summary>
    Task UpdateBillAsync(int id, BillRequest request);

    /// <summary>Deletes a bill that has no payments on record.</summary>
    Task DeleteBillAsync(int id);

    /// <summary>Records a payment against a bill as an expense. Cannot pay more than is outstanding.</summary>
    Task<Expense> PayBillAsync(BillPaymentRequest request);

    /// <summary>Issued invoices that customers still owe money on, oldest due date first.</summary>
    Task<List<ReceivableRow>> GetReceivablesAsync();

    Task<AccountOverview> GetOverviewAsync(int year);
}

public sealed class AccountingService : IAccountingService
{
    private const decimal MaxAmount = 999_999_999.99m;

    private readonly IDbContextFactory<AppDbContext> _factory;
    private readonly IDocumentRepository _documents;
    private readonly ISettingsRepository _settings;
    private readonly ICurrentUser _user;
    private readonly IAuditService _audit;
    private readonly TimeProvider _time;

    public AccountingService(IDbContextFactory<AppDbContext> factory, IDocumentRepository documents, ISettingsRepository settings,
        ICurrentUser user, IAuditService audit, TimeProvider time)
    {
        _factory = factory;
        _documents = documents;
        _settings = settings;
        _user = user;
        _audit = audit;
        _time = time;
    }

    private DateTime Today => _time.GetLocalNow().Date;
    private DateTime NowUtc => _time.GetUtcNow().UtcDateTime;

    // ------------------------------------------------------------------ categories

    public async Task<List<AccountCategory>> GetCategoriesAsync(AccountKind kind)
    {
        _user.Require(Permission.ViewAccounts);
        await using var db = await _factory.CreateDbContextAsync();
        return await db.AccountCategories.AsNoTracking().Where(c => c.Kind == kind && !c.IsArchived)
            .OrderBy(c => c.SortOrder).ThenBy(c => c.Name).ToListAsync();
    }

    // ------------------------------------------------------------------ income

    public async Task<List<IncomeLine>> GetIncomeAsync(DateTime from, DateTime until)
    {
        _user.Require(Permission.ViewAccounts);
        await using var db = await _factory.CreateDbContextAsync();

        var entries = await db.IncomeTransactions.AsNoTracking().Include(i => i.Category)
            .Where(i => i.Date >= from && i.Date < until).ToListAsync();
        var customers = await db.Customers.AsNoTracking().Select(c => new { c.Id, c.CompanyName }).ToDictionaryAsync(c => c.Id, c => c.CompanyName);

        var lines = entries.Select(i => new IncomeLine(i.Date, i.Category!.Name, $"#{i.Id}",
            i.CustomerId is { } c && customers.TryGetValue(c, out var name) ? name : null, i.Description, i.Amount,
            i.StatusLabel, i.Id, null, i.FileId, i.CategoryId, i.CustomerId)).ToList();

        // Customer payments come from the receipts that "Record payment" issued on the invoices.
        foreach (var d in await _documents.GetAllAsync())
        {
            var doc = d.Document;
            if (doc is not { Type: DocumentType.Receipt, Status: DocumentStatus.Issued }) continue;
            if (doc.IssueDate < from || doc.IssueDate >= until) continue;
            var detail = string.Join(", ", new[] { d.SourceNumber is null ? null : $"Invoice {d.SourceNumber}", doc.PaymentMethod }
                .Where(s => !string.IsNullOrWhiteSpace(s)));
            lines.Add(new IncomeLine(doc.IssueDate, "Customer payment", doc.Number ?? "(receipt)", doc.ClientCompanyName,
                detail.Length == 0 ? null : detail, doc.GrandTotal, string.Empty, null, d.Id, null));
        }

        return lines.OrderByDescending(l => l.Date).ThenByDescending(l => l.EntryId ?? 0).ToList();
    }

    public async Task<IncomeTransaction> AddIncomeAsync(IncomeRequest request)
    {
        _user.Require(Permission.ManageAccounts);
        var date = CheckDate(request.Date);
        var amount = CheckAmount(request.Amount);

        await using var db = await _factory.CreateDbContextAsync();
        var category = await RequireCategoryAsync(db, request.CategoryId, AccountKind.Income);
        if (request.CustomerId is { } customerId && !await db.Customers.AnyAsync(c => c.Id == customerId))
            throw new AccountingRuleException("The chosen customer no longer exists.");
        await RequireFileAsync(db, request.FileId);

        var entry = new IncomeTransaction
        {
            Date = date, CategoryId = category.Id, Amount = amount, Description = Clean(request.Description, 1000),
            CustomerId = request.CustomerId, FileId = request.FileId,
            CreatedByUserId = _user.User?.Id, CreatedBy = _user.User?.Username ?? "(unknown)", CreatedUtc = NowUtc
        };
        db.IncomeTransactions.Add(entry);
        await db.SaveChangesAsync();
        await _audit.LogAsync("Income recorded", $"#{entry.Id}: {await MoneyAsync(amount)} as {category.Name} on {date:yyyy-MM-dd}");
        return entry;
    }

    public async Task ReverseIncomeAsync(int id, string reason)
    {
        _user.Require(Permission.ManageAccounts);
        reason = CheckReason(reason);

        await using var db = await _factory.CreateDbContextAsync();
        var original = await db.IncomeTransactions.FirstOrDefaultAsync(i => i.Id == id)
                       ?? throw new AccountingRuleException("That entry no longer exists.");
        CheckReversible(original);

        var reversal = new IncomeTransaction
        {
            Date = Today, CategoryId = original.CategoryId, Amount = -original.Amount,
            Description = $"Reversal of #{original.Id}: {reason}".Truncate(1000), CustomerId = original.CustomerId,
            CreatedByUserId = _user.User?.Id, CreatedBy = _user.User?.Username ?? "(unknown)", CreatedUtc = NowUtc,
            ReversalOfId = original.Id, ReversalReason = reason
        };
        original.IsReversed = true;
        db.IncomeTransactions.Add(reversal);
        await db.SaveChangesAsync();   // both changes in one save: they happen together or not at all
        await _audit.LogAsync("Income reversed", $"#{original.Id} ({await MoneyAsync(original.Amount)}): {reason}");
    }

    // ------------------------------------------------------------------ expenses

    public async Task<List<ExpenseLine>> GetExpensesAsync(DateTime from, DateTime until)
    {
        _user.Require(Permission.ViewAccounts);
        await using var db = await _factory.CreateDbContextAsync();

        var rows = await db.Expenses.AsNoTracking().Include(e => e.Category)
            .Where(e => e.Date >= from && e.Date < until).ToListAsync();
        var suppliers = await db.Suppliers.AsNoTracking().Select(s => new { s.Id, s.CompanyName }).ToDictionaryAsync(s => s.Id, s => s.CompanyName);

        return rows.OrderByDescending(e => e.Date).ThenByDescending(e => e.Id)
            .Select(e => new ExpenseLine(e.Id, e.Date, e.Category!.Name,
                e.SupplierId is { } s && suppliers.TryGetValue(s, out var name) ? name : null,
                e.Reference, e.Description, e.Amount, e.StatusLabel, e.FileId, e.SupplierBillId, e.CategoryId, e.SupplierId)).ToList();
    }

    public async Task<Expense> AddExpenseAsync(ExpenseRequest request)
    {
        _user.Require(Permission.ManageAccounts);
        var date = CheckDate(request.Date);
        var amount = CheckAmount(request.Amount);

        await using var db = await _factory.CreateDbContextAsync();
        var category = await RequireCategoryAsync(db, request.CategoryId, AccountKind.Expense);
        if (request.SupplierId is { } supplierId && !await db.Suppliers.AnyAsync(s => s.Id == supplierId))
            throw new AccountingRuleException("The chosen supplier no longer exists.");
        await RequireFileAsync(db, request.FileId);

        var entry = new Expense
        {
            Date = date, CategoryId = category.Id, Amount = amount, Description = Clean(request.Description, 1000),
            SupplierId = request.SupplierId, Reference = Clean(request.Reference, 100), FileId = request.FileId,
            CreatedByUserId = _user.User?.Id, CreatedBy = _user.User?.Username ?? "(unknown)", CreatedUtc = NowUtc
        };
        db.Expenses.Add(entry);
        await db.SaveChangesAsync();
        await _audit.LogAsync("Expense recorded", $"#{entry.Id}: {await MoneyAsync(amount)} as {category.Name} on {date:yyyy-MM-dd}");
        return entry;
    }

    public async Task ReverseExpenseAsync(int id, string reason)
    {
        _user.Require(Permission.ManageAccounts);
        reason = CheckReason(reason);

        await using var db = await _factory.CreateDbContextAsync();
        var original = await db.Expenses.FirstOrDefaultAsync(e => e.Id == id)
                       ?? throw new AccountingRuleException("That entry no longer exists.");
        CheckReversible(original);

        var reversal = new Expense
        {
            Date = Today, CategoryId = original.CategoryId, Amount = -original.Amount,
            Description = $"Reversal of #{original.Id}: {reason}".Truncate(1000), SupplierId = original.SupplierId,
            Reference = original.Reference, SupplierBillId = original.SupplierBillId,   // keeps a bill's paid amount right
            CreatedByUserId = _user.User?.Id, CreatedBy = _user.User?.Username ?? "(unknown)", CreatedUtc = NowUtc,
            ReversalOfId = original.Id, ReversalReason = reason
        };
        original.IsReversed = true;
        db.Expenses.Add(reversal);
        await db.SaveChangesAsync();
        await _audit.LogAsync("Expense reversed", $"#{original.Id} ({await MoneyAsync(original.Amount)}): {reason}");
    }

    // ------------------------------------------------------------------ supplier bills

    public async Task<List<BillSummary>> GetBillsAsync()
    {
        _user.Require(Permission.ViewAccounts);
        await using var db = await _factory.CreateDbContextAsync();

        var bills = await db.SupplierBills.AsNoTracking().Include(b => b.Supplier).ToListAsync();
        var payments = await db.Expenses.AsNoTracking().Where(e => e.SupplierBillId != null)
            .Select(e => new { BillId = e.SupplierBillId!.Value, e.Amount }).ToListAsync();
        var paid = payments.GroupBy(p => p.BillId).ToDictionary(g => g.Key, g => g.Sum(p => p.Amount));

        return bills.Select(b => new BillSummary(b, b.Supplier?.CompanyName ?? "(deleted supplier)", paid.GetValueOrDefault(b.Id)))
            .OrderBy(b => b.State is BillState.Paid or BillState.Cancelled ? 1 : 0)
            .ThenBy(b => b.Bill.DueDate).ThenBy(b => b.Id).ToList();
    }

    public async Task<SupplierBill> AddBillAsync(BillRequest request)
    {
        _user.Require(Permission.ManageAccounts);
        var amount = CheckAmount(request.Amount);
        var reference = Clean(request.Reference, 100) ?? throw new AccountingRuleException("Enter the supplier's invoice number.");
        var billDate = request.BillDate.Date;
        if (billDate > Today) throw new AccountingRuleException("The bill date cannot be in the future.");
        if (billDate < new DateTime(2000, 1, 1)) throw new AccountingRuleException("The bill date is not valid.");
        if (request.DueDate.Date < billDate) throw new AccountingRuleException("The due date cannot be before the bill date.");

        await using var db = await _factory.CreateDbContextAsync();
        var supplier = await db.Suppliers.AsNoTracking().FirstOrDefaultAsync(s => s.Id == request.SupplierId)
                       ?? throw new AccountingRuleException("Choose a supplier.");
        await RequireFileAsync(db, request.FileId);

        // The same supplier invoice entered twice would be paid twice.
        var duplicate = await db.SupplierBills.AsNoTracking()
            .FirstOrDefaultAsync(b => b.SupplierId == supplier.Id && !b.IsCancelled && b.Reference.ToLower() == reference.ToLower());
        if (duplicate is not null)
            throw new AccountingRuleException($"A bill '{reference}' from {supplier.CompanyName} is already recorded.");

        var bill = new SupplierBill
        {
            SupplierId = supplier.Id, Reference = reference, BillDate = billDate, DueDate = request.DueDate.Date, Amount = amount,
            Description = Clean(request.Description, 1000), FileId = request.FileId,
            CreatedByUserId = _user.User?.Id, CreatedBy = _user.User?.Username ?? "(unknown)", CreatedUtc = NowUtc
        };
        db.SupplierBills.Add(bill);
        await db.SaveChangesAsync();
        await _audit.LogAsync("Supplier bill recorded", $"#{bill.Id}: {supplier.CompanyName} {reference}, {await MoneyAsync(amount)}, due {bill.DueDate:yyyy-MM-dd}");
        return bill;
    }

    public async Task CancelBillAsync(int id, string reason)
    {
        _user.Require(Permission.ManageAccounts);
        reason = CheckReason(reason);

        await using var db = await _factory.CreateDbContextAsync();
        var bill = await db.SupplierBills.FirstOrDefaultAsync(b => b.Id == id)
                   ?? throw new AccountingRuleException("That bill no longer exists.");
        if (bill.IsCancelled) throw new AccountingRuleException("This bill is already cancelled.");

        var paid = (await db.Expenses.AsNoTracking().Where(e => e.SupplierBillId == id).Select(e => e.Amount).ToListAsync()).Sum();
        if (paid != 0) throw new AccountingRuleException("This bill has payments recorded. Reverse the payments first, then cancel it.");

        bill.IsCancelled = true;
        bill.CancelReason = reason;
        await db.SaveChangesAsync();
        await _audit.LogAsync("Supplier bill cancelled", $"#{bill.Id} {bill.Reference}: {reason}");
    }

    public async Task<Expense> PayBillAsync(BillPaymentRequest request)
    {
        _user.Require(Permission.ManageAccounts);
        var date = CheckDate(request.Date);
        var amount = CheckAmount(request.Amount);

        await using var db = await _factory.CreateDbContextAsync();
        var bill = await db.SupplierBills.AsNoTracking().FirstOrDefaultAsync(b => b.Id == request.BillId)
                   ?? throw new AccountingRuleException("That bill no longer exists.");
        if (bill.IsCancelled) throw new AccountingRuleException("This bill was cancelled, so it cannot be paid.");
        var category = await RequireCategoryAsync(db, request.CategoryId, AccountKind.Expense);
        await RequireFileAsync(db, request.FileId);

        var paid = (await db.Expenses.AsNoTracking().Where(e => e.SupplierBillId == bill.Id).Select(e => e.Amount).ToListAsync()).Sum();
        var outstanding = bill.Amount - paid;
        if (outstanding <= 0) throw new AccountingRuleException("This bill is already paid in full.");
        if (amount > outstanding)
            throw new AccountingRuleException($"Only {await MoneyAsync(outstanding)} is still owed on this bill, so a payment of {await MoneyAsync(amount)} is too much.");

        var payment = new Expense
        {
            Date = date, CategoryId = category.Id, Amount = amount, Description = $"Payment of bill {bill.Reference}",
            SupplierId = bill.SupplierId, Reference = bill.Reference, SupplierBillId = bill.Id, FileId = request.FileId,
            CreatedByUserId = _user.User?.Id, CreatedBy = _user.User?.Username ?? "(unknown)", CreatedUtc = NowUtc
        };
        db.Expenses.Add(payment);
        await db.SaveChangesAsync();
        await _audit.LogAsync("Supplier bill paid", $"#{bill.Id} {bill.Reference}: {await MoneyAsync(amount)} on {date:yyyy-MM-dd}");
        return payment;
    }

    // ------------------------------------------------------------------ editing and deleting
    // Entries can be edited and deleted, but never silently: the activity log keeps what the entry looked like before.
    // A reversed entry and its reversal are locked together, so a reversal pair is never left half-undone, and a bill
    // keeps its payments (they cannot be orphaned or pushed above the bill's amount).

    private static void CheckEditable(PostedEntry entry)
    {
        if (entry.IsReversal) throw new AccountingRuleException("This entry is a reversal, so it is locked. If the original was wrong, enter it again.");
        if (entry.IsReversed) throw new AccountingRuleException("This entry has been reversed, so it is locked.");
    }

    public async Task UpdateIncomeAsync(int id, IncomeRequest request)
    {
        _user.Require(Permission.ManageAccounts);
        var date = CheckDate(request.Date);
        var amount = CheckAmount(request.Amount);

        await using var db = await _factory.CreateDbContextAsync();
        var entry = await db.IncomeTransactions.Include(i => i.Category).FirstOrDefaultAsync(i => i.Id == id)
                    ?? throw new AccountingRuleException("That entry no longer exists.");
        CheckEditable(entry);
        var category = await RequireCategoryAsync(db, request.CategoryId, AccountKind.Income);
        if (request.CustomerId is { } customerId && !await db.Customers.AnyAsync(c => c.Id == customerId))
            throw new AccountingRuleException("The chosen customer no longer exists.");
        await RequireFileAsync(db, request.FileId);

        var changes = new List<string>();
        if (entry.Date != date) changes.Add($"date {entry.Date:yyyy-MM-dd} to {date:yyyy-MM-dd}");
        if (entry.CategoryId != category.Id) changes.Add($"category {entry.Category?.Name} to {category.Name}");
        if (entry.Amount != amount) changes.Add($"amount {await MoneyAsync(entry.Amount)} to {await MoneyAsync(amount)}");
        var description = Clean(request.Description, 1000);
        if (entry.Description != description) changes.Add("description changed");
        if (entry.CustomerId != request.CustomerId) changes.Add("customer changed");
        if (entry.FileId != request.FileId) changes.Add("attachment changed");
        if (changes.Count == 0) return;

        entry.Date = date; entry.CategoryId = category.Id; entry.Amount = amount; entry.Description = description;
        entry.CustomerId = request.CustomerId; entry.FileId = request.FileId;
        await db.SaveChangesAsync();
        await _audit.LogAsync("Income edited", $"#{id}: {string.Join("; ", changes)}");
    }

    public async Task DeleteIncomeAsync(int id)
    {
        _user.Require(Permission.ManageAccounts);
        await using var db = await _factory.CreateDbContextAsync();
        var entry = await db.IncomeTransactions.Include(i => i.Category).FirstOrDefaultAsync(i => i.Id == id)
                    ?? throw new AccountingRuleException("That entry no longer exists.");
        CheckEditable(entry);

        db.IncomeTransactions.Remove(entry);
        await db.SaveChangesAsync();
        await _audit.LogAsync("Income deleted", $"#{id}: {await MoneyAsync(entry.Amount)} as {entry.Category?.Name} on {entry.Date:yyyy-MM-dd}" +
                                                (entry.Description is null ? "" : $" ({entry.Description.Truncate(120)})"));
    }

    public async Task UpdateExpenseAsync(int id, ExpenseRequest request)
    {
        _user.Require(Permission.ManageAccounts);
        var date = CheckDate(request.Date);
        var amount = CheckAmount(request.Amount);

        await using var db = await _factory.CreateDbContextAsync();
        var entry = await db.Expenses.Include(e => e.Category).FirstOrDefaultAsync(e => e.Id == id)
                    ?? throw new AccountingRuleException("That entry no longer exists.");
        CheckEditable(entry);
        var category = await RequireCategoryAsync(db, request.CategoryId, AccountKind.Expense);
        await RequireFileAsync(db, request.FileId);

        // A payment of a supplier bill keeps its supplier and reference, and may not push the bill past its amount.
        if (entry.SupplierBillId is { } billId)
        {
            var bill = await db.SupplierBills.AsNoTracking().FirstAsync(b => b.Id == billId);
            var others = (await db.Expenses.AsNoTracking().Where(e => e.SupplierBillId == billId && e.Id != id).Select(e => e.Amount).ToListAsync()).Sum();
            if (others + amount > bill.Amount)
                throw new AccountingRuleException($"Bill {bill.Reference} is only {await MoneyAsync(bill.Amount)}, and {await MoneyAsync(others)} has already been paid by other payments, so this payment can be at most {await MoneyAsync(bill.Amount - others)}.");
        }
        else if (request.SupplierId is { } supplierId && !await db.Suppliers.AnyAsync(s => s.Id == supplierId))
            throw new AccountingRuleException("The chosen supplier no longer exists.");

        var changes = new List<string>();
        if (entry.Date != date) changes.Add($"date {entry.Date:yyyy-MM-dd} to {date:yyyy-MM-dd}");
        if (entry.CategoryId != category.Id) changes.Add($"category {entry.Category?.Name} to {category.Name}");
        if (entry.Amount != amount) changes.Add($"amount {await MoneyAsync(entry.Amount)} to {await MoneyAsync(amount)}");
        var description = Clean(request.Description, 1000);
        if (entry.Description != description) changes.Add("description changed");
        if (entry.FileId != request.FileId) changes.Add("attachment changed");
        var supplierId2 = entry.SupplierBillId is null ? request.SupplierId : entry.SupplierId;
        var reference = entry.SupplierBillId is null ? Clean(request.Reference, 100) : entry.Reference;
        if (entry.SupplierId != supplierId2) changes.Add("supplier changed");
        if (entry.Reference != reference) changes.Add("reference changed");
        if (changes.Count == 0) return;

        entry.Date = date; entry.CategoryId = category.Id; entry.Amount = amount; entry.Description = description;
        entry.FileId = request.FileId; entry.SupplierId = supplierId2; entry.Reference = reference;
        await db.SaveChangesAsync();
        await _audit.LogAsync("Expense edited", $"#{id}: {string.Join("; ", changes)}");
    }

    public async Task DeleteExpenseAsync(int id)
    {
        _user.Require(Permission.ManageAccounts);
        await using var db = await _factory.CreateDbContextAsync();
        var entry = await db.Expenses.Include(e => e.Category).FirstOrDefaultAsync(e => e.Id == id)
                    ?? throw new AccountingRuleException("That entry no longer exists.");
        CheckEditable(entry);

        db.Expenses.Remove(entry);
        await db.SaveChangesAsync();
        await _audit.LogAsync("Expense deleted", $"#{id}: {await MoneyAsync(entry.Amount)} as {entry.Category?.Name} on {entry.Date:yyyy-MM-dd}" +
                                                 (entry.SupplierBillId is { } b ? $" (payment of bill #{b})" : "") +
                                                 (entry.Description is null ? "" : $" ({entry.Description.Truncate(120)})"));
    }

    public async Task UpdateBillAsync(int id, BillRequest request)
    {
        _user.Require(Permission.ManageAccounts);
        var amount = CheckAmount(request.Amount);
        var reference = Clean(request.Reference, 100) ?? throw new AccountingRuleException("Enter the supplier's invoice number.");
        var billDate = request.BillDate.Date;
        if (billDate > Today) throw new AccountingRuleException("The bill date cannot be in the future.");
        if (billDate < new DateTime(2000, 1, 1)) throw new AccountingRuleException("The bill date is not valid.");
        if (request.DueDate.Date < billDate) throw new AccountingRuleException("The due date cannot be before the bill date.");

        await using var db = await _factory.CreateDbContextAsync();
        var bill = await db.SupplierBills.Include(b => b.Supplier).FirstOrDefaultAsync(b => b.Id == id)
                   ?? throw new AccountingRuleException("That bill no longer exists.");
        if (bill.IsCancelled) throw new AccountingRuleException("This bill was cancelled, so it is locked.");
        var supplier = await db.Suppliers.AsNoTracking().FirstOrDefaultAsync(s => s.Id == request.SupplierId)
                       ?? throw new AccountingRuleException("Choose a supplier.");
        await RequireFileAsync(db, request.FileId);

        var payments = await db.Expenses.AsNoTracking().Where(e => e.SupplierBillId == id).Select(e => e.Amount).ToListAsync();
        var paid = payments.Sum();
        if (amount < paid)
            throw new AccountingRuleException($"{await MoneyAsync(paid)} has already been paid on this bill, so the amount cannot be lower than that.");
        if (supplier.Id != bill.SupplierId && payments.Count > 0)
            throw new AccountingRuleException("Payments are recorded against this supplier, so the supplier cannot be changed.");

        var duplicate = await db.SupplierBills.AsNoTracking().FirstOrDefaultAsync(b =>
            b.Id != id && b.SupplierId == supplier.Id && !b.IsCancelled && b.Reference.ToLower() == reference.ToLower());
        if (duplicate is not null)
            throw new AccountingRuleException($"A bill '{reference}' from {supplier.CompanyName} is already recorded.");

        var changes = new List<string>();
        if (bill.SupplierId != supplier.Id) changes.Add($"supplier {bill.Supplier?.CompanyName} to {supplier.CompanyName}");
        if (bill.Reference != reference) changes.Add($"reference {bill.Reference} to {reference}");
        if (bill.BillDate != billDate) changes.Add($"bill date {bill.BillDate:yyyy-MM-dd} to {billDate:yyyy-MM-dd}");
        if (bill.DueDate != request.DueDate.Date) changes.Add($"due date {bill.DueDate:yyyy-MM-dd} to {request.DueDate.Date:yyyy-MM-dd}");
        if (bill.Amount != amount) changes.Add($"amount {await MoneyAsync(bill.Amount)} to {await MoneyAsync(amount)}");
        var description = Clean(request.Description, 1000);
        if (bill.Description != description) changes.Add("description changed");
        if (bill.FileId != request.FileId) changes.Add("attachment changed");
        if (changes.Count == 0) return;

        bill.SupplierId = supplier.Id; bill.Reference = reference; bill.BillDate = billDate; bill.DueDate = request.DueDate.Date;
        bill.Amount = amount; bill.Description = description; bill.FileId = request.FileId;
        await db.SaveChangesAsync();
        await _audit.LogAsync("Supplier bill edited", $"#{id} {reference}: {string.Join("; ", changes)}");
    }

    public async Task DeleteBillAsync(int id)
    {
        _user.Require(Permission.ManageAccounts);
        await using var db = await _factory.CreateDbContextAsync();
        var bill = await db.SupplierBills.Include(b => b.Supplier).FirstOrDefaultAsync(b => b.Id == id)
                   ?? throw new AccountingRuleException("That bill no longer exists.");
        if (await db.Expenses.AnyAsync(e => e.SupplierBillId == id))
            throw new AccountingRuleException("This bill has payments on record, so it cannot be deleted. Delete the payments on the Expenses tab first, or cancel the bill instead.");

        db.SupplierBills.Remove(bill);
        await db.SaveChangesAsync();
        await _audit.LogAsync("Supplier bill deleted", $"#{id}: {bill.Supplier?.CompanyName} {bill.Reference}, {await MoneyAsync(bill.Amount)}");
    }

    // ------------------------------------------------------------------ receivables and the overview

    public async Task<List<ReceivableRow>> GetReceivablesAsync()
    {
        _user.Require(Permission.ViewAccounts);
        return (await _documents.GetAllAsync())
            .Where(d => d.Document is { Type: DocumentType.Invoice, Status: DocumentStatus.Issued } && d.Balance > 0)
            .OrderBy(d => d.Document.DueDate ?? DateTime.MaxValue).ThenBy(d => d.Document.Number)
            .Select(d => new ReceivableRow(d.Id, d.Document.ClientCompanyName, d.NumberText, d.Document.IssueDate, d.Document.DueDate,
                d.Document.GrandTotal, d.Paid, d.Credited, d.Balance, d.DaysOverdue)).ToList();
    }

    public async Task<AccountOverview> GetOverviewAsync(int year)
    {
        _user.Require(Permission.ViewAccounts);
        var from = new DateTime(year, 1, 1);
        var until = from.AddYears(1);

        var invoiced = new decimal[13];
        var received = new decimal[13];
        var spent = new decimal[13];
        var customerPayments = 0m;

        var all = await _documents.GetAllAsync();
        foreach (var d in all.Select(d => d.Document).Where(d => d.Status == DocumentStatus.Issued && d.IssueDate >= from && d.IssueDate < until))
        {
            var m = d.IssueDate.Month;
            switch (d.Type)
            {
                case DocumentType.Invoice: invoiced[m] += d.GrandTotal; break;
                case DocumentType.CreditNote: invoiced[m] -= d.GrandTotal; break;
                case DocumentType.Receipt: received[m] += d.GrandTotal; customerPayments += d.GrandTotal; break;
            }
        }

        await using var db = await _factory.CreateDbContextAsync();
        var otherIncome = 0m;
        foreach (var i in await db.IncomeTransactions.AsNoTracking().Where(i => i.Date >= from && i.Date < until).ToListAsync())
        {
            received[i.Date.Month] += i.Amount;
            otherIncome += i.Amount;
        }
        var totalSpent = 0m;
        foreach (var e in await db.Expenses.AsNoTracking().Where(e => e.Date >= from && e.Date < until).ToListAsync())
        {
            spent[e.Date.Month] += e.Amount;
            totalSpent += e.Amount;
        }

        var receivable = all.Where(d => d.Document is { Type: DocumentType.Invoice, Status: DocumentStatus.Issued }).Sum(d => Math.Max(0m, d.Balance));
        var payable = (await GetBillsAsync()).Sum(b => b.Outstanding);

        var months = Enumerable.Range(1, 12).Select(m => new MonthFigures(m, invoiced[m], received[m], spent[m])).ToList();
        return new AccountOverview(year, invoiced.Sum(), customerPayments, otherIncome, totalSpent, receivable, payable, months);
    }

    // ------------------------------------------------------------------ rules

    private DateTime CheckDate(DateTime date)
    {
        date = date.Date;
        if (date > Today) throw new AccountingRuleException("The date cannot be in the future.");
        if (date < new DateTime(2000, 1, 1)) throw new AccountingRuleException("The date is not valid.");
        return date;
    }

    private static decimal CheckAmount(decimal amount)
    {
        amount = Math.Round(amount, 2, MidpointRounding.AwayFromZero);
        if (amount <= 0) throw new AccountingRuleException("Enter an amount greater than zero.");
        if (amount > MaxAmount) throw new AccountingRuleException("That amount is too large.");
        return amount;
    }

    private static string CheckReason(string? reason)
    {
        reason = reason?.Trim() ?? string.Empty;
        if (reason.Length == 0) throw new AccountingRuleException("Enter a reason. It is kept with the record.");
        return reason.Truncate(500);
    }

    private static void CheckReversible(PostedEntry entry)
    {
        if (entry.IsReversal) throw new AccountingRuleException("This entry is itself a reversal. To correct it, enter the original again.");
        if (entry.IsReversed) throw new AccountingRuleException("This entry has already been reversed.");
    }

    private static async Task<AccountCategory> RequireCategoryAsync(AppDbContext db, int id, AccountKind kind)
    {
        var category = await db.AccountCategories.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id)
                       ?? throw new AccountingRuleException("Choose a category.");
        if (category.Kind != kind) throw new AccountingRuleException($"'{category.Name}' is not a{(kind == AccountKind.Income ? "n income" : "n expense")} category.");
        if (category.IsArchived) throw new AccountingRuleException($"The category '{category.Name}' is no longer in use.");
        return category;
    }

    private static async Task RequireFileAsync(AppDbContext db, int? fileId)
    {
        if (fileId is { } id && !await db.CompanyFiles.AnyAsync(f => f.Id == id))
            throw new AccountingRuleException("The attached document no longer exists.");
    }

    private static string? Clean(string? text, int max) => string.IsNullOrWhiteSpace(text) ? null : text.Trim().Truncate(max);

    private async Task<string> MoneyAsync(decimal amount)
    {
        var symbol = (await _settings.GetAsync()).CurrencySymbol;
        return $"{symbol}{amount.ToString("N2", CultureInfo.InvariantCulture)}";
    }
}

internal static class AccountingStringExtensions
{
    public static string Truncate(this string text, int max) => text.Length <= max ? text : text[..max];
}

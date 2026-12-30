using System.Globalization;
using System.IO;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using QuestPDF.Infrastructure;
using ArcAndOffice.Accounting;
using ArcAndOffice.Data;
using ArcAndOffice.Data.Repositories;
using ArcAndOffice.Models;
using ArcAndOffice.Security;
using ArcAndOffice.Services;

namespace ArcAndOffice.Tests;

/// <summary>Accounts, bills, the overview and the reports, against a real SQLite file with real invoices and receipts.</summary>
public sealed class AccountingTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "arcandoffice-accounting-tests", Guid.NewGuid().ToString("N"));
    private readonly ManualTime _time = new();
    private readonly CalculationService _calc = new();
    private IDbContextFactory<AppDbContext> _factory = null!;
    private Supplier _supplier = null!;

    // seeded category ids
    private const int Rent = 1, Utilities = 2, OtherExpenses = 8, OtherIncome = 9, Interest = 10;

    // the date the tests treat as "today": the clock's local date, so the rules about future dates behave the same everywhere
    private DateTime Today => _time.GetLocalNow().Date;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_dir);
        _factory = new PooledDbContextFactory<AppDbContext>(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_dir, "test.db")};Pooling=False").Options);
        await new DbInitializer(_factory, _calc, seedDemoData: true).InitializeAsync();   // sample customers and approved / sent quotations
        _supplier = await new SupplierRepository(_factory, TestAccess.Admin).SaveAsync(new Supplier { CompanyName = "Cable Co" });
    }

    public Task DisposeAsync()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
        return Task.CompletedTask;
    }

    private (AccountingService Accounts, ReportService Reports, DocumentRepository Documents) For(UserRole role)
    {
        var session = TestAccess.As(role);
        var documents = new DocumentRepository(_factory, _calc, session);
        var accounts = new AccountingService(_factory, documents, new SettingsRepository(_factory, session), session,
            new AuditService(_factory, session, _time), _time);
        return (accounts, new ReportService(accounts, documents, session, _time), documents);
    }

    private AccountingService Accountant() => For(UserRole.Accountant).Accounts;

    private async Task<(int InvoiceId, decimal Total)> IssuedInvoiceAsync(DocumentRepository documents)
    {
        var quotations = new QuotationRepository(_factory, TestAccess.Admin);
        var approved = (await quotations.GetAllAsync()).First(q => q.Status == QuotationStatus.Approved);
        var id = await documents.CreateInvoiceAsync(approved.Id);
        await documents.IssueAsync(id);
        return (id, (await documents.GetDetailAsync(id))!.Document.GrandTotal);
    }

    private static IncomeRequest Income(decimal amount, int category = OtherIncome, DateTime? date = null) =>
        new(date ?? DateTime.Today, category, amount, "test income");

    private static ExpenseRequest Spend(decimal amount, int category = Utilities, DateTime? date = null, int? supplier = null) =>
        new(date ?? DateTime.Today, category, amount, "test expense", supplier);

    // ---- permissions

    [Fact]
    public async Task Staff_CannotSeeOrChangeTheAccounts_ManagersCanOnlyLook_AccountantsCanDoBoth()
    {
        var staff = For(UserRole.Staff).Accounts;
        await Assert.ThrowsAsync<PermissionDeniedException>(() => staff.GetOverviewAsync(2026));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => staff.GetBillsAsync());
        await Assert.ThrowsAsync<PermissionDeniedException>(() => staff.AddExpenseAsync(Spend(10m)));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => For(UserRole.Staff).Reports.BuildAsync(ReportKind.AnnualIncome, 2026, 1));

        var manager = For(UserRole.Manager);
        Assert.NotNull(await manager.Accounts.GetOverviewAsync(2026));
        Assert.NotNull(await manager.Reports.BuildAsync(ReportKind.AnnualExpense, 2026, 1));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => manager.Accounts.AddExpenseAsync(Spend(10m)));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => manager.Accounts.AddIncomeAsync(Income(10m)));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => manager.Accounts.ReverseExpenseAsync(1, "no"));

        Assert.Equal(1, (await Accountant().AddExpenseAsync(Spend(10m))).Id);
    }

    // ---- validation

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public async Task AnAmountThatIsNotPositive_IsRefused(decimal amount)
    {
        var accounts = Accountant();
        Assert.Contains("greater than zero", (await Assert.ThrowsAsync<AccountingRuleException>(() => accounts.AddExpenseAsync(Spend(amount)))).Message);
        await Assert.ThrowsAsync<AccountingRuleException>(() => accounts.AddIncomeAsync(Income(amount)));
    }

    [Fact]
    public async Task Amounts_AreRoundedToTheSen_AndTooLargeOnesRefused()
    {
        var accounts = Accountant();
        Assert.Equal(10.13m, (await accounts.AddExpenseAsync(Spend(10.125m))).Amount);
        await Assert.ThrowsAsync<AccountingRuleException>(() => accounts.AddExpenseAsync(Spend(1_000_000_000m)));
    }

    [Fact]
    public async Task Entries_RefuseFutureDates_WrongKindsOfCategory_AndMissingLinks()
    {
        var accounts = Accountant();
        Assert.Contains("future", (await Assert.ThrowsAsync<AccountingRuleException>(() => accounts.AddExpenseAsync(Spend(5m, date: Today.AddDays(2))))).Message);
        Assert.Contains("not an expense category", (await Assert.ThrowsAsync<AccountingRuleException>(() => accounts.AddExpenseAsync(Spend(5m, category: OtherIncome)))).Message);
        Assert.Contains("not an income category", (await Assert.ThrowsAsync<AccountingRuleException>(() => accounts.AddIncomeAsync(Income(5m, category: Rent)))).Message);
        Assert.Contains("Choose a category", (await Assert.ThrowsAsync<AccountingRuleException>(() => accounts.AddIncomeAsync(Income(5m, category: 999)))).Message);
        Assert.Contains("supplier", (await Assert.ThrowsAsync<AccountingRuleException>(() => accounts.AddExpenseAsync(Spend(5m, supplier: 999)))).Message);
        Assert.Contains("customer", (await Assert.ThrowsAsync<AccountingRuleException>(() =>
            accounts.AddIncomeAsync(new IncomeRequest(Today, OtherIncome, 5m, null, CustomerId: 999)))).Message);
        Assert.Contains("document", (await Assert.ThrowsAsync<AccountingRuleException>(() =>
            accounts.AddIncomeAsync(new IncomeRequest(Today, OtherIncome, 5m, null, FileId: 999)))).Message);

        await using var db = await _factory.CreateDbContextAsync();
        Assert.Equal(0, await db.Expenses.CountAsync() + await db.IncomeTransactions.CountAsync());   // nothing half-saved
    }

    [Fact]
    public async Task Categories_AreTheSpecsEightExpenseHeadings_PlusIncomeOnes()
    {
        var accounts = Accountant();
        Assert.Equal(new[] { "Office Rental", "Utilities", "Equipment", "Maintenance", "Transportation", "Employee Expenses", "Material Purchases", "Other Expenses" },
            (await accounts.GetCategoriesAsync(AccountKind.Expense)).Select(c => c.Name));
        Assert.Contains("Interest Received", (await accounts.GetCategoriesAsync(AccountKind.Income)).Select(c => c.Name));
    }

    // ---- reversing: the original stays on record and an opposite entry cancels it

    [Fact]
    public async Task Reversing_AnExpense_AddsAnOppositeEntry_KeepsTheOriginal_AndNetsToZero()
    {
        var accounts = Accountant();
        var original = await accounts.AddExpenseAsync(Spend(250m, Rent));
        await accounts.ReverseExpenseAsync(original.Id, "Paid the wrong landlord");

        var lines = await accounts.GetExpensesAsync(Today.AddDays(-1), Today.AddDays(2));
        Assert.Equal(2, lines.Count);
        var first = lines.Single(l => l.Amount == 250m);
        var reversal = lines.Single(l => l.Amount == -250m);
        Assert.Equal("Reversed", first.Status);
        Assert.Equal($"Reversal of #{original.Id}", reversal.Status);
        Assert.Contains("Paid the wrong landlord", reversal.Description);
        Assert.Equal(0m, lines.Sum(l => l.Amount));
        Assert.False(first.CanReverse);
        Assert.False(reversal.CanReverse);

        Assert.Equal(0m, (await accounts.GetOverviewAsync(Today.Year)).Spent);
    }

    [Fact]
    public async Task Reversal_NeedsAReason_AndCannotBeDoneTwiceOrOnAReversal()
    {
        var accounts = Accountant();
        var income = await accounts.AddIncomeAsync(Income(80m));
        Assert.Contains("reason", (await Assert.ThrowsAsync<AccountingRuleException>(() => accounts.ReverseIncomeAsync(income.Id, "  "))).Message);

        await accounts.ReverseIncomeAsync(income.Id, "Entered twice");
        Assert.Contains("already been reversed", (await Assert.ThrowsAsync<AccountingRuleException>(() => accounts.ReverseIncomeAsync(income.Id, "again"))).Message);

        var reversalId = (await accounts.GetIncomeAsync(Today.AddDays(-1), Today.AddDays(2))).Single(l => l.Amount == -80m).EntryId!.Value;
        Assert.Contains("itself a reversal", (await Assert.ThrowsAsync<AccountingRuleException>(() => accounts.ReverseIncomeAsync(reversalId, "undo"))).Message);
        Assert.Contains("no longer exists", (await Assert.ThrowsAsync<AccountingRuleException>(() => accounts.ReverseIncomeAsync(999, "x"))).Message);
    }

    [Fact]
    public async Task EveryFinancialAction_IsInTheActivityLog_WithoutNeedingAnyoneToEditAnything()
    {
        var accounts = Accountant();
        var income = await accounts.AddIncomeAsync(Income(500m, Interest));
        await accounts.ReverseIncomeAsync(income.Id, "Wrong account");
        var expense = await accounts.AddExpenseAsync(Spend(75.5m, Rent));
        await accounts.ReverseExpenseAsync(expense.Id, "Duplicate");

        var log = await new AuditService(_factory, TestAccess.Admin, _time).GetRecentAsync();
        Assert.Contains(log, e => e.Action == "Income recorded" && e.Details!.Contains("RM500.00") && e.Details.Contains("Interest Received"));
        Assert.Contains(log, e => e.Action == "Income reversed" && e.Details!.Contains("Wrong account"));
        Assert.Contains(log, e => e.Action == "Expense recorded" && e.Details!.Contains("RM75.50"));
        Assert.Contains(log, e => e.Action == "Expense reversed" && e.Details!.Contains("Duplicate"));
        Assert.All(log.Where(e => e.Action.StartsWith("Income") || e.Action.StartsWith("Expense")), e => Assert.Equal("accountant", e.Username));
    }

    // ---- supplier bills (payables)

    private Task<SupplierBill> BillAsync(AccountingService accounts, decimal amount = 1000m, string reference = "SI-001", int dueInDays = 30) =>
        accounts.AddBillAsync(new BillRequest(_supplier.Id, reference, Today, Today.AddDays(dueInDays), amount));

    [Fact]
    public async Task ABill_IsPaidByPayments_AndItsStatusFollowsWhatWasPaid()
    {
        var accounts = Accountant();
        var bill = await BillAsync(accounts, 1000m);
        Assert.Equal("Unpaid", (await accounts.GetBillsAsync()).Single().StateLabel);
        Assert.Equal(1000m, (await accounts.GetOverviewAsync(Today.Year)).Payable);

        var payment = await accounts.PayBillAsync(new BillPaymentRequest(bill.Id, Today, 400m, Utilities));
        Assert.Equal(bill.Id, payment.SupplierBillId);
        Assert.Equal(_supplier.Id, payment.SupplierId);
        var partly = (await accounts.GetBillsAsync()).Single();
        Assert.Equal("Partly paid", partly.StateLabel);
        Assert.Equal(600m, partly.Outstanding);
        Assert.Equal(600m, (await accounts.GetOverviewAsync(Today.Year)).Payable);
        Assert.Equal(400m, (await accounts.GetOverviewAsync(Today.Year)).Spent);   // a payment is an expense

        await accounts.PayBillAsync(new BillPaymentRequest(bill.Id, Today, 600m, Utilities));
        var paid = (await accounts.GetBillsAsync()).Single();
        Assert.Equal("Paid", paid.StateLabel);
        Assert.Equal(0m, paid.Outstanding);
        Assert.Equal(0m, (await accounts.GetOverviewAsync(Today.Year)).Payable);
    }

    [Fact]
    public async Task APayment_CannotExceedWhatIsOwed_NorPayACancelledOrSettledBill()
    {
        var accounts = Accountant();
        var bill = await BillAsync(accounts, 100m);

        var tooMuch = await Assert.ThrowsAsync<AccountingRuleException>(() => accounts.PayBillAsync(new BillPaymentRequest(bill.Id, Today, 100.01m, Utilities)));
        Assert.Contains("Only RM100.00 is still owed", tooMuch.Message);

        await accounts.PayBillAsync(new BillPaymentRequest(bill.Id, Today, 100m, Utilities));
        Assert.Contains("already paid in full", (await Assert.ThrowsAsync<AccountingRuleException>(() => accounts.PayBillAsync(new BillPaymentRequest(bill.Id, Today, 1m, Utilities)))).Message);

        var second = await BillAsync(accounts, 50m, "SI-002");
        await accounts.CancelBillAsync(second.Id, "Entered by mistake");
        Assert.Contains("cancelled", (await Assert.ThrowsAsync<AccountingRuleException>(() => accounts.PayBillAsync(new BillPaymentRequest(second.Id, Today, 10m, Utilities)))).Message);
    }

    [Fact]
    public async Task ReversingAPayment_ReopensTheBill()
    {
        var accounts = Accountant();
        var bill = await BillAsync(accounts, 300m);
        var payment = await accounts.PayBillAsync(new BillPaymentRequest(bill.Id, Today, 300m, Utilities));
        Assert.Equal("Paid", (await accounts.GetBillsAsync()).Single().StateLabel);

        await accounts.ReverseExpenseAsync(payment.Id, "Bank rejected the transfer");

        var reopened = (await accounts.GetBillsAsync()).Single();
        Assert.Equal(300m, reopened.Outstanding);
        Assert.Equal("Unpaid", reopened.StateLabel);
    }

    [Fact]
    public async Task ABillWithPayments_CannotBeCancelled_UntilThePaymentsAreReversed()
    {
        var accounts = Accountant();
        var bill = await BillAsync(accounts, 200m);
        var payment = await accounts.PayBillAsync(new BillPaymentRequest(bill.Id, Today, 50m, Utilities));

        Assert.Contains("Reverse the payments first", (await Assert.ThrowsAsync<AccountingRuleException>(() => accounts.CancelBillAsync(bill.Id, "wrong"))).Message);
        await accounts.ReverseExpenseAsync(payment.Id, "wrong bill");
        await accounts.CancelBillAsync(bill.Id, "Entered under the wrong supplier");

        var cancelled = (await accounts.GetBillsAsync()).Single();
        Assert.Equal("Cancelled", cancelled.StateLabel);
        Assert.Equal(0m, cancelled.Outstanding);
        Assert.Equal(0m, (await accounts.GetOverviewAsync(Today.Year)).Payable);
        Assert.Contains("already cancelled", (await Assert.ThrowsAsync<AccountingRuleException>(() => accounts.CancelBillAsync(bill.Id, "again"))).Message);
    }

    [Fact]
    public async Task OverdueBills_AreFlaggedInWords_AndTheSameSupplierInvoiceCannotBeEnteredTwice()
    {
        var accounts = Accountant();
        // A bill whose due date has passed. (Entered with a past bill date: the rules allow backdating, not future dates.)
        await accounts.AddBillAsync(new BillRequest(_supplier.Id, "OLD-1", Today.AddDays(-60), Today.AddDays(-10), 90m));

        var overdue = (await accounts.GetBillsAsync()).Single();
        Assert.Equal("Overdue", overdue.StateLabel);
        Assert.True(overdue.DaysOverdue >= 10);

        Assert.Contains("already recorded", (await Assert.ThrowsAsync<AccountingRuleException>(() => accounts.AddBillAsync(
            new BillRequest(_supplier.Id, "old-1", Today, Today.AddDays(5), 90m)))).Message);   // same invoice number, any case
        Assert.Contains("due date", (await Assert.ThrowsAsync<AccountingRuleException>(() => accounts.AddBillAsync(
            new BillRequest(_supplier.Id, "X", Today, Today.AddDays(-1), 5m)))).Message);
        Assert.Contains("invoice number", (await Assert.ThrowsAsync<AccountingRuleException>(() => accounts.AddBillAsync(
            new BillRequest(_supplier.Id, "  ", Today, Today, 5m)))).Message);
    }

    [Fact]
    public async Task ASupplierWithBills_CannotBeDeleted()
    {
        await BillAsync(Accountant());
        var suppliers = new SupplierRepository(_factory, TestAccess.As(UserRole.Manager));
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => suppliers.DeleteAsync(_supplier.Id));
        Assert.Contains("bills on record", ex.Message);
        Assert.Single(await suppliers.GetAllAsync());
    }

    // ---- editing and deleting entries

    private async Task<List<string>> ActionsAsync() =>
        (await new AuditService(_factory, TestAccess.Admin, _time).GetRecentAsync()).Select(e => $"{e.Action}|{e.Details}").ToList();

    [Fact]
    public async Task EditingIncome_ChangesTheFigures_AndTheLogKeepsTheOldValues()
    {
        var accounts = Accountant();
        var entry = await accounts.AddIncomeAsync(Income(100m, OtherIncome));

        await accounts.UpdateIncomeAsync(entry.Id, new IncomeRequest(Today.AddDays(-1), Interest, 125.5m, "corrected"));

        var line = Assert.Single(await accounts.GetIncomeAsync(Today.AddDays(-3), Today.AddDays(2)));
        Assert.Equal(125.5m, line.Amount);
        Assert.Equal(Today.AddDays(-1), line.Date);
        Assert.Equal("Interest Received", line.Source);
        Assert.Equal("corrected", line.Description);
        Assert.Equal(125.5m, (await accounts.GetOverviewAsync(Today.Year)).OtherIncome);

        var log = await ActionsAsync();
        var edited = Assert.Single(log, l => l.StartsWith("Income edited"));
        Assert.Contains("amount RM100.00 to RM125.50", edited);
        Assert.Contains("category", edited);
    }

    [Fact]
    public async Task EditingWithNothingChanged_LogsNothing_AndBadInputIsStillRefused()
    {
        var accounts = Accountant();
        var entry = await accounts.AddExpenseAsync(Spend(40m, Utilities));

        await accounts.UpdateExpenseAsync(entry.Id, Spend(40m, Utilities));
        Assert.DoesNotContain(await ActionsAsync(), l => l.StartsWith("Expense edited"));

        await Assert.ThrowsAsync<AccountingRuleException>(() => accounts.UpdateExpenseAsync(entry.Id, Spend(0m)));
        await Assert.ThrowsAsync<AccountingRuleException>(() => accounts.UpdateExpenseAsync(entry.Id, Spend(5m, date: Today.AddDays(3))));
        await Assert.ThrowsAsync<AccountingRuleException>(() => accounts.UpdateExpenseAsync(entry.Id, Spend(5m, OtherIncome)));
        Assert.Contains("no longer exists", (await Assert.ThrowsAsync<AccountingRuleException>(() => accounts.UpdateExpenseAsync(999, Spend(5m)))).Message);
        Assert.Equal(40m, Assert.Single(await accounts.GetExpensesAsync(Today.AddDays(-1), Today.AddDays(2))).Amount);
    }

    [Fact]
    public async Task ADeletedEntry_IsGone_TheFiguresFollow_AndTheLogRecordsWhatItHeld()
    {
        var accounts = Accountant();
        var income = await accounts.AddIncomeAsync(Income(300m, Interest));
        var expense = await accounts.AddExpenseAsync(Spend(75.5m, Rent));

        await accounts.DeleteIncomeAsync(income.Id);
        await accounts.DeleteExpenseAsync(expense.Id);

        Assert.Empty(await accounts.GetIncomeAsync(Today.AddDays(-1), Today.AddDays(2)));
        Assert.Empty(await accounts.GetExpensesAsync(Today.AddDays(-1), Today.AddDays(2)));
        var overview = await accounts.GetOverviewAsync(Today.Year);
        Assert.Equal(0m, overview.OtherIncome);
        Assert.Equal(0m, overview.Spent);

        var log = await ActionsAsync();
        Assert.Contains(log, l => l.StartsWith("Income deleted") && l.Contains("RM300.00") && l.Contains("Interest Received"));
        Assert.Contains(log, l => l.StartsWith("Expense deleted") && l.Contains("RM75.50") && l.Contains("Rent"));
        await Assert.ThrowsAsync<AccountingRuleException>(() => accounts.DeleteIncomeAsync(income.Id));
    }

    [Fact]
    public async Task AReversedEntryAndItsReversal_AreLockedAgainstEditingAndDeleting()
    {
        var accounts = Accountant();
        var original = await accounts.AddExpenseAsync(Spend(250m, Rent));
        await accounts.ReverseExpenseAsync(original.Id, "Wrong landlord");
        var reversalId = (await accounts.GetExpensesAsync(Today.AddDays(-1), Today.AddDays(2))).Single(l => l.Amount == -250m).Id;

        foreach (var id in new[] { original.Id, reversalId })
        {
            Assert.Contains("locked", (await Assert.ThrowsAsync<AccountingRuleException>(() => accounts.UpdateExpenseAsync(id, Spend(1m)))).Message);
            Assert.Contains("locked", (await Assert.ThrowsAsync<AccountingRuleException>(() => accounts.DeleteExpenseAsync(id))).Message);
        }
        var lines = await accounts.GetExpensesAsync(Today.AddDays(-1), Today.AddDays(2));
        Assert.All(lines, l => Assert.False(l.CanChange));
        Assert.Equal(0m, lines.Sum(l => l.Amount));
    }

    [Fact]
    public async Task OnlyRolesThatManageAccounts_MayEditOrDelete_AndCustomerPaymentsAreNotEntriesToEdit()
    {
        var accountant = Accountant();
        var entry = await accountant.AddIncomeAsync(Income(10m));
        foreach (var role in new[] { UserRole.Staff, UserRole.Manager })
        {
            var other = For(role).Accounts;
            await Assert.ThrowsAsync<PermissionDeniedException>(() => other.UpdateIncomeAsync(entry.Id, Income(11m)));
            await Assert.ThrowsAsync<PermissionDeniedException>(() => other.DeleteIncomeAsync(entry.Id));
            await Assert.ThrowsAsync<PermissionDeniedException>(() => other.UpdateExpenseAsync(1, Spend(11m)));
            await Assert.ThrowsAsync<PermissionDeniedException>(() => other.DeleteExpenseAsync(1));
            await Assert.ThrowsAsync<PermissionDeniedException>(() => other.DeleteBillAsync(1));
        }

        var (accounts, _, documents) = For(UserRole.Accountant);
        var (invoiceId, total) = await IssuedInvoiceAsync(documents);
        await documents.RecordPaymentAsync(invoiceId, total / 2, Today, "Bank transfer", null);
        var payment = (await accounts.GetIncomeAsync(Today.AddDays(-1), Today.AddDays(2))).Single(l => l.IsCustomerPayment);
        Assert.False(payment.CanChange);   // it is changed by voiding the receipt on the invoice
    }

    [Fact]
    public async Task ABillPayment_CanBeEdited_ButNotAboveTheBill_KeepsItsSupplier_AndDeletingItReopensTheBill()
    {
        var accounts = Accountant();
        var bill = await BillAsync(accounts, 1000m);
        var first = await accounts.PayBillAsync(new BillPaymentRequest(bill.Id, Today, 400m, Utilities));
        await accounts.PayBillAsync(new BillPaymentRequest(bill.Id, Today, 300m, Utilities));

        // 1000 - 300 already paid by the other payment = at most 700 for this one
        var tooMuch = await Assert.ThrowsAsync<AccountingRuleException>(() => accounts.UpdateExpenseAsync(first.Id, Spend(701m, supplier: 999)));
        Assert.Contains("at most RM700.00", tooMuch.Message);
        await accounts.UpdateExpenseAsync(first.Id, new ExpenseRequest(Today, Utilities, 700m, "bigger", SupplierId: null, Reference: "changed"));

        var edited = (await accounts.GetExpensesAsync(Today.AddDays(-1), Today.AddDays(2))).Single(l => l.Id == first.Id);
        Assert.Equal(700m, edited.Amount);
        Assert.Equal("Cable Co", edited.Supplier);        // the supplier and reference stay those of the bill
        Assert.Equal("SI-001", edited.Reference);
        Assert.Equal(BillState.Paid, (await accounts.GetBillsAsync()).Single().State);

        await accounts.DeleteExpenseAsync(first.Id);
        var summary = (await accounts.GetBillsAsync()).Single();
        Assert.Equal(300m, summary.Paid);
        Assert.Equal(700m, summary.Outstanding);
        Assert.Equal(BillState.PartlyPaid, summary.State);
    }

    [Fact]
    public async Task EditingABill_KeepsItAboveWhatWasPaid_KeepsItsSupplierOncePaid_AndLocksACancelledBill()
    {
        var accounts = Accountant();
        var bill = await BillAsync(accounts, 1000m, "SI-100");
        await BillAsync(accounts, 50m, "SI-200");
        var other = await new SupplierRepository(_factory, TestAccess.Admin).SaveAsync(new Supplier { CompanyName = "Pipe Co" });

        // freely editable while nothing is paid
        await accounts.UpdateBillAsync(bill.Id, new BillRequest(other.Id, "SI-100", Today, Today.AddDays(45), 1200m, "re-priced"));
        var changed = (await accounts.GetBillsAsync()).Single(b => b.Id == bill.Id);
        Assert.Equal(1200m, changed.Bill.Amount);
        Assert.Equal("Pipe Co", changed.SupplierName);
        Assert.Equal(Today.AddDays(45), changed.Bill.DueDate);
        Assert.Contains(await ActionsAsync(), l => l.StartsWith("Supplier bill edited") && l.Contains("amount RM1,000.00 to RM1,200.00"));

        // the supplier invoice number rule still applies, but not against the bill itself
        await accounts.UpdateBillAsync(bill.Id, new BillRequest(other.Id, "SI-100", Today, Today.AddDays(45), 1200m));
        var duplicate = await Assert.ThrowsAsync<AccountingRuleException>(() =>
            accounts.UpdateBillAsync(bill.Id, new BillRequest(_supplier.Id, "SI-200", Today, Today.AddDays(45), 1200m)));
        Assert.Contains("already recorded", duplicate.Message);

        // with a payment on it
        await accounts.PayBillAsync(new BillPaymentRequest(bill.Id, Today, 500m, Utilities));
        var low = await Assert.ThrowsAsync<AccountingRuleException>(() =>
            accounts.UpdateBillAsync(bill.Id, new BillRequest(other.Id, "SI-100", Today, Today.AddDays(45), 400m)));
        Assert.Contains("cannot be lower", low.Message);
        var moved = await Assert.ThrowsAsync<AccountingRuleException>(() =>
            accounts.UpdateBillAsync(bill.Id, new BillRequest(_supplier.Id, "SI-100", Today, Today.AddDays(45), 1200m)));
        Assert.Contains("supplier cannot be changed", moved.Message);

        var cancelled = (await accounts.GetBillsAsync()).Single(b => b.Bill.Reference == "SI-200");
        await accounts.CancelBillAsync(cancelled.Id, "Duplicate");
        Assert.Contains("locked", (await Assert.ThrowsAsync<AccountingRuleException>(() =>
            accounts.UpdateBillAsync(cancelled.Id, new BillRequest(_supplier.Id, "SI-200", Today, Today, 50m)))).Message);
    }

    [Fact]
    public async Task ABillWithPayments_CannotBeDeleted_ButOneWithoutCan_AndItIsLogged()
    {
        var accounts = Accountant();
        var paid = await BillAsync(accounts, 100m, "SI-PAID");
        await accounts.PayBillAsync(new BillPaymentRequest(paid.Id, Today, 40m, Utilities));
        var unpaid = await BillAsync(accounts, 80m, "SI-OPEN");

        var refused = await Assert.ThrowsAsync<AccountingRuleException>(() => accounts.DeleteBillAsync(paid.Id));
        Assert.Contains("payments on record", refused.Message);

        await accounts.DeleteBillAsync(unpaid.Id);
        Assert.DoesNotContain(await accounts.GetBillsAsync(), b => b.Id == unpaid.Id);
        Assert.Contains(await ActionsAsync(), l => l.StartsWith("Supplier bill deleted") && l.Contains("SI-OPEN") && l.Contains("RM80.00"));
        Assert.Contains("no longer exists", (await Assert.ThrowsAsync<AccountingRuleException>(() => accounts.DeleteBillAsync(unpaid.Id))).Message);
    }

    // ---- income: customer payments come from receipts, so nothing is counted twice

    [Fact]
    public async Task CustomerPayments_AppearAsIncomeAutomatically_WithoutBeingEnteredAgain()
    {
        var (accounts, _, documents) = For(UserRole.Accountant);
        var (invoice, total) = await IssuedInvoiceAsync(documents);
        await documents.RecordPaymentAsync(invoice, 1000m, Today, "DuitNow", "REF-9");
        await accounts.AddIncomeAsync(Income(40m, Interest));

        var lines = await accounts.GetIncomeAsync(Today.AddDays(-1), Today.AddDays(2));
        var payment = lines.Single(l => l.IsCustomerPayment);
        Assert.Equal(1000m, payment.Amount);
        Assert.Equal("Customer payment", payment.Source);
        Assert.StartsWith("OR-", payment.Reference);
        Assert.Contains("DuitNow", payment.Description);
        Assert.False(payment.CanReverse);   // a payment is cancelled by voiding its receipt, not here

        var overview = await accounts.GetOverviewAsync(Today.Year);
        Assert.Equal(1000m, overview.CustomerPayments);
        Assert.Equal(40m, overview.OtherIncome);
        Assert.Equal(1040m, overview.Received);
        Assert.Equal(total, overview.Invoiced);
        Assert.Equal(total - 1000m, overview.Receivable);
    }

    [Fact]
    public async Task TheOverview_UsesCashForTheNetResult_AndBilledAmountsForInvoiced()
    {
        var (accounts, _, documents) = For(UserRole.Accountant);
        var (invoice, total) = await IssuedInvoiceAsync(documents);
        await documents.RecordPaymentAsync(invoice, 300m, Today, null, null);
        await accounts.AddExpenseAsync(Spend(120m, Rent));
        await accounts.AddIncomeAsync(Income(20m));

        var o = await accounts.GetOverviewAsync(Today.Year);
        Assert.Equal(total, o.Invoiced);               // billed, even though little is paid
        Assert.Equal(320m, o.Received);                // money in: 300 payment + 20 other
        Assert.Equal(120m, o.Spent);
        Assert.Equal(200m, o.Net);                     // cash in minus cash out, not billed minus cost
        var month = o.Months.Single(m => m.Month == Today.Month);
        Assert.Equal((total, 320m, 120m), (month.Invoiced, month.Received, month.Spent));
        Assert.Equal(12, o.Months.Count);
        Assert.Equal(o.Received, o.Months.Sum(m => m.Received));
    }

    [Fact]
    public async Task CreditNotes_ReduceWhatWasInvoiced()
    {
        var (accounts, _, documents) = For(UserRole.Accountant);
        var (invoice, total) = await IssuedInvoiceAsync(documents);
        var before = (await accounts.GetOverviewAsync(Today.Year)).Invoiced;
        Assert.Equal(total, before);

        var credit = await documents.CreateCreditNoteAsync(invoice);
        await documents.IssueAsync(credit);
        var creditTotal = (await documents.GetDetailAsync(credit))!.Document.GrandTotal;

        Assert.Equal(total - creditTotal, (await accounts.GetOverviewAsync(Today.Year)).Invoiced);
    }

    [Fact]
    public async Task Receivables_ListOnlyIssuedInvoicesWithABalance()
    {
        var (accounts, _, documents) = For(UserRole.Accountant);
        Assert.Empty(await accounts.GetReceivablesAsync());

        var (invoice, total) = await IssuedInvoiceAsync(documents);
        var row = Assert.Single(await accounts.GetReceivablesAsync());
        Assert.Equal(total, row.Outstanding);
        Assert.StartsWith("INV-", row.InvoiceNumber);

        await documents.RecordPaymentAsync(invoice, total, Today, null, null);
        Assert.Empty(await accounts.GetReceivablesAsync());
    }

    // ---- reports

    [Fact]
    public async Task MonthlyIncomeReport_ListsPaymentsAndOtherIncome_WithTotalsThatMatchTheOverview()
    {
        var (accounts, reports, documents) = For(UserRole.Accountant);
        var (invoice, _) = await IssuedInvoiceAsync(documents);
        await documents.RecordPaymentAsync(invoice, 700m, Today, "Cash", null);
        await accounts.AddIncomeAsync(Income(55.5m, Interest));

        var report = await reports.BuildAsync(ReportKind.MonthlyIncome, Today.Year, Today.Month);
        Assert.Equal("Monthly Income Report", report.Title);
        Assert.Equal(7, report.Columns.Count);
        var total = report.Rows.Single(r => r.Cells[4] as string == "Total income");
        Assert.Equal(755.5m, total.Cells[6]);
        Assert.Equal(700m, report.Rows.Single(r => r.Cells[4] as string == "Customer payments").Cells[6]);
        Assert.Equal(55.5m, report.Rows.Single(r => r.Cells[4] as string == "Other income").Cells[6]);
        Assert.Equal((await accounts.GetOverviewAsync(Today.Year)).Received, (decimal)total.Cells[6]!);
    }

    [Fact]
    public async Task MonthlyExpenseReport_HasASubtotalPerCategory_AndANetTotalAfterReversals()
    {
        var accounts = Accountant();
        await accounts.AddExpenseAsync(Spend(100m, Rent));
        await accounts.AddExpenseAsync(Spend(30m, Utilities));
        var wrong = await accounts.AddExpenseAsync(Spend(20m, Utilities));
        await accounts.ReverseExpenseAsync(wrong.Id, "typo");

        var report = await For(UserRole.Accountant).Reports.BuildAsync(ReportKind.MonthlyExpense, Today.Year, Today.Month);
        Assert.Equal(100m, report.Rows.Single(r => r.IsTotal && (r.Cells[4] as string) == "Subtotal: Office Rental").Cells[6]);
        Assert.Equal(30m, report.Rows.Single(r => r.IsTotal && (r.Cells[4] as string) == "Subtotal: Utilities").Cells[6]);   // 30 + 20 - 20
        Assert.Equal(130m, report.Rows.Single(r => (r.Cells[4] as string) == "Total expenses").Cells[6]);
        Assert.Equal(4, report.Rows.Count(r => !r.IsTotal));   // rent, utilities, the mistaken 20, and its reversal: nothing is hidden
    }

    [Fact]
    public async Task AnnualReports_PutEachCategoryOnARow_WithTwelveMonthsAndATotal()
    {
        var accounts = Accountant();
        var january = new DateTime(Today.Year, 1, 15);
        var march = new DateTime(Today.Year, 3, 10);
        await accounts.AddExpenseAsync(Spend(100m, Rent, january));
        await accounts.AddExpenseAsync(Spend(60m, Rent, march));
        await accounts.AddExpenseAsync(Spend(25m, Utilities, march));
        await accounts.AddIncomeAsync(Income(500m, Interest, january));

        var expenses = await For(UserRole.Accountant).Reports.BuildAsync(ReportKind.AnnualExpense, Today.Year, 1);
        Assert.Equal(14, expenses.Columns.Count);   // name, 12 months, total
        var rent = expenses.Rows.Single(r => (r.Cells[0] as string) == "Office Rental");
        Assert.Equal(100m, rent.Cells[1]);   // Jan
        Assert.Null(rent.Cells[2]);          // Feb: nothing, shown blank
        Assert.Equal(60m, rent.Cells[3]);    // Mar
        Assert.Equal(160m, rent.Cells[13]);
        var totals = expenses.Rows.Single(r => r.IsTotal);
        Assert.Equal(185m, totals.Cells[13]);
        Assert.Equal(85m, totals.Cells[3]);

        var income = await For(UserRole.Accountant).Reports.BuildAsync(ReportKind.AnnualIncome, Today.Year, 1);
        Assert.Equal(500m, income.Rows.Single(r => (r.Cells[0] as string) == "Interest Received").Cells[1]);
    }

    [Fact]
    public async Task OutstandingInvoiceReport_AndCustomerPaymentReport_AgreeWithTheLedger()
    {
        var (accounts, reports, documents) = For(UserRole.Accountant);
        var (invoice, total) = await IssuedInvoiceAsync(documents);
        await documents.RecordPaymentAsync(invoice, 250m, Today, null, null);

        var outstanding = await reports.BuildAsync(ReportKind.OutstandingInvoices, Today.Year, 1);
        var row = outstanding.Rows.Single(r => !r.IsTotal);
        Assert.Equal(total, row.Cells[4]);
        Assert.Equal(250m, row.Cells[5]);
        Assert.Equal(total - 250m, row.Cells[7]);
        Assert.Equal(total - 250m, outstanding.Rows.Single(r => r.IsTotal).Cells[7]);
        Assert.Contains("As at", outstanding.Subtitle);

        var customers = await reports.BuildAsync(ReportKind.CustomerPayments, Today.Year, 1);
        var customer = customers.Rows.Single(r => !r.IsTotal);
        Assert.Equal(1, customer.Cells[1]);
        Assert.Equal(total, customer.Cells[2]);
        Assert.Equal(250m, customer.Cells[4]);
        Assert.Equal(total - 250m, customer.Cells[5]);
        Assert.Equal(total - 250m, (await accounts.GetOverviewAsync(Today.Year)).Receivable);
    }

    [Fact]
    public async Task AnEmptyPeriod_GivesAnEmptyReport_NotAnError()
    {
        var report = await For(UserRole.Manager).Reports.BuildAsync(ReportKind.MonthlyIncome, 2001, 5);
        Assert.True(report.IsEmpty);
        Assert.Equal("May 2001", report.Subtitle);
        await Assert.ThrowsAsync<AccountingRuleException>(() => For(UserRole.Manager).Reports.BuildAsync(ReportKind.MonthlyIncome, 1999, 5));
        await Assert.ThrowsAsync<AccountingRuleException>(() => For(UserRole.Manager).Reports.BuildAsync(ReportKind.MonthlyIncome, 2026, 13));
    }

    // ---- exports

    [Fact]
    public async Task Reports_ExportToPdfAndExcel_WithRealNumbersInTheSheet()
    {
        QuestPDF.Settings.License = LicenseType.Community;
        var accounts = Accountant();
        await accounts.AddExpenseAsync(Spend(1234.5m, Rent));
        await accounts.AddExpenseAsync(Spend(10m, Utilities));
        var company = await new SettingsRepository(_factory, TestAccess.Admin).GetAsync();
        var exporter = new ReportExportService();

        foreach (var kind in new[] { ReportKind.MonthlyExpense, ReportKind.AnnualExpense, ReportKind.AnnualIncome, ReportKind.OutstandingInvoices })
        {
            var table = await For(UserRole.Accountant).Reports.BuildAsync(kind, Today.Year, Today.Month);
            var pdf = Path.Combine(_dir, $"{kind}.pdf");
            exporter.ExportPdf(table, company, pdf);
            Assert.StartsWith("%PDF-", System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(pdf).AsSpan(0, 5)));
        }

        var monthly = await For(UserRole.Accountant).Reports.BuildAsync(ReportKind.MonthlyExpense, Today.Year, Today.Month);
        var xlsx = Path.Combine(_dir, "monthly.xlsx");
        exporter.ExportXlsx(monthly, company, xlsx);

        using var workbook = new XLWorkbook(xlsx);
        var ws = workbook.Worksheet(1);
        Assert.Equal("Monthly Expense Report", ws.Cell(2, 1).GetString());
        Assert.Equal("Date", ws.Cell(5, 1).GetString());
        var amounts = Enumerable.Range(6, monthly.Rows.Count).Select(r => ws.Cell(r, 7)).Where(c => !c.IsEmpty()).ToList();
        Assert.All(amounts, c => Assert.Equal(XLDataType.Number, c.DataType));      // numbers, not text, so Excel can sum them
        Assert.Contains(amounts, c => c.GetDouble() == 1234.5);
        Assert.Contains("RM", amounts[0].Style.NumberFormat.Format);
        Assert.Equal(XLDataType.DateTime, ws.Cell(6, 1).DataType);
    }

    [Fact]
    public async Task AnEmptyReport_StillMakesAValidPdf()
    {
        QuestPDF.Settings.License = LicenseType.Community;
        var company = await new SettingsRepository(_factory, TestAccess.Admin).GetAsync();
        var table = await For(UserRole.Accountant).Reports.BuildAsync(ReportKind.MonthlyIncome, 2001, 1);
        var path = Path.Combine(_dir, "empty.pdf");
        new ReportExportService().ExportPdf(table, company, path);
        Assert.True(new FileInfo(path).Length > 500);
    }

    [Theory]
    [InlineData(1234.5, ReportColumnKind.Money, "1,234.50")]
    [InlineData(7, ReportColumnKind.Integer, "7")]
    public void Format_PrintsMoneyAndCounts(object value, ReportColumnKind kind, string expected)
    {
        var v = value is double d ? (object)(decimal)d : value is int i ? (object)i : value;
        Assert.Equal(expected, ReportExportService.Format(v, kind, CultureInfo.InvariantCulture));
    }
}

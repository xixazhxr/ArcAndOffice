using System.IO;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using QuestPDF.Infrastructure;
using ArcAndOffice.Accounting;
using ArcAndOffice.Data;
using ArcAndOffice.Data.Repositories;
using ArcAndOffice.Files;
using ArcAndOffice.Helpers;
using ArcAndOffice.Models;
using ArcAndOffice.Security;
using ArcAndOffice.Services;
using ArcAndOffice.ViewModels;

namespace ArcAndOffice.Tests;

/// <summary>The Account Management pages and the Reports page, driven the way the screens drive them.</summary>
public sealed class AccountManagementViewModelTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "arcandoffice-accounts-vm-tests", Guid.NewGuid().ToString("N"));
    private readonly ManualTime _time = new();
    private readonly CalculationService _calc = new();
    private IDbContextFactory<AppDbContext> _factory = null!;
    private LocalFileStorage _storage = null!;
    private Supplier _supplier = null!;
    private Customer _customer = null!;

    private const int Rent = 1, Utilities = 2, Interest = 10;
    private DateTime Today => _time.GetLocalNow().Date;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_dir);
        QuestPDF.Settings.License = LicenseType.Community;
        _storage = new LocalFileStorage(new FixedStorageLocation(Path.Combine(_dir, "store")));
        _factory = new PooledDbContextFactory<AppDbContext>(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_dir, "test.db")};Pooling=False").Options);
        await new DbInitializer(_factory, _calc, seedDemoData: true).InitializeAsync();
        _supplier = await new SupplierRepository(_factory, TestAccess.Admin).SaveAsync(new Supplier { CompanyName = "Cable Co" });
        _customer = (await new CustomerRepository(_factory, TestAccess.Admin).GetAllAsync()).First();
    }

    public Task DisposeAsync()
    {
        foreach (var file in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
        return Task.CompletedTask;
    }

    private sealed record Kit(IncomeViewModel Income, ExpensesViewModel Expenses, PayablesViewModel Payables, ReceivablesViewModel Receivables,
        AccountOverviewViewModel Overview, ReportsViewModel Reports, FakeDialogs Dialogs, IAccountingService Accounts, DocumentRepository Documents);

    private Kit For(UserRole role)
    {
        var session = TestAccess.As(role);
        var dialogs = new FakeDialogs();
        var audit = new AuditService(_factory, session, _time);
        var settings = new SettingsRepository(_factory, session);
        var documents = new DocumentRepository(_factory, _calc, session);
        var accounts = new AccountingService(_factory, documents, settings, session, audit, _time);
        var files = new CompanyFileService(_factory, _storage, session, audit, _time, Path.Combine(_dir, "preview"));
        var ui = new AccountingUi(dialogs, files, session);
        var customers = new CustomerRepository(_factory, session);
        var suppliers = new SupplierRepository(_factory, session);
        var navigation = new NavigationService(new ServiceCollection().BuildServiceProvider());
        var reports = new ReportService(accounts, documents, session, _time);
        return new Kit(
            new IncomeViewModel(accounts, customers, ui, dialogs, settings, session, _time),
            new ExpensesViewModel(accounts, suppliers, ui, dialogs, settings, session, _time),
            new PayablesViewModel(accounts, suppliers, settings, session, dialogs, ui, _time),
            new ReceivablesViewModel(accounts, settings, navigation, ui),
            new AccountOverviewViewModel(accounts, settings, ui, _time),
            new ReportsViewModel(reports, new ReportExportService(), settings, dialogs, ui, _time),
            dialogs, accounts, documents);
    }

    /// <summary>Waits (up to three seconds) for something a property change starts in the background.</summary>
    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 60 && !condition(); i++) await Task.Delay(50);
    }

    private string Sample(string name, byte[] bytes)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    // ---- income

    [Fact]
    public async Task Income_Loads_RecordsAnEntryFromTheForm_AndClearsTheFormAfterwards()
    {
        var kit = For(UserRole.Accountant);
        var vm = kit.Income;
        await vm.LoadAsync();
        Assert.True(vm.CanManage);
        Assert.Contains(vm.Categories, c => c.Name == "Interest Received");
        Assert.Contains(vm.CustomerChoices, c => c.Id == _customer.Id);
        Assert.Empty(vm.Lines);

        vm.Category = vm.Categories.Single(c => c.Name == "Interest Received");
        vm.Amount = 45.5m;
        vm.Description = "December interest";
        vm.SelectedCustomer = vm.CustomerChoices.Single(c => c.Id == _customer.Id);
        await vm.AddCommand.ExecuteAsync(null);

        Assert.Empty(kit.Dialogs.Errors);
        var line = Assert.Single(vm.Lines);
        Assert.Equal((45.5m, "Interest Received", _customer.CompanyName), (line.Amount, line.Source, line.Party));
        Assert.Equal(45.5m, vm.Total);
        Assert.Equal("1 line.", vm.Summary);
        Assert.Equal(0m, vm.Amount);
        Assert.Null(vm.Description);
    }

    [Fact]
    public async Task Income_EditLoadsTheFormThenSavesTheChange_CancelEditThrowsItAway_AndDeleteAsksFirst()
    {
        var kit = For(UserRole.Accountant);
        var vm = kit.Income;
        await vm.LoadAsync();
        vm.Category = vm.Categories.Single(c => c.Name == "Interest Received");
        vm.Amount = 45.5m;
        vm.Description = "December interest";
        vm.SelectedCustomer = vm.CustomerChoices.Single(c => c.Id == _customer.Id);
        await vm.AddCommand.ExecuteAsync(null);
        var line = Assert.Single(vm.Lines);
        Assert.False(vm.IsEditing);
        Assert.Equal("Record income", vm.SubmitText);

        // Edit puts the entry in the form, and the form says so.
        Assert.True(vm.EditCommand.CanExecute(line));
        vm.EditCommand.Execute(line);
        Assert.True(vm.IsEditing);
        Assert.Equal($"Edit income #{line.EntryId}", vm.FormTitle);
        Assert.Equal("Save changes", vm.SubmitText);
        Assert.Equal((45.5m, "December interest", "Interest Received"), (vm.Amount, vm.Description, vm.Category!.Name));
        Assert.Equal(_customer.Id, vm.SelectedCustomer.Id);

        vm.Amount = 50m;
        await vm.AddCommand.ExecuteAsync(null);
        Assert.Empty(kit.Dialogs.Errors);
        Assert.False(vm.IsEditing);
        Assert.Equal(50m, Assert.Single(vm.Lines).Amount);
        Assert.Equal(50m, vm.Total);
        Assert.Equal(0m, vm.Amount);   // the form is clear again

        // Cancel edit leaves the entry alone and empties the form.
        vm.EditCommand.Execute(vm.Lines[0]);
        vm.Amount = 999m;
        vm.CancelEditCommand.Execute(null);
        Assert.False(vm.IsEditing);
        Assert.Equal(0m, vm.Amount);
        Assert.Equal(50m, vm.Lines[0].Amount);

        // Delete asks first: "no" keeps it, "yes" removes it.
        kit.Dialogs.ConfirmAnswer = false;
        await vm.DeleteCommand.ExecuteAsync(vm.Lines[0]);
        Assert.Single(vm.Lines);
        kit.Dialogs.ConfirmAnswer = true;
        await vm.DeleteCommand.ExecuteAsync(vm.Lines[0]);
        Assert.Empty(vm.Lines);
        Assert.Empty(kit.Dialogs.Errors);
    }

    [Fact]
    public async Task Income_ReversedEntriesAndCustomerPayments_CannotBeEditedOrDeletedFromTheList_AndViewersGetNoButtons()
    {
        var accountant = For(UserRole.Accountant);
        await accountant.Income.LoadAsync();
        accountant.Income.Category = accountant.Income.Categories.First();
        accountant.Income.Amount = 20m;
        await accountant.Income.AddCommand.ExecuteAsync(null);
        accountant.Dialogs.NextPrompt = "Entered twice";
        accountant.Income.SelectedLine = accountant.Income.Lines.Single();
        await accountant.Income.ReverseCommand.ExecuteAsync(null);

        Assert.All(accountant.Income.Lines, l =>
        {
            Assert.False(accountant.Income.EditCommand.CanExecute(l));
            Assert.False(accountant.Income.DeleteCommand.CanExecute(l));
        });

        var manager = For(UserRole.Manager);   // may view the accounts, not change them
        await manager.Income.LoadAsync();
        Assert.All(manager.Income.Lines, l => Assert.False(manager.Income.EditCommand.CanExecute(l)));
    }

    [Fact]
    public async Task Expenses_EditASupplierPayment_KeepsItsSupplier_AndDeleteExplainsTheBillWillBeOwedAgain()
    {
        var kit = For(UserRole.Accountant);
        await kit.Payables.LoadAsync();
        kit.Payables.Supplier = kit.Payables.Suppliers.Single();
        kit.Payables.Reference = "SI-77";
        kit.Payables.Amount = 500m;
        await kit.Payables.AddBillCommand.ExecuteAsync(null);
        kit.Payables.SelectedBill = kit.Payables.Bills.Single();
        kit.Payables.PayAmount = 200m;
        await kit.Payables.PayCommand.ExecuteAsync(null);

        var expenses = kit.Expenses;
        await expenses.LoadAsync();
        var payment = Assert.Single(expenses.Lines);
        expenses.EditCommand.Execute(payment);
        Assert.True(expenses.IsEditing);
        Assert.False(expenses.CanEditSupplier);   // supplier and reference belong to the bill
        Assert.Equal("SI-77", expenses.Reference);
        expenses.Amount = 250m;
        await expenses.AddCommand.ExecuteAsync(null);
        Assert.Empty(kit.Dialogs.Errors);
        Assert.Equal(250m, Assert.Single(expenses.Lines).Amount);
        Assert.True(expenses.CanEditSupplier);

        await expenses.DeleteCommand.ExecuteAsync(expenses.Lines[0]);
        Assert.Empty(expenses.Lines);
        await kit.Payables.LoadAsync();
        Assert.Equal(500m, kit.Payables.Bills.Single().Outstanding);
    }

    [Fact]
    public async Task Payables_EditABill_ThenDeleteIt_AndABillWithPaymentsExplainsWhyItStays()
    {
        var kit = For(UserRole.Accountant);
        var vm = kit.Payables;
        await vm.LoadAsync();
        vm.Supplier = vm.Suppliers.Single();
        vm.Reference = "SI-1";
        vm.Amount = 300m;
        await vm.AddBillCommand.ExecuteAsync(null);
        var bill = Assert.Single(vm.Bills);

        vm.EditBillCommand.Execute(bill);
        Assert.True(vm.IsEditing);
        Assert.Equal($"Edit bill #{bill.Id}", vm.BillFormTitle);
        Assert.Equal((300m, "SI-1"), (vm.Amount, vm.Reference));
        vm.Amount = 350m;
        await vm.AddBillCommand.ExecuteAsync(null);
        Assert.Empty(kit.Dialogs.Errors);
        Assert.False(vm.IsEditing);
        Assert.Equal(350m, Assert.Single(vm.Bills).Bill.Amount);

        vm.SelectedBill = vm.Bills[0];
        vm.PayAmount = 50m;
        await vm.PayCommand.ExecuteAsync(null);
        await vm.DeleteBillCommand.ExecuteAsync(vm.Bills[0]);
        var error = Assert.Single(kit.Dialogs.Errors);
        Assert.Equal("Could not delete the bill", error.Title);
        Assert.Contains("payments on record", error.Message);
        Assert.Single(vm.Bills);
    }

    [Fact]
    public async Task Income_ABadEntry_IsExplainedInWords_AndKeepsWhatWasTyped()
    {
        var kit = For(UserRole.Accountant);
        await kit.Income.LoadAsync();
        kit.Income.Amount = 0m;
        kit.Income.Description = "should stay";

        await kit.Income.AddCommand.ExecuteAsync(null);

        var error = Assert.Single(kit.Dialogs.Errors);
        Assert.Equal("Could not record the income", error.Title);
        Assert.Contains("greater than zero", error.Message);
        Assert.Equal("should stay", kit.Income.Description);
        Assert.Empty(kit.Income.Lines);
    }

    [Fact]
    public async Task Income_Reversing_AsksForAReason_AndDoesNothingIfDeclined()
    {
        var kit = For(UserRole.Accountant);
        await kit.Accounts.AddIncomeAsync(new IncomeRequest(Today, Interest, 80m, "to undo"));
        await kit.Income.LoadAsync();
        kit.Income.SelectedLine = kit.Income.Lines.Single();
        Assert.True(kit.Income.ReverseCommand.CanExecute(null));

        kit.Dialogs.NextPrompt = null;   // the person cancels the prompt
        await kit.Income.ReverseCommand.ExecuteAsync(null);
        Assert.Single(kit.Income.Lines);

        kit.Dialogs.NextPrompt = "Entered twice";
        await kit.Income.ReverseCommand.ExecuteAsync(null);
        Assert.Equal(2, kit.Income.Lines.Count);
        Assert.Equal(0m, kit.Income.Total);
        Assert.Equal(new[] { "Reverse income entry", "Reverse income entry" }, kit.Dialogs.Prompts);
        Assert.Contains(kit.Income.Lines, l => l.Status == "Reversed");
    }

    [Fact]
    public async Task Income_ACustomerPayment_ShowsUpAutomatically_AndCannotBeReversedHere()
    {
        var kit = For(UserRole.Accountant);
        var q = (await new QuotationRepository(_factory, TestAccess.Admin).GetAllAsync()).First(x => x.Status == QuotationStatus.Approved);
        var invoice = await kit.Documents.CreateInvoiceAsync(q.Id);
        await kit.Documents.IssueAsync(invoice);
        await kit.Documents.RecordPaymentAsync(invoice, 500m, Today, "Cash", null);

        await kit.Income.LoadAsync();
        var payment = Assert.Single(kit.Income.Lines);
        Assert.Equal("Customer payment", payment.Source);

        kit.Income.SelectedLine = payment;
        Assert.False(kit.Income.ReverseCommand.CanExecute(null));   // cancelled by voiding the receipt on the invoice
    }

    [Fact]
    public async Task Managers_CanSeeTheAccounts_ButTheFormsAreNotForThem()
    {
        var kit = For(UserRole.Manager);
        await kit.Income.LoadAsync();
        Assert.False(kit.Income.CanManage);
        Assert.False(kit.Expenses.CanManage);
        Assert.False(kit.Payables.CanManage);

        kit.Income.Amount = 10m;
        await kit.Income.AddCommand.ExecuteAsync(null);
        Assert.Contains("not allowed", kit.Dialogs.Errors.Single().Message);   // the data layer refuses even if a button were reached
    }

    // ---- expenses and attachments

    [Fact]
    public async Task Expenses_RecordWithSupplierReferenceAndAReceipt_ThenOpenTheReceipt()
    {
        var kit = For(UserRole.Accountant);
        await kit.Expenses.LoadAsync();
        var vm = kit.Expenses;
        Assert.True(vm.CanAttach);

        kit.Dialogs.NextOpenPath = Sample("Receipt_Jan.pdf", SampleFiles.Pdf("receipt"));
        await vm.AttachCommand.ExecuteAsync(null);
        Assert.Empty(kit.Dialogs.Errors);
        Assert.True(vm.HasAttachment);
        Assert.Equal("Receipt_Jan", vm.AttachmentName);

        vm.Category = vm.Categories.Single(c => c.Name == "Utilities");
        vm.Amount = 132.4m;
        vm.Reference = "TNB-0001";
        vm.SelectedSupplier = vm.SupplierChoices.Single(s => s.Id == _supplier.Id);
        await vm.AddCommand.ExecuteAsync(null);

        var line = Assert.Single(vm.Lines);
        Assert.Equal(("Utilities", "Cable Co", "TNB-0001"), (line.Category, line.Supplier, line.Reference));
        Assert.NotNull(line.FileId);
        Assert.False(vm.HasAttachment);   // the form is ready for the next one

        vm.SelectedLine = line;
        await vm.OpenAttachmentCommand.ExecuteAsync(null);
        var opened = Assert.Single(kit.Dialogs.Opened);
        Assert.EndsWith("Receipt_Jan.pdf", opened);

        // the receipt really is in Company Documents, under Financial Documents
        await using var db = await _factory.CreateDbContextAsync();
        var file = await db.CompanyFiles.SingleAsync();
        Assert.Equal(AccountingUi.FinancialCategoryId, file.CategoryId);
    }

    [Fact]
    public async Task AWrongKindOfFile_CannotBeAttached_AndTheReasonIsShown()
    {
        var kit = For(UserRole.Accountant);
        await kit.Expenses.LoadAsync();
        kit.Dialogs.NextOpenPath = Sample("slip.pdf", SampleFiles.Exe());

        await kit.Expenses.AttachCommand.ExecuteAsync(null);

        Assert.Contains("not a real PDF", kit.Dialogs.Errors.Single().Message);
        Assert.False(kit.Expenses.HasAttachment);
    }

    [Fact]
    public async Task Expenses_Reversing_KeepsBothLines_AndTheMonthTotalNetsOut()
    {
        var kit = For(UserRole.Accountant);
        await kit.Accounts.AddExpenseAsync(new ExpenseRequest(Today, Rent, 1800m, "rent"));
        var wrong = await kit.Accounts.AddExpenseAsync(new ExpenseRequest(Today, Utilities, 60m, "wrong"));
        await kit.Expenses.LoadAsync();
        Assert.Equal(1860m, kit.Expenses.Total);

        kit.Expenses.SelectedLine = kit.Expenses.Lines.Single(l => l.Id == wrong.Id);
        kit.Dialogs.NextPrompt = "Wrong supplier";
        await kit.Expenses.ReverseCommand.ExecuteAsync(null);

        Assert.Equal(3, kit.Expenses.Lines.Count);
        Assert.Equal(1800m, kit.Expenses.Total);
    }

    [Fact]
    public async Task ChangingTheMonthOrYear_ShowsThatPeriod()
    {
        var kit = For(UserRole.Accountant);
        await kit.Accounts.AddExpenseAsync(new ExpenseRequest(Today, Rent, 100m, "this month"));
        await kit.Accounts.AddExpenseAsync(new ExpenseRequest(new DateTime(Today.Year, 1, 5), Rent, 40m, "january"));
        await kit.Expenses.LoadAsync();
        Assert.Equal(100m, kit.Expenses.Total);

        kit.Expenses.Month = 0;   // whole year
        await WaitUntil(() => kit.Expenses.Total == 140m);
        Assert.Equal(140m, kit.Expenses.Total);

        kit.Expenses.Month = 1;
        await WaitUntil(() => kit.Expenses.Total == 40m);
        Assert.Equal(40m, kit.Expenses.Total);
    }

    // ---- payables

    [Fact]
    public async Task Payables_AddABill_PayPartOfIt_AndPayTheRest()
    {
        var kit = For(UserRole.Accountant);
        await kit.Payables.LoadAsync();
        var vm = kit.Payables;
        Assert.Contains(vm.Suppliers, s => s.Id == _supplier.Id);

        vm.Supplier = vm.Suppliers.Single(s => s.Id == _supplier.Id);
        vm.Reference = "CC-77";
        vm.Amount = 1000m;
        vm.DueDate = Today.AddDays(14);
        await vm.AddBillCommand.ExecuteAsync(null);

        Assert.Empty(kit.Dialogs.Errors);
        var bill = Assert.Single(vm.Bills);
        Assert.Equal("Unpaid", bill.StateLabel);
        Assert.Equal(1000m, vm.TotalOutstanding);
        Assert.Equal(string.Empty, vm.Reference);   // form cleared

        Assert.False(vm.CanPay);
        vm.SelectedBill = bill;
        Assert.True(vm.CanPay);
        Assert.Equal(1000m, vm.PayAmount);           // offers what is owed
        Assert.Equal("Pay bill CC-77", vm.PayTitle);

        vm.PayAmount = 250m;
        await vm.PayCommand.ExecuteAsync(null);
        var partly = vm.Bills.Single();
        Assert.Equal(("Partly paid", 750m), (partly.StateLabel, partly.Outstanding));
        Assert.Equal(750m, vm.TotalOutstanding);
        Assert.Equal(750m, vm.PayAmount);            // next payment defaults to the rest

        await vm.PayCommand.ExecuteAsync(null);
        Assert.Equal("Paid", vm.Bills.Single().StateLabel);
        Assert.False(vm.CanPay);
        Assert.Equal(0m, vm.TotalOutstanding);
    }

    [Fact]
    public async Task Payables_OverpayingIsRefusedInWords_AndTheBillIsUnchanged()
    {
        var kit = For(UserRole.Accountant);
        await kit.Accounts.AddBillAsync(new BillRequest(_supplier.Id, "CC-1", Today, Today.AddDays(30), 100m));
        await kit.Payables.LoadAsync();
        kit.Payables.SelectedBill = kit.Payables.Bills.Single();
        kit.Payables.PayAmount = 150m;

        await kit.Payables.PayCommand.ExecuteAsync(null);

        var error = Assert.Single(kit.Dialogs.Errors);
        Assert.Equal("Could not record the payment", error.Title);
        Assert.Contains("Only RM100.00 is still owed", error.Message);
        Assert.Equal(100m, kit.Payables.Bills.Single().Outstanding);
    }

    [Fact]
    public async Task Payables_OverdueBillsAreCounted_AndACancelledBillLeavesTheTotals()
    {
        var kit = For(UserRole.Accountant);
        await kit.Accounts.AddBillAsync(new BillRequest(_supplier.Id, "OLD", Today.AddDays(-60), Today.AddDays(-20), 300m));
        await kit.Accounts.AddBillAsync(new BillRequest(_supplier.Id, "NEW", Today, Today.AddDays(30), 200m));
        await kit.Payables.LoadAsync();
        Assert.Equal((500m, 300m), (kit.Payables.TotalOutstanding, kit.Payables.TotalOverdue));
        Assert.Equal("2 unpaid bills of 2.", kit.Payables.Summary);

        kit.Payables.SelectedBill = kit.Payables.Bills.Single(b => b.Bill.Reference == "OLD");
        kit.Dialogs.NextPrompt = null;
        await kit.Payables.CancelBillCommand.ExecuteAsync(null);
        Assert.Equal(500m, kit.Payables.TotalOutstanding);   // declined: unchanged

        kit.Dialogs.NextPrompt = "Duplicate of a bill already entered";
        await kit.Payables.CancelBillCommand.ExecuteAsync(null);
        Assert.Equal((200m, 0m), (kit.Payables.TotalOutstanding, kit.Payables.TotalOverdue));
        Assert.Contains(kit.Payables.Bills, b => b.StateLabel == "Cancelled");
    }

    // ---- overview and receivables

    [Fact]
    public async Task Overview_ShowsTheYearsFigures_AndTheTotalRow_AndFollowsTheYearChoice()
    {
        var kit = For(UserRole.Accountant);
        await kit.Accounts.AddIncomeAsync(new IncomeRequest(Today, Interest, 90m, null));
        await kit.Accounts.AddExpenseAsync(new ExpenseRequest(Today, Rent, 40m, null));
        await kit.Accounts.AddBillAsync(new BillRequest(_supplier.Id, "B1", Today, Today.AddDays(30), 70m));

        await kit.Overview.LoadAsync();
        Assert.Equal((90m, 40m, 50m, 70m), (kit.Overview.Overview.Received, kit.Overview.Overview.Spent, kit.Overview.Overview.Net, kit.Overview.Overview.Payable));
        Assert.Equal(13, kit.Overview.Months.Count);                      // twelve months and a total
        var total = kit.Overview.Months.Last();
        Assert.True(total.IsTotal);
        Assert.Equal((90m, 40m, 50m), (total.Received, total.Spent, total.Net));
        Assert.Contains("cash", kit.Overview.Definitions);

        kit.Overview.Year = Today.Year - 1;
        await WaitUntil(() => kit.Overview.Overview.Received == 0m);
        Assert.Equal(0m, kit.Overview.Overview.Received);
        Assert.Equal(70m, kit.Overview.Overview.Payable);                // "now" figures ignore the year chosen
    }

    [Fact]
    public async Task Receivables_ListWhatCustomersOwe_WithTotals()
    {
        var kit = For(UserRole.Accountant);
        await kit.Receivables.LoadAsync();
        Assert.Equal("No customer owes you anything.", kit.Receivables.Summary);

        var q = (await new QuotationRepository(_factory, TestAccess.Admin).GetAllAsync()).First(x => x.Status == QuotationStatus.Approved);
        var invoice = await kit.Documents.CreateInvoiceAsync(q.Id);
        await kit.Documents.IssueAsync(invoice);
        var total = (await kit.Documents.GetDetailAsync(invoice))!.Document.GrandTotal;

        await kit.Receivables.LoadAsync();
        Assert.Single(kit.Receivables.Rows);
        Assert.Equal(total, kit.Receivables.TotalOutstanding);
        Assert.Equal("1 invoice outstanding.", kit.Receivables.Summary);
    }

    // ---- reports

    [Fact]
    public async Task Reports_OfferTheSixReports_ShowOnlyTheControlsEachNeeds_AndRebuildOnChange()
    {
        var kit = For(UserRole.Accountant);
        await kit.Accounts.AddExpenseAsync(new ExpenseRequest(Today, Rent, 100m, "rent"));
        var vm = kit.Reports;
        Assert.Equal(6, vm.Choices.Count);
        Assert.Equal(12, vm.Months.Count);   // a report is for one real month, so no "whole year"

        await vm.OnNavigatedToAsync(null);
        Assert.Equal("Monthly Income Report", vm.Title);
        Assert.True(vm.ShowMonth && vm.ShowYear);

        vm.SelectedChoice = vm.Choices.Single(c => c.Kind == ReportKind.AnnualExpense);
        await WaitUntil(() => vm.Title == "Annual Expense Summary");
        Assert.Equal("Annual Expense Summary", vm.Title);
        Assert.False(vm.ShowMonth);
        Assert.True(vm.ShowYear);
        Assert.Equal(14, vm.Table!.Columns.Count);
        Assert.Equal("Office Rental", vm.Rows[0].Cells[0]);
        Assert.Equal("100.00", vm.Rows[0].Cells[13]);

        vm.SelectedChoice = vm.Choices.Single(c => c.Kind == ReportKind.OutstandingInvoices);
        await WaitUntil(() => vm.Subtitle.StartsWith("As at"));
        Assert.False(vm.ShowYear);
        Assert.Contains("As at", vm.Subtitle);
    }

    [Fact]
    public async Task Reports_SaveAsPdfOrExcel_DependingOnTheFileTheUserChooses_AndSayWhereItWent()
    {
        var kit = For(UserRole.Accountant);
        await kit.Accounts.AddExpenseAsync(new ExpenseRequest(Today, Rent, 1234.5m, "rent"));
        var vm = kit.Reports;
        vm.SelectedChoice = vm.Choices.Single(c => c.Kind == ReportKind.MonthlyExpense);
        await vm.OnNavigatedToAsync(null);
        Assert.True(vm.ExportCommand.CanExecute(null));

        var xlsx = Path.Combine(_dir, "expenses.xlsx");
        kit.Dialogs.NextSavePath = xlsx;
        await vm.ExportCommand.ExecuteAsync(null);
        using (var wb = new XLWorkbook(xlsx)) Assert.Equal("Monthly Expense Report", wb.Worksheet(1).Cell(2, 1).GetString());
        Assert.Equal($"Saved to {xlsx}", vm.Status);

        var pdf = Path.Combine(_dir, "expenses.pdf");
        kit.Dialogs.NextSavePath = pdf;
        await vm.ExportCommand.ExecuteAsync(null);
        Assert.StartsWith("%PDF-", System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(pdf).AsSpan(0, 5)));

        kit.Dialogs.NextSavePath = null;   // cancelled: nothing more happens and no error
        await vm.ExportCommand.ExecuteAsync(null);
        Assert.Empty(kit.Dialogs.Errors);
    }

    [Fact]
    public async Task StaffCannotOpenTheReports_BecauseTheDataLayerRefuses()
    {
        var kit = For(UserRole.Staff);
        await kit.Reports.OnNavigatedToAsync(null);

        Assert.Contains("not allowed", kit.Dialogs.Errors.Single().Message);
        Assert.Empty(kit.Reports.Rows);
        Assert.False(kit.Reports.ExportCommand.CanExecute(null));
    }
}

public class AccountingPermissionMatrixTests
{
    [Theory]
    [InlineData(UserRole.Staff, Permission.ViewAccounts, false)]
    [InlineData(UserRole.Staff, Permission.ManageAccounts, false)]
    [InlineData(UserRole.Manager, Permission.ViewAccounts, true)]
    [InlineData(UserRole.Manager, Permission.ManageAccounts, false)]
    [InlineData(UserRole.Accountant, Permission.ViewAccounts, true)]
    [InlineData(UserRole.Accountant, Permission.ManageAccounts, true)]
    [InlineData(UserRole.Administrator, Permission.ManageAccounts, true)]
    public void Matrix(UserRole role, Permission permission, bool expected) =>
        Assert.Equal(expected, RolePermissions.Has(role, permission));
}

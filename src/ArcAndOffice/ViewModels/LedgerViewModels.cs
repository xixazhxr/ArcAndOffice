using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ArcAndOffice.Accounting;
using ArcAndOffice.Data.Repositories;
using ArcAndOffice.Helpers;
using ArcAndOffice.Models;
using ArcAndOffice.Security;
using ArcAndOffice.Services;

namespace ArcAndOffice.ViewModels;

public sealed record MonthChoice(int Number, string Name)
{
    /// <summary>0 means the whole year.</summary>
    public static IReadOnlyList<MonthChoice> All { get; } =
        new[] { new MonthChoice(0, "Whole year") }
            .Concat(Enumerable.Range(1, 12).Select(m => new MonthChoice(m, System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.GetMonthName(m))))
            .ToList();
}

/// <summary>What the income and expense pages share: a year / month filter and an entry form with an optional attachment.</summary>
public abstract partial class LedgerPageBase : ObservableObject
{
    protected readonly AccountingUi Ui;
    protected readonly IDialogService Dialogs;
    protected readonly ISettingsRepository Settings;
    protected readonly ICurrentUser User;
    protected readonly TimeProvider Time;
    private bool _loading;

    protected LedgerPageBase(AccountingUi ui, IDialogService dialogs, ISettingsRepository settings, ICurrentUser user, TimeProvider time)
    {
        Ui = ui;
        Dialogs = dialogs;
        Settings = settings;
        User = user;
        Time = time;
        var today = time.GetLocalNow().Date;
        _year = today.Year;
        _month = today.Month;
        _date = today;
        Years = Enumerable.Range(today.Year - 6, 8).Reverse().ToList();
    }

    public IReadOnlyList<int> Years { get; }
    public IReadOnlyList<MonthChoice> Months => MonthChoice.All;

    public bool CanManage => User.Has(Permission.ManageAccounts);
    public bool CanAttach => Ui.CanAttach;

    [ObservableProperty] private int _year;
    [ObservableProperty] private int _month;
    [ObservableProperty] private string _currencySymbol = CompanySettings.DefaultCurrencySymbol;
    [ObservableProperty] private string _summary = string.Empty;
    [ObservableProperty] private decimal _total;

    // ---- the entry form
    [ObservableProperty] private DateTime _date;
    [ObservableProperty] private decimal _amount;
    [ObservableProperty] private string? _description;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasAttachment))] private int? _attachmentId;
    [ObservableProperty] private string? _attachmentName;

    public bool HasAttachment => AttachmentId is not null;

    /// <summary>The entry being edited, or null when the form is recording a new one.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsEditing), nameof(FormTitle), nameof(SubmitText))]
    private int? _editingId;

    public bool IsEditing => EditingId is not null;
    public abstract string FormTitle { get; }
    public abstract string SubmitText { get; }

    /// <summary>Back to recording a new entry.</summary>
    protected virtual void StopEditing()
    {
        var wasEditing = IsEditing;
        EditingId = null;
        ClearForm();
        if (wasEditing) Date = Time.GetLocalNow().Date;   // an edited entry's date should not linger in the next new entry
    }

    protected (DateTime From, DateTime Until) Range() =>
        Month == 0 ? (new DateTime(Year, 1, 1), new DateTime(Year + 1, 1, 1)) : (new DateTime(Year, Month, 1), new DateTime(Year, Month, 1).AddMonths(1));

    partial void OnYearChanged(int value) { if (!_loading) _ = ReloadAsync(); }
    partial void OnMonthChanged(int value) { if (!_loading) _ = ReloadAsync(); }

    public abstract Task LoadAsync();

    protected async Task ReloadAsync()
    {
        _loading = true;
        try { await LoadAsync(); }
        finally { _loading = false; }
    }

    protected async Task LoadCommonAsync() => CurrencySymbol = (await Settings.GetAsync()).CurrencySymbol;

    protected void ClearForm()
    {
        Amount = 0;
        Description = null;
        AttachmentId = null;
        AttachmentName = null;
    }

    protected string Describe(int count) => count == 0 ? "Nothing recorded for this period." : $"{count} line{(count == 1 ? "" : "s")}.";

    [RelayCommand]
    private async Task AttachAsync()
    {
        if (await Ui.AttachAsync("Supporting document") is { } file)
        {
            AttachmentId = file.Id;
            AttachmentName = file.Name;
        }
    }

    [RelayCommand]
    private void RemoveAttachment()
    {
        AttachmentId = null;
        AttachmentName = null;
    }
}

/// <summary>Income: customer payments (automatic, from receipts) and other income entered here.</summary>
public partial class IncomeViewModel : LedgerPageBase
{
    private readonly IAccountingService _accounts;
    private readonly ICustomerRepository _customers;

    public IncomeViewModel(IAccountingService accounts, ICustomerRepository customers, AccountingUi ui, IDialogService dialogs,
        ISettingsRepository settings, ICurrentUser user, TimeProvider time) : base(ui, dialogs, settings, user, time)
    {
        _accounts = accounts;
        _customers = customers;
        _selectedCustomer = NoCustomer;
    }

    private static readonly LinkChoice NoCustomer = new(null, "(none)");

    public ObservableCollection<IncomeLine> Lines { get; } = new();
    public ObservableCollection<AccountCategory> Categories { get; } = new();
    public ObservableCollection<LinkChoice> CustomerChoices { get; } = new() { NoCustomer };

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(ReverseCommand), nameof(OpenAttachmentCommand))]
    private IncomeLine? _selectedLine;

    [ObservableProperty] private AccountCategory? _category;
    [ObservableProperty] private LinkChoice _selectedCustomer;

    public override async Task LoadAsync()
    {
        await Ui.RunAsync("Could not load income", async () =>
        {
            await LoadCommonAsync();
            if (Categories.Count == 0)
            {
                foreach (var c in await _accounts.GetCategoriesAsync(AccountKind.Income)) Categories.Add(c);
                Category ??= Categories.FirstOrDefault();
                if (User.Has(Permission.ViewCustomers))
                    foreach (var c in await _customers.GetAllAsync()) CustomerChoices.Add(new LinkChoice(c.Id, c.CompanyName));
            }

            var (from, until) = Range();
            var lines = await _accounts.GetIncomeAsync(from, until);
            Lines.Clear();
            foreach (var l in lines) Lines.Add(l);
            Total = lines.Sum(l => l.Amount);
            Summary = Describe(lines.Count);
        });
    }

    public override string FormTitle => IsEditing ? $"Edit income #{EditingId}" : "Record other income";
    public override string SubmitText => IsEditing ? "Save changes" : "Record income";

    protected override void StopEditing()
    {
        base.StopEditing();
        SelectedCustomer = CustomerChoices[0];
    }

    /// <summary>Records a new entry, or saves the changes when an entry is being edited.</summary>
    [RelayCommand]
    private Task AddAsync() => Ui.RunAsync(IsEditing ? "Could not save the changes" : "Could not record the income", async () =>
    {
        if (Category is null) throw new AccountingRuleException("Choose a category.");
        var request = new IncomeRequest(Date, Category.Id, Amount, Description, SelectedCustomer.Id, AttachmentId);
        if (EditingId is { } id) await _accounts.UpdateIncomeAsync(id, request);
        else await _accounts.AddIncomeAsync(request);
        StopEditing();
        await ReloadAsync();
    });

    private bool CanChange(IncomeLine? line) => CanManage && line?.CanChange == true;

    /// <summary>Loads a line into the form on the right so it can be changed.</summary>
    [RelayCommand(CanExecute = nameof(CanChange))]
    private void Edit(IncomeLine? line)
    {
        if (line?.EntryId is not { } id) return;
        EditingId = id;
        Date = line.Date;
        Category = Categories.FirstOrDefault(c => c.Id == line.CategoryId) ?? Category;
        Amount = line.Amount;
        Description = line.Description;
        SelectedCustomer = CustomerChoices.FirstOrDefault(c => c.Id is not null && c.Id == line.CustomerId) ?? CustomerChoices[0];
        AttachmentId = line.FileId;
        AttachmentName = line.FileId is null ? null : "Attached document";
    }

    [RelayCommand]
    private void CancelEdit() => StopEditing();

    [RelayCommand(CanExecute = nameof(CanChange))]
    private async Task DeleteAsync(IncomeLine? line)
    {
        if (line?.EntryId is not { } id) return;
        if (!await Dialogs.ConfirmAsync("Delete income entry",
                $"Delete entry #{id} ({CurrencySymbol}{line.Amount:N2}, {line.Source}, {line.Date:d})? This cannot be undone. " +
                "The deletion and what the entry held are written to the activity log.\n\nIf you only need to cancel the amount and keep the record, use Reverse entry instead.",
                "Delete"))
            return;
        await Ui.RunAsync("Could not delete the entry", async () =>
        {
            await _accounts.DeleteIncomeAsync(id);
            if (EditingId == id) StopEditing();
            await ReloadAsync();
        });
    }

    private bool CanReverse() => CanManage && SelectedLine?.CanReverse == true;

    [RelayCommand(CanExecute = nameof(CanReverse))]
    private async Task ReverseAsync()
    {
        var line = SelectedLine;
        if (line?.EntryId is not { } id) return;
        var reason = await Dialogs.PromptAsync("Reverse income entry",
            "This adds an opposite entry so the two cancel out, and keeps both on record.\n\nWhy is it being reversed?",
            "Reverse");
        if (reason is null) return;
        await Ui.RunAsync("Could not reverse the entry", async () =>
        {
            await _accounts.ReverseIncomeAsync(id, reason);
            await ReloadAsync();
        });
    }

    private bool HasFile() => SelectedLine?.FileId is not null;

    [RelayCommand(CanExecute = nameof(HasFile))]
    private Task OpenAttachmentAsync() => Ui.OpenAsync(SelectedLine!.FileId!.Value);
}

/// <summary>Expenses: money paid out, with an optional supplier, reference and receipt.</summary>
public partial class ExpensesViewModel : LedgerPageBase
{
    private readonly IAccountingService _accounts;
    private readonly ISupplierRepository _suppliers;

    public ExpensesViewModel(IAccountingService accounts, ISupplierRepository suppliers, AccountingUi ui, IDialogService dialogs,
        ISettingsRepository settings, ICurrentUser user, TimeProvider time) : base(ui, dialogs, settings, user, time)
    {
        _accounts = accounts;
        _suppliers = suppliers;
        _selectedSupplier = NoSupplier;
    }

    private static readonly LinkChoice NoSupplier = new(null, "(none)");

    public ObservableCollection<ExpenseLine> Lines { get; } = new();
    public ObservableCollection<AccountCategory> Categories { get; } = new();
    public ObservableCollection<LinkChoice> SupplierChoices { get; } = new() { NoSupplier };

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(ReverseCommand), nameof(OpenAttachmentCommand))]
    private ExpenseLine? _selectedLine;

    [ObservableProperty] private AccountCategory? _category;
    [ObservableProperty] private LinkChoice _selectedSupplier;
    [ObservableProperty] private string? _reference;

    public override async Task LoadAsync()
    {
        await Ui.RunAsync("Could not load expenses", async () =>
        {
            await LoadCommonAsync();
            if (Categories.Count == 0)
            {
                foreach (var c in await _accounts.GetCategoriesAsync(AccountKind.Expense)) Categories.Add(c);
                Category ??= Categories.FirstOrDefault();
                if (User.Has(Permission.ViewSuppliers))
                    foreach (var s in await _suppliers.GetAllAsync()) SupplierChoices.Add(new LinkChoice(s.Id, s.CompanyName));
            }

            var (from, until) = Range();
            var lines = await _accounts.GetExpensesAsync(from, until);
            Lines.Clear();
            foreach (var l in lines) Lines.Add(l);
            Total = lines.Sum(l => l.Amount);
            Summary = Describe(lines.Count);
        });
    }

    public override string FormTitle => IsEditing ? $"Edit expense #{EditingId}" : "Record an expense";
    public override string SubmitText => IsEditing ? "Save changes" : "Record expense";

    /// <summary>A payment of a supplier bill keeps its supplier and reference; they are shown but not editable.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanEditSupplier))] private bool _editingBillPayment;
    public bool CanEditSupplier => !EditingBillPayment;

    protected override void StopEditing()
    {
        base.StopEditing();
        Reference = null;
        SelectedSupplier = SupplierChoices[0];
        EditingBillPayment = false;
    }

    /// <summary>Records a new expense, or saves the changes when one is being edited.</summary>
    [RelayCommand]
    private Task AddAsync() => Ui.RunAsync(IsEditing ? "Could not save the changes" : "Could not record the expense", async () =>
    {
        if (Category is null) throw new AccountingRuleException("Choose a category.");
        var request = new ExpenseRequest(Date, Category.Id, Amount, Description, SelectedSupplier.Id, Reference, AttachmentId);
        if (EditingId is { } id) await _accounts.UpdateExpenseAsync(id, request);
        else await _accounts.AddExpenseAsync(request);
        StopEditing();
        await ReloadAsync();
    });

    private bool CanChange(ExpenseLine? line) => CanManage && line?.CanChange == true;

    /// <summary>Loads a line into the form on the right so it can be changed.</summary>
    [RelayCommand(CanExecute = nameof(CanChange))]
    private void Edit(ExpenseLine? line)
    {
        if (line is null) return;
        EditingId = line.Id;
        EditingBillPayment = line.BillId is not null;
        Date = line.Date;
        Category = Categories.FirstOrDefault(c => c.Id == line.CategoryId) ?? Category;
        Amount = line.Amount;
        Description = line.Description;
        Reference = line.Reference;
        SelectedSupplier = SupplierChoices.FirstOrDefault(s => s.Id is not null && s.Id == line.SupplierId) ?? SupplierChoices[0];
        AttachmentId = line.FileId;
        AttachmentName = line.FileId is null ? null : "Attached document";
    }

    [RelayCommand]
    private void CancelEdit() => StopEditing();

    [RelayCommand(CanExecute = nameof(CanChange))]
    private async Task DeleteAsync(ExpenseLine? line)
    {
        if (line is null) return;
        var payment = line.BillId is not null ? " It is a payment of a supplier bill, so the bill will show that amount as owed again." : "";
        if (!await Dialogs.ConfirmAsync("Delete expense",
                $"Delete expense #{line.Id} ({CurrencySymbol}{line.Amount:N2}, {line.Category}, {line.Date:d})? This cannot be undone.{payment} " +
                "The deletion and what the entry held are written to the activity log.\n\nIf you only need to cancel the amount and keep the record, use Reverse entry instead.",
                "Delete"))
            return;
        await Ui.RunAsync("Could not delete the expense", async () =>
        {
            await _accounts.DeleteExpenseAsync(line.Id);
            if (EditingId == line.Id) StopEditing();
            await ReloadAsync();
        });
    }

    private bool CanReverse() => CanManage && SelectedLine?.CanReverse == true;

    [RelayCommand(CanExecute = nameof(CanReverse))]
    private async Task ReverseAsync()
    {
        var line = SelectedLine;
        if (line is null) return;
        var reason = await Dialogs.PromptAsync("Reverse expense entry",
            "This adds an opposite entry so the two cancel out, and keeps both on record.\n\nWhy is it being reversed?",
            "Reverse");
        if (reason is null) return;
        await Ui.RunAsync("Could not reverse the entry", async () =>
        {
            await _accounts.ReverseExpenseAsync(line.Id, reason);
            await ReloadAsync();
        });
    }

    private bool HasFile() => SelectedLine?.FileId is not null;

    [RelayCommand(CanExecute = nameof(HasFile))]
    private Task OpenAttachmentAsync() => Ui.OpenAsync(SelectedLine!.FileId!.Value);
}

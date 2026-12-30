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

/// <summary>Payables: what the company owes suppliers. A bill is paid by recording payments against it.</summary>
public partial class PayablesViewModel : ObservableObject
{
    private readonly IAccountingService _accounts;
    private readonly ISupplierRepository _suppliers;
    private readonly ISettingsRepository _settings;
    private readonly ICurrentUser _user;
    private readonly IDialogService _dialogs;
    private readonly AccountingUi _ui;
    private readonly TimeProvider _time;

    public PayablesViewModel(IAccountingService accounts, ISupplierRepository suppliers, ISettingsRepository settings, ICurrentUser user,
        IDialogService dialogs, AccountingUi ui, TimeProvider time)
    {
        _accounts = accounts;
        _suppliers = suppliers;
        _settings = settings;
        _user = user;
        _dialogs = dialogs;
        _ui = ui;
        _time = time;
        var today = time.GetLocalNow().Date;
        _billDate = today;
        _dueDate = today.AddDays(30);
        _payDate = today;
    }

    public bool CanManage => _user.Has(Permission.ManageAccounts);
    public bool CanAttach => _ui.CanAttach;

    public ObservableCollection<BillSummary> Bills { get; } = new();
    public ObservableCollection<Supplier> Suppliers { get; } = new();
    public ObservableCollection<AccountCategory> PaymentCategories { get; } = new();

    [ObservableProperty] private string _currencySymbol = CompanySettings.DefaultCurrencySymbol;
    [ObservableProperty] private decimal _totalOutstanding;
    [ObservableProperty] private decimal _totalOverdue;
    [ObservableProperty] private string _summary = string.Empty;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanPay), nameof(PayTitle)),
     NotifyCanExecuteChangedFor(nameof(PayCommand), nameof(CancelBillCommand), nameof(OpenAttachmentCommand))]
    private BillSummary? _selectedBill;

    // ---- new bill form
    [ObservableProperty] private Supplier? _supplier;
    [ObservableProperty] private string _reference = string.Empty;
    [ObservableProperty] private DateTime _billDate;
    [ObservableProperty] private DateTime _dueDate;
    [ObservableProperty] private decimal _amount;
    [ObservableProperty] private string? _description;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasAttachment))] private int? _attachmentId;
    [ObservableProperty] private string? _attachmentName;

    // ---- payment form
    [ObservableProperty] private DateTime _payDate;
    [ObservableProperty] private decimal _payAmount;
    [ObservableProperty] private AccountCategory? _payCategory;

    public bool HasAttachment => AttachmentId is not null;
    public bool CanPay => CanManage && SelectedBill is { Outstanding: > 0 };
    public string PayTitle => SelectedBill is { } b ? $"Pay bill {b.Bill.Reference}" : "Pay a bill";

    partial void OnSelectedBillChanged(BillSummary? value)
    {
        if (value is { Outstanding: > 0 }) PayAmount = value.Outstanding;   // the usual case: pay what is owed
    }

    public async Task LoadAsync()
    {
        await _ui.RunAsync("Could not load the bills", async () =>
        {
            CurrencySymbol = (await _settings.GetAsync()).CurrencySymbol;
            if (Suppliers.Count == 0 && _user.Has(Permission.ViewSuppliers))
                foreach (var s in await _suppliers.GetAllAsync()) Suppliers.Add(s);
            if (PaymentCategories.Count == 0)
            {
                foreach (var c in await _accounts.GetCategoriesAsync(AccountKind.Expense)) PaymentCategories.Add(c);
                PayCategory ??= PaymentCategories.FirstOrDefault(c => c.Name == "Material Purchases") ?? PaymentCategories.FirstOrDefault();
            }

            var keep = SelectedBill?.Id;
            var bills = await _accounts.GetBillsAsync();
            Bills.Clear();
            foreach (var b in bills) Bills.Add(b);
            SelectedBill = Bills.FirstOrDefault(b => b.Id == keep);

            TotalOutstanding = bills.Sum(b => b.Outstanding);
            TotalOverdue = bills.Where(b => b.State == BillState.Overdue).Sum(b => b.Outstanding);
            var open = bills.Count(b => b.Outstanding > 0);
            Summary = bills.Count == 0 ? "No bills recorded yet." : $"{open} unpaid bill{(open == 1 ? "" : "s")} of {bills.Count}.";
        });
    }

    [RelayCommand]
    private async Task AttachAsync()
    {
        if (await _ui.AttachAsync("Supplier bill") is { } file)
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

    /// <summary>The bill being edited, or null when the form is recording a new one.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsEditing), nameof(BillFormTitle), nameof(BillSubmitText))]
    private int? _editingBillId;

    public bool IsEditing => EditingBillId is not null;
    public string BillFormTitle => IsEditing ? $"Edit bill #{EditingBillId}" : "Record a supplier bill";
    public string BillSubmitText => IsEditing ? "Save changes" : "Record bill";

    private void StopEditing()
    {
        var wasEditing = IsEditing;
        EditingBillId = null;
        Reference = string.Empty;
        Amount = 0;
        Description = null;
        AttachmentId = null;
        AttachmentName = null;
        if (!wasEditing) return;
        var today = _time.GetLocalNow().Date;   // an edited bill's dates should not linger in the next new bill
        BillDate = today;
        DueDate = today.AddDays(30);
    }

    /// <summary>Records a new bill, or saves the changes when a bill is being edited.</summary>
    [RelayCommand]
    private Task AddBillAsync() => _ui.RunAsync(IsEditing ? "Could not save the changes" : "Could not record the bill", async () =>
    {
        if (Supplier is null) throw new AccountingRuleException("Choose a supplier.");
        var request = new BillRequest(Supplier.Id, Reference, BillDate, DueDate, Amount, Description, AttachmentId);
        if (EditingBillId is { } id) await _accounts.UpdateBillAsync(id, request);
        else await _accounts.AddBillAsync(request);
        StopEditing();
        await LoadAsync();
    });

    private bool CanChangeBill(BillSummary? bill) => CanManage && bill is { Bill.IsCancelled: false };

    /// <summary>Loads a bill into the form on the right so it can be changed.</summary>
    [RelayCommand(CanExecute = nameof(CanChangeBill))]
    private void EditBill(BillSummary? bill)
    {
        if (bill is null) return;
        EditingBillId = bill.Id;
        Supplier = Suppliers.FirstOrDefault(s => s.Id == bill.Bill.SupplierId);
        Reference = bill.Bill.Reference;
        BillDate = bill.Bill.BillDate;
        DueDate = bill.Bill.DueDate;
        Amount = bill.Bill.Amount;
        Description = bill.Bill.Description;
        AttachmentId = bill.Bill.FileId;
        AttachmentName = bill.Bill.FileId is null ? null : "Attached document";
    }

    [RelayCommand]
    private void CancelEdit() => StopEditing();

    private bool CanDeleteBill(BillSummary? bill) => CanManage && bill is not null;

    [RelayCommand(CanExecute = nameof(CanDeleteBill))]
    private async Task DeleteBillAsync(BillSummary? bill)
    {
        if (bill is null) return;
        if (!await _dialogs.ConfirmAsync("Delete bill",
                $"Delete bill {bill.Bill.Reference} from {bill.SupplierName} ({CurrencySymbol}{bill.Bill.Amount:N2})? This cannot be undone. " +
                "The deletion is written to the activity log.\n\nA bill with payments cannot be deleted. Cancel it instead if you want to keep a record of it.",
                "Delete"))
            return;
        await _ui.RunAsync("Could not delete the bill", async () =>
        {
            await _accounts.DeleteBillAsync(bill.Id);
            if (EditingBillId == bill.Id) StopEditing();
            await LoadAsync();
        });
    }

    private bool CanPayNow() => CanPay;

    [RelayCommand(CanExecute = nameof(CanPayNow))]
    private Task PayAsync() => _ui.RunAsync("Could not record the payment", async () =>
    {
        if (SelectedBill is not { } bill) return;
        if (PayCategory is null) throw new AccountingRuleException("Choose a category for the payment.");
        await _accounts.PayBillAsync(new BillPaymentRequest(bill.Id, PayDate, PayAmount, PayCategory.Id));
        await LoadAsync();
    });

    private bool CanCancel() => CanManage && SelectedBill is { Bill.IsCancelled: false };

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private async Task CancelBillAsync()
    {
        if (SelectedBill is not { } bill) return;
        var reason = await _dialogs.PromptAsync("Cancel bill",
            $"Cancel bill {bill.Bill.Reference} from {bill.SupplierName}? It stays on record, marked as cancelled. A bill with payments must have them reversed first.\n\nWhy is it being cancelled?",
            "Cancel bill");
        if (reason is null) return;
        await _ui.RunAsync("Could not cancel the bill", async () =>
        {
            await _accounts.CancelBillAsync(bill.Id, reason);
            await LoadAsync();
        });
    }

    private bool HasFile() => SelectedBill?.Bill.FileId is not null;

    [RelayCommand(CanExecute = nameof(HasFile))]
    private Task OpenAttachmentAsync() => _ui.OpenAsync(SelectedBill!.Bill.FileId!.Value);
}

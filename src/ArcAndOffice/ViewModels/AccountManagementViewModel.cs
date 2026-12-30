using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ArcAndOffice.Accounting;
using ArcAndOffice.Data.Repositories;
using ArcAndOffice.Helpers;
using ArcAndOffice.Models;
using ArcAndOffice.Services;

namespace ArcAndOffice.ViewModels;

/// <summary>One line of the monthly table on the overview.</summary>
public sealed record MonthRow(string Label, decimal Invoiced, decimal Received, decimal Spent, decimal Net, bool IsTotal);

/// <summary>The financial overview: the headline figures for a year and a month-by-month table.</summary>
public partial class AccountOverviewViewModel : ObservableObject
{
    private readonly IAccountingService _accounts;
    private readonly ISettingsRepository _settings;
    private readonly AccountingUi _ui;

    public AccountOverviewViewModel(IAccountingService accounts, ISettingsRepository settings, AccountingUi ui, TimeProvider time)
    {
        _accounts = accounts;
        _settings = settings;
        _ui = ui;
        var year = time.GetLocalNow().Year;
        _year = year;
        Years = Enumerable.Range(year - 6, 8).Reverse().ToList();
    }

    public IReadOnlyList<int> Years { get; }
    public ObservableCollection<MonthRow> Months { get; } = new();

    [ObservableProperty] private int _year;
    [ObservableProperty] private string _currencySymbol = CompanySettings.DefaultCurrencySymbol;
    [ObservableProperty] private AccountOverview _overview = new(0, 0, 0, 0, 0, 0, 0, []);

    /// <summary>What each figure means, so nobody has to guess whether it counts billed or received money.</summary>
    public string Definitions =>
        "Invoiced = issued invoices minus credit notes, by invoice date (what you billed).\n" +
        "Received = customer payments (from receipts) plus other income (money that came in).\n" +
        "Spent = expenses and bill payments (money that went out).\n" +
        "Net result = Received minus Spent. It follows the cash, so an invoice that is not yet paid does not count.\n" +
        "Receivable = what customers owe now. Payable = what you owe suppliers now (both are as of today, whatever the year chosen).";

    partial void OnYearChanged(int value) => _ = LoadAsync();

    public async Task LoadAsync()
    {
        await _ui.RunAsync("Could not load the overview", async () =>
        {
            CurrencySymbol = (await _settings.GetAsync()).CurrencySymbol;
            var o = await _accounts.GetOverviewAsync(Year);
            Overview = o;
            Months.Clear();
            foreach (var m in o.Months)
                Months.Add(new MonthRow(System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.GetMonthName(m.Month),
                    m.Invoiced, m.Received, m.Spent, m.Net, false));
            Months.Add(new MonthRow($"Total {o.Year}", o.Invoiced, o.Received, o.Spent, o.Net, true));
        });
    }
}

/// <summary>Receivables: invoices customers still owe money on. Read-only; payments are recorded on the invoice.</summary>
public partial class ReceivablesViewModel : ObservableObject
{
    private readonly IAccountingService _accounts;
    private readonly ISettingsRepository _settings;
    private readonly INavigationService _navigation;
    private readonly AccountingUi _ui;

    public ReceivablesViewModel(IAccountingService accounts, ISettingsRepository settings, INavigationService navigation, AccountingUi ui)
    {
        _accounts = accounts;
        _settings = settings;
        _navigation = navigation;
        _ui = ui;
    }

    public ObservableCollection<ReceivableRow> Rows { get; } = new();

    [ObservableProperty] private string _currencySymbol = CompanySettings.DefaultCurrencySymbol;
    [ObservableProperty] private decimal _totalOutstanding;
    [ObservableProperty] private decimal _totalOverdue;
    [ObservableProperty] private string _summary = string.Empty;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(OpenInvoiceCommand))] private ReceivableRow? _selectedRow;

    public async Task LoadAsync()
    {
        await _ui.RunAsync("Could not load the receivables", async () =>
        {
            CurrencySymbol = (await _settings.GetAsync()).CurrencySymbol;
            var rows = await _accounts.GetReceivablesAsync();
            Rows.Clear();
            foreach (var r in rows) Rows.Add(r);
            TotalOutstanding = rows.Sum(r => r.Outstanding);
            TotalOverdue = rows.Where(r => r.DaysOverdue > 0).Sum(r => r.Outstanding);
            Summary = rows.Count == 0 ? "No customer owes you anything." : $"{rows.Count} invoice{(rows.Count == 1 ? "" : "s")} outstanding.";
        });
    }

    private bool HasRow() => SelectedRow is not null;

    [RelayCommand(CanExecute = nameof(HasRow))]
    private async Task OpenInvoiceAsync()
    {
        if (SelectedRow is { } row) await _navigation.NavigateToAsync<DocumentDetailViewModel>(row.DocumentId);
    }
}

/// <summary>The Account Management page: five tabs, each its own view model, loaded when its tab is shown.</summary>
public partial class AccountManagementViewModel : ObservableObject, INavigationAware
{
    public AccountManagementViewModel(AccountOverviewViewModel overview, IncomeViewModel income, ExpensesViewModel expenses,
        PayablesViewModel payables, ReceivablesViewModel receivables)
    {
        Overview = overview;
        Income = income;
        Expenses = expenses;
        Payables = payables;
        Receivables = receivables;
    }

    public AccountOverviewViewModel Overview { get; }
    public IncomeViewModel Income { get; }
    public ExpensesViewModel Expenses { get; }
    public PayablesViewModel Payables { get; }
    public ReceivablesViewModel Receivables { get; }

    [ObservableProperty] private int _selectedTab;

    public Task OnNavigatedToAsync(object? parameter) => LoadTabAsync(SelectedTab);

    // Reloaded each time a tab is shown, so a payment made on one tab is already reflected on the others.
    partial void OnSelectedTabChanged(int value) => _ = LoadTabAsync(value);

    private Task LoadTabAsync(int tab) => tab switch
    {
        0 => Overview.LoadAsync(),
        1 => Income.LoadAsync(),
        2 => Expenses.LoadAsync(),
        3 => Payables.LoadAsync(),
        4 => Receivables.LoadAsync(),
        _ => Task.CompletedTask
    };
}

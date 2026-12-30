using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ArcAndOffice.Security;
using Wpf.Ui.Controls;

namespace ArcAndOffice.ViewModels;

/// <summary>One screen of the guide. <see cref="Required"/> hides it from people whose role cannot use that part of the app.</summary>
public sealed record GuideStep(string Title, string Body, IReadOnlyList<string> Points, SymbolRegular Icon,
    Permission? Required = null, Type? Page = null);

/// <summary>What the guide says, in the order a new person meets the app: signing in, set-up, daily work, money, safety.</summary>
public static class GuideContent
{
    public static IReadOnlyList<GuideStep> All { get; } = new List<GuideStep>
    {
        new("Welcome to ArcAndOffice",
            "A short tour of how the app fits together, from signing in to getting paid. It takes about two minutes. " +
            "You can skip it now, and open it again whenever you like with the ? button at the bottom of the sidebar.",
            new[]
            {
                "Quotations, invoices, payments, simple accounts and company documents, all in one place.",
                "Your data stays on this computer, in a local database.",
                "Each page behind the dim background changes as you move through the guide."
            }, SymbolRegular.Sparkle24),

        new("Signing in and staying safe",
            "Everyone has their own account. What you see in the menu depends on your role.",
            new[]
            {
                "Sign in with your username and password. If an administrator gave you a one-time password, you choose your own the first time.",
                "The roles are Staff, Accountant, Manager and Administrator. If something is missing from your menu, your role does not include it.",
                "After 15 minutes without using the app, the screen locks. Type your password to carry on exactly where you were.",
                "Change your password or sign out from the card at the bottom of the sidebar."
            }, SymbolRegular.LockClosed24),

        new("Set up your company first",
            "Company Settings is the first stop. What you enter here is printed on every quotation and invoice.",
            new[]
            {
                "Company name, address, phone, email and tax ID, and your logo.",
                "Bank details, so customers know where to pay.",
                "The tax name and rate (for example SST), and your currency.",
                "Number prefixes (QT for quotations, INV for invoices), the default validity, and your standard terms.",
                "Where company documents are stored, and Save Settings when you are done."
            }, SymbolRegular.Settings24, Permission.ManageSettings, typeof(SettingsViewModel)),

        new("Add your team",
            "Create an account for each person, with the lowest role that lets them do their job.",
            new[]
            {
                "New User asks for a username, a name and a role.",
                "A one-time password is made and shown once. Give it to them privately. They choose their own when they sign in.",
                "Edit changes a name or role. Untick Can sign in to deactivate someone, or delete the account for good.",
                "Reset password gives someone a new one-time password if they forget theirs."
            }, SymbolRegular.PeopleSettings24, Permission.ManageUsers, typeof(UsersViewModel)),

        new("Your address book",
            "Keep the people and things you quote and buy in one place, and they are ready to pick whenever you need them.",
            new[]
            {
                "Customers are the companies you quote and invoice. You can also add one from inside a quotation with Save to customers.",
                "Products & Services is your catalogue, with price, cost and tax rate, so you can add lines in one click.",
                "Suppliers are the companies you buy from. You will use them for bills and expenses."
            }, SymbolRegular.People24, Permission.ViewCustomers, typeof(CustomerViewModel)),

        new("Write a quotation",
            "Press New Quotation at the top of the sidebar. The number is made for you.",
            new[]
            {
                "Choose or type the client, and add a project name if it helps.",
                "Add items from your catalogue or as blank lines. Each line can have its own discount and tax rate, and the totals update as you type.",
                "Save Draft keeps it private; Save keeps it with the status you chose (Sent, Approved, and so on).",
                "Preview, Print or Export it as a PDF, Excel or CSV. Ctrl+S saves and Ctrl+P previews."
            }, SymbolRegular.DocumentEdit24, Permission.EditQuotations, typeof(QuotationEditorViewModel)),

        new("Follow your quotations",
            "The Dashboard shows where every quotation stands.",
            new[]
            {
                "The cards add up what is waiting for an answer, what was approved, and how many quotations became work.",
                "Click a status (Draft, Sent, Approved...) to filter the list. Click it again to clear.",
                "Change a status straight from the list. Double-click a row to open it, or use the buttons to print, export or delete.",
                "When a customer says yes, set the quotation to Approved. That unlocks the next step."
            }, SymbolRegular.Home24, Permission.ViewQuotations, typeof(DashboardViewModel)),

        new("Invoice and get paid",
            "An approved quotation turns into an invoice with one button.",
            new[]
            {
                "Open an Approved quotation and press Create Invoice, then Issue it. The invoice number is given when you issue.",
                "When money arrives, open the invoice and choose Record payment. A receipt is made automatically.",
                "From an invoice you can also make delivery orders and credit notes.",
                "This page counts what is unpaid or overdue. An issued document is never deleted; it is voided, and the number is kept."
            }, SymbolRegular.ReceiptMoney24, Permission.ViewDocuments, typeof(DocumentsViewModel)),

        new("Keep the books",
            "Account Management shows the money coming in and going out, in plain words.",
            new[]
            {
                "Overview: what you invoiced, received and spent this year, and what is owed to you and by you.",
                "Income: customer payments appear by themselves. Add other income by hand.",
                "Expenses and Payables: record what you spend, and the supplier bills you owe, and pay them in full or in parts.",
                "Fix a mistake with the pencil (edit) or the bin (delete). Both are written to the activity log. Reports saves any period as PDF or Excel."
            }, SymbolRegular.Wallet24, Permission.ViewAccounts, typeof(AccountManagementViewModel)),

        new("Keep your company papers",
            "Company Documents is a safe place for contracts, registrations, tax papers and receipts.",
            new[]
            {
                "Upload files into categories, and search by name, description or who uploaded them.",
                "Some categories are protected, so only people allowed to see them can open them.",
                "Open gives you a read-only copy. Archive instead of deleting, so the record stays complete.",
                "Check files confirms nothing has gone missing or been changed."
            }, SymbolRegular.Folder24, Permission.ViewFiles, typeof(CompanyDocumentsViewModel)),

        new("Back up your data",
            "Everything is stored on this computer, so keep a copy somewhere else too.",
            new[]
            {
                "A backup is made automatically the first time the app starts each day.",
                "Use Back up now in Company Settings to save one to a USB drive or a cloud folder, every week or before anything risky.",
                "Company documents are backed up separately with Back up documents.",
                "Restore from backup checks the file first, keeps a copy of your current data, and brings the old data back."
            }, SymbolRegular.Save24, Permission.ManageSettings, typeof(SettingsViewModel)),

        new("You are all set",
            "That is the whole journey: set up, quote, invoice, get paid, and keep the books and papers tidy.",
            new[]
            {
                "Ctrl+S saves, Ctrl+P previews a PDF, and Ctrl+N adds a line in the quotation editor.",
                "The ? button at the bottom of the sidebar opens this guide again at any time.",
                "The Activity Log (administrators) shows who did what, and when."
            }, SymbolRegular.CheckmarkCircle24)
    };
}

/// <summary>
/// The first-time guide: a step-by-step popup over the app. It opens by itself the first time someone signs in, can be
/// skipped at any step (or with Esc), and can be opened again later. It only covers what the person's role can use.
/// </summary>
public sealed partial class GuideViewModel : ObservableObject
{
    private readonly ISessionService _session;
    private readonly IGuideService _service;
    private IReadOnlyList<GuideStep> _steps = Array.Empty<GuideStep>();

    public GuideViewModel(ISessionService session, IGuideService service)
    {
        _session = session;
        _service = service;
    }

    /// <summary>Shows the page a step is about, behind the popup. Set by the main window's view model.</summary>
    public Func<Type, Task>? NavigateTo { get; set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Current), nameof(Title), nameof(Body), nameof(Points), nameof(Icon),
        nameof(ProgressText), nameof(Progress), nameof(CanGoBack), nameof(IsLast), nameof(NextText))]
    private int _index;

    [ObservableProperty] private bool _isOpen;

    public IReadOnlyList<GuideStep> Steps => _steps;

    public GuideStep Current => _steps.Count == 0 ? new GuideStep(string.Empty, string.Empty, Array.Empty<string>(), SymbolRegular.Sparkle24)
        : _steps[Math.Clamp(Index, 0, _steps.Count - 1)];

    public string Title => Current.Title;
    public string Body => Current.Body;
    public IReadOnlyList<string> Points => Current.Points;
    public SymbolRegular Icon => Current.Icon;
    public string ProgressText => _steps.Count == 0 ? string.Empty : $"Step {Index + 1} of {_steps.Count}";
    public double Progress => _steps.Count == 0 ? 0 : (Index + 1) / (double)_steps.Count;
    public bool CanGoBack => Index > 0;
    public bool IsLast => _steps.Count > 0 && Index >= _steps.Count - 1;
    public string NextText => IsLast ? "Start using ArcAndOffice" : "Next";

    partial void OnIndexChanged(int value) => _ = ShowPageAsync();

    /// <summary>Opens the guide by itself, but only for someone who has not finished or skipped it before.</summary>
    public async Task OpenIfFirstTimeAsync()
    {
        try
        {
            if (await _service.NeedsGuideAsync()) Start();
        }
        catch
        {
            // A guide that cannot open must never get in the way of signing in.
        }
    }

    /// <summary>Opens the guide at the first step. Also the sidebar's ? button.</summary>
    [RelayCommand]
    private void Start()
    {
        _steps = GuideContent.All.Where(s => s.Required is not { } p || _session.Has(p)).ToList();
        OnPropertyChanged(nameof(Steps));
        Index = 0;
        OnPropertyChanged(nameof(Current));
        foreach (var name in new[] { nameof(Title), nameof(Body), nameof(Points), nameof(Icon), nameof(ProgressText), nameof(Progress),
                     nameof(CanGoBack), nameof(IsLast), nameof(NextText) })
            OnPropertyChanged(name);
        IsOpen = true;
    }

    [RelayCommand]
    private async Task NextAsync()
    {
        if (IsLast) await CloseAsync(goHome: true);
        else Index++;
    }

    [RelayCommand]
    private void Back()
    {
        if (Index > 0) Index--;
    }

    /// <summary>Closes the guide without finishing it. It will not open by itself again.</summary>
    [RelayCommand]
    private Task SkipAsync() => CloseAsync(goHome: false);

    private async Task CloseAsync(bool goHome)
    {
        if (!IsOpen) return;
        IsOpen = false;
        try { await _service.MarkSeenAsync(); }
        catch { /* not worth interrupting someone over */ }

        if (goHome && _session.Has(Permission.ViewQuotations) && NavigateTo is { } navigate)
            await SafelyAsync(() => navigate(typeof(DashboardViewModel)));
    }

    private Task ShowPageAsync()
    {
        if (!IsOpen) return Task.CompletedTask;
        return Current.Page is { } page && NavigateTo is { } navigate ? SafelyAsync(() => navigate(page)) : Task.CompletedTask;
    }

    private static async Task SafelyAsync(Func<Task> action)
    {
        try { await action(); }
        catch { /* the page behind the guide is a nicety */ }
    }
}

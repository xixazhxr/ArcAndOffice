using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ArcAndOffice.Data.Repositories;
using ArcAndOffice.Models;
using ArcAndOffice.Services;

namespace ArcAndOffice.ViewModels;

/// <summary>A document line; only the quantity of a delivery order or credit note draft can change.</summary>
public partial class DocumentLineViewModel(BusinessDocumentItem item, bool hasPrices, decimal? remaining, Action changed) : ObservableObject
{
    public int Id => item.Id;
    public string ItemName => item.ItemName;
    public string? Description => item.Description;

    /// <summary>The unit, with the most that may be entered when the quantity can change.</summary>
    public string UnitText => remaining is { } most ? $"{item.Unit} (max {most:0.##})" : item.Unit;

    // Null on delivery orders, which carry no prices.
    public decimal? UnitPrice => hasPrices ? item.UnitPrice : null;
    public decimal? TaxRate => hasPrices ? item.TaxRate : null;
    public decimal? LineTotal => hasPrices ? item.LineTotal : null;

    [ObservableProperty] private decimal _quantity = item.Quantity;
    partial void OnQuantityChanged(decimal value) => changed();
}

/// <summary>Shows one document: edit a draft, issue it, then collect payment, deliver, credit or void.</summary>
public partial class DocumentDetailViewModel(IDocumentRepository documents, ISettingsRepository settingsRepository,
    IPdfExportService pdf, INavigationService navigation, IDialogService dialogs)
    : ObservableObject, INavigationAware, INavigationGuard
{
    private static readonly HashSet<string> EditableProperties =
        [nameof(IssueDate), nameof(DueDate), nameof(Reference), nameof(Notes), nameof(ShippingFee), nameof(OtherFees)];

    private CompanySettings _settings = new();
    private bool _isLoading;

    public ObservableCollection<DocumentLineViewModel> Lines { get; } = new();
    public ObservableCollection<DocumentSummary> Related { get; } = new();
    public IReadOnlyList<string> PaymentMethods { get; } = ["Bank transfer", "DuitNow", "Cheque", "Cash", "Card", "Other"];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(Subtitle), nameof(Document), nameof(IsLoaded), nameof(IsDraft), nameof(IsIssued),
        nameof(IsOpenInvoice), nameof(CanReceivePayment), nameof(IsInvoice), nameof(IsCreditDraft), nameof(CanEditQuantities), nameof(HasLines),
        nameof(HasTotals), nameof(HasMoney), nameof(ReferenceLabel), nameof(NotesLabel), nameof(RelatedTitle), nameof(VoidNotice))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(IssueCommand), nameof(DeleteCommand), nameof(VoidCommand),
        nameof(CreateDeliveryOrderCommand), nameof(CreateCreditNoteCommand), nameof(RecordPaymentCommand))]
    private DocumentSummary? _summary;

    public BusinessDocument? Document => Summary?.Document;
    public bool IsLoaded => Summary is not null;
    public string Title => Summary is null ? "Document" : $"{Summary.TypeLabel} {Document!.Number ?? "(draft)"}";
    public string Subtitle => Summary is null ? string.Empty
        : $"{Document!.ClientCompanyName}  ·  from {(IsInvoice ? "quotation" : "invoice")} {Summary.SourceNumber}";
    public bool IsDraft => Document?.Status == DocumentStatus.Draft;
    public bool IsIssued => Document?.Status == DocumentStatus.Issued;
    public bool IsInvoice => Document?.Type == DocumentType.Invoice;
    public bool IsOpenInvoice => IsInvoice && IsIssued;
    public bool CanReceivePayment => IsOpenInvoice && Summary!.Balance > 0;
    public bool IsCreditDraft => IsDraft && Document!.Type == DocumentType.CreditNote;
    public bool CanEditQuantities => IsDraft && !IsInvoice;
    public bool HasLines => Document?.Items.Count > 0;
    public bool HasMoney => Document is { Type: not DocumentType.DeliveryOrder };
    public bool HasTotals => Document?.Type is DocumentType.Invoice or DocumentType.CreditNote;
    public string ReferenceLabel => PrintModelFactory.ReferenceLabel(Document?.Type ?? DocumentType.Invoice);
    public string NotesLabel => Document?.Type == DocumentType.CreditNote ? "Reason for credit" : "Notes";
    public string RelatedTitle => IsInvoice ? "Receipts, deliveries and credits" : "Invoice";
    public string? VoidNotice => Document is { Status: DocumentStatus.Voided } d ? $"Voided on {d.VoidedAt:g}. Reason: {d.VoidReason}" : null;

    [ObservableProperty] private DateTime _issueDate = DateTime.Today;
    [ObservableProperty] private DateTime? _dueDate;
    [ObservableProperty] private string? _reference;
    [ObservableProperty] private string? _notes;
    [ObservableProperty] private decimal _shippingFee;
    [ObservableProperty] private decimal _otherFees;

    [ObservableProperty] private decimal _paymentAmount;
    [ObservableProperty] private DateTime _paymentDate = DateTime.Today;
    [ObservableProperty] private string _paymentMethod = "Bank transfer";
    [ObservableProperty] private string? _paymentReference;
    [ObservableProperty] private string _voidReason = string.Empty;

    [ObservableProperty] private string _currencySymbol = CompanySettings.DefaultCurrencySymbol;
    [ObservableProperty] private string _taxLabel = CompanySettings.DefaultTaxLabel;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private bool _isDirty;

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is { } name && EditableProperties.Contains(name)) MarkDirty();
    }

    private void MarkDirty()
    {
        if (!_isLoading && IsDraft) IsDirty = true;
    }

    public async Task OnNavigatedToAsync(object? parameter)
    {
        try
        {
            _settings = await settingsRepository.GetAsync();
            CurrencySymbol = _settings.CurrencySymbol;
            TaxLabel = _settings.GetTaxLabel();
            if (parameter is int id) await LoadAsync(id);
        }
        catch (Exception ex)
        {
            await dialogs.ShowErrorAsync("Could not open document", ex.Message);
        }
    }

    public async Task<bool> CanNavigateAwayAsync() =>
        !IsDirty || await dialogs.ConfirmAsync("Unsaved changes", "This draft has unsaved changes. Leave without saving?", "Discard changes", "Stay");

    private async Task LoadAsync(int id)
    {
        var detail = await documents.GetDetailAsync(id) ?? throw new DocumentRuleException("This document no longer exists.");
        _isLoading = true;
        try
        {
            Summary = detail.Summary;
            var d = detail.Document;
            IssueDate = d.IssueDate;
            DueDate = d.DueDate;
            Reference = d.Reference;
            Notes = d.Notes;
            ShippingFee = d.ShippingFee;
            OtherFees = d.OtherFees;
            PaymentAmount = detail.Summary.Balance;
            PaymentReference = null;
            VoidReason = string.Empty;

            Lines.Clear();
            foreach (var item in d.Items)
                Lines.Add(new DocumentLineViewModel(item, d.Type != DocumentType.DeliveryOrder, detail.Remaining.TryGetValue(item.Id, out var most) ? most : null, MarkDirty));
            Related.Clear();
            foreach (var r in detail.Related) Related.Add(r);
        }
        finally
        {
            _isLoading = false;
        }
        IsDirty = false;
    }

    /// <summary>Runs an action; a broken rule is shown to the user and leaves the page as it was.</summary>
    private async Task<bool> TryAsync(string failure, Func<Task> action)
    {
        try
        {
            await action();
            return true;
        }
        catch (DocumentRuleException ex)
        {
            await dialogs.ShowInfoAsync(failure, ex.Message);
        }
        catch (Exception ex)
        {
            await dialogs.ShowErrorAsync(failure, ex.InnerException?.Message ?? ex.Message);
        }
        return false;
    }

    private Task SaveEditsAsync() => documents.SaveDraftAsync(new DocumentDraftEdit(Summary!.Id, IssueDate, DueDate, Reference, Notes,
        ShippingFee, OtherFees, Lines.ToDictionary(l => l.Id, l => l.Quantity)));

    [RelayCommand(CanExecute = nameof(IsDraft))]
    private Task SaveAsync() => TryAsync("Could not save", async () =>
    {
        await SaveEditsAsync();
        await LoadAsync(Summary!.Id);
        StatusMessage = $"Draft saved at {DateTime.Now:t}";
    });

    [RelayCommand(CanExecute = nameof(IsDraft))]
    private Task IssueAsync() => TryAsync("Could not issue", async () =>
    {
        // Save first, so the question shows the total that will really be issued.
        await SaveEditsAsync();
        await LoadAsync(Summary!.Id);
        var amount = HasMoney ? $" for {CurrencySymbol}{Document!.GrandTotal:N2}" : string.Empty;
        if (!await dialogs.ConfirmAsync($"Issue {Summary.TypeLabel.ToLowerInvariant()}",
                $"Issue this {Summary.TypeLabel.ToLowerInvariant()} to {Document!.ClientCompanyName}{amount}?\n\n" +
                "It gets its number now and can no longer be changed, only voided.", "Issue"))
            return;
        var number = await documents.IssueAsync(Summary.Id);
        await LoadAsync(Summary.Id);
        StatusMessage = $"{number} issued.";
    });

    [RelayCommand(CanExecute = nameof(IsDraft))]
    private async Task DeleteAsync()
    {
        if (!await dialogs.ConfirmAsync("Delete draft", "Delete this draft? This cannot be undone.", "Delete")) return;
        if (!await TryAsync("Could not delete", () => documents.DeleteDraftAsync(Summary!.Id))) return;
        IsDirty = false;
        await BackAsync();
    }

    [RelayCommand(CanExecute = nameof(IsIssued))]
    private Task VoidAsync() => TryAsync("Could not void", async () =>
    {
        if (string.IsNullOrWhiteSpace(VoidReason)) throw new DocumentRuleException("Enter a reason for voiding this document.");
        if (!await dialogs.ConfirmAsync("Void document", $"Void {Document!.Number}? Its number stays used and this cannot be undone.", "Void")) return;
        await documents.VoidAsync(Summary!.Id, VoidReason);
        await LoadAsync(Summary.Id);
        StatusMessage = $"{Document!.Number} voided.";
    });

    [RelayCommand(CanExecute = nameof(CanReceivePayment))]
    private Task RecordPaymentAsync() => TryAsync("Could not record payment", async () =>
    {
        if (!await dialogs.ConfirmAsync("Record payment",
                $"Issue an official receipt for {CurrencySymbol}{PaymentAmount:N2} received on {PaymentDate:d}?", "Issue receipt"))
            return;
        await documents.RecordPaymentAsync(Summary!.Id, PaymentAmount, PaymentDate, PaymentMethod, PaymentReference);
        await LoadAsync(Summary.Id);
        StatusMessage = "Payment recorded and receipt issued.";
    });

    [RelayCommand(CanExecute = nameof(IsOpenInvoice))]
    private Task CreateDeliveryOrderAsync() => OpenNewAsync(documents.CreateDeliveryOrderAsync);

    [RelayCommand(CanExecute = nameof(IsOpenInvoice))]
    private Task CreateCreditNoteAsync() => OpenNewAsync(documents.CreateCreditNoteAsync);

    private Task OpenNewAsync(Func<int, Task<int>> create) => TryAsync("Could not create document", async () =>
        await navigation.NavigateToAsync<DocumentDetailViewModel>(await create(Summary!.Id)));

    [RelayCommand]
    private async Task OpenRelatedAsync(DocumentSummary? document)
    {
        if (document is not null) await navigation.NavigateToAsync<DocumentDetailViewModel>(document.Id);
    }

    [RelayCommand]
    private Task PreviewAsync() => TryAsync("Preview failed", async () =>
    {
        if (await PrepareForPdfAsync() is not { } summary) return;
        dialogs.OpenWithShell(await Task.Run(() => pdf.CreatePreview(summary, _settings)));
    });

    [RelayCommand]
    private Task PrintAsync() => TryAsync("Print failed", async () =>
    {
        if (await PrepareForPdfAsync() is not { } summary) return;
        var path = await Task.Run(() => pdf.CreatePreview(summary, _settings));
        if (!dialogs.PrintFile(path))
            await dialogs.ShowInfoAsync("Document opened", "Your PDF viewer has no direct print command, so the document was opened instead. Press Ctrl+P there to print it.");
    });

    [RelayCommand]
    private Task ExportAsync() => TryAsync("Export failed", async () =>
    {
        if (await PrepareForPdfAsync() is not { } summary) return;
        var path = dialogs.ShowSaveFileDialog("Export PDF", "PDF document (*.pdf)|*.pdf",
            DashboardViewModel.SuggestFileName(summary.Document.Number ?? $"{summary.TypeLabel} draft", summary.Document.ClientCompanyName));
        if (path is null) return;
        await Task.Run(() => pdf.Export(summary, _settings, path));
        StatusMessage = $"Exported to {path}";
    });

    /// <summary>Saves pending draft edits, so the PDF always matches what is stored.</summary>
    private async Task<DocumentSummary?> PrepareForPdfAsync()
    {
        if (Summary is null) return null;
        if (IsDirty)
        {
            await SaveEditsAsync();
            await LoadAsync(Summary.Id);
        }
        return Summary;
    }

    [RelayCommand]
    private Task BackAsync() => navigation.NavigateToAsync<DocumentsViewModel>();
}

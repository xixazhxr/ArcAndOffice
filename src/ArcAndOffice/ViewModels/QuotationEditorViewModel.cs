using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ArcAndOffice.Data.Repositories;
using ArcAndOffice.Models;
using ArcAndOffice.Services;

namespace ArcAndOffice.ViewModels;

/// <summary>Create / edit a quotation with live calculation.</summary>
public partial class QuotationEditorViewModel : ObservableObject, INavigationAware, INavigationGuard
{
    // Properties that are part of the document; changing them marks the editor dirty.
    private static readonly HashSet<string> DocumentProperties = new()
    {
        nameof(IssueDate), nameof(ValidityDays), nameof(Status),
        nameof(ClientCompanyName), nameof(ClientContactPerson), nameof(ClientEmail), nameof(ClientPhone),
        nameof(ClientAddress), nameof(ClientTaxId), nameof(SelectedCustomer),
        nameof(DiscountType), nameof(DiscountValue), nameof(TaxRate), nameof(ShippingFee), nameof(OtherFees),
        nameof(ChargesTaxRate), nameof(TermsAndConditions), nameof(Notes), nameof(ProjectName), nameof(ProjectDescription)
    };

    private readonly IQuotationRepository _quotations;
    private readonly ICustomerRepository _customers;
    private readonly ICatalogRepository _catalog;
    private readonly ISettingsRepository _settingsRepo;
    private readonly ICalculationService _calc;
    private readonly IPdfExportService _pdf;
    private readonly IQuotationExportService _export;
    private readonly IDialogService _dialogs;
    private readonly INavigationService _navigation;
    private readonly IDocumentRepository _documents;

    private CompanySettings _settings = new();
    private bool _isLoading;

    public QuotationEditorViewModel(IQuotationRepository quotations, ICustomerRepository customers,
        ICatalogRepository catalog, ISettingsRepository settingsRepo, ICalculationService calc,
        IPdfExportService pdf, IQuotationExportService export, IDialogService dialogs, INavigationService navigation,
        IDocumentRepository documents)
    {
        _quotations = quotations;
        _customers = customers;
        _catalog = catalog;
        _settingsRepo = settingsRepo;
        _calc = calc;
        _pdf = pdf;
        _export = export;
        _dialogs = dialogs;
        _navigation = navigation;
        _documents = documents;

        Items.CollectionChanged += OnItemsCollectionChanged;
    }

    #region Collections

    public ObservableCollection<QuotationItemViewModel> Items { get; } = new();
    public ObservableCollection<Customer> Customers { get; } = new();
    public ObservableCollection<CatalogItem> CatalogItems { get; } = new();
    public ObservableCollection<TermsTemplate> TermsTemplates { get; } = new();

    #endregion

    #region Header

    [ObservableProperty, NotifyPropertyChangedFor(nameof(PageTitle), nameof(IsSaved), nameof(IsLocked), nameof(IsEditable), nameof(LockMessage))]
    [NotifyCanExecuteChangedFor(nameof(CreateRevisionCommand), nameof(SaveDraftCommand), nameof(CreateInvoiceCommand))]
    private int _id;

    // Status as last loaded from / saved to the database. Once it has left Draft the document is locked.
    private QuotationStatus _savedStatus = QuotationStatus.Draft;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(PageTitle))]
    private string _quotationNumber = string.Empty;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(RevisionLabel))]
    private int _revisionNumber;

    private int? _parentQuotationId;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ExpiryDate), nameof(ExpiryHint))]
    private DateTime _issueDate = DateTime.Today;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ExpiryDate), nameof(ExpiryHint))]
    private int _validityDays = 30;

    [ObservableProperty]
    private QuotationStatus _status = QuotationStatus.Draft;

    public DateTime ExpiryDate => IssueDate.Date.AddDays(Math.Max(0, ValidityDays));

    public string ExpiryHint
    {
        get
        {
            var days = (ExpiryDate - DateTime.Today).Days;
            return days switch
            {
                < 0 => $"Expired {-days} day(s) ago",
                0 => "Expires today",
                _ => $"{days} day(s) remaining"
            };
        }
    }

    public string PageTitle => Id == 0 ? "New Quotation" : $"Edit Quotation {QuotationNumber}";
    public string RevisionLabel => RevisionNumber > 0 ? $"Revision {RevisionNumber}" : "Original";
    public bool IsSaved => Id != 0;

    /// <summary>True for a saved quotation that has been issued (Sent, Approved, …): only its status can change.</summary>
    public bool IsLocked => Id != 0 && _savedStatus.IsIssued();
    public bool IsEditable => !IsLocked;

    public string LockMessage => IsLocked
        ? $"This quotation was issued ({_savedStatus}), so its contents are locked to match the copy your customer has. " +
          "You can still change its status. To change prices, items or terms, click New Revision."
        : string.Empty;

    private void SetSavedStatus(QuotationStatus status)
    {
        _savedStatus = status;
        OnPropertyChanged(nameof(IsLocked));
        OnPropertyChanged(nameof(IsEditable));
        OnPropertyChanged(nameof(LockMessage));
        SaveDraftCommand.NotifyCanExecuteChanged();
        CreateInvoiceCommand.NotifyCanExecuteChanged();
    }

    #endregion

    #region Client

    [ObservableProperty] private Customer? _selectedCustomer;
    [ObservableProperty] private string _clientCompanyName = string.Empty;
    [ObservableProperty] private string? _clientContactPerson;
    [ObservableProperty] private string? _clientEmail;
    [ObservableProperty] private string? _clientPhone;
    [ObservableProperty] private string? _clientAddress;
    [ObservableProperty] private string? _clientTaxId;

    partial void OnSelectedCustomerChanged(Customer? value)
    {
        if (_isLoading || value is null) return;
        ClientCompanyName = value.CompanyName;
        ClientContactPerson = value.ContactPerson;
        ClientEmail = value.Email;
        ClientPhone = value.Phone;
        ClientAddress = value.Address;
        ClientTaxId = value.TaxId;
    }

    #endregion

    #region Line items & catalog

    [ObservableProperty] private QuotationItemViewModel? _selectedItem;

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(AddFromCatalogCommand))]
    private CatalogItem? _selectedCatalogItem;

    #endregion

    #region Summary

    [ObservableProperty] private DiscountType _discountType = DiscountType.Percentage;
    [ObservableProperty] private decimal _discountValue;
    /// <summary>Tax rate (%) given to new lines; each line keeps its own rate.</summary>
    [ObservableProperty] private decimal _taxRate;
    [ObservableProperty] private decimal _shippingFee;
    [ObservableProperty] private decimal _otherFees;

    /// <summary>Tax rate (%) on shipping and other fees; 0 when they are not taxable.</summary>
    [ObservableProperty] private decimal _chargesTaxRate;

    [ObservableProperty] private IReadOnlyList<TaxLine> _taxBreakdown = Array.Empty<TaxLine>();

    [ObservableProperty] private decimal _subtotal;
    [ObservableProperty] private decimal _discountAmount;
    [ObservableProperty] private decimal _taxableAmount;
    [ObservableProperty] private decimal _taxAmount;
    [ObservableProperty] private decimal _grandTotal;
    [ObservableProperty] private int _itemCount;

    #endregion

    #region Terms & notes

    [ObservableProperty] private string? _termsAndConditions;
    [ObservableProperty] private string? _notes;
    [ObservableProperty] private string? _projectName;
    [ObservableProperty] private string? _projectDescription;

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(ApplyTermsTemplateCommand))]
    private TermsTemplate? _selectedTermsTemplate;

    [ObservableProperty] private string _newTemplateName = string.Empty;

    #endregion

    #region State

    [ObservableProperty] private string _currencySymbol = CompanySettings.DefaultCurrencySymbol;
    [ObservableProperty] private string _taxLabel = CompanySettings.DefaultTaxLabel;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _isDirty;
    [ObservableProperty] private string? _statusMessage;

    #endregion

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (_isLoading || e.PropertyName is null) return;

        if (e.PropertyName is nameof(DiscountType) or nameof(DiscountValue)
            or nameof(ShippingFee) or nameof(OtherFees) or nameof(ChargesTaxRate))
        {
            Recalculate();
        }

        if (DocumentProperties.Contains(e.PropertyName))
            IsDirty = true;
    }

    #region Navigation / loading

    public async Task OnNavigatedToAsync(object? parameter)
    {
        IsBusy = true;
        _isLoading = true;
        try
        {
            _settings = await _settingsRepo.GetAsync();
            CurrencySymbol = _settings.CurrencySymbol;
            TaxLabel = string.IsNullOrWhiteSpace(_settings.TaxLabel) ? "Tax" : _settings.TaxLabel;

            Reset(Customers, await _customers.GetAllAsync());
            Reset(CatalogItems, await _catalog.GetAllAsync(activeOnly: true));
            Reset(TermsTemplates, await _settingsRepo.GetTermsTemplatesAsync());

            if (parameter is int id && await _quotations.GetByIdAsync(id) is { } existing)
                LoadFrom(existing);
            else
                await StartNewAsync();
        }
        catch (Exception ex)
        {
            await _dialogs.ShowErrorAsync("Could not open quotation", ex.Message);
        }
        finally
        {
            _isLoading = false;
            Recalculate();
            IsDirty = false;
            IsBusy = false;
        }
    }

    public async Task<bool> CanNavigateAwayAsync()
    {
        if (!IsDirty) return true;
        return await _dialogs.ConfirmAsync("Unsaved changes",
            $"{QuotationNumber} has unsaved changes. Leave without saving?", "Discard changes", "Stay");
    }

    private async Task StartNewAsync()
    {
        Id = 0;
        RevisionNumber = 0;
        _parentQuotationId = null;
        QuotationNumber = await _quotations.GenerateNextNumberAsync(_settings.QuotationPrefix, DateTime.Today);
        IssueDate = DateTime.Today;
        ValidityDays = _settings.DefaultValidityDays;
        Status = QuotationStatus.Draft;
        SetSavedStatus(QuotationStatus.Draft);

        SelectedCustomer = null;
        ClientCompanyName = string.Empty;
        ClientContactPerson = ClientEmail = ClientPhone = ClientAddress = ClientTaxId = null;

        DiscountType = DiscountType.Percentage;
        DiscountValue = 0;
        TaxRate = _settings.DefaultTaxRate;
        ShippingFee = 0;
        OtherFees = 0;
        ChargesTaxRate = 0;

        TermsAndConditions = _settings.DefaultTerms;
        Notes = null;
        ProjectName = null;
        ProjectDescription = null;

        Items.Clear();
        Items.Add(NewLine());
        StatusMessage = null;
    }

    private void LoadFrom(Quotation q)
    {
        Id = q.Id;
        QuotationNumber = q.QuotationNumber;
        RevisionNumber = q.RevisionNumber;
        _parentQuotationId = q.ParentQuotationId;
        IssueDate = q.IssueDate;
        ValidityDays = q.ValidityDays;
        Status = q.Status;
        SetSavedStatus(q.Status);

        SelectedCustomer = Customers.FirstOrDefault(c => c.Id == q.CustomerId);
        ClientCompanyName = q.ClientCompanyName;
        ClientContactPerson = q.ClientContactPerson;
        ClientEmail = q.ClientEmail;
        ClientPhone = q.ClientPhone;
        ClientAddress = q.ClientAddress;
        ClientTaxId = q.ClientTaxId;

        DiscountType = q.DiscountType;
        DiscountValue = q.DiscountValue;
        TaxRate = q.TaxRate;
        ShippingFee = q.ShippingFee;
        OtherFees = q.OtherFees;
        ChargesTaxRate = q.ChargesTaxRate;

        TermsAndConditions = q.TermsAndConditions;
        Notes = q.Notes;
        ProjectName = q.ProjectName;
        ProjectDescription = q.ProjectDescription;

        Items.Clear();
        foreach (var item in q.Items.OrderBy(i => i.SortOrder))
            Items.Add(QuotationItemViewModel.FromEntity(item, _calc, OnItemChanged));

        StatusMessage = $"Last saved {q.UpdatedAt:g}";
    }

    private static void Reset<T>(ObservableCollection<T> target, IEnumerable<T> source)
    {
        target.Clear();
        foreach (var item in source) target.Add(item);
    }

    #endregion

    #region Calculation

    private void OnItemChanged(QuotationItemViewModel _)
    {
        if (_isLoading) return;
        Recalculate();
        IsDirty = true;
    }

    private void OnItemsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        for (var i = 0; i < Items.Count; i++) Items[i].LineNumber = i + 1;
        ItemCount = Items.Count;

        if (_isLoading) return;
        Recalculate();
        IsDirty = true;
    }

    private void Recalculate()
    {
        var totals = _calc.CalculateTotals(Items.Select(i => new TaxedAmount(i.LineTotal, i.TaxRate)),
            DiscountType, DiscountValue, ShippingFee, OtherFees, ChargesTaxRate);

        Subtotal = totals.Subtotal;
        DiscountAmount = totals.DiscountAmount;
        TaxableAmount = totals.TaxableAmount;
        TaxAmount = totals.TaxAmount;
        TaxBreakdown = totals.TaxBreakdown;
        GrandTotal = totals.GrandTotal;
    }

    #endregion

    #region Line item commands

    [RelayCommand]
    private void AddItem()
    {
        if (IsLocked) return;
        var item = NewLine();
        Items.Add(item);
        SelectedItem = item;
    }

    private QuotationItemViewModel NewLine() => new(_calc, OnItemChanged) { TaxRate = TaxRate };

    /// <summary>Sets every line to the default tax rate, e.g. after a rate change.</summary>
    [RelayCommand]
    private async Task ApplyTaxRateToAllLinesAsync()
    {
        if (IsLocked || Items.Count == 0) return;
        if (!await _dialogs.ConfirmAsync("Apply tax rate",
                $"Set the tax rate of all {Items.Count} line(s) to {TaxRate:0.##}%?", "Apply"))
            return;
        foreach (var item in Items) item.TaxRate = TaxRate;
    }

    private bool CanAddFromCatalog() => SelectedCatalogItem is not null;

    [RelayCommand(CanExecute = nameof(CanAddFromCatalog))]
    private void AddFromCatalog()
    {
        if (IsLocked) return;
        if (SelectedCatalogItem is null) return;

        // If the same catalog item is already on the quotation, bump its quantity instead of duplicating.
        var existing = Items.FirstOrDefault(i => i.CatalogItemId == SelectedCatalogItem.Id);
        if (existing is not null)
        {
            existing.Quantity += 1;
            SelectedItem = existing;
        }
        else
        {
            // Replace the initial empty placeholder row if it is untouched.
            if (Items.Count == 1 && string.IsNullOrWhiteSpace(Items[0].ItemName) && Items[0].UnitPrice == 0)
                Items.Clear();

            var item = QuotationItemViewModel.FromCatalog(SelectedCatalogItem, _calc, OnItemChanged);
            Items.Add(item);
            SelectedItem = item;
        }

        SelectedCatalogItem = null;
    }

    [RelayCommand]
    private void RemoveItem(QuotationItemViewModel? item)
    {
        if (IsLocked) return;
        item ??= SelectedItem;
        if (item is null) return;
        Items.Remove(item);
    }

    [RelayCommand]
    private void DuplicateItem(QuotationItemViewModel? item)
    {
        if (IsLocked) return;
        item ??= SelectedItem;
        if (item is null) return;
        var copy = item.Duplicate();
        Items.Insert(Items.IndexOf(item) + 1, copy);
        SelectedItem = copy;
    }

    [RelayCommand]
    private void MoveItemUp(QuotationItemViewModel? item)
    {
        if (IsLocked) return;
        item ??= SelectedItem;
        if (item is null) return;
        var index = Items.IndexOf(item);
        if (index > 0) Items.Move(index, index - 1);
        SelectedItem = item;
    }

    [RelayCommand]
    private void MoveItemDown(QuotationItemViewModel? item)
    {
        if (IsLocked) return;
        item ??= SelectedItem;
        if (item is null) return;
        var index = Items.IndexOf(item);
        if (index >= 0 && index < Items.Count - 1) Items.Move(index, index + 1);
        SelectedItem = item;
    }

    #endregion

    #region Client commands

    [RelayCommand]
    private void ClearClient()
    {
        if (IsLocked) return;
        SelectedCustomer = null;
        ClientCompanyName = string.Empty;
        ClientContactPerson = ClientEmail = ClientPhone = ClientAddress = ClientTaxId = null;
    }

    /// <summary>Saves the inline client details to the address book (creates or updates the selected customer).</summary>
    [RelayCommand]
    private async Task SaveClientToAddressBookAsync()
    {
        if (string.IsNullOrWhiteSpace(ClientCompanyName))
        {
            await _dialogs.ShowInfoAsync("Client", "Enter a company name first.");
            return;
        }

        var customer = SelectedCustomer?.Clone() ?? new Customer();
        customer.CompanyName = ClientCompanyName.Trim();
        customer.ContactPerson = ClientContactPerson;
        customer.Email = ClientEmail;
        customer.Phone = ClientPhone;
        customer.Address = ClientAddress;
        customer.TaxId = ClientTaxId;

        var saved = await _customers.SaveAsync(customer);

        _isLoading = true; // don't re-copy fields into the form
        Reset(Customers, await _customers.GetAllAsync());
        SelectedCustomer = Customers.FirstOrDefault(c => c.Id == saved.Id);
        _isLoading = false;

        IsDirty = true;
        StatusMessage = customer.Id == 0 ? $"Added '{saved.CompanyName}' to customers." : $"Updated customer '{saved.CompanyName}'.";
    }

    #endregion

    #region Terms commands

    private bool CanApplyTermsTemplate() => SelectedTermsTemplate is not null;

    [RelayCommand(CanExecute = nameof(CanApplyTermsTemplate))]
    private async Task ApplyTermsTemplateAsync()
    {
        if (IsLocked) return;
        if (SelectedTermsTemplate is null) return;
        if (!string.IsNullOrWhiteSpace(TermsAndConditions) && TermsAndConditions != SelectedTermsTemplate.Content &&
            !await _dialogs.ConfirmAsync("Apply template", $"Replace the current terms with '{SelectedTermsTemplate.Name}'?", "Replace"))
            return;

        TermsAndConditions = SelectedTermsTemplate.Content;
    }

    [RelayCommand]
    private async Task SaveTermsAsTemplateAsync()
    {
        var name = NewTemplateName?.Trim();
        if (string.IsNullOrEmpty(name) || string.IsNullOrWhiteSpace(TermsAndConditions))
        {
            await _dialogs.ShowInfoAsync("Save template", "Enter a template name and some terms text first.");
            return;
        }

        var saved = await _settingsRepo.SaveTermsTemplateAsync(new TermsTemplate { Name = name, Content = TermsAndConditions! });
        Reset(TermsTemplates, await _settingsRepo.GetTermsTemplatesAsync());
        SelectedTermsTemplate = TermsTemplates.FirstOrDefault(t => t.Id == saved.Id);
        NewTemplateName = string.Empty;
        StatusMessage = $"Template '{name}' saved.";
    }

    #endregion

    #region Document commands

    [RelayCommand(CanExecute = nameof(IsEditable))]
    private Task SaveDraftAsync() => SaveCoreAsync(QuotationStatus.Draft);

    [RelayCommand]
    private Task SaveAsync() => SaveCoreAsync(null);

    private async Task<bool> SaveCoreAsync(QuotationStatus? forceStatus)
    {
        if (IsLocked && (forceStatus ?? Status) == QuotationStatus.Draft)
        {
            await _dialogs.ShowInfoAsync("Quotation is issued",
                $"{QuotationNumber} has already been issued, so it can't go back to Draft. Click New Revision to make changes.");
            return false;
        }
        if (!await ValidateAsync()) return false;

        IsBusy = true;
        try
        {
            if (forceStatus is { } s) Status = s;

            if (Id == 0 && await _quotations.NumberExistsAsync(QuotationNumber, 0))
            {
                // Someone saved with this number meanwhile: allocate a fresh one.
                QuotationNumber = _parentQuotationId is { } parent
                    ? (await _quotations.GenerateRevisionNumberAsync(parent)).Number
                    : await _quotations.GenerateNextNumberAsync(_settings.QuotationPrefix, IssueDate);
            }

            var saved = await _quotations.SaveAsync(ToEntity());
            Id = saved.Id;
            SetSavedStatus(saved.Status);
            IsDirty = false;
            StatusMessage = $"Saved {QuotationNumber} ({Status}) at {DateTime.Now:t}";
            return true;
        }
        catch (Exception ex)
        {
            await _dialogs.ShowErrorAsync("Save failed", ex.InnerException?.Message ?? ex.Message);
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task<bool> ValidateAsync()
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(ClientCompanyName)) errors.Add("• Client company name is required.");
        if (Items.Count == 0) errors.Add("• Add at least one line item.");
        if (Items.Any(i => string.IsNullOrWhiteSpace(i.ItemName))) errors.Add("• Every line item needs a name.");
        if (Items.Any(i => i.Quantity <= 0)) errors.Add("• Quantities must be greater than zero.");
        if (Items.Any(i => i.UnitPrice < 0)) errors.Add("• Unit prices cannot be negative.");
        if (ValidityDays < 0) errors.Add("• Validity period cannot be negative.");
        if (Items.Any(i => i.TaxRate is < 0 or > 100) || ChargesTaxRate is < 0 or > 100 || TaxRate is < 0 or > 100)
            errors.Add("• Tax rates must be between 0 and 100.");
        if (ShippingFee < 0 || OtherFees < 0)
            errors.Add("• Shipping and other fees cannot be negative (use the discount instead).");

        if (errors.Count == 0) return true;
        await _dialogs.ShowInfoAsync("Please fix the following", string.Join(Environment.NewLine, errors));
        return false;
    }

    /// <summary>Copies the current document into a brand-new quotation with a new number.</summary>
    [RelayCommand]
    private async Task CloneAsync()
    {
        var source = QuotationNumber;
        _isLoading = true;
        try
        {
            Id = 0;
            RevisionNumber = 0;
            _parentQuotationId = null;
            QuotationNumber = await _quotations.GenerateNextNumberAsync(_settings.QuotationPrefix, DateTime.Today);
            IssueDate = DateTime.Today;
            Status = QuotationStatus.Draft;
            SetSavedStatus(QuotationStatus.Draft);
        }
        finally
        {
            _isLoading = false;
        }

        IsDirty = true;
        StatusMessage = $"Cloned from {source}. Save to keep the new quotation.";
    }

    private bool CanCreateRevision() => Id != 0;

    /// <summary>Creates a new revision (e.g. QT-2026-0001-R1) linked to the original quotation.</summary>
    [RelayCommand(CanExecute = nameof(CanCreateRevision))]
    private async Task CreateRevisionAsync()
    {
        if (IsDirty && !await _dialogs.ConfirmAsync("Create revision",
                "The current quotation has unsaved changes. They will be carried into the new revision and the original will stay as last saved. Continue?",
                "Continue"))
            return;

        var source = QuotationNumber;
        var (number, revision, rootId) = await _quotations.GenerateRevisionNumberAsync(Id);

        _isLoading = true;
        try
        {
            Id = 0;
            QuotationNumber = number;
            RevisionNumber = revision;
            _parentQuotationId = rootId;
            IssueDate = DateTime.Today;
            Status = QuotationStatus.Draft;
            SetSavedStatus(QuotationStatus.Draft);
        }
        finally
        {
            _isLoading = false;
        }

        IsDirty = true;
        StatusMessage = $"Revision {revision} of {source} created. Save to keep it.";
    }

    private bool CanCreateInvoice() => Id != 0 && _savedStatus == QuotationStatus.Approved;

    /// <summary>Drafts an invoice from this approved quotation (or reopens its draft) and shows it.</summary>
    [RelayCommand(CanExecute = nameof(CanCreateInvoice))]
    private async Task CreateInvoiceAsync()
    {
        try
        {
            var invoiceId = await _documents.CreateInvoiceAsync(Id);
            await _navigation.NavigateToAsync<DocumentDetailViewModel>(invoiceId);
        }
        catch (DocumentRuleException ex)
        {
            await _dialogs.ShowInfoAsync("Cannot create invoice", ex.Message);
        }
    }

    [RelayCommand]
    private async Task PrintAsync()
    {
        try
        {
            IsBusy = true;
            var path = await Task.Run(() => _pdf.CreatePreview(ToEntity(), _settings));
            if (!_dialogs.PrintFile(path))
                await _dialogs.ShowInfoAsync("Document opened", "Your PDF viewer has no direct print command, so the quotation was opened instead. Press Ctrl+P there to print it.");
        }
        catch (Exception ex)
        {
            await _dialogs.ShowErrorAsync("Print failed", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task PreviewPdfAsync()
    {
        try
        {
            IsBusy = true;
            var path = await Task.Run(() => _pdf.CreatePreview(ToEntity(), _settings));
            _dialogs.OpenWithShell(path);
        }
        catch (Exception ex)
        {
            await _dialogs.ShowErrorAsync("Preview failed", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Exports the current document to PDF, Excel (.xlsx) or CSV — the format is picked in the save dialog.</summary>
    [RelayCommand]
    private async Task ExportAsync()
    {
        if (!await ValidateAsync()) return;

        var entity = ToEntity();
        var path = _dialogs.ShowSaveFileDialog("Export quotation (PDF, Excel or CSV)",
            IQuotationExportService.QuotationFileFilter, DashboardViewModel.SuggestFileName(entity));
        if (path is null) return;

        try
        {
            IsBusy = true;
            await Task.Run(() => _export.ExportQuotation(entity, _settings, path));
            StatusMessage = $"Exported to {path}";
        }
        catch (Exception ex)
        {
            await _dialogs.ShowErrorAsync("Export failed", ex.Message);
            return;
        }
        finally
        {
            IsBusy = false;
        }

        if (await _dialogs.ConfirmAsync("Export complete", $"Saved to:\n{path}\n\nOpen it now?", "Open", "Close"))
            _dialogs.OpenWithShell(path);
    }

    [RelayCommand]
    private Task BackToDashboardAsync() => _navigation.NavigateToAsync<DashboardViewModel>();

    #endregion

    private Quotation ToEntity()
    {
        Recalculate();
        return new Quotation
        {
            Id = Id,
            QuotationNumber = QuotationNumber,
            RevisionNumber = RevisionNumber,
            ParentQuotationId = _parentQuotationId,
            IssueDate = IssueDate.Date,
            ValidityDays = ValidityDays,
            ExpiryDate = ExpiryDate,
            Status = Status,
            CustomerId = SelectedCustomer?.Id,
            ClientCompanyName = ClientCompanyName?.Trim() ?? string.Empty,
            ClientContactPerson = ClientContactPerson,
            ClientEmail = ClientEmail,
            ClientPhone = ClientPhone,
            ClientAddress = ClientAddress,
            ClientTaxId = ClientTaxId,
            Items = Items.Select((item, index) => item.ToEntity(index)).ToList(),
            DiscountType = DiscountType,
            DiscountValue = DiscountValue,
            TaxRate = TaxRate,
            ShippingFee = ShippingFee,
            OtherFees = OtherFees,
            ChargesTaxRate = ChargesTaxRate,
            Subtotal = Subtotal,
            DiscountAmount = DiscountAmount,
            TaxAmount = TaxAmount,
            GrandTotal = GrandTotal,
            TermsAndConditions = TermsAndConditions,
            Notes = Notes,
            ProjectName = string.IsNullOrWhiteSpace(ProjectName) ? null : ProjectName.Trim(),
            ProjectDescription = string.IsNullOrWhiteSpace(ProjectDescription) ? null : ProjectDescription.Trim()
        };
    }
}

using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QuotationCalculationGenerator.Data.Repositories;
using QuotationCalculationGenerator.Models;
using QuotationCalculationGenerator.Services;

namespace QuotationCalculationGenerator.ViewModels;

/// <summary>Company profile, defaults and Terms &amp; Conditions templates.</summary>
public partial class SettingsViewModel : ObservableObject, INavigationAware
{
    private readonly ISettingsRepository _repository;
    private readonly IDialogService _dialogs;
    private readonly IDatabaseBackupService _backup;

    public SettingsViewModel(ISettingsRepository repository, IDialogService dialogs, IDatabaseBackupService backup)
    {
        _repository = repository;
        _dialogs = dialogs;
        _backup = backup;
    }

    // Data & backups
    public string BackupDirectory => _backup.BackupDirectory;

    [RelayCommand]
    private async Task BackupNowAsync()
    {
        var path = _dialogs.ShowSaveFileDialog("Back up the database", "SQLite database (*.db)|*.db",
            $"quotations-backup-{DateTime.Now:yyyy-MM-dd-HHmm}.db");
        if (path is null) return;
        try
        {
            await Task.Run(() => _backup.BackupTo(path));
            StatusMessage = $"Backup saved to {path}";
        }
        catch (Exception ex)
        {
            await _dialogs.ShowErrorAsync("Backup failed", ex.Message);
        }
    }

    [RelayCommand]
    private void OpenBackupFolder()
    {
        Directory.CreateDirectory(_backup.BackupDirectory);
        _dialogs.OpenWithShell(_backup.BackupDirectory);
    }

    // Company profile
    [ObservableProperty] private string _companyName = string.Empty;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasLogo))] private string? _logoPath;
    [ObservableProperty] private string? _address;
    [ObservableProperty] private string? _phone;
    [ObservableProperty] private string? _email;
    [ObservableProperty] private string? _website;
    [ObservableProperty] private string? _taxId;
    [ObservableProperty] private string? _bankAccountDetails;

    // Defaults
    [ObservableProperty] private decimal _defaultTaxRate;
    [ObservableProperty] private string _taxLabel = CompanySettings.DefaultTaxLabel;
    [ObservableProperty] private string _currencySymbol = CompanySettings.DefaultCurrencySymbol;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(NumberPreview))] private string _quotationPrefix = "QT";
    [ObservableProperty] private int _defaultValidityDays = 30;
    [ObservableProperty] private string? _defaultTerms;
    [ObservableProperty] private string _invoicePrefix = "INV";
    [ObservableProperty] private string _deliveryOrderPrefix = "DO";
    [ObservableProperty] private string _receiptPrefix = "OR";
    [ObservableProperty] private string _creditNotePrefix = "CN";
    [ObservableProperty] private int _defaultPaymentTermDays = 30;

    [ObservableProperty] private string? _statusMessage;

    public bool HasLogo => !string.IsNullOrWhiteSpace(LogoPath) && File.Exists(LogoPath);
    public string NumberPreview => $"{(string.IsNullOrWhiteSpace(QuotationPrefix) ? "QT" : QuotationPrefix.Trim())}-{DateTime.Today.Year}-0001";

    // Terms templates
    public ObservableCollection<TermsTemplate> TermsTemplates { get; } = new();

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(DeleteTemplateCommand))]
    private TermsTemplate? _selectedTemplate;

    [ObservableProperty] private string _templateName = string.Empty;
    [ObservableProperty] private string _templateContent = string.Empty;

    partial void OnSelectedTemplateChanged(TermsTemplate? value)
    {
        TemplateName = value?.Name ?? string.Empty;
        TemplateContent = value?.Content ?? string.Empty;
    }

    public async Task OnNavigatedToAsync(object? parameter)
    {
        var s = await _repository.GetAsync();
        CompanyName = s.CompanyName;
        LogoPath = s.LogoPath;
        Address = s.Address;
        Phone = s.Phone;
        Email = s.Email;
        Website = s.Website;
        TaxId = s.TaxId;
        BankAccountDetails = s.BankAccountDetails;
        DefaultTaxRate = s.DefaultTaxRate;
        TaxLabel = s.TaxLabel;
        CurrencySymbol = s.CurrencySymbol;
        QuotationPrefix = s.QuotationPrefix;
        DefaultValidityDays = s.DefaultValidityDays;
        DefaultTerms = s.DefaultTerms;
        InvoicePrefix = s.InvoicePrefix;
        DeliveryOrderPrefix = s.DeliveryOrderPrefix;
        ReceiptPrefix = s.ReceiptPrefix;
        CreditNotePrefix = s.CreditNotePrefix;
        DefaultPaymentTermDays = s.DefaultPaymentTermDays;

        await LoadTemplatesAsync();
    }

    private async Task LoadTemplatesAsync(int? selectId = null)
    {
        TermsTemplates.Clear();
        foreach (var t in await _repository.GetTermsTemplatesAsync()) TermsTemplates.Add(t);
        SelectedTemplate = selectId is null ? null : TermsTemplates.FirstOrDefault(t => t.Id == selectId);
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(CompanyName)) errors.Add("• Company name is required.");
        if (DefaultTaxRate is < 0 or > 100) errors.Add("• Tax rate must be between 0 and 100.");
        if (DefaultValidityDays < 0) errors.Add("• Validity days cannot be negative.");
        if (string.IsNullOrWhiteSpace(QuotationPrefix) || QuotationPrefix.Trim().Contains(' '))
            errors.Add("• Quotation prefix is required and cannot contain spaces.");
        if (DefaultPaymentTermDays < 0) errors.Add("• Payment terms cannot be negative.");
        var prefixes = new[] { InvoicePrefix, DeliveryOrderPrefix, ReceiptPrefix, CreditNotePrefix }.Select(CleanPrefix).ToList();
        if (prefixes.Any(p => p.Length is 0 or > 10 || p.Contains(' ')))
            errors.Add("• Document prefixes are required, up to 10 characters, without spaces.");
        else if (prefixes.Distinct().Count() < prefixes.Count)
            errors.Add("• Each document type needs its own prefix.");
        if (errors.Count > 0)
        {
            await _dialogs.ShowInfoAsync("Please fix the following", string.Join(Environment.NewLine, errors));
            return;
        }

        await _repository.SaveAsync(new CompanySettings
        {
            CompanyName = CompanyName.Trim(),
            LogoPath = string.IsNullOrWhiteSpace(LogoPath) ? null : LogoPath,
            Address = Address,
            Phone = Phone,
            Email = Email,
            Website = Website,
            TaxId = TaxId,
            BankAccountDetails = BankAccountDetails,
            DefaultTaxRate = DefaultTaxRate,
            TaxLabel = string.IsNullOrWhiteSpace(TaxLabel) ? CompanySettings.DefaultTaxLabel : TaxLabel.Trim(),
            CurrencySymbol = string.IsNullOrWhiteSpace(CurrencySymbol) ? CompanySettings.DefaultCurrencySymbol : CurrencySymbol.Trim(),
            QuotationPrefix = QuotationPrefix.Trim().ToUpperInvariant(),
            DefaultValidityDays = DefaultValidityDays,
            DefaultTerms = DefaultTerms,
            InvoicePrefix = prefixes[0],
            DeliveryOrderPrefix = prefixes[1],
            ReceiptPrefix = prefixes[2],
            CreditNotePrefix = prefixes[3],
            DefaultPaymentTermDays = DefaultPaymentTermDays
        });

        QuotationPrefix = QuotationPrefix.Trim().ToUpperInvariant();
        (InvoicePrefix, DeliveryOrderPrefix, ReceiptPrefix, CreditNotePrefix) = (prefixes[0], prefixes[1], prefixes[2], prefixes[3]);
        StatusMessage = $"Settings saved at {DateTime.Now:t}";
    }

    private static string CleanPrefix(string? prefix) => (prefix ?? string.Empty).Trim().ToUpperInvariant();

    [RelayCommand]
    private void BrowseLogo()
    {
        var path = _dialogs.ShowOpenFileDialog("Select company logo", "Images (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg");
        if (path is not null) LogoPath = path;
    }

    [RelayCommand]
    private void ClearLogo() => LogoPath = null;

    [RelayCommand]
    private void NewTemplate()
    {
        SelectedTemplate = null;
        TemplateName = string.Empty;
        TemplateContent = string.Empty;
    }

    [RelayCommand]
    private async Task SaveTemplateAsync()
    {
        if (string.IsNullOrWhiteSpace(TemplateName) || string.IsNullOrWhiteSpace(TemplateContent))
        {
            await _dialogs.ShowInfoAsync("Template", "Template name and content are required.");
            return;
        }

        // Renaming: remove the old record so the name stays unique.
        if (SelectedTemplate is { } current && !string.Equals(current.Name, TemplateName.Trim(), StringComparison.Ordinal))
            await _repository.DeleteTermsTemplateAsync(current.Id);

        var saved = await _repository.SaveTermsTemplateAsync(new TermsTemplate { Name = TemplateName.Trim(), Content = TemplateContent });
        await LoadTemplatesAsync(saved.Id);
        StatusMessage = $"Template '{saved.Name}' saved.";
    }

    private bool CanDeleteTemplate() => SelectedTemplate is not null;

    [RelayCommand(CanExecute = nameof(CanDeleteTemplate))]
    private async Task DeleteTemplateAsync()
    {
        if (SelectedTemplate is null) return;
        if (!await _dialogs.ConfirmAsync("Delete template", $"Delete template '{SelectedTemplate.Name}'?", "Delete")) return;
        await _repository.DeleteTermsTemplateAsync(SelectedTemplate.Id);
        await LoadTemplatesAsync();
    }

    [RelayCommand]
    private void UseTemplateAsDefault()
    {
        if (!string.IsNullOrWhiteSpace(TemplateContent)) DefaultTerms = TemplateContent;
    }
}

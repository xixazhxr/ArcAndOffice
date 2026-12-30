using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ArcAndOffice.Data.Repositories;
using ArcAndOffice.Files;
using ArcAndOffice.Models;
using ArcAndOffice.Security;
using ArcAndOffice.Services;

namespace ArcAndOffice.ViewModels;

/// <summary>A folder in the category list, with how many documents it holds. A null category is "All documents".</summary>
public sealed record CategoryNode(FileCategory? Category, int Count)
{
    public string Name => Category?.Name ?? "All documents";
    public string Label => $"{Name} ({Count})";
    public bool IsProtected => Category?.IsProtected ?? false;
    public bool IsArchived => Category?.IsArchived ?? false;
}

public sealed record TypeFilter(string Label, string? Extension);
public sealed record SortChoice(string Label, FileSort Sort);

/// <summary>An entry of the customer / supplier pickers. A null id is "(none)".</summary>
public sealed record LinkChoice(int? Id, string Name);

/// <summary>One row of the document list, formatted for display.</summary>
public sealed class FileRow
{
    public FileRow(FileEntry entry) => Entry = entry;

    public FileEntry Entry { get; }
    public int Id => Entry.File.Id;
    public string Name => Entry.File.Name;
    public string CategoryName => Entry.CategoryName;
    public string TypeLabel => FileRules.TypeLabel(Entry.File.Extension);
    public string SizeText => FileRules.FormatSize(Entry.File.SizeBytes);
    public string UploadedText => Entry.File.UploadedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
    public string UploadedBy => Entry.File.UploadedByUsername;
    public bool IsArchived => Entry.File.IsArchived;

    /// <summary>Said in words, not only coloured: a file that is not on disk, or one put away.</summary>
    public string Status => Entry.Missing ? "Missing" : Entry.File.IsArchived ? "Archived" : string.Empty;
}

/// <summary>Company Documents: a file explorer for the company's papers, backed by <see cref="ICompanyFileService"/>.</summary>
public partial class CompanyDocumentsViewModel : ObservableObject, INavigationAware
{
    private readonly ICompanyFileService _files;
    private readonly ICustomerRepository _customers;
    private readonly ISupplierRepository _suppliers;
    private readonly IQuotationRepository _quotations;
    private readonly IDocumentRepository _documents;
    private readonly ICurrentUser _user;
    private readonly IDialogService _dialogs;

    private List<FileEntry> _entries = new();
    private List<FileCategory> _categories = new();
    private bool _suspend;
    private int? _originalQuotationId;
    private int? _originalDocumentId;
    private string _originalRelatedText = string.Empty;

    public CompanyDocumentsViewModel(ICompanyFileService files, ICustomerRepository customers, ISupplierRepository suppliers,
        IQuotationRepository quotations, IDocumentRepository documents, ICurrentUser user, IDialogService dialogs)
    {
        _files = files;
        _customers = customers;
        _suppliers = suppliers;
        _quotations = quotations;
        _documents = documents;
        _user = user;
        _dialogs = dialogs;

        TypeFilters = new List<TypeFilter>
        {
            new("All types", null), new("PDF", ".pdf"), new("Word", ".docx"), new("Excel", ".xlsx"),
            new("CSV", ".csv"), new("Images", ".jpg"), new("PNG", ".png")
        };
        SortChoices = new List<SortChoice>
        {
            new("Newest first", FileSort.Newest), new("Oldest first", FileSort.Oldest),
            new("Name A to Z", FileSort.NameAscending), new("Name Z to A", FileSort.NameDescending),
            new("Largest first", FileSort.Largest)
        };
        _selectedType = TypeFilters[0];
        _selectedSort = SortChoices[0];
        CustomerChoices = new ObservableCollection<LinkChoice> { new(null, "(none)") };
        SupplierChoices = new ObservableCollection<LinkChoice> { new(null, "(none)") };
        _selectedCustomer = CustomerChoices[0];
        _selectedSupplier = SupplierChoices[0];
    }

    // What this user may do (the data layer enforces it again; this only decides what to show).
    public bool CanUpload => _user.Has(Permission.UploadFiles);
    public bool CanManage => _user.Has(Permission.ManageFiles);
    public bool CanManageCategories => _user.Has(Permission.ManageFileCategories);

    public IReadOnlyList<TypeFilter> TypeFilters { get; }
    public IReadOnlyList<SortChoice> SortChoices { get; }

    public ObservableCollection<CategoryNode> CategoryNodes { get; } = new();
    public ObservableCollection<FileRow> Files { get; } = new();
    public ObservableCollection<FileCategory> UploadCategories { get; } = new();
    public ObservableCollection<LinkChoice> CustomerChoices { get; }
    public ObservableCollection<LinkChoice> SupplierChoices { get; }

    // ---- list state
    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private TypeFilter _selectedType;
    [ObservableProperty] private SortChoice _selectedSort;
    [ObservableProperty] private bool _showArchived;
    [ObservableProperty] private CategoryNode? _selectedCategory;
    [ObservableProperty] private string _storageRoot = string.Empty;
    [ObservableProperty] private string _summary = string.Empty;

    // ---- detail / upload panel
    [ObservableProperty, NotifyPropertyChangedFor(nameof(PanelTitle), nameof(IsExisting), nameof(CanSave), nameof(IsEditable), nameof(CanArchive))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(CancelCommand), nameof(PreviewCommand), nameof(DownloadCommand), nameof(ToggleArchiveCommand))]
    private bool _isPanelOpen;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(PanelTitle), nameof(IsExisting), nameof(SaveText), nameof(CanSave), nameof(IsEditable), nameof(CanArchive))]
    [NotifyCanExecuteChangedFor(nameof(PreviewCommand), nameof(DownloadCommand), nameof(ToggleArchiveCommand))]
    private bool _isUploading;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ArchiveText), nameof(ProtectedNotice))]
    [NotifyCanExecuteChangedFor(nameof(PreviewCommand), nameof(DownloadCommand), nameof(ToggleArchiveCommand))]
    private FileRow? _selectedFile;

    [ObservableProperty] private string _editName = string.Empty;
    [ObservableProperty] private string? _editDescription;
    [ObservableProperty] private string _sourcePath = string.Empty;
    [ObservableProperty] private FileCategory? _editCategory;
    [ObservableProperty] private LinkChoice _selectedCustomer;
    [ObservableProperty] private LinkChoice _selectedSupplier;
    [ObservableProperty] private string _relatedNumber = string.Empty;

    // ---- category editor (administrators)
    [ObservableProperty] private string _categoryName = string.Empty;
    [ObservableProperty] private bool _categoryProtected;

    public bool IsExisting => IsPanelOpen && !IsUploading;

    /// <summary>Uploading needs the right to upload; changing an existing document needs the right to manage documents.</summary>
    public bool CanSave => IsPanelOpen && (IsUploading ? CanUpload : CanManage);
    public bool IsEditable => IsUploading || CanManage;
    public bool CanArchive => IsExisting && CanManage;
    public string PanelTitle => IsUploading ? "Upload a document" : "Document details";
    public string SaveText => IsUploading ? "Upload" : "Save changes";
    public string ArchiveText => SelectedFile?.IsArchived == true ? "Restore" : "Archive";
    public string ProtectedNotice => SelectedFile?.Entry.File.Category?.IsProtected == true || EditCategory?.IsProtected == true
        ? "This category is protected: only managers and administrators can open its documents."
        : string.Empty;

    public string FileInfo => SelectedFile is { } f
        ? $"{f.TypeLabel}, {f.SizeText}. Uploaded {f.UploadedText} by {f.UploadedBy}. Checksum {f.Entry.File.Sha256[..12]}…"
        : string.Empty;

    // ------------------------------------------------------------------ loading

    public Task OnNavigatedToAsync(object? parameter) => InitializeAsync();

    private async Task InitializeAsync()
    {
        await Guard("Could not open Company Documents", async () =>
        {
            StorageRoot = await _files.GetStorageRootAsync();
            await LoadChoicesAsync();
            await LoadCategoriesAsync();
            await RefreshAsync();
        });
    }

    private async Task LoadChoicesAsync()
    {
        CustomerChoices.Clear();
        CustomerChoices.Add(new LinkChoice(null, "(none)"));
        SupplierChoices.Clear();
        SupplierChoices.Add(new LinkChoice(null, "(none)"));
        if (_user.Has(Permission.ViewCustomers))
            foreach (var c in await _customers.GetAllAsync()) CustomerChoices.Add(new LinkChoice(c.Id, c.CompanyName));
        if (_user.Has(Permission.ViewSuppliers))
            foreach (var s in await _suppliers.GetAllAsync()) SupplierChoices.Add(new LinkChoice(s.Id, s.CompanyName));
        SelectedCustomer = CustomerChoices[0];
        SelectedSupplier = SupplierChoices[0];
    }

    private async Task LoadCategoriesAsync()
    {
        _categories = await _files.GetCategoriesAsync(includeArchived: CanManageCategories);
        UploadCategories.Clear();
        foreach (var c in _categories.Where(c => !c.IsArchived)) UploadCategories.Add(c);
    }

    [RelayCommand]
    private Task RefreshAsync() => Guard("Could not load the documents", async () =>
    {
        var query = new FileQuery(SearchText, null, SelectedType.Extension, ShowArchived, SelectedSort.Sort);
        _entries = await _files.SearchAsync(query);
        RebuildCategoryNodes();
        ApplyCategoryFilter();
    });

    private void RebuildCategoryNodes()
    {
        var selectedId = SelectedCategory?.Category?.Id;
        var counts = _entries.GroupBy(e => e.File.CategoryId).ToDictionary(g => g.Key, g => g.Count());

        _suspend = true;
        CategoryNodes.Clear();
        CategoryNodes.Add(new CategoryNode(null, _entries.Count));
        foreach (var c in _categories) CategoryNodes.Add(new CategoryNode(c, counts.GetValueOrDefault(c.Id)));
        SelectedCategory = CategoryNodes.FirstOrDefault(n => n.Category?.Id == selectedId) ?? CategoryNodes[0];
        _suspend = false;
        FillCategoryEditor();
    }

    private void ApplyCategoryFilter()
    {
        var keep = SelectedFile?.Id;
        var categoryId = SelectedCategory?.Category?.Id;
        var rows = _entries.Where(e => categoryId is null || e.File.CategoryId == categoryId).Select(e => new FileRow(e)).ToList();

        _suspend = true;
        Files.Clear();
        foreach (var r in rows) Files.Add(r);
        SelectedFile = Files.FirstOrDefault(r => r.Id == keep);
        _suspend = false;

        Summary = rows.Count == 0
            ? (string.IsNullOrWhiteSpace(SearchText) ? "No documents here yet." : "No documents match your search.")
            : $"{rows.Count} document{(rows.Count == 1 ? "" : "s")}.";
        if (SelectedFile is null && IsExisting) ClosePanel();
    }

    partial void OnSearchTextChanged(string value) { if (!_suspend) _ = RefreshAsync(); }
    partial void OnSelectedTypeChanged(TypeFilter value) { if (!_suspend) _ = RefreshAsync(); }
    partial void OnSelectedSortChanged(SortChoice value) { if (!_suspend) _ = RefreshAsync(); }
    partial void OnShowArchivedChanged(bool value) { if (!_suspend) _ = RefreshAsync(); }

    partial void OnSelectedCategoryChanged(CategoryNode? value)
    {
        if (_suspend) return;
        FillCategoryEditor();
        ApplyCategoryFilter();
    }

    private void FillCategoryEditor()
    {
        CategoryName = SelectedCategory?.Category?.Name ?? string.Empty;
        CategoryProtected = SelectedCategory?.Category?.IsProtected ?? false;
    }

    partial void OnSelectedFileChanged(FileRow? value)
    {
        if (_suspend || value is null) return;
        _ = OpenFileAsync(value);
    }

    private async Task OpenFileAsync(FileRow row)
    {
        var f = row.Entry.File;
        IsUploading = false;
        SourcePath = string.Empty;
        EditName = f.Name;
        EditDescription = f.Description;
        EditCategory = _categories.FirstOrDefault(c => c.Id == f.CategoryId) ?? f.Category;
        SelectedCustomer = CustomerChoices.FirstOrDefault(c => c.Id == f.CustomerId) ?? CustomerChoices[0];
        SelectedSupplier = SupplierChoices.FirstOrDefault(s => s.Id == f.SupplierId) ?? SupplierChoices[0];
        _originalQuotationId = f.QuotationId;
        _originalDocumentId = f.BusinessDocumentId;
        RelatedNumber = _originalRelatedText = await DescribeRelatedAsync(f);
        IsPanelOpen = true;
        OnPropertyChanged(nameof(FileInfo));
        OnPropertyChanged(nameof(ProtectedNotice));
    }

    // ------------------------------------------------------------------ upload and edit

    private bool PanelOpen() => IsPanelOpen;
    private bool CanOpenSelected() => IsExisting && SelectedFile is not null;

    [RelayCommand]
    private void NewUpload()
    {
        _suspend = true;
        SelectedFile = null;
        _suspend = false;

        IsUploading = true;
        SourcePath = string.Empty;
        EditName = string.Empty;
        EditDescription = null;
        EditCategory = UploadCategories.FirstOrDefault(c => c.Id == SelectedCategory?.Category?.Id) ?? UploadCategories.FirstOrDefault();
        SelectedCustomer = CustomerChoices[0];
        SelectedSupplier = SupplierChoices[0];
        _originalQuotationId = _originalDocumentId = null;
        RelatedNumber = _originalRelatedText = string.Empty;
        IsPanelOpen = true;
        OnPropertyChanged(nameof(FileInfo));
        OnPropertyChanged(nameof(ProtectedNotice));
    }

    partial void OnEditCategoryChanged(FileCategory? value) => OnPropertyChanged(nameof(ProtectedNotice));

    [RelayCommand]
    private void BrowseFile()
    {
        var path = _dialogs.ShowOpenFileDialog("Choose a document to upload", FileRules.DialogFilter);
        if (path is null) return;
        SourcePath = path;
        if (string.IsNullOrWhiteSpace(EditName)) EditName = Path.GetFileNameWithoutExtension(path);
    }

    [RelayCommand(CanExecute = nameof(PanelOpen))]
    private Task SaveAsync() => Guard(IsUploading ? "Could not upload" : "Could not save", async () =>
    {
        var (quotationId, documentId) = await ResolveRelatedAsync();
        if (IsUploading)
        {
            if (EditCategory is null) throw new FileRuleException("Choose a category.");
            if (string.IsNullOrWhiteSpace(SourcePath)) throw new FileRuleException("Choose the file to upload.");

            var entry = await _files.UploadAsync(new FileUploadRequest(SourcePath, EditName, EditCategory.Id, EditDescription,
                SelectedCustomer.Id, SelectedSupplier.Id, quotationId, documentId));
            await ReloadAsync(entry.File.Id);
        }
        else if (SelectedFile is { } row)
        {
            var entry = await _files.UpdateAsync(row.Id, new FileDetailsUpdate(EditName, EditDescription,
                SelectedCustomer.Id, SelectedSupplier.Id, quotationId, documentId));
            await ReloadAsync(entry.File.Id);
        }
    });

    [RelayCommand(CanExecute = nameof(PanelOpen))]
    private void Cancel() => ClosePanel();

    private void ClosePanel()
    {
        _suspend = true;
        SelectedFile = null;
        _suspend = false;
        IsPanelOpen = false;
        IsUploading = false;
    }

    private async Task ReloadAsync(int selectId)
    {
        await LoadCategoriesAsync();
        await RefreshAsync();
        var row = Files.FirstOrDefault(r => r.Id == selectId);
        if (row is not null) SelectedFile = row;
        else ClosePanel();
    }

    // ------------------------------------------------------------------ the selected file

    [RelayCommand(CanExecute = nameof(CanOpenSelected))]
    private Task PreviewAsync() => Guard("Could not open the document", async () =>
    {
        var path = await _files.PrepareForPreviewAsync(SelectedFile!.Id);
        _dialogs.OpenWithShell(path);
    });

    [RelayCommand(CanExecute = nameof(CanOpenSelected))]
    private Task DownloadAsync() => Guard("Could not download", async () =>
    {
        var row = SelectedFile!;
        var extension = row.Entry.File.Extension;
        var suggested = Path.GetFileNameWithoutExtension(row.Entry.File.OriginalFileName) + extension;
        var destination = _dialogs.ShowSaveFileDialog("Save a copy of the document",
            $"{FileRules.TypeLabel(extension)} (*{extension})|*{extension}", suggested);
        if (destination is null) return;

        await _files.DownloadAsync(row.Id, destination);
        Summary = $"Saved a copy to {destination}";
    });

    [RelayCommand(CanExecute = nameof(CanOpenSelected))]
    private Task ToggleArchiveAsync() => Guard("Could not change the document", async () =>
    {
        var row = SelectedFile!;
        var archive = !row.IsArchived;
        if (archive && !await _dialogs.ConfirmAsync("Archive document",
                $"Archive '{row.Name}'? It is hidden from the list (tick 'Show archived' to see it) and can be restored.", "Archive"))
            return;
        await _files.SetArchivedAsync(row.Id, archive);
        await ReloadAsync(row.Id);
    });

    // ------------------------------------------------------------------ maintenance

    [RelayCommand]
    private Task CheckFilesAsync() => Guard("Could not check the documents", async () =>
    {
        var report = await _files.VerifyAllAsync();
        if (report.AllGood)
        {
            await _dialogs.ShowInfoAsync("Documents checked", $"All {report.Checked} document(s) are present and unchanged.");
            return;
        }

        string List(IReadOnlyList<string> names) => string.Join("\n", names.Take(10).Select(n => "  • " + n)) +
                                                     (names.Count > 10 ? $"\n  … and {names.Count - 10} more" : "");
        var text = $"{report.Checked} document(s) checked.";
        if (report.Missing.Count > 0) text += $"\n\nMissing from the storage folder ({report.Missing.Count}):\n{List(report.Missing)}";
        if (report.Changed.Count > 0) text += $"\n\nChanged since upload ({report.Changed.Count}):\n{List(report.Changed)}";
        text += "\n\nRestore these from a backup.";
        await _dialogs.ShowErrorAsync("Problems found", text);
        await RefreshAsync();
    });

    [RelayCommand]
    private void OpenStorageFolder()
    {
        if (Directory.Exists(StorageRoot)) _dialogs.OpenWithShell(StorageRoot);
        else Summary = "The storage folder does not exist yet. It is created with the first upload.";
    }

    // ------------------------------------------------------------------ categories (administrators)

    [RelayCommand]
    private Task AddCategoryAsync() => Guard("Could not add the category", async () =>
    {
        var saved = await _files.SaveCategoryAsync(new FileCategory { Name = CategoryName, IsProtected = CategoryProtected });
        await LoadCategoriesAsync();
        await RefreshAsync();
        SelectedCategory = CategoryNodes.FirstOrDefault(n => n.Category?.Id == saved.Id);
    });

    [RelayCommand]
    private Task SaveCategoryAsync() => Guard("Could not save the category", async () =>
    {
        if (SelectedCategory?.Category is not { } current) throw new FileRuleException("Select a category first.");
        var edited = current.Clone();
        edited.Name = CategoryName;
        edited.IsProtected = CategoryProtected;
        await _files.SaveCategoryAsync(edited);
        await LoadCategoriesAsync();
        await RefreshAsync();
    });

    [RelayCommand]
    private Task ToggleArchiveCategoryAsync() => Guard("Could not change the category", async () =>
    {
        if (SelectedCategory?.Category is not { } current) throw new FileRuleException("Select a category first.");
        var edited = current.Clone();
        edited.IsArchived = !current.IsArchived;
        if (edited.IsArchived && !await _dialogs.ConfirmAsync("Archive category",
                $"Archive '{current.Name}'? Its documents stay readable; no new documents can be added to it.", "Archive"))
            return;
        await _files.SaveCategoryAsync(edited);
        await LoadCategoriesAsync();
        await RefreshAsync();
    });

    // ------------------------------------------------------------------ related quotation / invoice

    private async Task<string> DescribeRelatedAsync(CompanyFile f)
    {
        if (f.QuotationId is { } q && _user.Has(Permission.ViewQuotations))
            return (await _quotations.GetByIdAsync(q))?.QuotationNumber ?? string.Empty;
        if (f.BusinessDocumentId is { } d)
            return _user.Has(Permission.ViewDocuments)
                ? (await _documents.GetAllAsync()).FirstOrDefault(x => x.Id == d)?.NumberText ?? string.Empty
                : "(linked invoice)";   // not shown to someone who may not see invoices, but kept on save
        return string.Empty;
    }

    private async Task<(int? QuotationId, int? DocumentId)> ResolveRelatedAsync()
    {
        var text = RelatedNumber?.Trim() ?? string.Empty;
        if (text == _originalRelatedText) return (_originalQuotationId, _originalDocumentId);   // untouched
        if (text.Length == 0) return (null, null);

        var quotation = (await _quotations.GetAllAsync())
            .FirstOrDefault(q => string.Equals(q.QuotationNumber, text, StringComparison.OrdinalIgnoreCase));
        if (quotation is not null) return (quotation.Id, null);

        var canSeeInvoices = _user.Has(Permission.ViewDocuments);
        if (canSeeInvoices)
        {
            var document = (await _documents.GetAllAsync())
                .FirstOrDefault(d => string.Equals(d.Document.Number, text, StringComparison.OrdinalIgnoreCase));
            if (document is not null) return (null, document.Id);
        }
        throw new FileRuleException($"No quotation{(canSeeInvoices ? " or invoice" : "")} has the number '{text}'. " +
                                    "Type it exactly, or leave this empty.");
    }

    // ------------------------------------------------------------------ error handling

    /// <summary>Runs an action; problems the user can act on are shown in words instead of crashing the page.</summary>
    private async Task Guard(string title, Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex) when (ex is FileRuleException or PermissionDeniedException or IOException
                                       or UnauthorizedAccessException or InvalidOperationException)
        {
            await _dialogs.ShowErrorAsync(title, ex.Message);
        }
    }
}

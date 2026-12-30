using System.IO;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using ArcAndOffice.Data;
using ArcAndOffice.Data.Repositories;
using ArcAndOffice.Files;
using ArcAndOffice.Models;
using ArcAndOffice.Security;
using ArcAndOffice.Services;
using ArcAndOffice.ViewModels;

namespace ArcAndOffice.Tests;

/// <summary>A stand-in for the dialogs: answers are set by the test, and everything shown is recorded.</summary>
internal sealed class FakeDialogs : IDialogService
{
    public string? NextOpenPath { get; set; }
    public string? NextSavePath { get; set; }
    public bool ConfirmAnswer { get; set; } = true;
    public List<(string Title, string Message)> Errors { get; } = new();
    public List<(string Title, string Message)> Infos { get; } = new();
    public List<string> Opened { get; } = new();

    public Task ShowInfoAsync(string title, string message) { Infos.Add((title, message)); return Task.CompletedTask; }
    public Task ShowErrorAsync(string title, string message) { Errors.Add((title, message)); return Task.CompletedTask; }
    public Task<bool> ConfirmAsync(string title, string message, string confirmText = "Yes", string cancelText = "Cancel") => Task.FromResult(ConfirmAnswer);
    public string? ShowSaveFileDialog(string title, string filter, string defaultFileName) => NextSavePath;
    public string? ShowOpenFileDialog(string title, string filter, string? initialDirectory = null) => NextOpenPath;
    public string? ShowFolderDialog(string title) => null;
    public string? NextPrompt { get; set; }
    public List<string> Prompts { get; } = new();
    public Task<string?> PromptAsync(string title, string message, string confirmText = "OK") { Prompts.Add(title); return Task.FromResult(NextPrompt); }
    public void OpenWithShell(string path) => Opened.Add(path);
    public bool CopyToClipboard(string text) => true;
    public List<string> Printed { get; } = new();
    public bool PrintWorks { get; set; } = true;
    public bool PrintFile(string path) { Printed.Add(path); return PrintWorks; }
}

public sealed class CompanyDocumentsViewModelTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "arcandoffice-documents-vm-tests", Guid.NewGuid().ToString("N"));
    private readonly ManualTime _time = new();
    private IDbContextFactory<AppDbContext> _factory = null!;
    private LocalFileStorage _storage = null!;
    private readonly CalculationService _calc = new();

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_dir);
        _storage = new LocalFileStorage(new FixedStorageLocation(Path.Combine(_dir, "store")));
        _factory = new PooledDbContextFactory<AppDbContext>(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_dir, "test.db")};Pooling=False").Options);
        await new DbInitializer(_factory, _calc, seedDemoData: true).InitializeAsync();   // also gives us sample customers and quotations
    }

    public Task DisposeAsync()
    {
        foreach (var file in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
        return Task.CompletedTask;
    }

    private (CompanyDocumentsViewModel Vm, FakeDialogs Dialogs, CompanyFileService Service) Open(UserRole role)
    {
        var session = TestAccess.As(role);
        var dialogs = new FakeDialogs();
        var service = new CompanyFileService(_factory, _storage, session, new AuditService(_factory, session, _time), _time,
            Path.Combine(_dir, "preview"));
        var vm = new CompanyDocumentsViewModel(service, new CustomerRepository(_factory, session), new SupplierRepository(_factory, session),
            new QuotationRepository(_factory, session), new DocumentRepository(_factory, _calc, session), session, dialogs);
        return (vm, dialogs, service);
    }

    private string Sample(string name, byte[] bytes)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static async Task Load(CompanyDocumentsViewModel vm) => await vm.OnNavigatedToAsync(null);

    private static async Task UploadThroughThePanel(CompanyDocumentsViewModel vm, FakeDialogs dialogs, string path, string? name = null, int? categoryId = null)
    {
        dialogs.NextOpenPath = path;
        vm.NewUploadCommand.Execute(null);
        vm.BrowseFileCommand.Execute(null);
        if (name is not null) vm.EditName = name;
        if (categoryId is not null) vm.EditCategory = vm.UploadCategories.Single(c => c.Id == categoryId);
        await vm.SaveCommand.ExecuteAsync(null);
    }

    [Fact]
    public async Task Opening_ListsTheCategoriesWithCounts_AndTheStorageFolder()
    {
        var (vm, _, _) = Open(UserRole.Administrator);
        await Load(vm);

        Assert.Equal("All documents", vm.CategoryNodes[0].Name);
        Assert.Equal(11, vm.CategoryNodes.Count);   // "All documents" and the ten defaults
        Assert.Equal(Path.Combine(_dir, "store"), vm.StorageRoot);
        Assert.Equal("No documents here yet.", vm.Summary);
        Assert.True(vm.CanUpload && vm.CanManage && vm.CanManageCategories);
    }

    [Fact]
    public async Task Uploading_ThroughThePanel_AddsTheDocument_AndShowsItsDetails()
    {
        var (vm, dialogs, _) = Open(UserRole.Manager);
        await Load(vm);

        await UploadThroughThePanel(vm, dialogs, Sample("Company_Tax_2026.pdf", SampleFiles.Pdf()), "Company Tax 2026", categoryId: 3);

        Assert.Empty(dialogs.Errors);
        Assert.Equal("Company Tax 2026", Assert.Single(vm.Files).Name);
        Assert.Equal(vm.Files[0], vm.SelectedFile);
        Assert.True(vm.IsExisting);          // the panel now shows the saved document, not an empty upload form
        Assert.False(vm.IsUploading);
        Assert.Equal(1, vm.CategoryNodes.Single(n => n.Category?.Id == 3).Count);
        Assert.Equal(1, vm.CategoryNodes[0].Count);
        Assert.Contains("PDF document", vm.FileInfo);
    }

    [Fact]
    public async Task Browsing_PrefillsTheNameFromTheFileName_ButKeepsOneTheUserTyped()
    {
        var (vm, dialogs, _) = Open(UserRole.Staff);
        await Load(vm);

        dialogs.NextOpenPath = Sample("Quarterly_Report.pdf", SampleFiles.Pdf());
        vm.NewUploadCommand.Execute(null);
        vm.BrowseFileCommand.Execute(null);
        Assert.Equal("Quarterly_Report", vm.EditName);

        vm.EditName = "Q3 report";
        dialogs.NextOpenPath = Sample("other.pdf", SampleFiles.Pdf("o"));
        vm.BrowseFileCommand.Execute(null);
        Assert.Equal("Q3 report", vm.EditName);
    }

    [Fact]
    public async Task AFailedUpload_ShowsTheReasonInWords_AndKeepsThePanelOpenForCorrection()
    {
        var (vm, dialogs, _) = Open(UserRole.Staff);
        await Load(vm);

        await UploadThroughThePanel(vm, dialogs, Sample("fake.pdf", SampleFiles.Exe()), "Fake");

        var error = Assert.Single(dialogs.Errors);
        Assert.Equal("Could not upload", error.Title);
        Assert.Contains("not a real PDF", error.Message);
        Assert.True(vm.IsUploading && vm.IsPanelOpen);
        Assert.Empty(vm.Files);

        // Saving with no file chosen at all says so as well.
        vm.SourcePath = string.Empty;
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Contains("Choose the file", dialogs.Errors.Last().Message);
    }

    [Fact]
    public async Task Staff_SeeNoProtectedCategories_NoManagementButtons_AndCannotChangeADocument()
    {
        var (admin, adminDialogs, _) = Open(UserRole.Administrator);
        await Load(admin);
        await UploadThroughThePanel(admin, adminDialogs, Sample("contract.pdf", SampleFiles.Pdf("c")), "Contract", categoryId: 6);
        await UploadThroughThePanel(admin, adminDialogs, Sample("open.pdf", SampleFiles.Pdf("o")), "Open paper", categoryId: 3);

        var (staff, _, _) = Open(UserRole.Staff);
        await Load(staff);

        Assert.DoesNotContain(staff.CategoryNodes, n => n.IsProtected);
        Assert.Equal(new[] { "Open paper" }, staff.Files.Select(f => f.Name));
        Assert.True(staff.CanUpload);
        Assert.False(staff.CanManage);
        Assert.False(staff.CanManageCategories);

        staff.SelectedFile = staff.Files[0];
        await Task.Delay(100);   // selecting opens the panel on a background step
        Assert.True(staff.IsExisting);
        Assert.False(staff.CanSave);       // no Save button for someone who may not change documents
        Assert.False(staff.CanArchive);
        Assert.False(staff.IsEditable);
    }

    [Fact]
    public async Task Search_AndTypeFilter_NarrowTheList_AndTheCategoryCountsFollow()
    {
        var (vm, dialogs, _) = Open(UserRole.Manager);
        await Load(vm);
        await UploadThroughThePanel(vm, dialogs, Sample("tax.pdf", SampleFiles.Pdf("1")), "Tax return", categoryId: 3);
        await UploadThroughThePanel(vm, dialogs, Sample("logo.png", SampleFiles.Png()), "Logo", categoryId: 10);

        vm.SearchText = "tax";
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(new[] { "Tax return" }, vm.Files.Select(f => f.Name));
        Assert.Equal(1, vm.CategoryNodes[0].Count);

        vm.SearchText = string.Empty;
        vm.SelectedType = vm.TypeFilters.Single(t => t.Label == "PNG");
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(new[] { "Logo" }, vm.Files.Select(f => f.Name));

        vm.SearchText = "payroll";
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.Empty(vm.Files);
        Assert.Equal("No documents match your search.", vm.Summary);
    }

    [Fact]
    public async Task ChoosingACategory_ShowsOnlyItsDocuments()
    {
        var (vm, dialogs, _) = Open(UserRole.Manager);
        await Load(vm);
        await UploadThroughThePanel(vm, dialogs, Sample("a.pdf", SampleFiles.Pdf("a")), "In tax", categoryId: 3);
        await UploadThroughThePanel(vm, dialogs, Sample("b.pdf", SampleFiles.Pdf("b")), "In others", categoryId: 10);
        Assert.Equal(2, vm.Files.Count);

        vm.SelectedCategory = vm.CategoryNodes.Single(n => n.Category?.Id == 10);
        Assert.Equal(new[] { "In others" }, vm.Files.Select(f => f.Name));

        vm.SelectedCategory = vm.CategoryNodes[0];
        Assert.Equal(2, vm.Files.Count);
    }

    [Fact]
    public async Task Download_SavesACopyWhereTheUserChooses_AndDoesNothingIfTheyCancel()
    {
        var (vm, dialogs, _) = Open(UserRole.Staff);
        await Load(vm);
        var bytes = SampleFiles.Pdf("download me");
        await UploadThroughThePanel(vm, dialogs, Sample("a.pdf", bytes), "Statement", categoryId: 3);

        dialogs.NextSavePath = null;   // cancelled
        await vm.DownloadCommand.ExecuteAsync(null);
        Assert.Empty(dialogs.Errors);

        var destination = Path.Combine(_dir, "downloaded.pdf");
        dialogs.NextSavePath = destination;
        await vm.DownloadCommand.ExecuteAsync(null);
        Assert.Equal(bytes, File.ReadAllBytes(destination));
        Assert.Contains("Saved a copy", vm.Summary);
    }

    [Fact]
    public async Task Open_HandsAReadOnlyCopyToTheDefaultProgram_AndATamperedFileIsRefusedInWords()
    {
        var (vm, dialogs, service) = Open(UserRole.Staff);
        await Load(vm);
        await UploadThroughThePanel(vm, dialogs, Sample("a.pdf", SampleFiles.Pdf("fine")), "Statement", categoryId: 3);

        await vm.PreviewCommand.ExecuteAsync(null);
        var opened = Assert.Single(dialogs.Opened);
        Assert.True(File.Exists(opened));
        Assert.StartsWith(Path.Combine(_dir, "preview"), opened);

        var stored = vm.SelectedFile!.Entry.File;
        File.WriteAllBytes(await _storage.ResolveAsync("Tax", stored.StoredFileName), SampleFiles.Pdf("changed"));
        await vm.PreviewCommand.ExecuteAsync(null);

        Assert.Single(dialogs.Opened);   // nothing more was opened
        Assert.Contains("has changed since it was uploaded", dialogs.Errors.Single().Message);
        service.ClearPreviews();
    }

    [Fact]
    public async Task Archiving_AsksFirst_ThenHidesTheDocument_AndRestoreBringsItBack()
    {
        var (vm, dialogs, _) = Open(UserRole.Manager);
        await Load(vm);
        await UploadThroughThePanel(vm, dialogs, Sample("a.pdf", SampleFiles.Pdf()), "Old paper", categoryId: 3);

        dialogs.ConfirmAnswer = false;
        await vm.ToggleArchiveCommand.ExecuteAsync(null);
        Assert.Single(vm.Files);                      // declined: nothing changed

        dialogs.ConfirmAnswer = true;
        await vm.ToggleArchiveCommand.ExecuteAsync(null);
        Assert.Empty(vm.Files);

        vm.ShowArchived = true;
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.Equal("Archived", Assert.Single(vm.Files).Status);

        vm.SelectedFile = vm.Files[0];
        await Task.Delay(100);
        Assert.Equal("Restore", vm.ArchiveText);
        await vm.ToggleArchiveCommand.ExecuteAsync(null);   // restoring asks for no confirmation
        vm.ShowArchived = false;
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.Single(vm.Files);
    }

    [Fact]
    public async Task RenamingAndRelinking_SavesTheChanges_AndAnUnknownNumberIsExplained()
    {
        var (vm, dialogs, _) = Open(UserRole.Manager);
        await Load(vm);
        await UploadThroughThePanel(vm, dialogs, Sample("a.pdf", SampleFiles.Pdf()), "Before", categoryId: 2);

        vm.EditName = "After";
        vm.SelectedCustomer = vm.CustomerChoices.First(c => c.Name == "Globex Corporation");
        vm.RelatedNumber = "QT-2026-0001";   // a seeded sample quotation
        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Empty(dialogs.Errors);
        var file = vm.Files.Single().Entry.File;
        Assert.Equal("After", file.Name);
        Assert.NotNull(file.CustomerId);
        Assert.NotNull(file.QuotationId);
        Assert.Equal("QT-2026-0001", vm.RelatedNumber);   // shown again when the document is reopened

        vm.RelatedNumber = "QT-9999-9999";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Contains("No quotation or invoice has the number 'QT-9999-9999'", dialogs.Errors.Single().Message);
        Assert.NotNull(vm.Files.Single().Entry.File.QuotationId);   // the bad entry changed nothing

        vm.RelatedNumber = string.Empty;
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Null(vm.Files.Single().Entry.File.QuotationId);
    }

    [Fact]
    public async Task Administrators_AddRenameProtectAndArchiveCategories_FromThePage()
    {
        var (vm, dialogs, _) = Open(UserRole.Administrator);
        await Load(vm);

        vm.CategoryName = "Insurance";
        vm.CategoryProtected = true;
        await vm.AddCategoryCommand.ExecuteAsync(null);
        Assert.Empty(dialogs.Errors);
        var insurance = vm.CategoryNodes.Single(n => n.Name == "Insurance");
        Assert.True(insurance.IsProtected);
        Assert.Equal(insurance, vm.SelectedCategory);

        vm.CategoryName = "Insurance policies";
        vm.CategoryProtected = false;
        await vm.SaveCategoryCommand.ExecuteAsync(null);
        Assert.Contains(vm.CategoryNodes, n => n.Name == "Insurance policies" && !n.IsProtected);

        await vm.ToggleArchiveCategoryCommand.ExecuteAsync(null);
        Assert.True(vm.CategoryNodes.Single(n => n.Name == "Insurance policies").IsArchived);
        Assert.DoesNotContain(vm.UploadCategories, c => c.Name == "Insurance policies");   // no new uploads into it

        vm.CategoryName = "tax documents";   // duplicate of a default
        await vm.AddCategoryCommand.ExecuteAsync(null);
        Assert.Contains("already a category", dialogs.Errors.Last().Message);
    }

    [Fact]
    public async Task CheckFiles_ReportsAllGood_OrNamesTheProblems()
    {
        var (vm, dialogs, _) = Open(UserRole.Manager);
        await Load(vm);
        await UploadThroughThePanel(vm, dialogs, Sample("a.pdf", SampleFiles.Pdf()), "Statement", categoryId: 3);

        await vm.CheckFilesCommand.ExecuteAsync(null);
        Assert.Contains("present and unchanged", dialogs.Infos.Single().Message);

        File.Delete(await _storage.ResolveAsync("Tax", vm.SelectedFile!.Entry.File.StoredFileName));
        await vm.CheckFilesCommand.ExecuteAsync(null);
        var problem = dialogs.Errors.Single();
        Assert.Equal("Problems found", problem.Title);
        Assert.Contains("Statement", problem.Message);
        Assert.Equal("Missing", vm.Files.Single().Status);   // and the list now says so too
    }
}

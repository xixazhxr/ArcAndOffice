using System.IO;
using System.IO.Compression;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using ArcAndOffice.Data;
using ArcAndOffice.Data.Repositories;
using ArcAndOffice.Files;
using ArcAndOffice.Models;
using ArcAndOffice.Security;

namespace ArcAndOffice.Tests;

internal sealed class FixedStorageLocation(string root) : IStorageLocation
{
    public string Root { get; set; } = root;
    public Task<string> GetRootAsync() => Task.FromResult(Root);
}

/// <summary>Real bytes for each allowed type, so content checks are tested against files that look genuine.</summary>
internal static class SampleFiles
{
    public static byte[] Pdf(string text = "hello") => Encoding.ASCII.GetBytes("%PDF-1.4\n" + text + "\n%%EOF");
    public static byte[] Png() => new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0 };
    public static byte[] Jpeg() => new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0, 0x10, 0x4A, 0x46, 0x49, 0x46 };
    public static byte[] Csv() => Encoding.UTF8.GetBytes("Date,Amount\n2026-12-30,100.00\n");

    /// <summary>A zip holding the parts every Word / Excel file has (no real content needed to pass the structure check).</summary>
    public static byte[] Office(string folder)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var name in new[] { "[Content_Types].xml", folder + "document.xml" })
                using (var w = new StreamWriter(zip.CreateEntry(name).Open())) w.Write("<x/>");
        }
        return ms.ToArray();
    }

    public static byte[] Zip()
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            using (var w = new StreamWriter(zip.CreateEntry("readme.txt").Open())) w.Write("not office");
        return ms.ToArray();
    }

    public static byte[] Exe() => new byte[] { 0x4D, 0x5A, 0x90, 0x00, 0x03, 0, 0, 0 };
}

public class FileRuleTests
{
    private static string? Check(string fileName, byte[] bytes)
    {
        var problem = FileRules.CheckNameAndSize(fileName, bytes.Length);
        if (problem is not null) return problem;
        using var stream = new MemoryStream(bytes);
        return FileRules.CheckContent(stream, FileRules.NormalizeExtension(fileName));
    }

    [Theory]
    [InlineData("tax.pdf")]
    [InlineData("TAX.PDF")]
    [InlineData("report.docx")]
    [InlineData("sheet.xlsx")]
    [InlineData("data.csv")]
    [InlineData("photo.jpg")]
    [InlineData("photo.jpeg")]
    [InlineData("scan.png")]
    public void GenuineFilesOfEachAllowedTypeAreAccepted(string name)
    {
        var bytes = FileRules.NormalizeExtension(name) switch
        {
            ".pdf" => SampleFiles.Pdf(),
            ".docx" => SampleFiles.Office("word/"),
            ".xlsx" => SampleFiles.Office("xl/"),
            ".csv" => SampleFiles.Csv(),
            ".png" => SampleFiles.Png(),
            _ => SampleFiles.Jpeg()
        };
        Assert.Null(Check(name, bytes));
    }

    [Theory]
    [InlineData("setup.exe")]
    [InlineData("macro.docm")]
    [InlineData("page.html")]
    [InlineData("script.ps1")]
    [InlineData("archive.zip")]
    [InlineData("noextension")]
    [InlineData("double.pdf.exe")]
    public void OtherTypesAreRefusedByName_WithTheAllowedListInTheMessage(string name)
    {
        var problem = FileRules.CheckNameAndSize(name, 100);
        Assert.NotNull(problem);
        Assert.Contains(".pdf", problem);
    }

    [Fact]
    public void ARenamedProgramDoesNotPassAsADocument()
    {
        Assert.Contains("not a real PDF", Check("invoice.pdf", SampleFiles.Exe()));
        Assert.Contains("not a real PNG", Check("logo.png", SampleFiles.Exe()));
        Assert.Contains("not a real JPEG", Check("photo.jpg", SampleFiles.Exe()));
        Assert.NotNull(Check("data.csv", SampleFiles.Exe()));
    }

    [Fact]
    public void AnOrdinaryZipIsNotAWordOrExcelFile()
    {
        Assert.Contains("not a real Word", Check("report.docx", SampleFiles.Zip()));
        Assert.Contains("not a real Excel", Check("sheet.xlsx", SampleFiles.Zip()));
        // and a Word file is not an Excel file
        Assert.Contains("not a real Excel", Check("sheet.xlsx", SampleFiles.Office("word/")));
    }

    [Fact]
    public void TypeIsChecked_NotJustTheName()
    {
        Assert.NotNull(Check("a.pdf", SampleFiles.Png()));
        Assert.NotNull(Check("a.png", SampleFiles.Pdf()));
        Assert.NotNull(Check("a.csv", SampleFiles.Pdf()));
        Assert.NotNull(Check("a.csv", new byte[] { (byte)'a', 0, (byte)'b' }));
    }

    [Fact]
    public void EmptyAndOversizedFilesAreRefused()
    {
        Assert.Contains("empty", FileRules.CheckNameAndSize("a.pdf", 0));
        Assert.Contains("limit", FileRules.CheckNameAndSize("a.pdf", FileRules.MaxBytes + 1));
        Assert.Null(FileRules.CheckNameAndSize("a.pdf", FileRules.MaxBytes));
    }

    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(1536, "1.5 KB")]
    [InlineData(5 * 1024 * 1024, "5 MB")]
    public void SizesAreShownInPlainUnits(long bytes, string expected) => Assert.Equal(expected, FileRules.FormatSize(bytes));
}

/// <summary>Storage and service tests share one throw-away database and storage folder.</summary>
public sealed class CompanyDocumentTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "arcandoffice-document-store-tests", Guid.NewGuid().ToString("N"));
    private readonly ManualTime _time = new();
    private IDbContextFactory<AppDbContext> _factory = null!;
    private FixedStorageLocation _location = null!;
    private LocalFileStorage _storage = null!;
    private string _inbox = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_dir);
        _inbox = Path.Combine(_dir, "inbox");
        Directory.CreateDirectory(_inbox);
        _location = new FixedStorageLocation(Path.Combine(_dir, "store"));
        _storage = new LocalFileStorage(_location);
        _factory = new PooledDbContextFactory<AppDbContext>(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_dir, "test.db")};Pooling=False").Options);
        await using var db = await _factory.CreateDbContextAsync();
        await db.Database.MigrateAsync();
    }

    public Task DisposeAsync()
    {
        foreach (var file in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
        return Task.CompletedTask;
    }

    private CompanyFileService ServiceFor(UserRole role)
    {
        var session = TestAccess.As(role);
        return new CompanyFileService(_factory, _storage, session, new AuditService(_factory, session, _time), _time,
            previewRoot: Path.Combine(_dir, "preview"));
    }

    private string Write(string name, byte[] bytes)
    {
        var path = Path.Combine(_inbox, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    // ids of seeded categories
    private const int Tax = 3;
    private const int Contracts = 6;
    private const int Others = 10;

    private Task<FileEntry> UploadAsync(CompanyFileService service, string name, byte[] bytes, int category, string? display = null) =>
        service.UploadAsync(new FileUploadRequest(Write(name, bytes), display ?? Path.GetFileNameWithoutExtension(name), category));

    // ---- the seeded categories

    [Fact]
    public async Task TheTenDefaultCategoriesExist_AndTheSensitiveOnesAreProtected()
    {
        var all = await ServiceFor(UserRole.Administrator).GetCategoriesAsync();
        Assert.Equal(10, all.Count);
        Assert.Equal(new[] { "Invoices", "Quotations", "Tax Documents", "Financial Documents", "Company Registration",
            "Contracts & Agreements", "Employee Documents", "Project Documents", "Important Company Documents", "Others" },
            all.Select(c => c.Name));
        Assert.Equal(new[] { "Contracts & Agreements", "Employee Documents", "Important Company Documents" },
            all.Where(c => c.IsProtected).Select(c => c.Name));
    }

    // ---- storage

    [Fact]
    public async Task Store_PutsTheFileUnderAGeneratedNameInsideTheCategoryFolder_AndHashesIt()
    {
        var source = Write("My Tax Return (final).pdf", SampleFiles.Pdf("content"));
        var stored = await _storage.StoreAsync(source, "Tax", ".pdf");

        Assert.Matches("^[0-9a-f]{32}\\.pdf$", stored.StoredFileName);
        Assert.DoesNotContain("Tax Return", stored.StoredFileName);
        var path = await _storage.ResolveAsync("Tax", stored.StoredFileName);
        Assert.StartsWith(Path.Combine(_dir, "store", "Tax") + Path.DirectorySeparatorChar, path);
        Assert.Equal(await _storage.HashAsync(source), stored.Sha256);
        Assert.Equal(await _storage.HashAsync(path), stored.Sha256);
        Assert.Equal(new FileInfo(source).Length, stored.SizeBytes);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.part"));
    }

    [Theory]
    [InlineData("..")]
    [InlineData("..\\..\\Windows")]
    [InlineData("../etc")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("C:\\temp")]
    [InlineData("")]
    [InlineData("bad|name")]
    public async Task Resolve_RefusesAnythingThatCouldEscapeTheStorageFolder(string folder)
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => _storage.ResolveAsync(folder, "file.pdf"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _storage.ResolveAsync("Tax", folder.Length == 0 ? "" : folder + "\\x.pdf"));
    }

    [Fact]
    public async Task Store_RefusesABadFile_AndLeavesNothingBehind()
    {
        var exe = Write("fake.pdf", SampleFiles.Exe());
        await Assert.ThrowsAsync<InvalidOperationException>(() => _storage.StoreAsync(exe, "Tax", ".pdf"));
        var tax = Path.Combine(_dir, "store", "Tax");
        Assert.True(!Directory.Exists(tax) || Directory.GetFiles(tax).Length == 0);
    }

    [Fact]
    public async Task Backup_CopiesOnlyWhatIsNotThereYet_AndRefusesAFolderInsideTheStore()
    {
        var service = ServiceFor(UserRole.Administrator);
        await UploadAsync(service, "a.pdf", SampleFiles.Pdf("a"), Tax);
        await UploadAsync(service, "b.pdf", SampleFiles.Pdf("b"), Others);
        var target = Path.Combine(_dir, "backup");

        Assert.Equal(2, await service.BackupFilesAsync(target));
        Assert.Equal(2, Directory.GetFiles(target, "*.pdf", SearchOption.AllDirectories).Length);
        Assert.Equal(0, await service.BackupFilesAsync(target));   // nothing new

        await UploadAsync(service, "c.pdf", SampleFiles.Pdf("c"), Tax);
        Assert.Equal(1, await service.BackupFilesAsync(target));

        var inside = await Assert.ThrowsAsync<FileRuleException>(() => service.BackupFilesAsync(Path.Combine(_dir, "store", "Tax")));
        Assert.Contains("outside", inside.Message);
    }

    // ---- uploading

    [Fact]
    public async Task Upload_SavesTheFileAndItsRecord_AndLogsIt()
    {
        var service = ServiceFor(UserRole.Staff);
        var entry = await UploadAsync(service, "Company_Tax_2026.pdf", SampleFiles.Pdf(), Tax, "Company Tax 2026");

        Assert.Equal("Company Tax 2026", entry.File.Name);
        Assert.Equal("Tax Documents", entry.CategoryName);
        Assert.Equal(".pdf", entry.File.Extension);
        Assert.Equal("Company_Tax_2026.pdf", entry.File.OriginalFileName);
        Assert.Equal("staff", entry.File.UploadedByUsername);
        Assert.False(entry.Missing);

        var log = await new AuditService(_factory, TestAccess.As(UserRole.Administrator), _time).GetRecentAsync();
        Assert.Contains(log, e => e.Action == "Document uploaded" && e.Details!.Contains("Company Tax 2026"));
    }

    [Fact]
    public async Task Upload_RefusesTheSameContentInTheSameCategory_ButNotInAnotherOne()
    {
        var service = ServiceFor(UserRole.Staff);
        await UploadAsync(service, "first.pdf", SampleFiles.Pdf("same"), Tax, "First copy");

        var ex = await Assert.ThrowsAsync<FileRuleException>(() => UploadAsync(service, "renamed.pdf", SampleFiles.Pdf("same"), Tax, "Other name"));
        Assert.Contains("already in 'Tax Documents' as 'First copy'", ex.Message);
        Assert.Single(Directory.GetFiles(Path.Combine(_dir, "store", "Tax")));   // the rejected copy was removed

        await UploadAsync(service, "elsewhere.pdf", SampleFiles.Pdf("same"), Others, "Other category is fine");
    }

    [Fact]
    public async Task Upload_GivesTwoDocumentsWithTheSameNameADifferentNumber()
    {
        var service = ServiceFor(UserRole.Staff);
        var a = await UploadAsync(service, "a.pdf", SampleFiles.Pdf("a"), Tax, "Statement");
        var b = await UploadAsync(service, "b.pdf", SampleFiles.Pdf("b"), Tax, "Statement");
        Assert.Equal("Statement", a.File.Name);
        Assert.Equal("Statement (2)", b.File.Name);
    }

    [Fact]
    public async Task Upload_RefusesBadInput_WithMessagesInWords()
    {
        var service = ServiceFor(UserRole.Staff);
        Assert.Contains("name", (await Assert.ThrowsAsync<FileRuleException>(() => UploadAsync(service, "a.pdf", SampleFiles.Pdf(), Tax, "  "))).Message);
        Assert.Contains("not an allowed", (await Assert.ThrowsAsync<FileRuleException>(() => UploadAsync(service, "a.exe", SampleFiles.Exe(), Tax))).Message);
        Assert.Contains("not a real PDF", (await Assert.ThrowsAsync<FileRuleException>(() => UploadAsync(service, "a.pdf", SampleFiles.Exe(), Tax))).Message);
        Assert.Contains("Choose a category", (await Assert.ThrowsAsync<FileRuleException>(() => UploadAsync(service, "a.pdf", SampleFiles.Pdf(), 999))).Message);
        Assert.Contains("Choose the file", (await Assert.ThrowsAsync<FileRuleException>(() =>
            service.UploadAsync(new FileUploadRequest(Path.Combine(_inbox, "nope.pdf"), "x", Tax)))).Message);
        Assert.Contains("customer", (await Assert.ThrowsAsync<FileRuleException>(() =>
            service.UploadAsync(new FileUploadRequest(Write("c.pdf", SampleFiles.Pdf("c")), "x", Tax, CustomerId: 12345)))).Message);

        // None of the failures left a file or a record.
        await using var db = await _factory.CreateDbContextAsync();
        Assert.Equal(0, await db.CompanyFiles.CountAsync());
        var taxFolder = Path.Combine(_dir, "store", "Tax");
        Assert.True(!Directory.Exists(taxFolder) || Directory.GetFiles(taxFolder).Length == 0);
    }

    // ---- who may do what

    [Fact]
    public async Task ProtectedCategories_AreInvisibleAndUnreachableWithoutThePermission()
    {
        var staff = ServiceFor(UserRole.Staff);
        var manager = ServiceFor(UserRole.Manager);
        var secret = await UploadAsync(manager, "contract.pdf", SampleFiles.Pdf("contract"), Contracts, "Supplier contract");
        await UploadAsync(staff, "open.pdf", SampleFiles.Pdf("open"), Tax, "Public paper");

        Assert.DoesNotContain(await staff.GetCategoriesAsync(), c => c.IsProtected);
        Assert.Contains(await manager.GetCategoriesAsync(), c => c.IsProtected);
        Assert.Equal(new[] { "Public paper" }, (await staff.SearchAsync(new FileQuery())).Select(e => e.File.Name));
        Assert.Equal(2, (await manager.SearchAsync(new FileQuery())).Count);
        Assert.Empty(await staff.SearchAsync(new FileQuery(Text: "contract")));

        // Knowing the id is not enough, and neither is uploading into it.
        await Assert.ThrowsAsync<PermissionDeniedException>(() => staff.PrepareForPreviewAsync(secret.File.Id));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => staff.DownloadAsync(secret.File.Id, Path.Combine(_dir, "stolen.pdf")));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => UploadAsync(staff, "x.pdf", SampleFiles.Pdf("x"), Contracts));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => staff.UpdateAsync(secret.File.Id, new FileDetailsUpdate("Hacked", null)));
        Assert.False(File.Exists(Path.Combine(_dir, "stolen.pdf")));
    }

    [Fact]
    public async Task Staff_CanUploadAndView_ButNotRenameArchiveOrManageCategories()
    {
        var staff = ServiceFor(UserRole.Staff);
        var entry = await UploadAsync(staff, "a.pdf", SampleFiles.Pdf(), Tax);

        await Assert.ThrowsAsync<PermissionDeniedException>(() => staff.UpdateAsync(entry.File.Id, new FileDetailsUpdate("New", null)));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => staff.SetArchivedAsync(entry.File.Id, true));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => staff.VerifyAllAsync());
        await Assert.ThrowsAsync<PermissionDeniedException>(() => staff.SaveCategoryAsync(new FileCategory { Name = "Mine" }));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => staff.BackupFilesAsync(Path.Combine(_dir, "bk")));
    }

    [Fact]
    public async Task AccountantsAndManagersManageFiles_ButOnlyAdministratorsManageCategories()
    {
        var entry = await UploadAsync(ServiceFor(UserRole.Staff), "a.pdf", SampleFiles.Pdf(), Tax, "Old name");

        foreach (var role in new[] { UserRole.Accountant, UserRole.Manager })
        {
            var service = ServiceFor(role);
            var renamed = await service.UpdateAsync(entry.File.Id, new FileDetailsUpdate($"By {role}", "note"));
            Assert.Equal($"By {role}", renamed.File.Name);
            await Assert.ThrowsAsync<PermissionDeniedException>(() => service.SaveCategoryAsync(new FileCategory { Name = "Nope" }));
        }
        await ServiceFor(UserRole.Administrator).SaveCategoryAsync(new FileCategory { Name = "Insurance" });
    }

    [Fact]
    public async Task NobodySignedIn_CanDoNothing()
    {
        var nobody = new CompanyFileService(_factory, _storage, new SessionService(),
            new AuditService(_factory, new SessionService(), _time), _time);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => nobody.SearchAsync(new FileQuery()));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => nobody.GetCategoriesAsync());
    }

    // ---- categories

    [Fact]
    public async Task Categories_GetSafeFolderNames_AndNamesStayUnique()
    {
        var admin = ServiceFor(UserRole.Administrator);
        var evil = await admin.SaveCategoryAsync(new FileCategory { Name = "../Evil Folder! \\ ..\\x" });
        Assert.Matches("^[A-Za-z0-9]+$", evil.FolderName);

        var again = await admin.SaveCategoryAsync(new FileCategory { Name = "Evil  folder x" });
        Assert.NotEqual(evil.FolderName, again.FolderName);

        var duplicate = await Assert.ThrowsAsync<FileRuleException>(() => admin.SaveCategoryAsync(new FileCategory { Name = "tax DOCUMENTS" }));
        Assert.Contains("already a category", duplicate.Message);
        await Assert.ThrowsAsync<FileRuleException>(() => admin.SaveCategoryAsync(new FileCategory { Name = "   " }));
    }

    [Fact]
    public async Task RenamingACategory_NeverMovesItsFiles()
    {
        var admin = ServiceFor(UserRole.Administrator);
        var entry = await UploadAsync(admin, "a.pdf", SampleFiles.Pdf(), Tax);
        var category = (await admin.GetCategoriesAsync()).Single(c => c.Id == Tax);
        var folderBefore = category.FolderName;

        category.Name = "Taxes 2026";
        await admin.SaveCategoryAsync(category);

        var after = (await admin.GetCategoriesAsync()).Single(c => c.Id == Tax);
        Assert.Equal("Taxes 2026", after.Name);
        Assert.Equal(folderBefore, after.FolderName);
        Assert.False((await admin.SearchAsync(new FileQuery())).Single().Missing);
        Assert.NotNull(entry);
    }

    [Fact]
    public async Task AnArchivedCategory_AcceptsNoNewFiles_ButItsFilesStayReadable()
    {
        var admin = ServiceFor(UserRole.Administrator);
        var entry = await UploadAsync(admin, "a.pdf", SampleFiles.Pdf(), Others, "Kept");
        var category = (await admin.GetCategoriesAsync()).Single(c => c.Id == Others);
        category.IsArchived = true;
        await admin.SaveCategoryAsync(category);

        var staff = ServiceFor(UserRole.Staff);
        Assert.DoesNotContain(await staff.GetCategoriesAsync(), c => c.Id == Others);
        Assert.Contains("archived", (await Assert.ThrowsAsync<FileRuleException>(() => UploadAsync(staff, "b.pdf", SampleFiles.Pdf("b"), Others))).Message);
        Assert.Equal("Kept", (await staff.SearchAsync(new FileQuery())).Single().File.Name);
        var copy = await staff.PrepareForPreviewAsync(entry.File.Id);
        Assert.True(File.Exists(copy));

        // A document cannot be restored into a category that is still archived.
        await admin.SetArchivedAsync(entry.File.Id, true);
        Assert.Contains("Restore the category", (await Assert.ThrowsAsync<FileRuleException>(() => admin.SetArchivedAsync(entry.File.Id, false))).Message);
    }

    // ---- finding, archiving, renaming

    [Fact]
    public async Task Search_FindsByEveryWord_AcrossNameDescriptionAndOriginalFileName()
    {
        var service = ServiceFor(UserRole.Manager);
        await UploadAsync(service, "Company_Tax_2026.pdf", SampleFiles.Pdf("1"), Tax, "Tax return");
        await UploadAsync(service, "Tax_Receipt_January.pdf", SampleFiles.Pdf("2"), Tax, "January receipt");
        await UploadAsync(service, "logo.png", SampleFiles.Png(), Others, "Logo");

        Assert.Equal(new[] { "Tax return" }, (await service.SearchAsync(new FileQuery("company tax 2026"))).Select(e => e.File.Name));
        Assert.Equal(2, (await service.SearchAsync(new FileQuery("tax"))).Count);
        Assert.Empty(await service.SearchAsync(new FileQuery("payroll")));
        Assert.Equal(new[] { "Logo" }, (await service.SearchAsync(new FileQuery(Extension: ".png"))).Select(e => e.File.Name));
        Assert.Equal(2, (await service.SearchAsync(new FileQuery(CategoryId: Tax))).Count);
        // wildcard characters typed by the user are just characters
        Assert.Empty(await service.SearchAsync(new FileQuery("%")));
    }

    [Fact]
    public async Task Search_SortsByNameDateAndSize()
    {
        var service = ServiceFor(UserRole.Manager);
        await UploadAsync(service, "b.pdf", SampleFiles.Pdf("small"), Tax, "B");
        _time.Advance(TimeSpan.FromMinutes(1));
        await UploadAsync(service, "a.pdf", SampleFiles.Pdf(new string('x', 5000)), Tax, "A");

        Assert.Equal(new[] { "A", "B" }, (await service.SearchAsync(new FileQuery(Sort: FileSort.NameAscending))).Select(e => e.File.Name));
        Assert.Equal(new[] { "B", "A" }, (await service.SearchAsync(new FileQuery(Sort: FileSort.NameDescending))).Select(e => e.File.Name));
        Assert.Equal(new[] { "A", "B" }, (await service.SearchAsync(new FileQuery(Sort: FileSort.Newest))).Select(e => e.File.Name));
        Assert.Equal(new[] { "B", "A" }, (await service.SearchAsync(new FileQuery(Sort: FileSort.Oldest))).Select(e => e.File.Name));
        Assert.Equal(new[] { "A", "B" }, (await service.SearchAsync(new FileQuery(Sort: FileSort.Largest))).Select(e => e.File.Name));
    }

    [Fact]
    public async Task Archive_HidesADocumentUntilAskedFor_AndRestoreBringsItBack()
    {
        var service = ServiceFor(UserRole.Manager);
        var entry = await UploadAsync(service, "a.pdf", SampleFiles.Pdf(), Tax, "Old paper");

        await service.SetArchivedAsync(entry.File.Id, true);
        Assert.Empty(await service.SearchAsync(new FileQuery()));
        var shown = (await service.SearchAsync(new FileQuery(IncludeArchived: true))).Single();
        Assert.True(shown.File.IsArchived);

        await service.SetArchivedAsync(entry.File.Id, false);
        Assert.Single(await service.SearchAsync(new FileQuery()));

        // an archived duplicate is pointed out rather than silently allowed again
        await service.SetArchivedAsync(entry.File.Id, true);
        var dup = await Assert.ThrowsAsync<FileRuleException>(() => UploadAsync(service, "again.pdf", SampleFiles.Pdf(), Tax, "Again"));
        Assert.Contains("archived", dup.Message);
    }

    [Fact]
    public async Task Rename_ChangesOnlyTheDisplayName_AndIsLogged()
    {
        var service = ServiceFor(UserRole.Manager);
        var entry = await UploadAsync(service, "a.pdf", SampleFiles.Pdf(), Tax, "Before");
        var storedBefore = entry.File.StoredFileName;

        var renamed = await service.UpdateAsync(entry.File.Id, new FileDetailsUpdate("After", "a description"));
        Assert.Equal("After", renamed.File.Name);
        Assert.Equal("a description", renamed.File.Description);
        Assert.Equal(storedBefore, renamed.File.StoredFileName);
        Assert.False(renamed.Missing);

        var log = await new AuditService(_factory, TestAccess.As(UserRole.Administrator), _time).GetRecentAsync();
        Assert.Contains(log, e => e.Action == "Document renamed" && e.Details == "'Before' to 'After'");
    }

    // ---- opening, downloading and integrity

    [Fact]
    public async Task Download_GivesBackTheSameBytes_AndIsLogged()
    {
        var service = ServiceFor(UserRole.Staff);
        var bytes = SampleFiles.Pdf("exactly these bytes");
        var entry = await UploadAsync(service, "a.pdf", bytes, Tax, "Statement");

        var destination = Path.Combine(_dir, "copy.pdf");
        await service.DownloadAsync(entry.File.Id, destination);
        Assert.Equal(bytes, File.ReadAllBytes(destination));

        var log = await new AuditService(_factory, TestAccess.As(UserRole.Administrator), _time).GetRecentAsync();
        Assert.Contains(log, e => e.Action == "Document downloaded" && e.Details == "'Statement'");
    }

    [Fact]
    public async Task Preview_MakesAReadOnlyCopyWithTheOriginalNameInTheTempFolder()
    {
        var service = ServiceFor(UserRole.Staff);
        var entry = await UploadAsync(service, "Quarterly Report.pdf", SampleFiles.Pdf(), Tax);

        var copy = await service.PrepareForPreviewAsync(entry.File.Id);
        Assert.StartsWith(Path.Combine(_dir, "preview"), copy);
        Assert.Equal("Quarterly Report.pdf", Path.GetFileName(copy));
        Assert.True(new FileInfo(copy).IsReadOnly);
        Assert.NotEqual(await _storage.ResolveAsync("Tax", entry.File.StoredFileName), copy);   // not the stored file itself
    }

    [Fact]
    public async Task ClearPreviews_RemovesTheOpenedCopies_ButNotTheStoredFiles()
    {
        var service = ServiceFor(UserRole.Manager);
        var entry = await UploadAsync(service, "secret.pdf", SampleFiles.Pdf(), Tax);
        var copy = await service.PrepareForPreviewAsync(entry.File.Id);
        Assert.True(File.Exists(copy));

        service.ClearPreviews();   // the copy is read-only; cleanup must still succeed

        Assert.False(File.Exists(copy));
        Assert.True(File.Exists(await _storage.ResolveAsync("Tax", entry.File.StoredFileName)));
        service.ClearPreviews();   // and doing it again with nothing there is harmless
    }

    [Fact]
    public async Task ATamperedFile_IsNeverOpened_AndTheAttemptIsLogged()
    {
        var service = ServiceFor(UserRole.Staff);
        var entry = await UploadAsync(service, "a.pdf", SampleFiles.Pdf("original"), Tax, "Statement");
        var path = await _storage.ResolveAsync("Tax", entry.File.StoredFileName);
        File.WriteAllBytes(path, SampleFiles.Pdf("tampered"));

        var preview = await Assert.ThrowsAsync<FileRuleException>(() => service.PrepareForPreviewAsync(entry.File.Id));
        Assert.Contains("has changed since it was uploaded", preview.Message);
        await Assert.ThrowsAsync<FileRuleException>(() => service.DownloadAsync(entry.File.Id, Path.Combine(_dir, "x.pdf")));
        Assert.False(File.Exists(Path.Combine(_dir, "x.pdf")));

        var log = await new AuditService(_factory, TestAccess.As(UserRole.Administrator), _time).GetRecentAsync();
        Assert.Contains(log, e => e.Action == "Document failed its check");
    }

    [Fact]
    public async Task AMissingFile_IsFlagged_AndOpeningItExplainsWhatToDo()
    {
        var service = ServiceFor(UserRole.Manager);
        var entry = await UploadAsync(service, "a.pdf", SampleFiles.Pdf(), Tax, "Statement");
        File.Delete(await _storage.ResolveAsync("Tax", entry.File.StoredFileName));

        Assert.True((await service.SearchAsync(new FileQuery())).Single().Missing);
        var ex = await Assert.ThrowsAsync<FileRuleException>(() => service.PrepareForPreviewAsync(entry.File.Id));
        Assert.Contains("missing from the storage folder", ex.Message);
        Assert.Contains("copy the files back", ex.Message);
    }

    [Fact]
    public async Task CheckFiles_ReportsMissingAndChangedFiles()
    {
        var service = ServiceFor(UserRole.Manager);
        var good = await UploadAsync(service, "good.pdf", SampleFiles.Pdf("1"), Tax, "Good");
        var gone = await UploadAsync(service, "gone.pdf", SampleFiles.Pdf("2"), Tax, "Gone");
        var edited = await UploadAsync(service, "edited.pdf", SampleFiles.Pdf("3"), Others, "Edited");

        var clean = await service.VerifyAllAsync();
        Assert.True(clean.AllGood);
        Assert.Equal(3, clean.Checked);

        File.Delete(await _storage.ResolveAsync("Tax", gone.File.StoredFileName));
        File.AppendAllText(await _storage.ResolveAsync("Others", edited.File.StoredFileName), "extra");

        var report = await service.VerifyAllAsync();
        Assert.False(report.AllGood);
        Assert.Equal(new[] { "Gone" }, report.Missing);
        Assert.Equal(new[] { "Edited" }, report.Changed);
        Assert.NotNull(good);
    }

    [Fact]
    public async Task MovingTheStorageFolder_MakesFilesShowAsMissing_UntilTheyAreCopiedBack()
    {
        var service = ServiceFor(UserRole.Manager);
        var entry = await UploadAsync(service, "a.pdf", SampleFiles.Pdf(), Tax, "Statement");

        var oldRoot = _location.Root;
        _location.Root = Path.Combine(_dir, "elsewhere");
        Assert.True((await service.SearchAsync(new FileQuery())).Single().Missing);

        CopyDirectory(oldRoot, _location.Root);
        Assert.False((await service.SearchAsync(new FileQuery())).Single().Missing);
        Assert.True(File.Exists(await service.PrepareForPreviewAsync(entry.File.Id)));
    }

    private static void CopyDirectory(string from, string to)
    {
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    // ---- links to other records

    [Fact]
    public async Task DeletingALinkedCustomerOrSupplier_KeepsTheDocument_AndClearsTheLink()
    {
        var admin = TestAccess.Admin;
        var customer = await new CustomerRepository(_factory, admin).SaveAsync(new Customer { CompanyName = "ABC Manufacturing" });
        var supplier = await new SupplierRepository(_factory, admin).SaveAsync(new Supplier { CompanyName = "Cable Co" });
        var service = ServiceFor(UserRole.Administrator);
        var entry = await service.UploadAsync(new FileUploadRequest(Write("a.pdf", SampleFiles.Pdf()), "Linked", Tax,
            CustomerId: customer.Id, SupplierId: supplier.Id));
        Assert.Equal(customer.Id, entry.File.CustomerId);

        await new CustomerRepository(_factory, admin).DeleteAsync(customer.Id);
        await new SupplierRepository(_factory, admin).DeleteAsync(supplier.Id);

        var after = (await service.SearchAsync(new FileQuery())).Single();
        Assert.Equal("Linked", after.File.Name);
        Assert.Null(after.File.CustomerId);
        Assert.Null(after.File.SupplierId);
        Assert.False(after.Missing);
    }

    [Fact]
    public async Task ACategoryThatStillHoldsFilesCannotBeRemovedFromTheDatabase()
    {
        await UploadAsync(ServiceFor(UserRole.Staff), "a.pdf", SampleFiles.Pdf(), Tax);
        await using var db = await _factory.CreateDbContextAsync();
        await Assert.ThrowsAnyAsync<Exception>(async () =>
            await db.FileCategories.Where(c => c.Id == Tax).ExecuteDeleteAsync());
    }

    [Fact]
    public async Task TheStorageFolderComesFromTheSetting_OrTheDefault()
    {
        var settings = new SettingsRepository(_factory, TestAccess.Admin);
        var location = new SettingsStorageLocation(settings, Path.Combine(_dir, "default"));
        Assert.Equal(Path.Combine(_dir, "default"), await location.GetRootAsync());

        var s = await settings.GetAsync();
        s.DocumentStoragePath = Path.Combine(_dir, "custom");
        await settings.SaveAsync(s);
        Assert.Equal(Path.Combine(_dir, "custom"), await location.GetRootAsync());

        s.DocumentStoragePath = "  ";
        await settings.SaveAsync(s);
        Assert.Equal(Path.Combine(_dir, "default"), await location.GetRootAsync());
    }

    // ---- suppliers

    [Fact]
    public async Task Suppliers_AreViewedByAllRoles_ButManagedOnlyByAccountantsManagersAndAdministrators()
    {
        var repo = new SupplierRepository(_factory, TestAccess.As(UserRole.Accountant));
        var saved = await repo.SaveAsync(new Supplier { CompanyName = "  Cable Co  ", RegistrationNumber = "202601000123" });
        Assert.Equal("Cable Co", saved.CompanyName);
        Assert.Single(await repo.GetAllAsync());

        var staff = new SupplierRepository(_factory, TestAccess.As(UserRole.Staff));
        Assert.Single(await staff.GetAllAsync());
        await Assert.ThrowsAsync<PermissionDeniedException>(() => staff.SaveAsync(new Supplier { CompanyName = "x" }));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => staff.DeleteAsync(saved.Id));

        await Assert.ThrowsAsync<InvalidOperationException>(() => repo.SaveAsync(new Supplier { CompanyName = "   " }));
        await new SupplierRepository(_factory, TestAccess.As(UserRole.Manager)).DeleteAsync(saved.Id);
        Assert.Empty(await repo.GetAllAsync());
    }
}

public class DocumentPermissionMatrixTests
{
    [Theory]
    [InlineData(UserRole.Staff, Permission.ViewFiles, true)]
    [InlineData(UserRole.Staff, Permission.UploadFiles, true)]
    [InlineData(UserRole.Staff, Permission.ManageFiles, false)]
    [InlineData(UserRole.Staff, Permission.ViewProtectedFiles, false)]
    [InlineData(UserRole.Staff, Permission.ManageSuppliers, false)]
    [InlineData(UserRole.Accountant, Permission.ManageFiles, true)]
    [InlineData(UserRole.Accountant, Permission.ManageSuppliers, true)]
    [InlineData(UserRole.Accountant, Permission.ViewProtectedFiles, false)]
    [InlineData(UserRole.Manager, Permission.ViewProtectedFiles, true)]
    [InlineData(UserRole.Manager, Permission.ManageFiles, true)]
    [InlineData(UserRole.Manager, Permission.ManageFileCategories, false)]
    [InlineData(UserRole.Administrator, Permission.ManageFileCategories, true)]
    public void Matrix(UserRole role, Permission permission, bool expected) =>
        Assert.Equal(expected, RolePermissions.Has(role, permission));
}

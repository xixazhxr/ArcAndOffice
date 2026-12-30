using System.IO;
using System.Text;
using Microsoft.EntityFrameworkCore;
using ArcAndOffice.Data;
using ArcAndOffice.Models;
using ArcAndOffice.Security;

namespace ArcAndOffice.Files;

public enum FileSort { Newest, Oldest, NameAscending, NameDescending, Largest }

public sealed record FileQuery(string? Text = null, int? CategoryId = null, string? Extension = null,
    bool IncludeArchived = false, FileSort Sort = FileSort.Newest);

public sealed record FileUploadRequest(string SourcePath, string Name, int CategoryId, string? Description = null,
    int? CustomerId = null, int? SupplierId = null, int? QuotationId = null, int? BusinessDocumentId = null);

public sealed record FileDetailsUpdate(string Name, string? Description, int? CustomerId = null, int? SupplierId = null,
    int? QuotationId = null, int? BusinessDocumentId = null);

/// <summary>A file with what the screen needs next to it. <see cref="Missing"/> means the stored file is not on disk.</summary>
public sealed record FileEntry(CompanyFile File, string CategoryName, bool Missing);

public sealed record FileCheckReport(int Checked, IReadOnlyList<string> Missing, IReadOnlyList<string> Changed)
{
    public bool AllGood => Missing.Count == 0 && Changed.Count == 0;
}

/// <summary>Raised for things the user can fix (wrong file type, duplicate, missing file). The message is for them.</summary>
public sealed class FileRuleException : InvalidOperationException
{
    public FileRuleException(string message) : base(message) { }
}

public interface ICompanyFileService
{
    Task<string> GetStorageRootAsync();

    Task<List<FileCategory>> GetCategoriesAsync(bool includeArchived = false);
    Task<FileCategory> SaveCategoryAsync(FileCategory category);

    Task<List<FileEntry>> SearchAsync(FileQuery query);
    Task<FileEntry> UploadAsync(FileUploadRequest request);
    Task<FileEntry> UpdateAsync(int id, FileDetailsUpdate update);
    Task SetArchivedAsync(int id, bool archived);

    /// <summary>Copies the stored file to <paramref name="destinationPath"/> after checking it is intact.</summary>
    Task DownloadAsync(int id, string destinationPath);

    /// <summary>Makes a read-only copy in the temp folder for opening in the default program. Returns its path.</summary>
    Task<string> PrepareForPreviewAsync(int id);

    /// <summary>Deletes the temporary copies made for opening. Called at sign-out and exit, so confidential papers do not linger in Temp.</summary>
    void ClearPreviews();

    /// <summary>Re-reads every stored file and reports those that are missing or no longer match what was uploaded.</summary>
    Task<FileCheckReport> VerifyAllAsync();

    /// <summary>Copies stored files to a folder elsewhere. Returns how many were copied.</summary>
    Task<int> BackupFilesAsync(string targetDirectory);
}

public sealed class CompanyFileService : ICompanyFileService
{
    private readonly IDbContextFactory<AppDbContext> _factory;
    private readonly IFileStorage _storage;
    private readonly ICurrentUser _user;
    private readonly IAuditService _audit;
    private readonly TimeProvider _time;
    private readonly string _previewRoot;

    public CompanyFileService(IDbContextFactory<AppDbContext> factory, IFileStorage storage, ICurrentUser user,
        IAuditService audit, TimeProvider time, string? previewRoot = null)
    {
        _factory = factory;
        _storage = storage;
        _user = user;
        _audit = audit;
        _time = time;
        _previewRoot = previewRoot ?? Path.Combine(Path.GetTempPath(), "ArcAndOffice", "Documents");
    }

    public Task<string> GetStorageRootAsync()
    {
        _user.Require(Permission.ViewFiles);
        return _storage.GetRootAsync();
    }

    // ------------------------------------------------------------------ categories

    public async Task<List<FileCategory>> GetCategoriesAsync(bool includeArchived = false)
    {
        _user.Require(Permission.ViewFiles);
        await using var db = await _factory.CreateDbContextAsync();
        IQueryable<FileCategory> query = db.FileCategories.AsNoTracking();
        if (!includeArchived) query = query.Where(c => !c.IsArchived);
        if (!_user.Has(Permission.ViewProtectedFiles)) query = query.Where(c => !c.IsProtected);
        return await query.OrderBy(c => c.SortOrder).ThenBy(c => c.Name).ToListAsync();
    }

    public async Task<FileCategory> SaveCategoryAsync(FileCategory category)
    {
        _user.Require(Permission.ManageFileCategories);
        var name = category.Name?.Trim() ?? string.Empty;
        if (name.Length == 0) throw new FileRuleException("Enter a name for the category.");
        if (name.Length > 100) throw new FileRuleException("The category name is too long (100 characters at most).");

        await using var db = await _factory.CreateDbContextAsync();
        var lower = name.ToLowerInvariant();
        if (await db.FileCategories.AnyAsync(c => c.Id != category.Id && c.Name.ToLower() == lower))
            throw new FileRuleException($"There is already a category called '{name}'.");

        FileCategory saved;
        if (category.Id == 0)
        {
            saved = new FileCategory
            {
                Name = name,
                FolderName = await MakeFolderNameAsync(db, name),
                IsProtected = category.IsProtected,
                SortOrder = (await db.FileCategories.MaxAsync(c => (int?)c.SortOrder) ?? 0) + 1
            };
            db.FileCategories.Add(saved);
            await db.SaveChangesAsync();
            await _audit.LogAsync("Category created", $"'{name}'{(saved.IsProtected ? " (protected)" : "")}");
        }
        else
        {
            saved = await db.FileCategories.FirstOrDefaultAsync(c => c.Id == category.Id)
                    ?? throw new FileRuleException("That category no longer exists.");
            var changes = new List<string>();
            if (saved.Name != name) changes.Add($"renamed '{saved.Name}' to '{name}'");
            if (saved.IsProtected != category.IsProtected) changes.Add(category.IsProtected ? "now protected" : "no longer protected");
            if (saved.IsArchived != category.IsArchived) changes.Add(category.IsArchived ? "archived" : "restored");
            // The folder on disk keeps its original name, so renaming a category never moves any file.
            saved.Name = name;
            saved.IsProtected = category.IsProtected;
            saved.IsArchived = category.IsArchived;
            await db.SaveChangesAsync();
            if (changes.Count > 0) await _audit.LogAsync("Category changed", $"'{name}': {string.Join(", ", changes)}");
        }
        return saved;
    }

    /// <summary>A folder name of letters and digits only, made from the category name and unique among categories.</summary>
    private static async Task<string> MakeFolderNameAsync(AppDbContext db, string name)
    {
        var words = new string(name.Select(c => char.IsAsciiLetterOrDigit(c) ? c : ' ').ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var folder = string.Concat(words.Select(w => char.ToUpperInvariant(w[0]) + w[1..])).Truncate(40);
        if (folder.Length == 0) folder = "Category";

        var candidate = folder;
        for (var i = 2; await db.FileCategories.AnyAsync(c => c.FolderName.ToLower() == candidate.ToLower()); i++)
            candidate = folder + i;
        return candidate;
    }

    // ------------------------------------------------------------------ listing

    public async Task<List<FileEntry>> SearchAsync(FileQuery query)
    {
        _user.Require(Permission.ViewFiles);
        await using var db = await _factory.CreateDbContextAsync();

        IQueryable<CompanyFile> files = db.CompanyFiles.AsNoTracking().Include(f => f.Category);
        if (!_user.Has(Permission.ViewProtectedFiles)) files = files.Where(f => !f.Category!.IsProtected);
        if (!query.IncludeArchived) files = files.Where(f => !f.IsArchived);
        if (query.CategoryId is { } categoryId) files = files.Where(f => f.CategoryId == categoryId);
        if (!string.IsNullOrWhiteSpace(query.Extension))
        {
            var ext = query.Extension.ToLowerInvariant();
            files = ext == ".jpg" ? files.Where(f => f.Extension == ".jpg" || f.Extension == ".jpeg") : files.Where(f => f.Extension == ext);
        }
        if (!string.IsNullOrWhiteSpace(query.Text))
        {
            // Every word has to match somewhere, so "company tax 2026" finds "Company_Tax_2026.pdf" too.
            foreach (var word in query.Text.Split(new[] { ' ', '_', '-' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var w = EscapeLike(word);
                files = files.Where(f => EF.Functions.Like(f.Name, $"%{w}%", "\\") || EF.Functions.Like(f.OriginalFileName, $"%{w}%", "\\")
                                      || (f.Description != null && EF.Functions.Like(f.Description, $"%{w}%", "\\"))
                                      || EF.Functions.Like(f.UploadedByUsername, $"%{w}%", "\\"));
            }
        }

        files = query.Sort switch
        {
            FileSort.Oldest => files.OrderBy(f => f.UploadedUtc),
            FileSort.NameAscending => files.OrderBy(f => f.Name),
            FileSort.NameDescending => files.OrderByDescending(f => f.Name),
            FileSort.Largest => files.OrderByDescending(f => f.SizeBytes),
            _ => files.OrderByDescending(f => f.UploadedUtc)
        };

        var list = await files.ToListAsync();
        var root = await _storage.GetRootAsync();   // once, not once per file
        return list.Select(f => new FileEntry(f, f.Category!.Name, !Exists(root, f))).ToList();
    }

    private async Task<bool> ExistsAsync(CompanyFile file) => Exists(await _storage.GetRootAsync(), file);

    private bool Exists(string root, CompanyFile file)
    {
        try { return File.Exists(_storage.ResolveIn(root, file.Category!.FolderName, file.StoredFileName)); }
        catch (InvalidOperationException) { return false; }
    }

    // ------------------------------------------------------------------ uploading and editing

    public async Task<FileEntry> UploadAsync(FileUploadRequest request)
    {
        _user.Require(Permission.UploadFiles);
        var name = request.Name?.Trim() ?? string.Empty;
        if (name.Length == 0) throw new FileRuleException("Enter a name for the document.");
        if (name.Length > 200) throw new FileRuleException("The document name is too long (200 characters at most).");
        if (!File.Exists(request.SourcePath)) throw new FileRuleException("Choose the file to upload.");
        // Type and size first, so the person sees the list of allowed types before anything is copied.
        if (FileRules.CheckNameAndSize(request.SourcePath, new FileInfo(request.SourcePath).Length) is { } fileProblem)
            throw new FileRuleException(fileProblem);

        await using var db = await _factory.CreateDbContextAsync();
        var category = await db.FileCategories.FirstOrDefaultAsync(c => c.Id == request.CategoryId)
                       ?? throw new FileRuleException("Choose a category.");
        if (category.IsArchived) throw new FileRuleException($"The category '{category.Name}' is archived. Choose another.");
        RequireAccess(category);
        await RequireLinksExistAsync(db, request.CustomerId, request.SupplierId, request.QuotationId, request.BusinessDocumentId);

        var extension = FileRules.NormalizeExtension(request.SourcePath);
        StoredFileInfo stored;
        try
        {
            stored = await _storage.StoreAsync(request.SourcePath, category.FolderName, extension);
        }
        catch (InvalidOperationException ex)
        {
            throw new FileRuleException(ex.Message);   // wrong type, wrong content, too big
        }
        catch (IOException ex)
        {
            throw new FileRuleException($"The file could not be read: {ex.Message}");
        }

        // The same content in the same category is a duplicate, whatever it was called.
        var duplicate = await db.CompanyFiles.AsNoTracking()
            .FirstOrDefaultAsync(f => f.CategoryId == category.Id && f.Sha256 == stored.Sha256);
        if (duplicate is not null)
        {
            await _storage.DeleteAsync(category.FolderName, stored.StoredFileName);
            throw new FileRuleException($"This file is already in '{category.Name}' as '{duplicate.Name}'" +
                                        (duplicate.IsArchived ? " (archived; restore it instead)." : "."));
        }

        var file = new CompanyFile
        {
            Name = await UniqueNameAsync(db, category.Id, name, excludeId: 0),
            Description = Clean(request.Description),
            CategoryId = category.Id,
            OriginalFileName = Path.GetFileName(request.SourcePath).Truncate(260),
            StoredFileName = stored.StoredFileName,
            Extension = extension,
            SizeBytes = stored.SizeBytes,
            Sha256 = stored.Sha256,
            UploadedByUserId = _user.User?.Id,
            UploadedByUsername = _user.User?.Username ?? "(unknown)",
            UploadedUtc = _time.GetUtcNow().UtcDateTime,
            CustomerId = request.CustomerId,
            SupplierId = request.SupplierId,
            QuotationId = request.QuotationId,
            BusinessDocumentId = request.BusinessDocumentId
        };

        try
        {
            db.CompanyFiles.Add(file);
            await db.SaveChangesAsync();
        }
        catch
        {
            await _storage.DeleteAsync(category.FolderName, stored.StoredFileName);   // no orphan file without a record
            throw;
        }

        await _audit.LogAsync("Document uploaded", $"'{file.Name}' in '{category.Name}' ({FileRules.FormatSize(file.SizeBytes)})");
        return new FileEntry(file, category.Name, Missing: false);
    }

    public async Task<FileEntry> UpdateAsync(int id, FileDetailsUpdate update)
    {
        _user.Require(Permission.ManageFiles);
        var name = update.Name?.Trim() ?? string.Empty;
        if (name.Length == 0) throw new FileRuleException("Enter a name for the document.");
        if (name.Length > 200) throw new FileRuleException("The document name is too long (200 characters at most).");

        await using var db = await _factory.CreateDbContextAsync();
        var file = await db.CompanyFiles.Include(f => f.Category).FirstOrDefaultAsync(f => f.Id == id)
                   ?? throw new FileRuleException("That document no longer exists.");
        RequireAccess(file.Category!);
        await RequireLinksExistAsync(db, update.CustomerId, update.SupplierId, update.QuotationId, update.BusinessDocumentId);

        var oldName = file.Name;
        if (!string.Equals(oldName, name, StringComparison.Ordinal))
            file.Name = await UniqueNameAsync(db, file.CategoryId, name, excludeId: file.Id);
        file.Description = Clean(update.Description);
        file.CustomerId = update.CustomerId;
        file.SupplierId = update.SupplierId;
        file.QuotationId = update.QuotationId;
        file.BusinessDocumentId = update.BusinessDocumentId;
        await db.SaveChangesAsync();

        if (oldName != file.Name) await _audit.LogAsync("Document renamed", $"'{oldName}' to '{file.Name}'");
        return new FileEntry(file, file.Category!.Name, !await ExistsAsync(file));
    }

    public async Task SetArchivedAsync(int id, bool archived)
    {
        _user.Require(Permission.ManageFiles);
        await using var db = await _factory.CreateDbContextAsync();
        var file = await db.CompanyFiles.Include(f => f.Category).FirstOrDefaultAsync(f => f.Id == id)
                   ?? throw new FileRuleException("That document no longer exists.");
        RequireAccess(file.Category!);
        if (file.IsArchived == archived) return;

        // Restoring needs the category to be open again, so a file never reappears in a hidden folder.
        if (!archived && file.Category!.IsArchived)
            throw new FileRuleException($"The category '{file.Category.Name}' is archived. Restore the category first.");

        file.IsArchived = archived;
        if (!archived) file.Name = await UniqueNameAsync(db, file.CategoryId, file.Name, excludeId: file.Id);
        await db.SaveChangesAsync();
        await _audit.LogAsync(archived ? "Document archived" : "Document restored", $"'{file.Name}'");
    }

    // ------------------------------------------------------------------ reading

    public async Task DownloadAsync(int id, string destinationPath)
    {
        var (file, source) = await OpenVerifiedAsync(id);
        File.Copy(source, destinationPath, overwrite: true);
        await _audit.LogAsync("Document downloaded", $"'{file.Name}'");
    }

    public async Task<string> PrepareForPreviewAsync(int id)
    {
        var (file, source) = await OpenVerifiedAsync(id);

        var folder = Path.Combine(_previewRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var copy = Path.Combine(folder, SafeFileName(file.OriginalFileName, file.Extension));
        File.Copy(source, copy);
        File.SetAttributes(copy, FileAttributes.ReadOnly);
        await _audit.LogAsync("Document opened", $"'{file.Name}'");
        return copy;
    }

    /// <summary>Finds the file, checks the user may see it and that it is present and unchanged.</summary>
    private async Task<(CompanyFile File, string FullPath)> OpenVerifiedAsync(int id)
    {
        _user.Require(Permission.ViewFiles);
        await using var db = await _factory.CreateDbContextAsync();
        var file = await db.CompanyFiles.AsNoTracking().Include(f => f.Category).FirstOrDefaultAsync(f => f.Id == id)
                   ?? throw new FileRuleException("That document no longer exists.");
        RequireAccess(file.Category!);

        var path = await _storage.ResolveAsync(file.Category!.FolderName, file.StoredFileName);
        if (!File.Exists(path))
            throw new FileRuleException($"'{file.Name}' is missing from the storage folder ({Path.GetDirectoryName(path)}). " +
                                        "If the storage folder was moved, copy the files back.");
        if (await _storage.HashAsync(path) != file.Sha256)
        {
            await _audit.LogAsync("Document failed its check", $"'{file.Name}' no longer matches what was uploaded");
            throw new FileRuleException($"'{file.Name}' has changed since it was uploaded, so it was not opened. " +
                                        "Restore it from a backup, or ask an administrator.");
        }
        return (file, path);
    }

    // ------------------------------------------------------------------ maintenance

    public async Task<FileCheckReport> VerifyAllAsync()
    {
        _user.Require(Permission.ManageFiles);
        await using var db = await _factory.CreateDbContextAsync();
        var files = await db.CompanyFiles.AsNoTracking().Include(f => f.Category).ToListAsync();
        if (!_user.Has(Permission.ViewProtectedFiles)) files = files.Where(f => !f.Category!.IsProtected).ToList();

        var missing = new List<string>();
        var changed = new List<string>();
        var root = await _storage.GetRootAsync();
        foreach (var f in files)
        {
            var path = _storage.ResolveIn(root, f.Category!.FolderName, f.StoredFileName);
            if (!File.Exists(path)) missing.Add(f.Name);
            else if (await _storage.HashAsync(path) != f.Sha256) changed.Add(f.Name);
        }

        await _audit.LogAsync("Documents checked",
            $"{files.Count} checked, {missing.Count} missing, {changed.Count} changed");
        return new FileCheckReport(files.Count, missing, changed);
    }

    public async Task<int> BackupFilesAsync(string targetDirectory)
    {
        _user.Require(Permission.ManageSettings);
        int copied;
        try
        {
            copied = await _storage.BackupAsync(targetDirectory);
        }
        catch (InvalidOperationException ex)
        {
            throw new FileRuleException(ex.Message);
        }
        await _audit.LogAsync("Documents backed up", $"{copied} file(s) copied to {targetDirectory}");
        return copied;
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>Protected categories need their own permission, on top of the right to see documents at all.</summary>
    private void RequireAccess(FileCategory category)
    {
        _user.Require(Permission.ViewFiles);
        if (category.IsProtected) _user.Require(Permission.ViewProtectedFiles);
    }

    private static async Task RequireLinksExistAsync(AppDbContext db, int? customerId, int? supplierId, int? quotationId, int? documentId)
    {
        if (customerId is { } c && !await db.Customers.AnyAsync(x => x.Id == c)) throw new FileRuleException("The chosen customer no longer exists.");
        if (supplierId is { } s && !await db.Suppliers.AnyAsync(x => x.Id == s)) throw new FileRuleException("The chosen supplier no longer exists.");
        if (quotationId is { } q && !await db.Quotations.AnyAsync(x => x.Id == q)) throw new FileRuleException("The chosen quotation no longer exists.");
        if (documentId is { } d && !await db.Documents.AnyAsync(x => x.Id == d)) throw new FileRuleException("The chosen invoice no longer exists.");
    }

    /// <summary>"Report", then "Report (2)", "Report (3)"... so two documents in a category never share a name.</summary>
    private static async Task<string> UniqueNameAsync(AppDbContext db, int categoryId, string name, int excludeId)
    {
        var candidate = name;
        for (var i = 2; await db.CompanyFiles.AnyAsync(f => f.CategoryId == categoryId && f.Id != excludeId && f.Name == candidate); i++)
            candidate = $"{name} ({i})";
        return candidate;
    }

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim().Truncate(1000);

    /// <summary>Makes % and \ typed in the search box match themselves instead of acting as wildcards.</summary>
    private static string EscapeLike(string word) => word.Replace("\\", "\\\\").Replace("%", "\\%");

    public void ClearPreviews()
    {
        try
        {
            if (!Directory.Exists(_previewRoot)) return;
            foreach (var folder in Directory.GetDirectories(_previewRoot))
            {
                try
                {
                    foreach (var file in Directory.GetFiles(folder)) File.SetAttributes(file, FileAttributes.Normal);   // copies are read-only
                    Directory.Delete(folder, recursive: true);
                }
                catch (IOException) { }                     // still open in a viewer: removed next time
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>The uploaded file name with anything that is not allowed in a Windows file name removed.</summary>
    private static string SafeFileName(string original, string extension)
    {
        var name = Path.GetFileName(original);
        var cleaned = new StringBuilder();
        foreach (var c in name) if (Array.IndexOf(Path.GetInvalidFileNameChars(), c) < 0) cleaned.Append(c);
        var result = cleaned.ToString().Trim().TrimEnd('.');
        return result.Length == 0 ? "document" + extension : result;
    }
}

internal static class StringExtensions
{
    public static string Truncate(this string text, int max) => text.Length <= max ? text : text[..max];
}

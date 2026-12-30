using System.IO;
using System.Security.Cryptography;
using ArcAndOffice.Data.Repositories;

namespace ArcAndOffice.Files;

/// <summary>Where the files live. Separate from the storage code so a shared folder or NAS can be used later.</summary>
public interface IStorageLocation
{
    Task<string> GetRootAsync();
}

/// <summary>The folder from Company Settings, or <c>Files</c> inside the data folder if none is set.</summary>
public sealed class SettingsStorageLocation : IStorageLocation
{
    private readonly ISettingsRepository _settings;
    private readonly string _defaultRoot;

    public SettingsStorageLocation(ISettingsRepository settings, string defaultRoot)
    {
        _settings = settings;
        _defaultRoot = defaultRoot;
    }

    public async Task<string> GetRootAsync()
    {
        var configured = (await _settings.GetAsync()).DocumentStoragePath;
        return string.IsNullOrWhiteSpace(configured) ? _defaultRoot : configured.Trim();
    }
}

public sealed record StoredFileInfo(string StoredFileName, long SizeBytes, string Sha256);

public interface IFileStorage
{
    Task<string> GetRootAsync();

    /// <summary>Checks, copies and hashes a file into the category folder under a generated name.</summary>
    Task<StoredFileInfo> StoreAsync(string sourcePath, string categoryFolder, string extension);

    /// <summary>The full path of a stored file. Throws if the names would lead outside the storage folder.</summary>
    Task<string> ResolveAsync(string categoryFolder, string storedFileName);

    /// <summary>The same check against a root that is already known, so a loop over many files does not look the folder up each time.</summary>
    string ResolveIn(string root, string categoryFolder, string storedFileName);

    Task DeleteAsync(string categoryFolder, string storedFileName);

    Task<string> HashAsync(string fullPath);

    /// <summary>Copies files that the backup folder does not have yet. Returns how many were copied.</summary>
    Task<int> BackupAsync(string targetDirectory);
}

/// <summary>
/// Stores files on a local or network folder. Names on disk are generated (a GUID plus the extension), the
/// category folder name is validated, and every path is checked to stay inside the storage folder, so nothing
/// a user types can choose where a file goes.
/// </summary>
public sealed class LocalFileStorage : IFileStorage
{
    private readonly IStorageLocation _location;

    public LocalFileStorage(IStorageLocation location) => _location = location;

    public Task<string> GetRootAsync() => _location.GetRootAsync();

    public async Task<StoredFileInfo> StoreAsync(string sourcePath, string categoryFolder, string extension)
    {
        extension = extension.ToLowerInvariant();
        if (!FileRules.IsAllowedExtension(extension)) throw new InvalidOperationException($"'{extension}' files are not accepted.");

        var storedName = Guid.NewGuid().ToString("N") + extension;
        var finalPath = await ResolveAsync(categoryFolder, storedName);
        Directory.CreateDirectory(Path.GetDirectoryName(finalPath)!);
        var partPath = finalPath + ".part";

        try
        {
            await using var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
            if (FileRules.CheckNameAndSize(sourcePath, source.Length) is { } sizeProblem) throw new InvalidOperationException(sizeProblem);
            if (FileRules.CheckContent(source, extension) is { } contentProblem) throw new InvalidOperationException(contentProblem);
            source.Position = 0;

            using var sha = SHA256.Create();
            long total = 0;
            await using (var target = new FileStream(partPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                int n;
                while ((n = await source.ReadAsync(buffer)) > 0)
                {
                    total += n;
                    if (total > FileRules.MaxBytes)   // the file grew while it was being copied
                        throw new InvalidOperationException($"The file is larger than the {FileRules.FormatSize(FileRules.MaxBytes)} limit.");
                    sha.TransformBlock(buffer, 0, n, null, 0);
                    await target.WriteAsync(buffer.AsMemory(0, n));
                }
                sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            }

            File.Move(partPath, finalPath);   // GUID names do not collide; this never overwrites
            return new StoredFileInfo(storedName, total, Convert.ToHexString(sha.Hash!).ToLowerInvariant());
        }
        catch
        {
            TryDelete(partPath);
            throw;
        }
    }

    public async Task<string> ResolveAsync(string categoryFolder, string storedFileName) =>
        ResolveIn(await _location.GetRootAsync(), categoryFolder, storedFileName);

    public string ResolveIn(string rootFolder, string categoryFolder, string storedFileName)
    {
        RequirePlainName(categoryFolder, "folder");
        RequirePlainName(storedFileName, "file");

        var root = Path.GetFullPath(rootFolder);
        var full = Path.GetFullPath(Path.Combine(root, categoryFolder, storedFileName));
        var prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("That path is outside the document storage folder.");
        return full;
    }

    public async Task DeleteAsync(string categoryFolder, string storedFileName) =>
        TryDelete(await ResolveAsync(categoryFolder, storedFileName));

    public async Task<string> HashAsync(string fullPath)
    {
        await using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 81920, useAsync: true);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream)).ToLowerInvariant();
    }

    public async Task<int> BackupAsync(string targetDirectory)
    {
        var root = Path.GetFullPath(await _location.GetRootAsync());
        if (!Directory.Exists(root)) return 0;

        var target = Path.GetFullPath(targetDirectory);
        var rootPrefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        if ((target + Path.DirectorySeparatorChar).StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Choose a backup folder outside the document storage folder.");

        var copied = 0;
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            if (file.EndsWith(".part", StringComparison.OrdinalIgnoreCase)) continue;
            var destination = Path.Combine(target, Path.GetRelativePath(root, file));
            // Stored files never change (names are unique), so a copy of the same size is already a good copy.
            if (File.Exists(destination) && new FileInfo(destination).Length == new FileInfo(file).Length) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination, overwrite: true);
            copied++;
        }
        return copied;
    }

    private static void RequirePlainName(string name, string what)
    {
        if (string.IsNullOrWhiteSpace(name) || name != Path.GetFileName(name) || name is "." or ".."
            || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidOperationException($"Not a valid {what} name.");
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

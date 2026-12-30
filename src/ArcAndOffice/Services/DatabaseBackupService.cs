using System.IO;
using System.Reflection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Migrations;
using ArcAndOffice.Data;
using ArcAndOffice.Security;
using Serilog;

namespace ArcAndOffice.Services;

/// <summary>What a backup file holds, for the "are you sure?" question before a restore.</summary>
public sealed record BackupContents(int Quotations, int Documents, int Customers, int Suppliers, int Users, int Files, string LastMigration);

/// <summary>The result of checking a backup file. When <see cref="Ok"/> is false, <see cref="Message"/> says why in plain words.</summary>
public sealed record BackupCheck(bool Ok, string Message, BackupContents? Contents = null);

/// <summary>What a finished restore did, so the person can be told.</summary>
public sealed record RestoreOutcome(string SourceName, string? SafetyBackupPath);

public interface IDatabaseBackupService
{
    /// <summary>Folder holding the automatic daily backups.</summary>
    string BackupDirectory { get; }

    /// <summary>Makes today's automatic backup if there isn't one yet, and prunes old ones. Returns the new file, or null.</summary>
    string? RunDailyBackup();

    /// <summary>Writes a consistent copy of the database to <paramref name="destinationPath"/>.</summary>
    void BackupTo(string destinationPath);

    /// <summary>
    /// Opens a copy of the file and checks it is intact, is an ArcAndOffice database, and was not made by a newer version.
    /// Never changes the file.
    /// </summary>
    BackupCheck Verify(string path);

    /// <summary>True when a restore has been staged and will be applied the next time the app starts.</summary>
    bool HasPendingRestore { get; }

    /// <summary>
    /// Checks the file and stages it to replace the database at the next start. Needs permission to change settings.
    /// Throws <see cref="InvalidOperationException"/> with a plain-words reason if the file cannot be used.
    /// </summary>
    BackupContents StageRestore(string path);

    /// <summary>Forgets a staged restore.</summary>
    void CancelPendingRestore();

    /// <summary>
    /// Applies a staged restore. Must run before anything opens the database. First saves the current data as a
    /// "before-restore" backup. Returns null if nothing was staged.
    /// </summary>
    RestoreOutcome? ApplyPendingRestore();
}

/// <summary>
/// Copies the SQLite database with SQLite's online backup API, which produces a consistent copy even while the
/// app has the database open (a plain file copy can catch it half-written). Every automatic backup is checked
/// straight after it is made, because a backup that cannot be restored is worse than none.
/// </summary>
public class DatabaseBackupService : IDatabaseBackupService
{
    private const string FilePrefix = "quotations-";
    private static readonly byte[] SqliteHeader = "SQLite format 3\0"u8.ToArray();
    private static readonly string[] RequiredTables = { "Quotations", "Documents", "CompanySettings", "__EFMigrationsHistory" };

    private readonly string _databasePath;
    private readonly int _keep;
    private readonly ICurrentUser? _user;
    private readonly Lazy<HashSet<string>> _knownMigrations = new(() => typeof(AppDbContext).Assembly.GetTypes()
        .Select(t => t.GetCustomAttribute<MigrationAttribute>()?.Id)
        .OfType<string>()
        .ToHashSet(StringComparer.Ordinal));

    public DatabaseBackupService(string databasePath, string backupDirectory, int keep = 14, ICurrentUser? user = null)
    {
        _databasePath = databasePath;
        BackupDirectory = backupDirectory;
        _keep = Math.Max(1, keep);
        _user = user;
    }

    public string BackupDirectory { get; }

    private string PendingPath => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(_databasePath))!, "restore-pending.db");
    private string PendingNotePath => Path.ChangeExtension(PendingPath, ".txt");

    public bool HasPendingRestore => File.Exists(PendingPath);

    // ------------------------------------------------------------------ backing up

    public string? RunDailyBackup()
    {
        if (!File.Exists(_databasePath)) return null; // first run: nothing to protect yet

        Directory.CreateDirectory(BackupDirectory);
        var target = Path.Combine(BackupDirectory, $"{FilePrefix}{DateTime.Today:yyyy-MM-dd}.db");
        string? created = null;
        if (!File.Exists(target))
        {
            BackupTo(target);
            var check = Verify(target);
            if (!check.Ok)
            {
                File.Delete(target);   // a bad backup would be mistaken for a good one, so do not keep it
                throw new IOException($"The new backup failed its check and was removed. {check.Message}");
            }
            Log.Information("Daily backup made and checked: {File}", Path.GetFileName(target));
            created = target;
        }

        // File names sort by date, so keep the newest N.
        foreach (var old in Directory.GetFiles(BackupDirectory, $"{FilePrefix}*.db")
                     .OrderByDescending(Path.GetFileName, StringComparer.Ordinal)
                     .Skip(_keep))
        {
            File.Delete(old);
        }
        PruneSafetyBackups();
        return created;
    }

    /// <summary>The "before-restore" and "before-upgrade" copies are kept for a while, but only the newest few of each.</summary>
    private void PruneSafetyBackups()
    {
        foreach (var prefix in new[] { "before-restore-", "before-upgrade-" })
            foreach (var old in Directory.GetFiles(BackupDirectory, $"{prefix}*.db")
                         .OrderByDescending(Path.GetFileName, StringComparer.Ordinal)
                         .Skip(SafetyBackupsKept))
                DeleteQuietly(old);
    }

    public const int SafetyBackupsKept = 5;

    public void BackupTo(string destinationPath)
    {
        if (!File.Exists(_databasePath))
            throw new FileNotFoundException("There is no database to back up yet.", _databasePath);
        CopyDatabase(_databasePath, destinationPath);
    }

    /// <summary>Copies a SQLite database with the online backup API. A temporary file is used so a failure leaves nothing half-written.</summary>
    private static void CopyDatabase(string sourcePath, string destinationPath)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(destinationPath))!;
        Directory.CreateDirectory(directory);

        var temp = Path.Combine(directory, $".{Path.GetFileName(destinationPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var source = new SqliteConnection($"Data Source={sourcePath};Mode=ReadOnly;Pooling=False"))
            using (var destination = new SqliteConnection($"Data Source={temp};Pooling=False"))
            {
                source.Open();
                destination.Open();
                source.BackupDatabase(destination);
            }
            File.Move(temp, destinationPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    // ------------------------------------------------------------------ checking

    public BackupCheck Verify(string path)
    {
        if (!File.Exists(path)) return new(false, "That file does not exist.");
        if (new FileInfo(path).Length == 0) return new(false, "That file is empty.");

        try
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                var header = new byte[SqliteHeader.Length];
                if (stream.Read(header, 0, header.Length) < header.Length || !header.AsSpan().SequenceEqual(SqliteHeader))
                    return new(false, "That is not a database file, so it is not an ArcAndOffice backup.");
            }
        }
        catch (IOException ex)
        {
            return new(false, $"The file could not be read: {ex.Message}");
        }

        // Work on a copy, so checking can never change or lock the person's backup.
        var temp = Path.Combine(Path.GetTempPath(), $"arcandoffice-verify-{Guid.NewGuid():N}.db");
        try
        {
            File.Copy(path, temp);
            foreach (var extra in new[] { "-wal", "-shm" })   // a backup that was copied while open may have these beside it
                if (File.Exists(path + extra)) File.Copy(path + extra, temp + extra);

            using var connection = new SqliteConnection($"Data Source={temp};Pooling=False");
            connection.Open();

            var integrity = Scalar(connection, "PRAGMA integrity_check") as string;
            if (integrity != "ok")
                return new(false, $"The file is damaged and cannot be trusted ({Shorten(integrity)}).");

            var tables = Column(connection, "SELECT name FROM sqlite_master WHERE type = 'table'").ToHashSet(StringComparer.OrdinalIgnoreCase);
            var missing = RequiredTables.Where(t => !tables.Contains(t)).ToList();
            if (missing.Count > 0)
                return new(false, "This is a database, but not an ArcAndOffice one (it has no " + missing[0] + " table).");

            var applied = Column(connection, "SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId").ToList();
            var unknown = applied.Where(id => !_knownMigrations.Value.Contains(id)).ToList();
            if (unknown.Count > 0)
                return new(false, "This backup was made by a newer version of ArcAndOffice. Update the app first, then restore it.");

            int Count(string table) => tables.Contains(table) ? Convert.ToInt32(Scalar(connection, $"SELECT COUNT(*) FROM \"{table}\"")) : 0;
            var contents = new BackupContents(Count("Quotations"), Count("Documents"), Count("Customers"), Count("Suppliers"),
                Count("Users"), Count("CompanyFiles"), applied.LastOrDefault() ?? "(none)");
            return new(true, "The backup is intact.", contents);
        }
        catch (SqliteException ex)
        {
            return new(false, $"The file could not be read as a database ({Shorten(ex.Message)}).");
        }
        catch (IOException ex)
        {
            return new(false, $"The file could not be read: {ex.Message}");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            foreach (var f in new[] { temp, temp + "-wal", temp + "-shm" })
                try { if (File.Exists(f)) File.Delete(f); } catch (IOException) { }
        }
    }

    private static object? Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    private static IEnumerable<string> Column(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        var values = new List<string>();
        while (reader.Read()) values.Add(reader.GetString(0));
        return values;
    }

    private static string Shorten(string? text) =>
        string.IsNullOrWhiteSpace(text) ? "no details" : (text.Length > 90 ? text[..90] + "…" : text).Replace('\n', ' ');

    // ------------------------------------------------------------------ restoring

    public BackupContents StageRestore(string path)
    {
        _user?.Require(Permission.ManageSettings);

        var check = Verify(path);
        if (!check.Ok) throw new InvalidOperationException(check.Message);

        CopyDatabase(path, PendingPath);   // a normalised, self-contained copy, kept beside the live database
        File.WriteAllText(PendingNotePath, Path.GetFileName(path));
        Log.Information("A restore from {File} was staged and will be applied at the next start", Path.GetFileName(path));
        return check.Contents!;
    }

    public void CancelPendingRestore()
    {
        _user?.Require(Permission.ManageSettings);
        DeleteQuietly(PendingPath);
        DeleteQuietly(PendingNotePath);
    }

    public RestoreOutcome? ApplyPendingRestore()
    {
        if (!File.Exists(PendingPath)) return null;

        var source = File.Exists(PendingNotePath) ? File.ReadAllText(PendingNotePath).Trim() : "a backup";

        // Checked once more: it has been sitting in the folder since it was staged.
        var check = Verify(PendingPath);
        if (!check.Ok)
        {
            DeleteQuietly(PendingPath);
            DeleteQuietly(PendingNotePath);
            throw new IOException($"The staged backup failed its final check, so nothing was changed. {check.Message}");
        }

        string? safety = null;
        if (File.Exists(_databasePath))
        {
            Directory.CreateDirectory(BackupDirectory);
            safety = Path.Combine(BackupDirectory, $"before-restore-{DateTime.Now:yyyyMMdd-HHmmss}.db");
            BackupTo(safety);   // the data that is about to be replaced, kept so the restore can itself be undone
        }

        // Leftover journal files from the old database must not be applied to the restored one.
        DeleteQuietly(_databasePath + "-wal");
        DeleteQuietly(_databasePath + "-shm");
        File.Move(PendingPath, _databasePath, overwrite: true);
        DeleteQuietly(PendingNotePath);

        Log.Information("The database was restored from {Source}. The previous data was saved as {Safety}", source, safety);
        return new RestoreOutcome(source, safety);
    }

    private static void DeleteQuietly(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

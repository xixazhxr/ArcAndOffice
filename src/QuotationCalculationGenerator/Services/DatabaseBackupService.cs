using System.IO;
using Microsoft.Data.Sqlite;

namespace QuotationCalculationGenerator.Services;

public interface IDatabaseBackupService
{
    /// <summary>Folder holding the automatic daily backups.</summary>
    string BackupDirectory { get; }

    /// <summary>Makes today's automatic backup if there isn't one yet, and prunes old ones. Returns the new file, or null.</summary>
    string? RunDailyBackup();

    /// <summary>Writes a consistent copy of the database to <paramref name="destinationPath"/>.</summary>
    void BackupTo(string destinationPath);
}

/// <summary>
/// Copies the SQLite database with SQLite's online backup API, which produces a consistent copy even while the
/// app has the database open (a plain file copy can catch it half-written).
/// </summary>
public class DatabaseBackupService : IDatabaseBackupService
{
    private const string FilePrefix = "quotations-";
    private readonly string _databasePath;
    private readonly int _keep;

    public DatabaseBackupService(string databasePath, string backupDirectory, int keep = 14)
    {
        _databasePath = databasePath;
        BackupDirectory = backupDirectory;
        _keep = Math.Max(1, keep);
    }

    public string BackupDirectory { get; }

    public string? RunDailyBackup()
    {
        if (!File.Exists(_databasePath)) return null; // first run: nothing to protect yet

        Directory.CreateDirectory(BackupDirectory);
        var target = Path.Combine(BackupDirectory, $"{FilePrefix}{DateTime.Today:yyyy-MM-dd}.db");
        string? created = null;
        if (!File.Exists(target))
        {
            BackupTo(target);
            created = target;
        }

        // File names sort by date, so keep the newest N.
        foreach (var old in Directory.GetFiles(BackupDirectory, $"{FilePrefix}*.db")
                     .OrderByDescending(Path.GetFileName, StringComparer.Ordinal)
                     .Skip(_keep))
        {
            File.Delete(old);
        }
        return created;
    }

    public void BackupTo(string destinationPath)
    {
        if (!File.Exists(_databasePath))
            throw new FileNotFoundException("There is no database to back up yet.", _databasePath);

        var directory = Path.GetDirectoryName(Path.GetFullPath(destinationPath))!;
        Directory.CreateDirectory(directory);

        // Write to a temporary file first so a failed backup never leaves a half-written file behind.
        var temp = Path.Combine(directory, $".{Path.GetFileName(destinationPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var source = new SqliteConnection($"Data Source={_databasePath};Mode=ReadOnly;Pooling=False"))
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
}

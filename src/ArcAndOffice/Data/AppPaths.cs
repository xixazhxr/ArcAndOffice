using System.IO;

namespace ArcAndOffice.Data;

public static class AppPaths
{
    /// <summary>Set this environment variable to keep the data somewhere else (e.g. a test copy).</summary>
    public const string DataDirectoryVariable = "ARCANDOFFICE_DATA_DIR";

    public static string DataDirectory
    {
        get
        {
            var overridden = Environment.GetEnvironmentVariable(DataDirectoryVariable);
            if (!string.IsNullOrWhiteSpace(overridden))
            {
                Directory.CreateDirectory(overridden);
                return overridden;
            }

            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var dir = Path.Combine(localAppData, "ArcAndOffice");
            var legacyDir = Path.Combine(localAppData, LegacyDataFolderName);
            if (!Directory.Exists(dir) && Directory.Exists(legacyDir) && !TryMove(legacyDir, dir))
                return legacyDir;
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    /// <summary>The app was called "Quotation Calculation Generator" before; its data lived under this folder name.</summary>
    private const string LegacyDataFolderName = "QuotationCalculationGenerator";

    /// <summary>
    /// One-time upgrade from the old app name: moves the data folder so the database and backups carry over.
    /// If the move fails (e.g. the old app is still running), the caller keeps using the old folder rather
    /// than starting on an empty database.
    /// </summary>
    private static bool TryMove(string from, string to)
    {
        try
        {
            Directory.Move(from, to);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static string DatabasePath => Path.Combine(DataDirectory, "quotations.db");

    public static string BackupDirectory => Path.Combine(DataDirectory, "Backups");

    public static string ConnectionString => $"Data Source={DatabasePath}";
}

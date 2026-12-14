using System.IO;

namespace QuotationCalculationGenerator.Data;

public static class AppPaths
{
    /// <summary>Set this environment variable to keep the data somewhere else (e.g. a test copy).</summary>
    public const string DataDirectoryVariable = "QCG_DATA_DIR";

    public static string DataDirectory
    {
        get
        {
            var overridden = Environment.GetEnvironmentVariable(DataDirectoryVariable);
            var dir = !string.IsNullOrWhiteSpace(overridden)
                ? overridden
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "QuotationCalculationGenerator");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string DatabasePath => Path.Combine(DataDirectory, "quotations.db");

    public static string BackupDirectory => Path.Combine(DataDirectory, "Backups");

    public static string ConnectionString => $"Data Source={DatabasePath}";
}

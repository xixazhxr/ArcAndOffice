using System.IO;

namespace QuotationCalculationGenerator.Data;

public static class AppPaths
{
    public static string DataDirectory
    {
        get
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "QuotationCalculationGenerator");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string DatabasePath => Path.Combine(DataDirectory, "quotations.db");

    public static string ConnectionString => $"Data Source={DatabasePath}";
}

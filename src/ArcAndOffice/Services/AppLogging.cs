using System.IO;
using Serilog;
using Serilog.Core;
using ArcAndOffice.Data;

namespace ArcAndOffice.Services;

/// <summary>
/// The application log: one file per day in the <c>Logs</c> folder of the data folder, the last 14 kept.
/// It records start-up, database upgrades, backups and every unexpected error with its details, so a problem can be
/// diagnosed afterwards. Passwords and password hashes are never written to it. It can contain names and file paths
/// that appear in error messages, so look through a log before sending it to anyone.
/// </summary>
public static class AppLogging
{
    public const int DaysKept = 14;

    public static string LogDirectory => Path.Combine(AppPaths.DataDirectory, "Logs");

    /// <summary>Makes the logger for a folder. Separate from <see cref="Initialize"/> so tests can use their own folder.</summary>
    public static Logger CreateLogger(string directory) => new LoggerConfiguration()
        .MinimumLevel.Information()
        .WriteTo.File(Path.Combine(directory, "arcandoffice-.log"),
            rollingInterval: RollingInterval.Day,
            retainedFileCountLimit: DaysKept,
            shared: true,   // a second copy of the app (or a viewer) may have the file open
            outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
        .CreateLogger();

    /// <summary>Starts the application-wide log. If the folder cannot be written the app still runs, without a log.</summary>
    public static void Initialize()
    {
        try
        {
            Log.Logger = CreateLogger(LogDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Logger = Logger.None;
        }
    }

    public static void Close() => Log.CloseAndFlush();
}

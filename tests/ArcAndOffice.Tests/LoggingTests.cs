using System.IO;
using Serilog;
using ArcAndOffice.Services;

namespace ArcAndOffice.Tests;

public sealed class LoggingTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "arcandoffice-log-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void TheLog_RecordsMessagesAndFullExceptions_InADailyFile()
    {
        using (var logger = AppLogging.CreateLogger(_dir))
        {
            logger.Information("Backup made: {File}", "quotations-2026-12-30.db");
            try { throw new InvalidOperationException("the disk is full"); }
            catch (Exception ex) { logger.Error(ex, "Unexpected error shown to the user"); }
        }

        var file = Assert.Single(Directory.GetFiles(_dir));
        Assert.Matches(@"arcandoffice-\d{8}\.log$", file);
        var text = File.ReadAllText(file);
        Assert.Contains("[INF] Backup made: quotations-2026-12-30.db", text);
        Assert.Contains("[ERR] Unexpected error shown to the user", text);
        Assert.Contains("InvalidOperationException: the disk is full", text);
        Assert.Contains("LoggingTests.TheLog_RecordsMessagesAndFullExceptions", text);   // the stack trace
    }

    [Fact]
    public void TheLog_CanBeReadWhileTheAppHasItOpen()
    {
        using var logger = AppLogging.CreateLogger(_dir);
        logger.Information("first");
        var file = Directory.GetFiles(_dir).Single();

        using var reader = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);   // a viewer opened it
        logger.Information("second");   // must not throw

        Assert.True(reader.Length > 0);
    }

    [Fact]
    public void LogLevel_IsInformation_SoDebugNoiseIsNotKept()
    {
        using (var logger = AppLogging.CreateLogger(_dir))
        {
            logger.Debug("chatter");
            logger.Warning("something odd");
        }
        var text = File.ReadAllText(Directory.GetFiles(_dir).Single());
        Assert.DoesNotContain("chatter", text);
        Assert.Contains("something odd", text);
    }

    [Fact]
    public void ARetentionLimitOfTwoWeeksIsConfigured() => Assert.Equal(14, AppLogging.DaysKept);
}

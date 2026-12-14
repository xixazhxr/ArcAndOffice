using System.IO;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using QuotationCalculationGenerator.Data;
using QuotationCalculationGenerator.Services;

namespace QuotationCalculationGenerator.Tests;

public sealed class BackupTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "qcg-backup-tests", Guid.NewGuid().ToString("N"));
    private string DbPath => Path.Combine(_dir, "quotations.db");
    private string BackupDir => Path.Combine(_dir, "Backups");

    private static IDbContextFactory<AppDbContext> Factory(string path) =>
        new PooledDbContextFactory<AppDbContext>(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={path};Pooling=False").Options);

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_dir);
        await new DbInitializer(Factory(DbPath), new CalculationService()).InitializeAsync();
    }

    public Task DisposeAsync()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Backup_IsAReadableCopyWithTheSameData()
    {
        var target = Path.Combine(_dir, "manual.db");
        // Keep a connection open, as the running app would.
        await using var live = await Factory(DbPath).CreateDbContextAsync();
        await live.Database.OpenConnectionAsync();

        new DatabaseBackupService(DbPath, BackupDir).BackupTo(target);

        await using var copy = await Factory(target).CreateDbContextAsync();
        Assert.Equal(await live.Quotations.CountAsync(), await copy.Quotations.CountAsync());
        Assert.Equal(await live.QuotationItems.SumAsync(i => (double)i.LineTotal), await copy.QuotationItems.SumAsync(i => (double)i.LineTotal));
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
    }

    [Fact]
    public void DailyBackup_RunsOncePerDay()
    {
        var service = new DatabaseBackupService(DbPath, BackupDir);
        var first = service.RunDailyBackup();
        Assert.NotNull(first);
        Assert.True(File.Exists(first));
        Assert.Null(service.RunDailyBackup());
        Assert.Single(Directory.GetFiles(BackupDir, "*.db"));
    }

    [Fact]
    public void DailyBackup_KeepsOnlyTheNewest()
    {
        Directory.CreateDirectory(BackupDir);
        for (var d = 1; d <= 5; d++)
            File.WriteAllText(Path.Combine(BackupDir, $"quotations-2020-01-0{d}.db"), "old");
        File.WriteAllText(Path.Combine(BackupDir, "my-own-copy.db"), "not ours"); // never touched

        new DatabaseBackupService(DbPath, BackupDir, keep: 3).RunDailyBackup();

        var kept = Directory.GetFiles(BackupDir, "quotations-*.db").Select(Path.GetFileName).OrderBy(n => n).ToList();
        Assert.Equal(new[] { "quotations-2020-01-04.db", "quotations-2020-01-05.db", $"quotations-{DateTime.Today:yyyy-MM-dd}.db" }, kept);
        Assert.True(File.Exists(Path.Combine(BackupDir, "my-own-copy.db")));
    }

    [Fact]
    public void DailyBackup_DoesNothingBeforeTheDatabaseExists()
    {
        var service = new DatabaseBackupService(Path.Combine(_dir, "missing.db"), BackupDir);
        Assert.Null(service.RunDailyBackup());
        Assert.False(Directory.Exists(BackupDir));
    }
}

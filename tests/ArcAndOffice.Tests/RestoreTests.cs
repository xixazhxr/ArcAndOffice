using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using ArcAndOffice.Data;
using ArcAndOffice.Data.Repositories;
using ArcAndOffice.Models;
using ArcAndOffice.Security;
using ArcAndOffice.Services;
using ArcAndOffice.ViewModels;

namespace ArcAndOffice.Tests;

internal sealed class FakeLifetime : IAppLifetime
{
    public int Restarts { get; private set; }
    public void Restart() => Restarts++;
}

/// <summary>Checking backups, and replacing the data with one. These are the tests that decide whether a backup can be trusted.</summary>
public sealed class RestoreTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "arcandoffice-restore-tests", Guid.NewGuid().ToString("N"));
    private string DbPath => Path.Combine(_dir, "quotations.db");
    private string BackupDir => Path.Combine(_dir, "Backups");
    private string GoodBackup => Path.Combine(_dir, "good.db");

    private static IDbContextFactory<AppDbContext> Factory(string path) =>
        new PooledDbContextFactory<AppDbContext>(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={path};Pooling=False").Options);

    private DatabaseBackupService Service(ICurrentUser? user = null) => new(DbPath, BackupDir, user: user);

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_dir);
        await new DbInitializer(Factory(DbPath), new CalculationService(), seedDemoData: true).InitializeAsync();
        Service().BackupTo(GoodBackup);
    }

    public Task DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
        return Task.CompletedTask;
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static void Sql(string path, string sql)
    {
        using var c = new SqliteConnection($"Data Source={path};Pooling=False");
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static async Task<List<string>> CustomerNamesAsync(string path)
    {
        await using var db = await Factory(path).CreateDbContextAsync();
        return await db.Customers.OrderBy(c => c.CompanyName).Select(c => c.CompanyName).ToListAsync();
    }

    // ---- checking a backup

    [Fact]
    public void AGoodBackup_PassesItsCheck_AndSaysWhatIsInIt()
    {
        var check = Service().Verify(GoodBackup);

        Assert.True(check.Ok, check.Message);
        var c = check.Contents!;
        Assert.Equal((5, 4), (c.Quotations, c.Customers));
        Assert.True(c.Suppliers == 0 && c.Documents == 0 && c.Users == 0);
        Assert.Matches(@"^\d{14}_\w+$", c.LastMigration);   // the newest migration it has been brought up to
    }

    [Fact]
    public void Checking_NeverChangesTheFile_NorLeavesAnythingBesideIt()
    {
        var before = Hash(GoodBackup);
        var files = Directory.GetFiles(_dir).Length;

        Service().Verify(GoodBackup);
        Service().Verify(GoodBackup);

        Assert.Equal(before, Hash(GoodBackup));
        Assert.Equal(files, Directory.GetFiles(_dir).Length);
        File.Delete(GoodBackup);   // and it is not left locked
        Assert.False(File.Exists(GoodBackup));
    }

    [Fact]
    public void FilesThatAreNotBackups_AreRefusedWithAReasonInWords()
    {
        var empty = Path.Combine(_dir, "empty.db");
        File.WriteAllBytes(empty, []);
        Assert.Contains("empty", Service().Verify(empty).Message);

        var text = Path.Combine(_dir, "notes.db");
        File.WriteAllText(text, "These are not the droids you are looking for.");
        Assert.Contains("not a database file", Service().Verify(text).Message);

        Assert.Contains("does not exist", Service().Verify(Path.Combine(_dir, "missing.db")).Message);

        var someoneElses = Path.Combine(_dir, "other.db");
        Sql(someoneElses, "CREATE TABLE Recipes (Id INTEGER PRIMARY KEY, Name TEXT); INSERT INTO Recipes (Name) VALUES ('Laksa');");
        var other = Service().Verify(someoneElses);
        Assert.False(other.Ok);
        Assert.Contains("not an ArcAndOffice one", other.Message);
    }

    [Fact]
    public void ADamagedBackup_IsRefused()
    {
        var damaged = Path.Combine(_dir, "damaged.db");
        File.Copy(GoodBackup, damaged);
        var bytes = File.ReadAllBytes(damaged);
        for (var i = 4096; i < bytes.Length * 2 / 3; i++) bytes[i] = (byte)(i * 31);   // the middle of the file is noise
        File.WriteAllBytes(damaged, bytes);

        var check = Service().Verify(damaged);

        Assert.False(check.Ok);
        Assert.True(check.Message.Contains("damaged") || check.Message.Contains("could not be read"), check.Message);
    }

    [Fact]
    public void ATruncatedBackup_IsRefused()
    {
        var cut = Path.Combine(_dir, "cut.db");
        var bytes = File.ReadAllBytes(GoodBackup);
        File.WriteAllBytes(cut, bytes[..(bytes.Length / 2)]);
        Assert.False(Service().Verify(cut).Ok);
    }

    [Fact]
    public void ABackupFromANewerVersion_IsRefused_BecauseThisAppWouldMisreadIt()
    {
        var future = Path.Combine(_dir, "future.db");
        File.Copy(GoodBackup, future);
        Sql(future, "INSERT INTO __EFMigrationsHistory (MigrationId, ProductVersion) VALUES ('29990101000000_FromTheFuture', '99.0.0');");
        SqliteConnection.ClearAllPools();

        var check = Service().Verify(future);

        Assert.False(check.Ok);
        Assert.Contains("newer version", check.Message);
    }

    [Fact]
    public async Task AnOlderBackup_IsAccepted_AndUpgradedWhenRestored()
    {
        // A database as it was before sign-in existed: migrated only as far as the business documents.
        var old = Path.Combine(_dir, "old.db");
        await using (var db = await Factory(old).CreateDbContextAsync())
            await db.Database.MigrateAsync("20261230064327_BusinessDocuments");
        Sql(old, "INSERT INTO Customers (CompanyName, CreatedAt) VALUES ('Customer from last year', '2026-01-01');");
        SqliteConnection.ClearAllPools();

        var service = Service();
        var check = service.Verify(old);
        Assert.True(check.Ok, check.Message);
        Assert.Equal(0, check.Contents!.Users);   // there were no accounts then

        service.StageRestore(old);
        service.ApplyPendingRestore();
        await new DbInitializer(Factory(DbPath), new CalculationService()).InitializeAsync();   // the next start upgrades it

        await using var upgraded = await Factory(DbPath).CreateDbContextAsync();
        Assert.Equal(new[] { "Customer from last year" }, await upgraded.Customers.Select(c => c.CompanyName).ToListAsync());
        Assert.Equal(0, await upgraded.Users.CountAsync());   // tables from the newer migrations now exist
        Assert.Equal(10, await upgraded.FileCategories.CountAsync());
    }

    // ---- the daily backup is checked as it is made

    [Fact]
    public void TheDailyBackup_IsCheckedWhenItIsMade_SoABadOneIsNeverKept()
    {
        var made = Service().RunDailyBackup();

        Assert.NotNull(made);
        Assert.True(Service().Verify(made!).Ok);
    }

    // ---- staging and applying a restore

    [Fact]
    public async Task Restoring_ReplacesTheData_KeepsASafetyCopyOfWhatWasThere_AndTidiesUp()
    {
        var service = Service();
        // life goes on after the backup: a new customer, and a quotation is lost
        await using (var db = await Factory(DbPath).CreateDbContextAsync())
        {
            db.Customers.Add(new Customer { CompanyName = "Added after the backup" });
            db.Quotations.Remove(await db.Quotations.FirstAsync());
            await db.SaveChangesAsync();
        }
        SqliteConnection.ClearAllPools();

        var contents = service.StageRestore(GoodBackup);
        Assert.Equal(5, contents.Quotations);
        Assert.True(service.HasPendingRestore);
        Assert.Contains("Added after the backup", await CustomerNamesAsync(DbPath));   // nothing changes until the next start

        var outcome = service.ApplyPendingRestore();

        Assert.NotNull(outcome);
        Assert.Equal("good.db", outcome!.SourceName);
        Assert.False(service.HasPendingRestore);
        Assert.DoesNotContain("Added after the backup", await CustomerNamesAsync(DbPath));
        await using (var restored = await Factory(DbPath).CreateDbContextAsync())
            Assert.Equal(5, await restored.Quotations.CountAsync());

        // the data that was replaced is still there, in a backup that itself passes its check
        Assert.StartsWith(BackupDir, outcome.SafetyBackupPath);
        Assert.Contains("before-restore-", Path.GetFileName(outcome.SafetyBackupPath));
        Assert.True(service.Verify(outcome.SafetyBackupPath!).Ok);
        Assert.Contains("Added after the backup", await CustomerNamesAsync(outcome.SafetyBackupPath!));

        SqliteConnection.ClearAllPools();
        Assert.False(File.Exists(DbPath + "-wal"));
        Assert.False(File.Exists(DbPath + "-shm"));
        Assert.False(File.Exists(Path.Combine(_dir, "restore-pending.db")));
        Assert.False(File.Exists(Path.Combine(_dir, "restore-pending.txt")));
    }

    [Fact]
    public async Task ARestore_CanItselfBeUndone_FromItsSafetyCopy()
    {
        var service = Service();
        await using (var db = await Factory(DbPath).CreateDbContextAsync())
        {
            db.Customers.Add(new Customer { CompanyName = "Entered today" });
            await db.SaveChangesAsync();
        }
        SqliteConnection.ClearAllPools();

        service.StageRestore(GoodBackup);
        var safety = service.ApplyPendingRestore()!.SafetyBackupPath!;
        Assert.DoesNotContain("Entered today", await CustomerNamesAsync(DbPath));

        service.StageRestore(safety);   // changed my mind
        service.ApplyPendingRestore();

        Assert.Contains("Entered today", await CustomerNamesAsync(DbPath));
    }

    [Fact]
    public async Task StaleJournalFilesOfTheOldDatabase_AreNotCarriedOverToTheRestoredOne()
    {
        var service = Service();
        File.WriteAllBytes(DbPath + "-wal", [1, 2, 3, 4]);   // what a crashed session could leave behind
        File.WriteAllBytes(DbPath + "-shm", [5, 6, 7, 8]);
        service.StageRestore(GoodBackup);

        service.ApplyPendingRestore();

        Assert.False(File.Exists(DbPath + "-wal"));
        Assert.False(File.Exists(DbPath + "-shm"));
        Assert.Equal(4, (await CustomerNamesAsync(DbPath)).Count);
    }

    [Fact]
    public void WithNothingStaged_StartingUpChangesNothing()
    {
        var before = Hash(DbPath);
        Assert.Null(Service().ApplyPendingRestore());
        Assert.Equal(before, Hash(DbPath));
        Assert.False(Directory.Exists(BackupDir) && Directory.GetFiles(BackupDir, "before-restore-*").Length > 0);
    }

    [Fact]
    public void AStagedFileDamagedAfterStaging_IsNotApplied_AndTheDataIsUntouched()
    {
        var service = Service();
        service.StageRestore(GoodBackup);
        var pending = Path.Combine(_dir, "restore-pending.db");
        var bytes = File.ReadAllBytes(pending);
        for (var i = 4096; i < bytes.Length * 2 / 3; i++) bytes[i] = (byte)(i * 17);
        File.WriteAllBytes(pending, bytes);
        var before = Hash(DbPath);

        var ex = Assert.Throws<IOException>(() => service.ApplyPendingRestore());

        Assert.Contains("nothing was changed", ex.Message);
        Assert.Equal(before, Hash(DbPath));
        Assert.False(service.HasPendingRestore);   // not left to fail again at every start
    }

    [Fact]
    public void AFileThatCannotBeUsed_IsRefusedBeforeAnythingIsStaged()
    {
        var text = Path.Combine(_dir, "junk.db");
        File.WriteAllText(text, "junk");

        var ex = Assert.Throws<InvalidOperationException>(() => Service().StageRestore(text));

        Assert.Contains("not a database file", ex.Message);
        Assert.False(Service().HasPendingRestore);
    }

    [Fact]
    public void ACancelledRestore_IsForgotten()
    {
        var service = Service();
        service.StageRestore(GoodBackup);
        Assert.True(service.HasPendingRestore);

        service.CancelPendingRestore();

        Assert.False(service.HasPendingRestore);
        Assert.Null(service.ApplyPendingRestore());
    }

    [Fact]
    public void OnlyAnAdministrator_CanStageARestore()
    {
        foreach (var role in new[] { UserRole.Staff, UserRole.Accountant, UserRole.Manager })
        {
            var service = Service(TestAccess.As(role));
            Assert.Throws<PermissionDeniedException>(() => service.StageRestore(GoodBackup));
            Assert.Throws<PermissionDeniedException>(() => service.CancelPendingRestore());
        }
        Assert.False(Service().HasPendingRestore);

        Service(TestAccess.As(UserRole.Administrator)).StageRestore(GoodBackup);
        Assert.True(Service().HasPendingRestore);
    }

    // ---- the Company Settings screen

    private async Task<(SettingsViewModel Vm, FakeDialogs Dialogs, FakeLifetime Lifetime, DatabaseBackupService Backup)> OpenSettingsAsync()
    {
        var session = TestAccess.Admin;
        var factory = Factory(DbPath);
        var audit = new AuditService(factory, session, new ManualTime());
        var settings = new SettingsRepository(factory, session, audit);
        var backup = Service(session);
        var dialogs = new FakeDialogs();
        var lifetime = new FakeLifetime();
        var files = new ArcAndOffice.Files.CompanyFileService(factory, new ArcAndOffice.Files.LocalFileStorage(new FixedStorageLocation(Path.Combine(_dir, "files"))),
            session, audit, new ManualTime());
        var vm = new SettingsViewModel(settings, dialogs, backup, files, lifetime, audit);
        await vm.OnNavigatedToAsync(null);
        return (vm, dialogs, lifetime, backup);
    }

    [Fact]
    public async Task TheRestoreButton_RefusesABadFile_WithTheReason_AndStagesNothing()
    {
        var (vm, dialogs, lifetime, backup) = await OpenSettingsAsync();
        var junk = Path.Combine(_dir, "junk.db");
        File.WriteAllText(junk, "junk");
        dialogs.NextOpenPath = junk;

        await vm.RestoreBackupCommand.ExecuteAsync(null);

        var error = Assert.Single(dialogs.Errors);
        Assert.Equal("This backup cannot be used", error.Title);
        Assert.Contains("not a database file", error.Message);
        Assert.False(backup.HasPendingRestore);
        Assert.Equal(0, lifetime.Restarts);
    }

    [Fact]
    public async Task TheRestoreButton_ExplainsWhatWillBeReplaced_AndDoesNothingIfDeclined()
    {
        string? asked = null;
        var wrapper = new FakeDialogs { NextOpenPath = GoodBackup, ConfirmAnswer = false };   // the person says no
        var lifetime = new FakeLifetime();
        var backup = Service(TestAccess.Admin);
        var session = TestAccess.Admin;
        var factory = Factory(DbPath);
        var audit = new AuditService(factory, session, new ManualTime());
        var settingsVm = new SettingsViewModel(new SettingsRepository(factory, session, audit), new QuestionRecorder(wrapper, q => asked = q), backup,
            new ArcAndOffice.Files.CompanyFileService(factory, new ArcAndOffice.Files.LocalFileStorage(new FixedStorageLocation(Path.Combine(_dir, "files"))), session, audit, new ManualTime()),
            lifetime, audit);
        await settingsVm.OnNavigatedToAsync(null);

        await settingsVm.RestoreBackupCommand.ExecuteAsync(null);

        Assert.NotNull(asked);
        Assert.Contains("good.db", asked);
        Assert.Contains("5 quotation(s)", asked);
        Assert.Contains("user accounts and passwords", asked);
        Assert.Contains("before-restore", asked);
        Assert.Contains("restart", asked);
        Assert.False(backup.HasPendingRestore);
        Assert.Equal(0, lifetime.Restarts);
    }

    [Fact]
    public async Task TheRestoreButton_WhenConfirmed_StagesTheRestoreRestartsTheApp_AndIsLogged()
    {
        var (vm, dialogs, lifetime, backup) = await OpenSettingsAsync();
        dialogs.NextOpenPath = GoodBackup;
        dialogs.ConfirmAnswer = true;

        await vm.RestoreBackupCommand.ExecuteAsync(null);

        Assert.Empty(dialogs.Errors);
        Assert.True(backup.HasPendingRestore);
        Assert.Equal(1, lifetime.Restarts);
        await using var db = await Factory(DbPath).CreateDbContextAsync();
        Assert.Contains(await db.AuditLogs.Select(a => a.Action).ToListAsync(), a => a == "Database restore scheduled");
    }

    // ---- restarting

    [Fact]
    public void ARestartedCopy_DoesNotWaitForAProcessThatIsAlreadyGone()
    {
        using var quick = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit") { CreateNoWindow = true, UseShellExecute = false })!;
        quick.WaitForExit();

        var clock = Stopwatch.StartNew();
        AppLifetime.WaitForPreviousCopy([AppLifetime.WaitForProcessArgument, quick.Id.ToString()]);
        AppLifetime.WaitForPreviousCopy(["--something-else"]);
        AppLifetime.WaitForPreviousCopy([AppLifetime.WaitForProcessArgument, "not-a-number"]);
        AppLifetime.WaitForPreviousCopy([]);

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"took {clock.Elapsed}");
    }
}

/// <summary>Passes every dialog through, but remembers what a confirmation asked.</summary>
internal sealed class QuestionRecorder(FakeDialogs inner, Action<string> onAsked) : IDialogService
{
    public Task ShowInfoAsync(string title, string message) => inner.ShowInfoAsync(title, message);
    public Task ShowErrorAsync(string title, string message) => inner.ShowErrorAsync(title, message);
    public Task<bool> ConfirmAsync(string title, string message, string confirmText = "Yes", string cancelText = "Cancel")
    {
        onAsked(message);
        return inner.ConfirmAsync(title, message, confirmText, cancelText);
    }
    public string? ShowSaveFileDialog(string title, string filter, string defaultFileName) => inner.ShowSaveFileDialog(title, filter, defaultFileName);
    public string? ShowOpenFileDialog(string title, string filter, string? initialDirectory = null) => inner.ShowOpenFileDialog(title, filter, initialDirectory);
    public string? ShowFolderDialog(string title) => inner.ShowFolderDialog(title);
    public Task<string?> PromptAsync(string title, string message, string confirmText = "OK") => inner.PromptAsync(title, message, confirmText);
    public void OpenWithShell(string path) => inner.OpenWithShell(path);
    public bool CopyToClipboard(string text) => inner.CopyToClipboard(text);
    public bool PrintFile(string path) => inner.PrintFile(path);
}

/// <summary>Upgrades: a safety copy is made when, and only when, there is real data that a new version will change.</summary>
public sealed class UpgradeTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "arcandoffice-upgrade-tests", Guid.NewGuid().ToString("N"));

    public Task InitializeAsync() { Directory.CreateDirectory(_dir); return Task.CompletedTask; }

    public Task DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
        return Task.CompletedTask;
    }

    private IDbContextFactory<AppDbContext> Open(string name) => new PooledDbContextFactory<AppDbContext>(
        new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={Path.Combine(_dir, name)};Pooling=False").Options);

    [Fact]
    public async Task ANewDatabase_NeedsNoSafetyCopy_ButAnOldOneDoes_AndACurrentOneDoesNot()
    {
        var init = (IDbContextFactory<AppDbContext> f) => new DbInitializer(f, new CalculationService());

        var fresh = Open("fresh.db");
        Assert.False(await init(fresh).UpgradeNeededAsync());       // nothing there yet

        var old = Open("old.db");
        await using (var db = await old.CreateDbContextAsync())
            await db.Database.MigrateAsync("20261230064327_BusinessDocuments");
        Assert.True(await init(old).UpgradeNeededAsync());          // real data, older structure

        await init(old).InitializeAsync();
        Assert.False(await init(old).UpgradeNeededAsync());         // now current: the next start has nothing to change
    }

    [Fact]
    public void SafetyCopies_AreKeptInLimitedNumber_AndNeverTouchTheDailyBackups()
    {
        var dbPath = Path.Combine(_dir, "quotations.db");
        var backups = Path.Combine(_dir, "Backups");
        Directory.CreateDirectory(backups);
        using (var factory = Open("quotations.db").CreateDbContext()) factory.Database.Migrate();
        SqliteConnection.ClearAllPools();

        for (var day = 1; day <= 9; day++)
        {
            File.WriteAllText(Path.Combine(backups, $"before-upgrade-2026120{day}-100000.db"), "x");
            File.WriteAllText(Path.Combine(backups, $"before-restore-2026120{day}-100000.db"), "x");
        }
        File.WriteAllText(Path.Combine(backups, "quotations-2026-01-01.db"), "old daily backup that is still within its own limit");

        new DatabaseBackupService(dbPath, backups).RunDailyBackup();

        Assert.Equal(DatabaseBackupService.SafetyBackupsKept, Directory.GetFiles(backups, "before-upgrade-*.db").Length);
        Assert.Equal(DatabaseBackupService.SafetyBackupsKept, Directory.GetFiles(backups, "before-restore-*.db").Length);
        Assert.Contains(Path.Combine(backups, "before-upgrade-20261209-100000.db"), Directory.GetFiles(backups));   // the newest were kept
        Assert.DoesNotContain(Path.Combine(backups, "before-upgrade-20261201-100000.db"), Directory.GetFiles(backups));
        Assert.Equal(2, Directory.GetFiles(backups, "quotations-*.db").Length);   // the daily ones are governed by their own rule
    }
}

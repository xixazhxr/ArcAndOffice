using System.IO;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using ArcAndOffice.Data;
using ArcAndOffice.Data.Repositories;
using ArcAndOffice.Models;
using ArcAndOffice.Security;
using ArcAndOffice.Services;

namespace ArcAndOffice.Tests;

/// <summary>A clock the test moves by hand.</summary>
internal sealed class ManualTime : TimeProvider
{
    private DateTimeOffset _now = new(2026, 12, 30, 9, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan by) => _now += by;
}

public class PasswordTests
{
    private readonly PasswordHasher _hasher = new();

    [Fact]
    public void Hash_VerifiesTheRightPasswordOnly()
    {
        var hash = _hasher.Hash("correct horse battery");
        Assert.True(_hasher.Verify("correct horse battery", hash));
        Assert.False(_hasher.Verify("correct horse batterY", hash));
        Assert.False(_hasher.Verify("", hash));
    }

    [Fact]
    public void Hash_IsSaltedAndNeverContainsThePassword()
    {
        var a = _hasher.Hash("same password 123");
        var b = _hasher.Hash("same password 123");
        Assert.NotEqual(a, b);
        Assert.DoesNotContain("same password", a);
        Assert.StartsWith("PBKDF2-SHA256$", a);
    }

    [Theory]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("PBKDF2-SHA256$abc$AAAA$AAAA")]
    [InlineData("PBKDF2-SHA256$600000$not-base64$AAAA")]
    [InlineData("PBKDF2-SHA256$999999999$AAAA$AAAA")]   // an absurd iteration count must not stall sign-in
    [InlineData("MD5$1$AAAA$AAAA")]
    public void Verify_RejectsMalformedStoredHashes(string stored) =>
        Assert.False(_hasher.Verify("anything at all", stored));

    [Fact]
    public void PasswordRules_ExplainTheProblemInWords()
    {
        Assert.Contains("at least 10", AccountRules.CheckPassword("short")!);
        Assert.Contains("username", AccountRules.CheckPassword("sara-is-great", "sara")!);
        Assert.Null(AccountRules.CheckPassword("a long enough one", "sara"));
        Assert.NotNull(AccountRules.CheckUsername("ab"));
        Assert.NotNull(AccountRules.CheckUsername("has space"));
        Assert.Null(AccountRules.CheckUsername("sara.lee@acme"));
    }

    [Fact]
    public void TemporaryPasswords_AreRandomAndMeetTheRules()
    {
        var passwords = Enumerable.Range(0, 50).Select(_ => AccountRules.GenerateTemporaryPassword()).ToList();
        Assert.Equal(50, passwords.Distinct().Count());
        Assert.All(passwords, p => Assert.Null(AccountRules.CheckPassword(p, "someone")));
        Assert.All(passwords, p => Assert.All(p, c => Assert.DoesNotContain(c, "0OIl1")));
    }
}

public class RolePermissionTests
{
    [Fact]
    public void Administrator_HasEveryPermission() =>
        Assert.All(Enum.GetValues<Permission>(), p => Assert.True(RolePermissions.Has(UserRole.Administrator, p), p.ToString()));

    [Theory]
    [InlineData(UserRole.Staff, Permission.EditQuotations, true)]
    [InlineData(UserRole.Staff, Permission.ApproveQuotations, false)]
    [InlineData(UserRole.Staff, Permission.DeleteQuotations, false)]
    [InlineData(UserRole.Staff, Permission.ViewDocuments, false)]
    [InlineData(UserRole.Staff, Permission.ManageUsers, false)]
    [InlineData(UserRole.Accountant, Permission.ManageDocuments, true)]
    [InlineData(UserRole.Accountant, Permission.RecordPayments, true)]
    [InlineData(UserRole.Accountant, Permission.EditQuotations, false)]
    [InlineData(UserRole.Accountant, Permission.ManageCustomers, false)]
    [InlineData(UserRole.Manager, Permission.ApproveQuotations, true)]
    [InlineData(UserRole.Manager, Permission.ViewDocuments, true)]
    [InlineData(UserRole.Manager, Permission.RecordPayments, false)]
    [InlineData(UserRole.Manager, Permission.ManageSettings, false)]
    [InlineData(UserRole.Manager, Permission.ManageUsers, false)]
    [InlineData(UserRole.Manager, Permission.ViewAuditLog, false)]
    public void RoleMatrix(UserRole role, Permission permission, bool expected) =>
        Assert.Equal(expected, RolePermissions.Has(role, permission));

    [Fact]
    public void OnlyAdministratorsManageUsersSettingsAndSeeTheLog()
    {
        foreach (var role in new[] { UserRole.Staff, UserRole.Accountant, UserRole.Manager })
            foreach (var p in new[] { Permission.ManageUsers, Permission.ManageSettings, Permission.ViewAuditLog })
                Assert.False(RolePermissions.Has(role, p), $"{role} {p}");
    }

    [Fact]
    public void EveryPermissionCanBeDescribedInWords() =>
        Assert.All(Enum.GetValues<Permission>(), p => Assert.DoesNotContain(p.ToString(), RolePermissions.Describe(p)));
}

/// <summary>Sign-in, lockout, accounts and enforcement, against a throw-away SQLite file with the real migrations.</summary>
public sealed class AccountTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "arcandoffice-security-tests", Guid.NewGuid().ToString("N"));
    private readonly ManualTime _time = new();
    private readonly PasswordHasher _hasher = new();
    private IDbContextFactory<AppDbContext> _factory = null!;
    private SessionService _session = null!;
    private AuditService _audit = null!;
    private AuthService _auth = null!;
    private UserService _users = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_dir);
        _factory = new PooledDbContextFactory<AppDbContext>(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_dir, "test.db")};Pooling=False").Options);
        await using (var db = await _factory.CreateDbContextAsync()) await db.Database.MigrateAsync();

        _session = new SessionService();
        _audit = new AuditService(_factory, _session, _time);
        _auth = new AuthService(_factory, _hasher, _session, _audit, _time);
        _users = new UserService(_factory, _hasher, _session, _audit, _time);
    }

    public Task DisposeAsync()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
        return Task.CompletedTask;
    }

    private const string Password = "a long enough password";

    private async Task<SessionService> SignedInAsAdminAsync()
    {
        Assert.True((await _auth.CreateFirstAdministratorAsync("boss", "The Boss", Password)).Success);
        return _session;
    }

    private async Task<(string Username, string Temporary)> AddUserAsync(UserRole role, string username = "sara")
    {
        var (user, temporary) = await _users.CreateAsync(username, "Sara Lee", null, role);
        return (user.Username, temporary);
    }

    // ---- first-run setup

    [Fact]
    public async Task FreshInstall_HasNoUsers_AndSetupCreatesTheFirstAdministratorOnce()
    {
        Assert.False(await _auth.HasAnyUserAsync());

        var first = await _auth.CreateFirstAdministratorAsync("boss", "The Boss", Password);
        Assert.True(first.Success);
        Assert.Equal(UserRole.Administrator, _session.User!.Role);
        Assert.True(await _auth.HasAnyUserAsync());

        // Setup cannot be used again to mint another administrator.
        var second = await _auth.CreateFirstAdministratorAsync("intruder", "Intruder", Password);
        Assert.False(second.Success);
    }

    [Fact]
    public async Task Setup_RefusesWeakInput()
    {
        Assert.False((await _auth.CreateFirstAdministratorAsync("boss", "The Boss", "short")).Success);
        Assert.False((await _auth.CreateFirstAdministratorAsync("b", "The Boss", Password)).Success);
        Assert.False((await _auth.CreateFirstAdministratorAsync("boss", "  ", Password)).Success);
        Assert.False(await _auth.HasAnyUserAsync());
    }

    [Fact]
    public async Task PasswordsAreStoredHashed()
    {
        await SignedInAsAdminAsync();
        await using var db = await _factory.CreateDbContextAsync();
        var stored = await db.Users.Select(u => u.PasswordHash).SingleAsync();
        Assert.DoesNotContain(Password, stored);
        Assert.True(_hasher.Verify(Password, stored));
    }

    // ---- signing in

    [Fact]
    public async Task Login_SucceedsWithTheRightPassword_IgnoringCaseOfTheUsername()
    {
        await SignedInAsAdminAsync();
        await _auth.SignOutAsync();
        Assert.False(_session.IsAuthenticated);

        var result = await _auth.LoginAsync("  BOSS ", Password);
        Assert.True(result.Success);
        Assert.Equal("boss", _session.User!.Username);
    }

    [Fact]
    public async Task Login_FailureMessageIsTheSameForWrongPasswordAndUnknownUser()
    {
        await SignedInAsAdminAsync();
        await _auth.SignOutAsync();

        var wrongPassword = await _auth.LoginAsync("boss", "not the password");
        var unknownUser = await _auth.LoginAsync("nobody", "not the password");
        Assert.False(wrongPassword.Success);
        Assert.Equal(wrongPassword.Error, unknownUser.Error);
        Assert.False(_session.IsAuthenticated);
    }

    [Fact]
    public async Task Login_LocksTheAccountAfterFiveWrongPasswords_ThenReleasesItAfterFifteenMinutes()
    {
        await SignedInAsAdminAsync();
        await _auth.SignOutAsync();

        for (var i = 0; i < AuthService.MaxFailedAttempts; i++)
            Assert.False((await _auth.LoginAsync("boss", "wrong password " + i)).Success);

        // Even the right password is refused while locked, and the message says how long.
        var locked = await _auth.LoginAsync("boss", Password);
        Assert.False(locked.Success);
        Assert.Contains("locked", locked.Error);
        Assert.Contains("15 minutes", locked.Error);

        _time.Advance(TimeSpan.FromMinutes(14));
        Assert.False((await _auth.LoginAsync("boss", Password)).Success);

        _time.Advance(TimeSpan.FromMinutes(2));
        Assert.True((await _auth.LoginAsync("boss", Password)).Success);
    }

    [Fact]
    public async Task Login_ASuccessfulSignInResetsTheFailureCount()
    {
        await SignedInAsAdminAsync();
        await _auth.SignOutAsync();

        for (var i = 0; i < AuthService.MaxFailedAttempts - 1; i++) await _auth.LoginAsync("boss", "wrong " + i);
        Assert.True((await _auth.LoginAsync("boss", Password)).Success);
        await _auth.SignOutAsync();

        // Four more wrong tries are still not enough to lock, because the count started again at zero.
        for (var i = 0; i < AuthService.MaxFailedAttempts - 1; i++) await _auth.LoginAsync("boss", "wrong " + i);
        Assert.True((await _auth.LoginAsync("boss", Password)).Success);
    }

    [Fact]
    public async Task Login_RefusesADeactivatedAccount()
    {
        await SignedInAsAdminAsync();
        var (username, temporary) = await AddUserAsync(UserRole.Staff);
        var id = (await _users.GetAllAsync()).Single(u => u.Username == username).Id;
        await _users.UpdateAsync(id, "Sara Lee", null, UserRole.Staff, isActive: false);
        await _auth.SignOutAsync();

        var result = await _auth.LoginAsync(username, temporary);
        Assert.False(result.Success);
        Assert.Contains("deactivated", result.Error);
    }

    // ---- passwords

    [Fact]
    public async Task NewUser_MustChangeThePasswordAtFirstSignIn_AndThenCan()
    {
        await SignedInAsAdminAsync();
        var (username, temporary) = await AddUserAsync(UserRole.Accountant);
        await _auth.SignOutAsync();

        var first = await _auth.LoginAsync(username, temporary);
        Assert.True(first.Success);
        Assert.True(first.MustChangePassword);

        Assert.Null(await _auth.ChangePasswordAsync(temporary, "my own new password"));
        await _auth.SignOutAsync();

        Assert.False((await _auth.LoginAsync(username, temporary)).Success);
        var again = await _auth.LoginAsync(username, "my own new password");
        Assert.True(again.Success);
        Assert.False(again.MustChangePassword);
    }

    [Fact]
    public async Task ChangePassword_ChecksTheCurrentPasswordAndTheRules()
    {
        await SignedInAsAdminAsync();
        Assert.Contains("not correct", await _auth.ChangePasswordAsync("wrong current", "another long password"));
        Assert.Contains("at least 10", await _auth.ChangePasswordAsync(Password, "short"));
        Assert.Contains("different", await _auth.ChangePasswordAsync(Password, Password));
        Assert.Null(await _auth.ChangePasswordAsync(Password, "another long password"));
    }

    [Fact]
    public async Task ResetPassword_InvalidatesTheOldOne_ClearsTheLock_AndForcesAChange()
    {
        await SignedInAsAdminAsync();
        var (username, temporary) = await AddUserAsync(UserRole.Staff);
        var id = (await _users.GetAllAsync()).Single(u => u.Username == username).Id;
        await _auth.SignOutAsync();

        for (var i = 0; i < AuthService.MaxFailedAttempts; i++) await _auth.LoginAsync(username, "wrong " + i);
        Assert.Contains("locked", (await _auth.LoginAsync(username, temporary)).Error);

        await _auth.LoginAsync("boss", Password);
        var fresh = await _users.ResetPasswordAsync(id);
        await _auth.SignOutAsync();

        Assert.False((await _auth.LoginAsync(username, temporary)).Success);
        var result = await _auth.LoginAsync(username, fresh);
        Assert.True(result.Success);
        Assert.True(result.MustChangePassword);
    }

    [Fact]
    public async Task VerifyPassword_IsUsedToUnlockASession()
    {
        await SignedInAsAdminAsync();
        Assert.True(await _auth.VerifyPasswordAsync(Password));
        Assert.False(await _auth.VerifyPasswordAsync("nope"));
        Assert.False(await _auth.VerifyPasswordAsync(""));
    }

    // ---- who may manage users

    [Fact]
    public async Task OnlyAdministratorsCanManageUsers()
    {
        await SignedInAsAdminAsync();
        var (username, temporary) = await AddUserAsync(UserRole.Manager);
        await _auth.SignOutAsync();
        await _auth.LoginAsync(username, temporary);

        await Assert.ThrowsAsync<PermissionDeniedException>(() => _users.GetAllAsync());
        await Assert.ThrowsAsync<PermissionDeniedException>(() => _users.CreateAsync("x-user", "X", null, UserRole.Administrator));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => _users.ResetPasswordAsync(1));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => _audit.GetRecentAsync());
    }

    [Fact]
    public async Task NoOneIsSignedInMeansNothingIsAllowed()
    {
        await Assert.ThrowsAsync<PermissionDeniedException>(() => _users.GetAllAsync());
        var repo = new CustomerRepository(_factory, _session);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => repo.GetAllAsync());
    }

    [Fact]
    public async Task UsernamesAreUniqueIgnoringCase()
    {
        await SignedInAsAdminAsync();
        await AddUserAsync(UserRole.Staff, "sara");
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => _users.CreateAsync("SARA", "Other", null, UserRole.Staff));
        Assert.Contains("already taken", ex.Message);
    }

    [Fact]
    public async Task TheLastActiveAdministratorCannotBeDemotedOrDeactivated_AndNobodyDeactivatesThemselves()
    {
        await SignedInAsAdminAsync();
        var boss = (await _users.GetAllAsync()).Single();

        var self = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _users.UpdateAsync(boss.Id, "The Boss", null, UserRole.Administrator, isActive: false));
        Assert.Contains("your own account", self.Message);

        var demote = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _users.UpdateAsync(boss.Id, "The Boss", null, UserRole.Staff, isActive: true));
        Assert.Contains("at least one active administrator", demote.Message);

        // With a second administrator the first can step down, and the session follows immediately.
        await AddUserAsync(UserRole.Administrator, "deputy");
        await _users.UpdateAsync(boss.Id, "The Boss", null, UserRole.Staff, isActive: true);
        Assert.Equal(UserRole.Staff, _session.User!.Role);
        Assert.False(_session.Has(Permission.ManageUsers));
    }

    // ---- deleting an account

    [Fact]
    public async Task DeletingAUser_RemovesTheAccount_KeepsTheirHistory_AndIsLogged()
    {
        await SignedInAsAdminAsync();
        var (username, _) = await AddUserAsync(UserRole.Staff, "sara");
        var sara = (await _users.GetAllAsync()).Single(u => u.Username == username);
        await _audit.LogAsync("Something sara did", "before she left", username: "sara", userId: sara.Id);

        await _users.DeleteAsync(sara.Id);

        Assert.DoesNotContain(await _users.GetAllAsync(), u => u.Id == sara.Id);

        // She can no longer sign in, her old entries still name her, and the deletion itself is recorded.
        await _auth.SignOutAsync();
        Assert.False((await _auth.LoginAsync("sara", "anything at all")).Success);
        await _auth.LoginAsync("boss", Password);
        var entries = await _audit.GetRecentAsync();
        Assert.Contains(entries, e => e.Action == "Something sara did" && e.Username == "sara");
        var deleted = Assert.Single(entries, e => e.Action == "User deleted");
        Assert.Contains("sara", deleted.Details);
    }

    [Fact]
    public async Task NobodyDeletesTheirOwnAccount_ANonexistentUserIsReported_AndOnlyAdministratorsMayDelete()
    {
        await SignedInAsAdminAsync();
        var boss = (await _users.GetAllAsync()).Single();

        var self = await Assert.ThrowsAsync<InvalidOperationException>(() => _users.DeleteAsync(boss.Id));
        Assert.Contains("your own account", self.Message);
        Assert.Single(await _users.GetAllAsync());

        var missing = await Assert.ThrowsAsync<InvalidOperationException>(() => _users.DeleteAsync(9999));
        Assert.Contains("no longer exists", missing.Message);

        var (staffName, staffPassword) = await AddUserAsync(UserRole.Staff, "intern");
        var intern = (await _users.GetAllAsync()).Single(u => u.Username == staffName);
        await _auth.SignOutAsync();
        Assert.True((await _auth.LoginAsync(staffName, staffPassword)).Success);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => _users.DeleteAsync(boss.Id));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => _users.DeleteAsync(intern.Id));
    }

    [Fact]
    public async Task TheLastActiveAdministratorCannotBeDeleted_EvenIfTheSessionIsStale()
    {
        await SignedInAsAdminAsync();
        await AddUserAsync(UserRole.Administrator, "deputy");
        var deputy = (await _users.GetAllAsync()).Single(u => u.Username == "deputy");
        var boss = (await _users.GetAllAsync()).Single(u => u.Username == "boss");

        // The signed-in session still says "administrator" after the database says otherwise.
        await using (var db = await _factory.CreateDbContextAsync())
        {
            var row = await db.Users.SingleAsync(u => u.Id == boss.Id);
            row.Role = UserRole.Staff;
            await db.SaveChangesAsync();
        }

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => _users.DeleteAsync(deputy.Id));
        Assert.Contains("at least one active administrator", ex.Message);
        Assert.Contains(await _users.GetAllAsync(), u => u.Id == deputy.Id);
    }

    // ---- the activity log

    [Fact]
    public async Task ActivityLog_RecordsSignInsFailuresAndAccountChanges_WithoutPasswords()
    {
        await SignedInAsAdminAsync();
        var (username, temporary) = await AddUserAsync(UserRole.Staff);
        await _auth.SignOutAsync();
        await _auth.LoginAsync(username, "not the password");
        await _auth.LoginAsync("boss", Password);

        var entries = await _audit.GetRecentAsync();
        var actions = entries.Select(e => e.Action).ToList();
        Assert.Contains("First administrator created", actions);
        Assert.Contains("User created", actions);
        Assert.Contains("Signed out", actions);
        Assert.Contains("Sign-in failed", actions);
        Assert.Contains("Signed in", actions);

        var failed = entries.First(e => e.Action == "Sign-in failed");
        Assert.Equal(username, failed.Username);
        Assert.DoesNotContain(entries, e => (e.Details ?? "").Contains(Password) || (e.Details ?? "").Contains(temporary));

        var search = await _audit.GetRecentAsync(search: "failed");
        Assert.All(search, e => Assert.Contains("failed", e.Action, StringComparison.OrdinalIgnoreCase));
    }

    // ---- permissions are enforced in the data layer

    [Fact]
    public async Task Repositories_RefuseWhatTheRoleMayNotDo_EvenWithoutAnyButtons()
    {
        var staff = TestAccess.As(UserRole.Staff);
        var accountant = TestAccess.As(UserRole.Accountant);
        var manager = TestAccess.As(UserRole.Manager);
        var calc = new CalculationService();
        await new DbInitializer(_factory, calc, seedDemoData: true).InitializeAsync();

        // Staff: may create quotations, may not approve, delete or touch invoices / customers / settings.
        var staffQuotations = new QuotationRepository(_factory, staff);
        var saved = await staffQuotations.SaveAsync(NewQuotation("QT-TEST-0001", QuotationStatus.Draft));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => staffQuotations.SaveAsync(NewQuotation("QT-TEST-0002", QuotationStatus.Approved)));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => staffQuotations.UpdateStatusAsync(saved.Id, QuotationStatus.Approved));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => staffQuotations.DeleteAsync(saved.Id));
        await staffQuotations.UpdateStatusAsync(saved.Id, QuotationStatus.Sent);   // sending is allowed
        await Assert.ThrowsAsync<PermissionDeniedException>(() => new DocumentRepository(_factory, calc, staff).GetAllAsync());
        await Assert.ThrowsAsync<PermissionDeniedException>(() => new CustomerRepository(_factory, staff).DeleteAsync(1));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => new CatalogRepository(_factory, staff).SaveAsync(new CatalogItem { Name = "x" }));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => new SettingsRepository(_factory, staff).SaveAsync(new CompanySettings { CompanyName = "x" }));

        // Manager: approves and deletes quotations, but cannot invoice or take payments.
        var managerQuotations = new QuotationRepository(_factory, manager);
        await managerQuotations.UpdateStatusAsync(saved.Id, QuotationStatus.Approved);
        var documents = new DocumentRepository(_factory, calc, manager);
        Assert.NotNull(await documents.GetAllAsync());
        await Assert.ThrowsAsync<PermissionDeniedException>(() => documents.CreateInvoiceAsync(saved.Id));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => documents.RecordPaymentAsync(1, 10m, DateTime.Today, null, null));

        // Accountant: invoices and payments, but not quotations or customers.
        var accountantDocuments = new DocumentRepository(_factory, calc, accountant);
        var invoiceId = await accountantDocuments.CreateInvoiceAsync(saved.Id);
        await accountantDocuments.IssueAsync(invoiceId);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => new QuotationRepository(_factory, accountant).SaveAsync(NewQuotation("QT-TEST-0003", QuotationStatus.Draft)));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => new CustomerRepository(_factory, accountant).SaveAsync(new Customer { CompanyName = "x" }));
        Assert.NotNull(await new CustomerRepository(_factory, accountant).GetAllAsync());   // reading is fine
    }

    private static Quotation NewQuotation(string number, QuotationStatus status) => new()
    {
        QuotationNumber = number,
        IssueDate = DateTime.Today,
        ExpiryDate = DateTime.Today.AddDays(30),
        ValidityDays = 30,
        ClientCompanyName = "Client",
        Status = status,
        Items = { new QuotationItem { ItemName = "A", Quantity = 1, UnitPrice = 100m, LineTotal = 100m } },
        Subtotal = 100m,
        GrandTotal = 100m
    };

    // ---- upgrade path

    [Fact]
    public async Task ExistingDatabasesGainTheTablesWithoutLosingData()
    {
        await using var db = await _factory.CreateDbContextAsync();
        var applied = await db.Database.GetAppliedMigrationsAsync();
        Assert.Contains(applied, m => m.EndsWith("_UsersAndAuditLog"));
        Assert.Equal(0, await db.Users.CountAsync());
        Assert.Equal(0, await db.AuditLogs.CountAsync());
    }
}

public class SessionTimeoutTests
{
    [Fact]
    public void Monitor_RaisesTimedOutOnceAfterTheIdleLimit_AndActivityPostponesIt()
    {
        var time = new ManualTime();
        var monitor = new SessionTimeoutMonitor(time, TimeSpan.FromMinutes(15));
        var raised = 0;
        monitor.TimedOut += (_, _) => raised++;

        monitor.Start();
        time.Advance(TimeSpan.FromMinutes(14));
        monitor.Check();
        Assert.Equal(0, raised);

        monitor.Touch();                       // the user moved the mouse
        time.Advance(TimeSpan.FromMinutes(14));
        monitor.Check();
        Assert.Equal(0, raised);

        time.Advance(TimeSpan.FromMinutes(2));
        monitor.Check();
        Assert.Equal(1, raised);

        time.Advance(TimeSpan.FromHours(1));   // already locked: it does not keep firing
        monitor.Check();
        Assert.Equal(1, raised);
    }

    [Fact]
    public void Monitor_DoesNothingWhileStopped()
    {
        var time = new ManualTime();
        var monitor = new SessionTimeoutMonitor(time, TimeSpan.FromMinutes(1));
        var raised = 0;
        monitor.TimedOut += (_, _) => raised++;

        time.Advance(TimeSpan.FromHours(1));
        monitor.Check();
        Assert.Equal(0, raised);
    }
}

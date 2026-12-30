using System.IO;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ArcAndOffice.Data;
using ArcAndOffice.Models;
using ArcAndOffice.Security;
using ArcAndOffice.ViewModels;

namespace ArcAndOffice.Tests;

/// <summary>The first-time guide: who gets it, when it opens, what each role sees, and that skipping it is remembered.</summary>
public sealed class GuideTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "arcandoffice-guide-tests", Guid.NewGuid().ToString("N"));
    private readonly ManualTime _time = new();
    private IDbContextFactory<AppDbContext> _factory = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_dir);
        _factory = new PooledDbContextFactory<AppDbContext>(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_dir, "test.db")};Pooling=False").Options);
        await using var db = await _factory.CreateDbContextAsync();
        await db.Database.MigrateAsync();
    }

    public Task DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
        return Task.CompletedTask;
    }

    // ---- remembering who has seen it

    [Fact]
    public async Task ANewAccountNeedsTheGuide_UntilItIsFinishedOrSkipped_AndOtherAccountsAreUnaffected()
    {
        var session = new SessionService();
        var audit = new AuditService(_factory, session, _time);
        var hasher = new PasswordHasher();
        var auth = new AuthService(_factory, hasher, session, audit, _time);
        var users = new UserService(_factory, hasher, session, audit, _time);
        var guide = new GuideService(_factory, session);

        Assert.False(await guide.NeedsGuideAsync());                 // nobody is signed in
        await guide.MarkSeenAsync();                                  // and that is not an error

        Assert.True((await auth.CreateFirstAdministratorAsync("boss", "The Boss", "a long enough password")).Success);
        Assert.True(await guide.NeedsGuideAsync());                   // the first administrator gets the guide
        await guide.MarkSeenAsync();
        Assert.False(await guide.NeedsGuideAsync());

        var (newcomer, temporary) = await users.CreateAsync("sara", "Sara Lee", null, UserRole.Staff);
        await auth.SignOutAsync();
        Assert.True((await auth.LoginAsync(newcomer.Username, temporary)).Success);
        Assert.True(await guide.NeedsGuideAsync());                   // the boss having seen it does not count for Sara

        await auth.SignOutAsync();
        Assert.True((await auth.LoginAsync("boss", "a long enough password")).Success);
        Assert.False(await guide.NeedsGuideAsync());                  // and Sara not having seen it does not bring it back for the boss
    }

    [Fact]
    public async Task PeopleWhoAlreadyUsedTheApp_AreNotShownTheGuideAfterAnUpgrade()
    {
        var path = Path.Combine(_dir, "old.db");
        var connection = $"Data Source={path};Pooling=False";
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;

        // a database as it was before the guide existed, with someone already in it
        await using (var db = new AppDbContext(options))
            await db.GetService<IMigrator>().MigrateAsync("20261230130930_ProjectFieldsAndAccounting");
        await using (var raw = new SqliteConnection(connection))
        {
            await raw.OpenAsync();
            await using var cmd = raw.CreateCommand();
            cmd.CommandText = "INSERT INTO Users (Username, NormalizedUsername, DisplayName, PasswordHash, Role, IsActive, MustChangePassword, " +
                              "FailedLoginCount, CreatedUtc, UpdatedUtc) VALUES ('veteran', 'VETERAN', 'Veteran', 'x', 'Staff', 1, 0, 0, '2026-01-01', '2026-01-01')";
            await cmd.ExecuteNonQueryAsync();
        }

        await using (var db = new AppDbContext(options)) await db.Database.MigrateAsync();

        await using var after = new AppDbContext(options);
        Assert.True((await after.Users.SingleAsync()).GuideSeen);
    }

    // ---- what the guide shows

    private sealed class FakeGuideService : IGuideService
    {
        public bool Needs { get; set; } = true;
        public bool Throws { get; set; }
        public int Marked { get; private set; }

        public Task<bool> NeedsGuideAsync() => Throws ? throw new InvalidOperationException("database busy") : Task.FromResult(Needs);

        public Task MarkSeenAsync()
        {
            if (Throws) throw new InvalidOperationException("database busy");
            Marked++;
            Needs = false;
            return Task.CompletedTask;
        }
    }

    private static (GuideViewModel Vm, FakeGuideService Service, List<Type> Visited) Guide(UserRole role)
    {
        var service = new FakeGuideService();
        var visited = new List<Type>();
        var vm = new GuideViewModel(TestAccess.As(role), service)
        {
            NavigateTo = type => { visited.Add(type); return Task.CompletedTask; }
        };
        return (vm, service, visited);
    }

    [Fact]
    public void EveryStepSaysSomething_StartsWithAWelcomeAndEndsWithAWrapUp()
    {
        var steps = GuideContent.All;
        Assert.True(steps.Count >= 10);
        Assert.All(steps, s =>
        {
            Assert.False(string.IsNullOrWhiteSpace(s.Title));
            Assert.False(string.IsNullOrWhiteSpace(s.Body));
            Assert.NotEmpty(s.Points);
            Assert.All(s.Points, p => Assert.False(string.IsNullOrWhiteSpace(p)));
        });
        Assert.Equal("Welcome to ArcAndOffice", steps[0].Title);
        Assert.Null(steps[0].Required);
        Assert.Equal("You are all set", steps[^1].Title);
        Assert.Null(steps[^1].Required);
        Assert.Equal(steps.Count, steps.Select(s => s.Title).Distinct().Count());
    }

    [Fact]
    public void AnAdministratorSeesEveryStep_ButStaffOnlySeeWhatTheirRoleCanUse()
    {
        var admin = Guide(UserRole.Administrator).Vm;
        admin.StartCommand.Execute(null);
        Assert.Equal(GuideContent.All.Count, admin.Steps.Count);

        var staff = Guide(UserRole.Staff).Vm;
        staff.StartCommand.Execute(null);
        var titles = staff.Steps.Select(s => s.Title).ToList();
        Assert.Contains("Welcome to ArcAndOffice", titles);
        Assert.Contains("Write a quotation", titles);
        Assert.Contains("You are all set", titles);
        Assert.DoesNotContain("Add your team", titles);               // needs Manage users
        Assert.DoesNotContain("Set up your company first", titles);   // needs Manage settings
        Assert.DoesNotContain("Keep the books", titles);              // needs View accounts
        Assert.DoesNotContain("Invoice and get paid", titles);        // needs View documents
        Assert.All(staff.Steps, s => Assert.True(s.Required is null || RolePermissions.Has(UserRole.Staff, s.Required.Value)));
    }

    // ---- moving through it

    [Fact]
    public async Task NextAndBackMoveThroughTheSteps_TheProgressFollows_AndTheLastButtonSaysWhatItDoes()
    {
        var (vm, _, _) = Guide(UserRole.Administrator);
        vm.StartCommand.Execute(null);

        Assert.True(vm.IsOpen);
        Assert.Equal(0, vm.Index);
        Assert.False(vm.CanGoBack);
        Assert.Equal($"Step 1 of {vm.Steps.Count}", vm.ProgressText);
        Assert.Equal("Next", vm.NextText);

        await vm.NextCommand.ExecuteAsync(null);
        Assert.Equal(1, vm.Index);
        Assert.True(vm.CanGoBack);
        Assert.Equal(vm.Steps[1].Title, vm.Title);
        Assert.True(vm.Progress > 1d / vm.Steps.Count);

        vm.BackCommand.Execute(null);
        Assert.Equal(0, vm.Index);
        vm.BackCommand.Execute(null);                                  // already at the first step: nothing happens
        Assert.Equal(0, vm.Index);

        while (!vm.IsLast) await vm.NextCommand.ExecuteAsync(null);
        Assert.Equal("Start using ArcAndOffice", vm.NextText);
        Assert.Equal(1d, vm.Progress);
    }

    [Fact]
    public async Task EachStepShowsItsPageBehindThePopup_AndFinishingEndsOnTheDashboard()
    {
        var (vm, service, visited) = Guide(UserRole.Administrator);
        vm.StartCommand.Execute(null);
        Assert.Empty(visited);                                         // the welcome is not about a page

        while (!vm.IsLast) await vm.NextCommand.ExecuteAsync(null);
        var expected = vm.Steps.Where(s => s.Page is not null).Select(s => s.Page!).ToList();
        Assert.Equal(expected, visited);                               // every page step went to its page, in order
        Assert.Contains(typeof(SettingsViewModel), visited);
        Assert.Contains(typeof(QuotationEditorViewModel), visited);

        visited.Clear();
        await vm.NextCommand.ExecuteAsync(null);                       // "Start using ArcAndOffice"
        Assert.False(vm.IsOpen);
        Assert.Equal(1, service.Marked);
        Assert.Equal(new[] { typeof(DashboardViewModel) }, visited);
    }

    [Fact]
    public async Task Skipping_ClosesItAtOnce_AtAnyStep_AndIsRemembered()
    {
        var (vm, service, visited) = Guide(UserRole.Manager);
        await vm.OpenIfFirstTimeAsync();
        Assert.True(vm.IsOpen);
        await vm.NextCommand.ExecuteAsync(null);
        await vm.NextCommand.ExecuteAsync(null);
        visited.Clear();

        await vm.SkipCommand.ExecuteAsync(null);

        Assert.False(vm.IsOpen);
        Assert.Equal(1, service.Marked);
        Assert.Empty(visited);                                         // skipping leaves you where you are

        await vm.OpenIfFirstTimeAsync();                               // the next sign-in: it stays closed
        Assert.False(vm.IsOpen);
    }

    [Fact]
    public async Task ItOpensByItselfOnlyForSomeoneWhoHasNotSeenIt_ButCanAlwaysBeOpenedAgain()
    {
        var (vm, service, _) = Guide(UserRole.Accountant);
        service.Needs = false;

        await vm.OpenIfFirstTimeAsync();
        Assert.False(vm.IsOpen);

        vm.StartCommand.Execute(null);                                 // the ? button
        Assert.True(vm.IsOpen);
        Assert.Equal(0, vm.Index);

        await vm.NextCommand.ExecuteAsync(null);
        await vm.SkipCommand.ExecuteAsync(null);
        vm.StartCommand.Execute(null);                                 // and again, from the first step
        Assert.True(vm.IsOpen);
        Assert.Equal(0, vm.Index);
    }

    [Fact]
    public async Task AProblemRemembering_NeverGetsInTheWay()
    {
        var (vm, service, _) = Guide(UserRole.Staff);
        service.Throws = true;

        await vm.OpenIfFirstTimeAsync();                               // cannot ask: stays closed instead of failing the sign-in
        Assert.False(vm.IsOpen);

        vm.StartCommand.Execute(null);
        await vm.SkipCommand.ExecuteAsync(null);                       // cannot save: still closes
        Assert.False(vm.IsOpen);
    }

    [Fact]
    public async Task APageThatCannotBeShown_DoesNotStopTheGuide()
    {
        var service = new FakeGuideService();
        var vm = new GuideViewModel(TestAccess.As(UserRole.Administrator), service)
        {
            NavigateTo = _ => throw new InvalidOperationException("the page is busy")
        };
        vm.StartCommand.Execute(null);

        while (!vm.IsLast) await vm.NextCommand.ExecuteAsync(null);

        Assert.True(vm.IsOpen);
        await vm.NextCommand.ExecuteAsync(null);
        Assert.False(vm.IsOpen);
    }
}

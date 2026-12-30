using System.IO;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using ArcAndOffice.Data;
using ArcAndOffice.Services;

namespace ArcAndOffice.Tests;

/// <summary>What a brand-new database contains: only what the app needs, unless demo data is asked for.</summary>
public sealed class FirstRunTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "arcandoffice-firstrun-tests", Guid.NewGuid().ToString("N"));

    public Task InitializeAsync() { Directory.CreateDirectory(_dir); return Task.CompletedTask; }

    public Task DisposeAsync()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
        return Task.CompletedTask;
    }

    private IDbContextFactory<AppDbContext> Open(string name) => new PooledDbContextFactory<AppDbContext>(
        new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={Path.Combine(_dir, name)};Pooling=False").Options);

    [Fact]
    public async Task ARealInstall_StartsWithNoSampleRecords_ButWithWhatTheAppNeeds()
    {
        var factory = Open("real.db");
        await new DbInitializer(factory, new CalculationService()).InitializeAsync();

        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(0, await db.Customers.CountAsync());
        Assert.Equal(0, await db.CatalogItems.CountAsync());
        Assert.Equal(0, await db.Quotations.CountAsync());
        Assert.Equal(0, await db.Documents.CountAsync());

        var company = await db.CompanySettings.SingleAsync();
        Assert.DoesNotContain("Acme", company.CompanyName);
        Assert.True(string.IsNullOrWhiteSpace(company.Address));
        Assert.True(string.IsNullOrWhiteSpace(company.BankAccountDetails));   // no invented bank account on someone's invoices
        Assert.False(string.IsNullOrWhiteSpace(company.DefaultTerms));
        Assert.Equal("QT", company.QuotationPrefix);

        Assert.True(await db.TermsTemplates.CountAsync() >= 1);
        Assert.Equal(10, await db.FileCategories.CountAsync());      // reference data from the migrations
        Assert.Equal(13, await db.AccountCategories.CountAsync());
    }

    [Fact]
    public async Task DemoData_IsOnlyMadeWhenAskedFor()
    {
        var factory = Open("demo.db");
        await new DbInitializer(factory, new CalculationService(), seedDemoData: true).InitializeAsync();

        await using var db = await factory.CreateDbContextAsync();
        Assert.True(await db.Customers.CountAsync() >= 4);
        Assert.True(await db.CatalogItems.CountAsync() >= 7);
        Assert.Equal(5, await db.Quotations.CountAsync());
        Assert.Equal("Acme Solutions Co., Ltd.", (await db.CompanySettings.SingleAsync()).CompanyName);
    }

    [Fact]
    public async Task StartingAgain_NeverAddsSamplesToARealDatabaseThatIsAlreadyInUse()
    {
        var factory = Open("inuse.db");
        await new DbInitializer(factory, new CalculationService()).InitializeAsync();
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.Customers.Add(new ArcAndOffice.Models.Customer { CompanyName = "My first customer" });
            await db.SaveChangesAsync();
        }

        await new DbInitializer(factory, new CalculationService()).InitializeAsync();   // the next launch

        await using var check = await factory.CreateDbContextAsync();
        Assert.Equal(new[] { "My first customer" }, await check.Customers.Select(c => c.CompanyName).ToListAsync());
    }

    [Fact]
    public void DemoDataIsAnExplicitOptIn()
    {
        var before = Environment.GetEnvironmentVariable(DbInitializer.DemoDataVariable);
        try
        {
            Environment.SetEnvironmentVariable(DbInitializer.DemoDataVariable, null);
            Assert.False(DbInitializer.DemoDataRequested);
            Environment.SetEnvironmentVariable(DbInitializer.DemoDataVariable, "0");
            Assert.False(DbInitializer.DemoDataRequested);
            Environment.SetEnvironmentVariable(DbInitializer.DemoDataVariable, "1");
            Assert.True(DbInitializer.DemoDataRequested);
        }
        finally { Environment.SetEnvironmentVariable(DbInitializer.DemoDataVariable, before); }
    }
}

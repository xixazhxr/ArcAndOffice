using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace QuotationCalculationGenerator.Data;

/// <summary>Used only by the `dotnet ef` tooling to create migrations.</summary>
public class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(AppPaths.ConnectionString)
            .Options;
        return new AppDbContext(options);
    }
}

using Microsoft.EntityFrameworkCore;
using ArcAndOffice.Models;
using ArcAndOffice.Security;

namespace ArcAndOffice.Data.Repositories;

public interface ICatalogRepository
{
    Task<List<CatalogItem>> GetAllAsync(bool activeOnly = false);
    Task<CatalogItem> SaveAsync(CatalogItem item);
    Task DeleteAsync(int id);
}

public class CatalogRepository : ICatalogRepository
{
    private readonly IDbContextFactory<AppDbContext> _factory;
    private readonly ICurrentUser _user;
    private readonly IAuditService? _audit;

    public CatalogRepository(IDbContextFactory<AppDbContext> factory, ICurrentUser user, IAuditService? audit = null)
    {
        _factory = factory;
        _user = user;
        _audit = audit;
    }

    public async Task<List<CatalogItem>> GetAllAsync(bool activeOnly = false)
    {
        _user.Require(Permission.ViewCatalog);
        await using var db = await _factory.CreateDbContextAsync();
        var query = db.CatalogItems.AsNoTracking();
        if (activeOnly) query = query.Where(c => c.IsActive);
        return await query.OrderBy(c => c.Code).ThenBy(c => c.Name).ToListAsync();
    }

    public async Task<CatalogItem> SaveAsync(CatalogItem item)
    {
        _user.Require(Permission.ManageCatalog);
        await using var db = await _factory.CreateDbContextAsync();
        var entity = item.Clone();
        var isNew = entity.Id == 0;
        if (isNew) db.CatalogItems.Add(entity);
        else db.CatalogItems.Update(entity);
        await db.SaveChangesAsync();
        await _audit.TryLogAsync(isNew ? "Product added" : "Product updated", $"{entity.DisplayName}, price {entity.UnitPrice.ToString("N2", System.Globalization.CultureInfo.InvariantCulture)}");
        return entity;
    }

    public async Task DeleteAsync(int id)
    {
        _user.Require(Permission.ManageCatalog);
        await using var db = await _factory.CreateDbContextAsync();
        var name = await db.CatalogItems.Where(c => c.Id == id).Select(c => c.Name).FirstOrDefaultAsync();
        await db.CatalogItems.Where(c => c.Id == id).ExecuteDeleteAsync();
        if (name is not null) await _audit.TryLogAsync("Product deleted", name);
    }
}

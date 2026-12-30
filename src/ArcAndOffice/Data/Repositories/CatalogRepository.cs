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

    public CatalogRepository(IDbContextFactory<AppDbContext> factory, ICurrentUser user)
    {
        _factory = factory;
        _user = user;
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
        if (entity.Id == 0) db.CatalogItems.Add(entity);
        else db.CatalogItems.Update(entity);
        await db.SaveChangesAsync();
        return entity;
    }

    public async Task DeleteAsync(int id)
    {
        _user.Require(Permission.ManageCatalog);
        await using var db = await _factory.CreateDbContextAsync();
        await db.CatalogItems.Where(c => c.Id == id).ExecuteDeleteAsync();
    }
}

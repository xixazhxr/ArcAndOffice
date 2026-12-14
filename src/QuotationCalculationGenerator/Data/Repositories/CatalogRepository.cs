using Microsoft.EntityFrameworkCore;
using QuotationCalculationGenerator.Models;

namespace QuotationCalculationGenerator.Data.Repositories;

public interface ICatalogRepository
{
    Task<List<CatalogItem>> GetAllAsync(bool activeOnly = false);
    Task<CatalogItem> SaveAsync(CatalogItem item);
    Task DeleteAsync(int id);
}

public class CatalogRepository : ICatalogRepository
{
    private readonly IDbContextFactory<AppDbContext> _factory;
    public CatalogRepository(IDbContextFactory<AppDbContext> factory) => _factory = factory;

    public async Task<List<CatalogItem>> GetAllAsync(bool activeOnly = false)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var query = db.CatalogItems.AsNoTracking();
        if (activeOnly) query = query.Where(c => c.IsActive);
        return await query.OrderBy(c => c.Code).ThenBy(c => c.Name).ToListAsync();
    }

    public async Task<CatalogItem> SaveAsync(CatalogItem item)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var entity = item.Clone();
        if (entity.Id == 0) db.CatalogItems.Add(entity);
        else db.CatalogItems.Update(entity);
        await db.SaveChangesAsync();
        return entity;
    }

    public async Task DeleteAsync(int id)
    {
        await using var db = await _factory.CreateDbContextAsync();
        await db.CatalogItems.Where(c => c.Id == id).ExecuteDeleteAsync();
    }
}

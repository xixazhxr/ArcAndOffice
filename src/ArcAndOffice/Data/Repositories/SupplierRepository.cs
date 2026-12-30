using Microsoft.EntityFrameworkCore;
using ArcAndOffice.Models;
using ArcAndOffice.Security;

namespace ArcAndOffice.Data.Repositories;

public interface ISupplierRepository
{
    Task<List<Supplier>> GetAllAsync();
    Task<Supplier> SaveAsync(Supplier supplier);
    Task DeleteAsync(int id);
}

public class SupplierRepository : ISupplierRepository
{
    private readonly IDbContextFactory<AppDbContext> _factory;
    private readonly ICurrentUser _user;

    public SupplierRepository(IDbContextFactory<AppDbContext> factory, ICurrentUser user)
    {
        _factory = factory;
        _user = user;
    }

    public async Task<List<Supplier>> GetAllAsync()
    {
        _user.Require(Permission.ViewSuppliers);
        await using var db = await _factory.CreateDbContextAsync();
        return await db.Suppliers.AsNoTracking().OrderBy(s => s.CompanyName).ToListAsync();
    }

    public async Task<Supplier> SaveAsync(Supplier supplier)
    {
        _user.Require(Permission.ManageSuppliers);
        if (string.IsNullOrWhiteSpace(supplier.CompanyName))
            throw new InvalidOperationException("Enter the supplier's company name.");

        await using var db = await _factory.CreateDbContextAsync();
        var entity = supplier.Clone();
        entity.CompanyName = entity.CompanyName.Trim();
        if (entity.Id == 0) db.Suppliers.Add(entity);
        else db.Suppliers.Update(entity);
        await db.SaveChangesAsync();
        return entity;
    }

    /// <summary>Removes the supplier. Documents filed against it are kept; only their link is cleared.</summary>
    public async Task DeleteAsync(int id)
    {
        _user.Require(Permission.ManageSuppliers);
        await using var db = await _factory.CreateDbContextAsync();
        if (await db.SupplierBills.AnyAsync(b => b.SupplierId == id))
            throw new InvalidOperationException("This supplier has bills on record, so it is kept for your accounts and cannot be deleted.");
        await db.Suppliers.Where(s => s.Id == id).ExecuteDeleteAsync();
    }
}

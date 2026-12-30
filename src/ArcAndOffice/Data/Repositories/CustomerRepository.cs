using Microsoft.EntityFrameworkCore;
using ArcAndOffice.Models;
using ArcAndOffice.Security;

namespace ArcAndOffice.Data.Repositories;

public interface ICustomerRepository
{
    Task<List<Customer>> GetAllAsync();
    Task<Customer> SaveAsync(Customer customer);
    Task DeleteAsync(int id);
}

public class CustomerRepository : ICustomerRepository
{
    private readonly IDbContextFactory<AppDbContext> _factory;
    private readonly ICurrentUser _user;
    private readonly IAuditService? _audit;

    public CustomerRepository(IDbContextFactory<AppDbContext> factory, ICurrentUser user, IAuditService? audit = null)
    {
        _factory = factory;
        _user = user;
        _audit = audit;
    }

    public async Task<List<Customer>> GetAllAsync()
    {
        _user.Require(Permission.ViewCustomers);
        await using var db = await _factory.CreateDbContextAsync();
        return await db.Customers.AsNoTracking().OrderBy(c => c.CompanyName).ToListAsync();
    }

    public async Task<Customer> SaveAsync(Customer customer)
    {
        _user.Require(Permission.ManageCustomers);
        await using var db = await _factory.CreateDbContextAsync();
        var entity = customer.Clone();
        entity.Quotations = new List<Quotation>();
        var isNew = entity.Id == 0;
        if (isNew) db.Customers.Add(entity);
        else db.Customers.Update(entity);
        await db.SaveChangesAsync();
        await _audit.TryLogAsync(isNew ? "Customer added" : "Customer updated", entity.CompanyName);
        return entity;
    }

    public async Task DeleteAsync(int id)
    {
        _user.Require(Permission.ManageCustomers);
        await using var db = await _factory.CreateDbContextAsync();
        var name = await db.Customers.Where(c => c.Id == id).Select(c => c.CompanyName).FirstOrDefaultAsync();
        // Quotations keep their client snapshot; only the link is removed.
        await db.Quotations.Where(q => q.CustomerId == id)
            .ExecuteUpdateAsync(s => s.SetProperty(q => q.CustomerId, (int?)null));
        await db.Customers.Where(c => c.Id == id).ExecuteDeleteAsync();
        if (name is not null) await _audit.TryLogAsync("Customer deleted", name);
    }
}

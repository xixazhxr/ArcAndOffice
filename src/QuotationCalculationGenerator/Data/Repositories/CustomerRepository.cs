using Microsoft.EntityFrameworkCore;
using QuotationCalculationGenerator.Models;

namespace QuotationCalculationGenerator.Data.Repositories;

public interface ICustomerRepository
{
    Task<List<Customer>> GetAllAsync();
    Task<Customer> SaveAsync(Customer customer);
    Task DeleteAsync(int id);
}

public class CustomerRepository : ICustomerRepository
{
    private readonly IDbContextFactory<AppDbContext> _factory;
    public CustomerRepository(IDbContextFactory<AppDbContext> factory) => _factory = factory;

    public async Task<List<Customer>> GetAllAsync()
    {
        await using var db = await _factory.CreateDbContextAsync();
        return await db.Customers.AsNoTracking().OrderBy(c => c.CompanyName).ToListAsync();
    }

    public async Task<Customer> SaveAsync(Customer customer)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var entity = customer.Clone();
        entity.Quotations = new List<Quotation>();
        if (entity.Id == 0) db.Customers.Add(entity);
        else db.Customers.Update(entity);
        await db.SaveChangesAsync();
        return entity;
    }

    public async Task DeleteAsync(int id)
    {
        await using var db = await _factory.CreateDbContextAsync();
        // Quotations keep their client snapshot; only the link is removed.
        await db.Quotations.Where(q => q.CustomerId == id)
            .ExecuteUpdateAsync(s => s.SetProperty(q => q.CustomerId, (int?)null));
        await db.Customers.Where(c => c.Id == id).ExecuteDeleteAsync();
    }
}

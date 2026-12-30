using Microsoft.EntityFrameworkCore;
using ArcAndOffice.Models;
using ArcAndOffice.Security;

namespace ArcAndOffice.Data.Repositories;

public interface ISettingsRepository
{
    Task<CompanySettings> GetAsync();
    Task SaveAsync(CompanySettings settings);

    Task<List<TermsTemplate>> GetTermsTemplatesAsync();
    Task<TermsTemplate> SaveTermsTemplateAsync(TermsTemplate template);
    Task DeleteTermsTemplateAsync(int id);
}

public class SettingsRepository : ISettingsRepository
{
    private readonly IDbContextFactory<AppDbContext> _factory;
    private readonly ICurrentUser _user;

    public SettingsRepository(IDbContextFactory<AppDbContext> factory, ICurrentUser user)
    {
        _factory = factory;
        _user = user;
    }

    public async Task<CompanySettings> GetAsync()
    {
        await using var db = await _factory.CreateDbContextAsync();
        var settings = await db.CompanySettings.AsNoTracking().FirstOrDefaultAsync();
        if (settings is not null) return settings;

        settings = new CompanySettings();
        db.CompanySettings.Add(settings);
        await db.SaveChangesAsync();
        return settings;
    }

    public async Task SaveAsync(CompanySettings settings)
    {
        _user.Require(Permission.ManageSettings);
        await using var db = await _factory.CreateDbContextAsync();
        settings.Id = CompanySettings.SingletonId;
        var exists = await db.CompanySettings.AnyAsync(s => s.Id == settings.Id);
        if (exists) db.CompanySettings.Update(settings);
        else db.CompanySettings.Add(settings);
        await db.SaveChangesAsync();
    }

    public async Task<List<TermsTemplate>> GetTermsTemplatesAsync()
    {
        await using var db = await _factory.CreateDbContextAsync();
        return await db.TermsTemplates.AsNoTracking().OrderBy(t => t.Name).ToListAsync();
    }

    /// <summary>Inserts a template, or overwrites the content of an existing one with the same name.</summary>
    public async Task<TermsTemplate> SaveTermsTemplateAsync(TermsTemplate template)
    {
        _user.Require(Permission.ManageSettings);
        await using var db = await _factory.CreateDbContextAsync();
        var existing = await db.TermsTemplates.FirstOrDefaultAsync(t => t.Name == template.Name);
        if (existing is not null)
        {
            existing.Content = template.Content;
            await db.SaveChangesAsync();
            return existing;
        }

        db.TermsTemplates.Add(template);
        await db.SaveChangesAsync();
        return template;
    }

    public async Task DeleteTermsTemplateAsync(int id)
    {
        _user.Require(Permission.ManageSettings);
        await using var db = await _factory.CreateDbContextAsync();
        await db.TermsTemplates.Where(t => t.Id == id).ExecuteDeleteAsync();
    }
}

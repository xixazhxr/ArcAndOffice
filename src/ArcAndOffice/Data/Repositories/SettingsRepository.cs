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
    private readonly IAuditService? _audit;

    public SettingsRepository(IDbContextFactory<AppDbContext> factory, ICurrentUser user, IAuditService? audit = null)
    {
        _factory = factory;
        _user = user;
        _audit = audit;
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
        var before = await db.CompanySettings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == settings.Id);
        if (before is not null) db.CompanySettings.Update(settings);
        else db.CompanySettings.Add(settings);
        await db.SaveChangesAsync();

        // Which settings changed, not their values: the bank details and tax id are not for a log.
        var changed = before is null ? [] : ChangedSettings(before, settings);
        if (before is null || changed.Count > 0)
            await _audit.TryLogAsync("Company settings changed", before is null ? "First saved" : string.Join(", ", changed));
    }

    private static List<string> ChangedSettings(CompanySettings a, CompanySettings b)
    {
        var changed = new List<string>();
        foreach (var p in typeof(CompanySettings).GetProperties().Where(p => p.CanRead && p.CanWrite && p.Name != nameof(CompanySettings.Id)))
            if (!Equals(p.GetValue(a), p.GetValue(b))) changed.Add(p.Name);
        return changed;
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
            await _audit.TryLogAsync("Terms template updated", existing.Name);
            return existing;
        }

        db.TermsTemplates.Add(template);
        await db.SaveChangesAsync();
        await _audit.TryLogAsync("Terms template added", template.Name);
        return template;
    }

    public async Task DeleteTermsTemplateAsync(int id)
    {
        _user.Require(Permission.ManageSettings);
        await using var db = await _factory.CreateDbContextAsync();
        var name = await db.TermsTemplates.Where(t => t.Id == id).Select(t => t.Name).FirstOrDefaultAsync();
        await db.TermsTemplates.Where(t => t.Id == id).ExecuteDeleteAsync();
        if (name is not null) await _audit.TryLogAsync("Terms template deleted", name);
    }
}

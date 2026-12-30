using Microsoft.EntityFrameworkCore;
using ArcAndOffice.Data;

namespace ArcAndOffice.Security;

/// <summary>Remembers, per person, whether the first-time guide has been finished or skipped.</summary>
public interface IGuideService
{
    /// <summary>True for a signed-in person who has not yet finished or skipped the guide.</summary>
    Task<bool> NeedsGuideAsync();

    /// <summary>Records that the signed-in person has dealt with the guide, so it does not open by itself again.</summary>
    Task MarkSeenAsync();
}

public sealed class GuideService : IGuideService
{
    private readonly IDbContextFactory<AppDbContext> _factory;
    private readonly ICurrentUser _user;

    public GuideService(IDbContextFactory<AppDbContext> factory, ICurrentUser user)
    {
        _factory = factory;
        _user = user;
    }

    public async Task<bool> NeedsGuideAsync()
    {
        if (_user.User?.Id is not { } id) return false;
        await using var db = await _factory.CreateDbContextAsync();
        var row = await db.Users.AsNoTracking().Where(u => u.Id == id).Select(u => new { u.GuideSeen }).FirstOrDefaultAsync();
        return row is { GuideSeen: false };
    }

    public async Task MarkSeenAsync()
    {
        if (_user.User?.Id is not { } id) return;
        await using var db = await _factory.CreateDbContextAsync();
        await db.Users.Where(u => u.Id == id).ExecuteUpdateAsync(s => s.SetProperty(u => u.GuideSeen, true));
    }
}

using Microsoft.EntityFrameworkCore;
using ArcAndOffice.Data;
using ArcAndOffice.Models;

namespace ArcAndOffice.Security;

public interface IAuditService
{
    /// <summary>Records an action by the signed-in user. Pass <paramref name="username"/> for events with nobody signed in.</summary>
    Task LogAsync(string action, string? details = null, string? username = null, int? userId = null);

    /// <summary>Newest first. Needs <see cref="Permission.ViewAuditLog"/>.</summary>
    Task<List<AuditLogEntry>> GetRecentAsync(int count = 500, string? search = null);
}

/// <summary>The activity log. Entries are only added, never edited or removed by the app.</summary>
public sealed class AuditService : IAuditService
{
    private readonly IDbContextFactory<AppDbContext> _factory;
    private readonly ICurrentUser _current;
    private readonly TimeProvider _time;

    public AuditService(IDbContextFactory<AppDbContext> factory, ICurrentUser current, TimeProvider time)
    {
        _factory = factory;
        _current = current;
        _time = time;
    }

    public async Task LogAsync(string action, string? details = null, string? username = null, int? userId = null)
    {
        await using var db = await _factory.CreateDbContextAsync();
        db.AuditLogs.Add(new AuditLogEntry
        {
            TimestampUtc = _time.GetUtcNow().UtcDateTime,
            UserId = userId ?? _current.User?.Id,
            Username = username ?? _current.User?.Username ?? "(nobody)",
            Action = action,
            Details = details
        });
        await db.SaveChangesAsync();
    }

    public async Task<List<AuditLogEntry>> GetRecentAsync(int count = 500, string? search = null)
    {
        _current.Require(Permission.ViewAuditLog);
        await using var db = await _factory.CreateDbContextAsync();
        IQueryable<AuditLogEntry> query = db.AuditLogs.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(e => EF.Functions.Like(e.Username, $"%{term}%")
                                  || EF.Functions.Like(e.Action, $"%{term}%")
                                  || (e.Details != null && EF.Functions.Like(e.Details, $"%{term}%")));
        }
        return await query.OrderByDescending(e => e.Id).Take(count).ToListAsync();
    }
}

/// <summary>How the data layer writes to the activity log without ever failing the action it is recording.</summary>
public static class AuditExtensions
{
    /// <summary>
    /// Writes an entry if an audit service is present. By then the business change is already saved, so a problem writing
    /// the entry is reported in the application log instead of being thrown at someone whose invoice was in fact issued.
    /// </summary>
    public static async Task TryLogAsync(this IAuditService? audit, string action, string? details = null)
    {
        if (audit is null) return;
        try
        {
            await audit.LogAsync(action, details);
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Could not write the activity log entry '{Action}'", action);
        }
    }
}

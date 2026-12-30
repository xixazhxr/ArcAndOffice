using Microsoft.EntityFrameworkCore;
using ArcAndOffice.Data;
using ArcAndOffice.Models;

namespace ArcAndOffice.Security;

/// <summary>Account administration. Every method needs <see cref="Permission.ManageUsers"/>.</summary>
public interface IUserService
{
    Task<List<AppUser>> GetAllAsync();

    /// <summary>Creates an account with a one-time password the new user must change at first sign-in.</summary>
    Task<(AppUser User, string TemporaryPassword)> CreateAsync(string username, string displayName, string? email, UserRole role);

    Task UpdateAsync(int id, string displayName, string? email, UserRole role, bool isActive);

    /// <summary>Gives the user a new one-time password and clears any sign-in lock. Returns the password.</summary>
    Task<string> ResetPasswordAsync(int id);

    /// <summary>
    /// Removes the account for good. Not your own account, and never the last active administrator. The activity log
    /// keeps the person's name against what they did.
    /// </summary>
    Task DeleteAsync(int id);
}

public sealed class UserService : IUserService
{
    private readonly IDbContextFactory<AppDbContext> _factory;
    private readonly IPasswordHasher _hasher;
    private readonly ISessionService _session;
    private readonly IAuditService _audit;
    private readonly TimeProvider _time;

    public UserService(IDbContextFactory<AppDbContext> factory, IPasswordHasher hasher, ISessionService session,
        IAuditService audit, TimeProvider time)
    {
        _factory = factory;
        _hasher = hasher;
        _session = session;
        _audit = audit;
        _time = time;
    }

    private DateTime Now => _time.GetUtcNow().UtcDateTime;

    public async Task<List<AppUser>> GetAllAsync()
    {
        _session.Require(Permission.ManageUsers);
        await using var db = await _factory.CreateDbContextAsync();
        return await db.Users.AsNoTracking().OrderBy(u => u.DisplayName).ToListAsync();
    }

    public async Task<(AppUser User, string TemporaryPassword)> CreateAsync(string username, string displayName, string? email, UserRole role)
    {
        _session.Require(Permission.ManageUsers);
        username = username?.Trim() ?? string.Empty;
        displayName = displayName?.Trim() ?? string.Empty;
        if (AccountRules.CheckUsername(username) is { } problem) throw new InvalidOperationException(problem);
        if (displayName.Length == 0) throw new InvalidOperationException("Enter the person's name.");

        await using var db = await _factory.CreateDbContextAsync();
        var normalized = AccountRules.Normalize(username);
        if (await db.Users.AnyAsync(u => u.NormalizedUsername == normalized))
            throw new InvalidOperationException($"The username '{username}' is already taken.");

        var temporary = AccountRules.GenerateTemporaryPassword();
        var user = new AppUser
        {
            Username = username,
            NormalizedUsername = normalized,
            DisplayName = displayName,
            Email = string.IsNullOrWhiteSpace(email) ? null : email.Trim(),
            PasswordHash = _hasher.Hash(temporary),
            Role = role,
            IsActive = true,
            MustChangePassword = true,
            CreatedUtc = Now,
            UpdatedUtc = Now
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        await _audit.LogAsync("User created", $"Account '{username}' with role {role}");
        return (user, temporary);
    }

    public async Task UpdateAsync(int id, string displayName, string? email, UserRole role, bool isActive)
    {
        _session.Require(Permission.ManageUsers);
        displayName = displayName?.Trim() ?? string.Empty;
        if (displayName.Length == 0) throw new InvalidOperationException("Enter the person's name.");

        await using var db = await _factory.CreateDbContextAsync();
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id)
                   ?? throw new InvalidOperationException("That user no longer exists.");

        if (!isActive && _session.User?.Id == id)
            throw new InvalidOperationException("You cannot deactivate your own account.");

        // Someone must always be able to manage users, or nobody could fix a mistake.
        var losesAdminRights = user.IsActive && user.Role == UserRole.Administrator
                               && (!isActive || role != UserRole.Administrator);
        if (losesAdminRights && !await db.Users.AnyAsync(u => u.Id != id && u.IsActive && u.Role == UserRole.Administrator))
            throw new InvalidOperationException("There must always be at least one active administrator.");

        var changes = new List<string>();
        if (user.Role != role) changes.Add($"role {user.Role} to {role}");
        if (user.IsActive != isActive) changes.Add(isActive ? "reactivated" : "deactivated");
        if (user.DisplayName != displayName) changes.Add("name changed");

        user.DisplayName = displayName;
        user.Email = string.IsNullOrWhiteSpace(email) ? null : email.Trim();
        user.Role = role;
        user.IsActive = isActive;
        user.UpdatedUtc = Now;
        await db.SaveChangesAsync();

        if (_session.User?.Id == id) _session.UpdateRole(role);
        if (changes.Count > 0)
            await _audit.LogAsync("User updated", $"Account '{user.Username}': {string.Join(", ", changes)}");
    }

    public async Task<string> ResetPasswordAsync(int id)
    {
        _session.Require(Permission.ManageUsers);
        await using var db = await _factory.CreateDbContextAsync();
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id)
                   ?? throw new InvalidOperationException("That user no longer exists.");

        var temporary = AccountRules.GenerateTemporaryPassword();
        user.PasswordHash = _hasher.Hash(temporary);
        user.MustChangePassword = true;
        user.FailedLoginCount = 0;
        user.LockedUntilUtc = null;
        user.UpdatedUtc = Now;
        await db.SaveChangesAsync();
        await _audit.LogAsync("Password reset", $"Account '{user.Username}'");
        return temporary;
    }

    public async Task DeleteAsync(int id)
    {
        _session.Require(Permission.ManageUsers);
        if (_session.User?.Id == id)
            throw new InvalidOperationException("You cannot delete your own account.");

        await using var db = await _factory.CreateDbContextAsync();
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id)
                   ?? throw new InvalidOperationException("That user no longer exists.");

        // Someone must always be able to manage users, or nobody could fix a mistake.
        if (user.IsActive && user.Role == UserRole.Administrator
            && !await db.Users.AnyAsync(u => u.Id != id && u.IsActive && u.Role == UserRole.Administrator))
            throw new InvalidOperationException("There must always be at least one active administrator.");

        db.Users.Remove(user);
        await db.SaveChangesAsync();
        await _audit.LogAsync("User deleted", $"Account '{user.Username}' ({user.Role})");
    }
}

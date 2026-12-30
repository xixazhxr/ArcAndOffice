using Microsoft.EntityFrameworkCore;
using ArcAndOffice.Data;
using ArcAndOffice.Models;

namespace ArcAndOffice.Security;

public sealed record LoginResult(bool Success, string? Error = null, bool MustChangePassword = false);

public interface IAuthService
{
    /// <summary>False on a fresh install, which means the first administrator has to be created.</summary>
    Task<bool> HasAnyUserAsync();

    /// <summary>First-run setup. Refuses once any account exists.</summary>
    Task<LoginResult> CreateFirstAdministratorAsync(string username, string displayName, string password);

    Task<LoginResult> LoginAsync(string username, string password);

    /// <summary>Checks the signed-in user's own password again, to unlock a timed-out session.</summary>
    Task<bool> VerifyPasswordAsync(string password);

    /// <summary>Changes the signed-in user's password. Returns a plain-words problem, or null on success.</summary>
    Task<string?> ChangePasswordAsync(string currentPassword, string newPassword);

    Task SignOutAsync(string reason = "Signed out");
}

public sealed class AuthService : IAuthService
{
    public const int MaxFailedAttempts = 5;
    public static readonly TimeSpan LockDuration = TimeSpan.FromMinutes(15);

    private const string WrongCredentials = "The username or password is not correct.";

    private readonly IDbContextFactory<AppDbContext> _factory;
    private readonly IPasswordHasher _hasher;
    private readonly ISessionService _session;
    private readonly IAuditService _audit;
    private readonly TimeProvider _time;
    private readonly Lazy<string> _dummyHash;

    public AuthService(IDbContextFactory<AppDbContext> factory, IPasswordHasher hasher, ISessionService session,
        IAuditService audit, TimeProvider time)
    {
        _factory = factory;
        _hasher = hasher;
        _session = session;
        _audit = audit;
        _time = time;
        // Checked against when the username does not exist, so a wrong username takes as long as a wrong password.
        _dummyHash = new Lazy<string>(() => hasher.Hash("not-a-real-password"));
    }

    private DateTime Now => _time.GetUtcNow().UtcDateTime;

    public async Task<bool> HasAnyUserAsync()
    {
        await using var db = await _factory.CreateDbContextAsync();
        return await db.Users.AnyAsync();
    }

    public async Task<LoginResult> CreateFirstAdministratorAsync(string username, string displayName, string password)
    {
        username = username?.Trim() ?? string.Empty;
        displayName = displayName?.Trim() ?? string.Empty;
        if (AccountRules.CheckUsername(username) is { } usernameProblem) return new(false, usernameProblem);
        if (displayName.Length == 0) return new(false, "Enter your name.");
        if (AccountRules.CheckPassword(password, username) is { } passwordProblem) return new(false, passwordProblem);

        await using var db = await _factory.CreateDbContextAsync();
        if (await db.Users.AnyAsync())
            return new(false, "An account already exists. Sign in instead.");

        var user = new AppUser
        {
            Username = username,
            NormalizedUsername = AccountRules.Normalize(username),
            DisplayName = displayName,
            PasswordHash = _hasher.Hash(password),
            Role = UserRole.Administrator,
            IsActive = true,
            LastLoginUtc = Now,
            CreatedUtc = Now,
            UpdatedUtc = Now
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();

        _session.SignIn(ToSession(user));
        await _audit.LogAsync("First administrator created", $"Account '{user.Username}'");
        return new(true);
    }

    public async Task<LoginResult> LoginAsync(string username, string password)
    {
        username = username?.Trim() ?? string.Empty;
        if (username.Length == 0 || string.IsNullOrEmpty(password))
            return new(false, "Enter your username and password.");

        await using var db = await _factory.CreateDbContextAsync();
        var normalized = AccountRules.Normalize(username);
        var user = await db.Users.FirstOrDefaultAsync(u => u.NormalizedUsername == normalized);

        if (user is null)
        {
            _hasher.Verify(password, _dummyHash.Value);
            await _audit.LogAsync("Sign-in failed", "Unknown username", username);
            return new(false, WrongCredentials);
        }

        if (user.LockedUntilUtc is { } until && until > Now)
        {
            var minutes = Math.Max(1, (int)Math.Ceiling((until - Now).TotalMinutes));
            await _audit.LogAsync("Sign-in refused", "Account is locked", user.Username, user.Id);
            return new(false, $"This account is locked after too many wrong passwords. Try again in {minutes} minute{(minutes == 1 ? "" : "s")}.");
        }

        if (!_hasher.Verify(password, user.PasswordHash))
        {
            user.FailedLoginCount++;
            var locked = user.FailedLoginCount >= MaxFailedAttempts;
            if (locked)
            {
                user.LockedUntilUtc = Now + LockDuration;
                user.FailedLoginCount = 0;
            }
            user.UpdatedUtc = Now;
            await db.SaveChangesAsync();
            await _audit.LogAsync(locked ? "Account locked" : "Sign-in failed",
                locked ? $"{MaxFailedAttempts} wrong passwords in a row; locked for {(int)LockDuration.TotalMinutes} minutes" : "Wrong password",
                user.Username, user.Id);
            return new(false, locked
                ? $"Too many wrong passwords. The account is locked for {(int)LockDuration.TotalMinutes} minutes."
                : WrongCredentials);
        }

        if (!user.IsActive)
        {
            await _audit.LogAsync("Sign-in refused", "Account is deactivated", user.Username, user.Id);
            return new(false, "This account has been deactivated. Ask an administrator.");
        }

        user.FailedLoginCount = 0;
        user.LockedUntilUtc = null;
        user.LastLoginUtc = Now;
        user.UpdatedUtc = Now;
        await db.SaveChangesAsync();

        _session.SignIn(ToSession(user));
        await _audit.LogAsync("Signed in");
        return new(true, MustChangePassword: user.MustChangePassword);
    }

    public async Task<bool> VerifyPasswordAsync(string password)
    {
        if (_session.User is not { } current || string.IsNullOrEmpty(password)) return false;
        await using var db = await _factory.CreateDbContextAsync();
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == current.Id);
        var ok = user is not null && user.IsActive && _hasher.Verify(password, user.PasswordHash);
        if (!ok) await _audit.LogAsync("Unlock failed", "Wrong password");
        return ok;
    }

    public async Task<string?> ChangePasswordAsync(string currentPassword, string newPassword)
    {
        if (_session.User is not { } current) return "You are not signed in.";

        await using var db = await _factory.CreateDbContextAsync();
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == current.Id);
        if (user is null || !_hasher.Verify(currentPassword ?? string.Empty, user.PasswordHash))
        {
            await _audit.LogAsync("Password change failed", "Current password was wrong");
            return "The current password is not correct.";
        }

        if (AccountRules.CheckPassword(newPassword, user.Username) is { } problem) return problem;
        if (newPassword == currentPassword) return "The new password must be different from the current one.";

        user.PasswordHash = _hasher.Hash(newPassword);
        user.MustChangePassword = false;
        user.UpdatedUtc = Now;
        await db.SaveChangesAsync();
        await _audit.LogAsync("Password changed");
        return null;
    }

    public async Task SignOutAsync(string reason = "Signed out")
    {
        if (!_session.IsAuthenticated) return;
        await _audit.LogAsync(reason);
        _session.SignOut();
    }

    private static SessionUser ToSession(AppUser u) => new(u.Id, u.Username, u.DisplayName, u.Role);
}

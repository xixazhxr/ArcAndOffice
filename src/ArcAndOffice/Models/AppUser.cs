using ArcAndOffice.Security;

namespace ArcAndOffice.Models;

/// <summary>A person who can sign in. The password itself is never stored, only a salted hash.</summary>
public class AppUser
{
    public int Id { get; set; }

    /// <summary>The login name as it was typed when the account was made.</summary>
    public string Username { get; set; } = string.Empty;

    /// <summary>Upper-case form used for lookups and the unique index, so "Sara" and "SARA" are the same account.</summary>
    public string NormalizedUsername { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;
    public string? Email { get; set; }

    /// <summary>Format "PBKDF2-SHA256$iterations$salt$hash" (see <see cref="PasswordHasher"/>).</summary>
    public string PasswordHash { get; set; } = string.Empty;

    public UserRole Role { get; set; } = UserRole.Staff;
    public bool IsActive { get; set; } = true;

    /// <summary>Set after an administrator resets the password: the user must choose their own before working.</summary>
    public bool MustChangePassword { get; set; }

    /// <summary>True once this person has finished or skipped the first-time guide, so it is not shown again on its own.</summary>
    public bool GuideSeen { get; set; }

    public int FailedLoginCount { get; set; }
    public DateTime? LockedUntilUtc { get; set; }
    public DateTime? LastLoginUtc { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }

    public string RoleLabel => Role.ToString();
    public string StatusLabel => IsActive ? "Active" : "Deactivated";
    public string LastLoginLabel => LastLoginUtc is { } t ? t.ToLocalTime().ToString("g") : "Never";
}

/// <summary>One line of the activity log: who did what, and when. Entries are only ever added.</summary>
public class AuditLogEntry
{
    public int Id { get; set; }
    public DateTime TimestampUtc { get; set; }

    /// <summary>Null for events with no signed-in user (a failed sign-in, first-run setup).</summary>
    public int? UserId { get; set; }

    /// <summary>Kept as text so the entry still reads correctly if the user is later renamed or removed.</summary>
    public string Username { get; set; } = string.Empty;

    public string Action { get; set; } = string.Empty;
    public string? Details { get; set; }
}

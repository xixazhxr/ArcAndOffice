namespace ArcAndOffice.Security;

/// <summary>Who is signed in. Holds no password data.</summary>
public sealed record SessionUser(int Id, string Username, string DisplayName, UserRole Role);

/// <summary>Raised when a signed-in user does something their role does not allow.</summary>
public sealed class PermissionDeniedException : Exception
{
    public PermissionDeniedException(string message) : base(message) { }
}

/// <summary>The signed-in user and the permission check used by the data layer.</summary>
public interface ICurrentUser
{
    SessionUser? User { get; }
    bool IsAuthenticated { get; }
    bool Has(Permission permission);

    /// <summary>Throws <see cref="PermissionDeniedException"/> unless the signed-in user holds the permission.</summary>
    void Require(Permission permission);
}

public interface ISessionService : ICurrentUser
{
    event EventHandler? Changed;
    void SignIn(SessionUser user);
    void SignOut();

    /// <summary>Applies a role change made to the signed-in user, so it takes effect without signing in again.</summary>
    void UpdateRole(UserRole role);
}

public sealed class SessionService : ISessionService
{
    public SessionUser? User { get; private set; }
    public bool IsAuthenticated => User is not null;
    public event EventHandler? Changed;

    public bool Has(Permission permission) => User is { } u && RolePermissions.Has(u.Role, permission);

    public void Require(Permission permission)
    {
        if (User is null)
            throw new PermissionDeniedException("You are not signed in.");
        if (!RolePermissions.Has(User.Role, permission))
            throw new PermissionDeniedException(
                $"Your role ({User.Role}) is not allowed to {RolePermissions.Describe(permission)}. Ask an administrator if you need this.");
    }

    public void SignIn(SessionUser user)
    {
        User = user;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void SignOut()
    {
        User = null;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void UpdateRole(UserRole role)
    {
        if (User is null) return;
        User = User with { Role = role };
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

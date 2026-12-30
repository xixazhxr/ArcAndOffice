using ArcAndOffice.Security;

namespace ArcAndOffice.Tests;

/// <summary>Signed-in users for tests that are about something other than permissions.</summary>
internal static class TestAccess
{
    public static SessionService As(UserRole role)
    {
        var session = new SessionService();
        session.SignIn(new SessionUser(1, role.ToString().ToLowerInvariant(), role.ToString(), role));
        return session;
    }

    /// <summary>Can do everything, so existing business-rule tests are unaffected by permissions.</summary>
    public static SessionService Admin => As(UserRole.Administrator);
}

using System.Security.Cryptography;

namespace ArcAndOffice.Security;

public interface IPasswordHasher
{
    string Hash(string password);
    bool Verify(string password, string storedHash);
}

/// <summary>
/// PBKDF2 with HMAC-SHA256 and a random salt per password (a standard, built-in algorithm).
/// Stored as <c>PBKDF2-SHA256$iterations$salt$hash</c>, so the iteration count can be raised later and old
/// hashes still verify.
/// </summary>
public sealed class PasswordHasher : IPasswordHasher
{
    private const string Prefix = "PBKDF2-SHA256";
    private const int Iterations = 600_000;   // OWASP's 2023 recommendation for PBKDF2-HMAC-SHA256
    private const int SaltBytes = 16;
    private const int HashBytes = 32;
    private const int MaxAcceptedIterations = 5_000_000;   // a tampered row must not be able to stall the sign-in

    public string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, HashBytes);
        return $"{Prefix}${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    public bool Verify(string password, string storedHash)
    {
        var parts = storedHash.Split('$');
        if (parts.Length != 4 || parts[0] != Prefix || !int.TryParse(parts[1], out var iterations)
            || iterations is < 1 or > MaxAcceptedIterations)
            return false;

        byte[] salt, expected;
        try
        {
            salt = Convert.FromBase64String(parts[2]);
            expected = Convert.FromBase64String(parts[3]);
        }
        catch (FormatException)
        {
            return false;
        }

        var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }
}

/// <summary>What a password and a username have to look like.</summary>
public static class AccountRules
{
    public const int MinPasswordLength = 10;

    /// <summary>Returns a plain-words problem with the password, or null when it is acceptable.</summary>
    public static string? CheckPassword(string? password, string? username = null)
    {
        if (string.IsNullOrEmpty(password) || password.Length < MinPasswordLength)
            return $"The password must be at least {MinPasswordLength} characters long.";
        if (!string.IsNullOrWhiteSpace(username) && password.Contains(username.Trim(), StringComparison.OrdinalIgnoreCase))
            return "The password must not contain the username.";
        if (password.Trim().Length == 0)
            return "The password cannot be only spaces.";
        return null;
    }

    /// <summary>Returns a plain-words problem with the username, or null when it is acceptable.</summary>
    public static string? CheckUsername(string? username)
    {
        var name = username?.Trim() ?? string.Empty;
        if (name.Length is < 3 or > 50)
            return "The username must be 3 to 50 characters long.";
        if (!name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or '@'))
            return "The username can only use letters, digits and . _ - @";
        return null;
    }

    public static string Normalize(string username) => username.Trim().ToUpperInvariant();

    /// <summary>A random one-time password for new accounts and resets. Leaves out look-alike characters (0/O, 1/l/I).</summary>
    public static string GenerateTemporaryPassword()
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";
        var chars = new char[14];
        for (var i = 0; i < chars.Length; i++)
            chars[i] = alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
        return new string(chars);
    }
}

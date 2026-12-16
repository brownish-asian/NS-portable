using System;
using System.Security.Cryptography;
using navigationshurely.persistence;

namespace navigationshurely.security;

/// <summary>
/// Owns the persisted, per-OS-user administrator grant.
/// This is an application feature gate, not a replacement for OS security:
/// anyone who can edit the user's settings file can alter local app settings.
/// </summary>
public sealed class AdminSecurityService
{
    private const int PasswordIterations = 600_000;
    private const int SaltSize = 16;
    private const int HashSize = 32;
    public const int MinimumPasswordLength = 8;

    private readonly AppSettings _settings;
    private readonly string _currentUserIdentity;
    private readonly Action _persistSettings;

    public AdminSecurityService(
        AppSettings settings,
        string currentUserIdentity,
        Action persistSettings)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _currentUserIdentity = currentUserIdentity ??
            throw new ArgumentNullException(nameof(currentUserIdentity));
        _persistSettings = persistSettings ??
            throw new ArgumentNullException(nameof(persistSettings));
    }

    public bool IsAdminVerifiedForCurrentUser =>
        !string.IsNullOrWhiteSpace(_currentUserIdentity) &&
        string.Equals(
            _settings.AdminVerifiedUserIdentity,
            _currentUserIdentity,
            StringComparison.Ordinal);

    // A partially damaged verifier is treated as configured and fails closed.
    public bool HasRevocationPassword =>
        !string.IsNullOrWhiteSpace(_settings.AdminRevocationPasswordHash) ||
        !string.IsNullOrWhiteSpace(_settings.AdminRevocationPasswordSalt);

    public bool VerifyRevocationPassword(string password)
    {
        if (string.IsNullOrEmpty(password) || !HasRevocationPassword)
            return false;

        string saltText = _settings.AdminRevocationPasswordSalt ?? string.Empty;
        string hashText = _settings.AdminRevocationPasswordHash ?? string.Empty;
        if (string.IsNullOrWhiteSpace(saltText) || string.IsNullOrWhiteSpace(hashText))
            return false;

        try
        {
            byte[] salt = Convert.FromBase64String(saltText);
            byte[] expectedHash = Convert.FromBase64String(hashText);
            if (salt.Length != SaltSize || expectedHash.Length != HashSize)
                return false;

            byte[] actualHash = DeriveHash(password, salt);
            try
            {
                return CryptographicOperations.FixedTimeEquals(expectedHash, actualHash);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(actualHash);
            }
        }
        catch (FormatException)
        {
            // A malformed stored verifier must never permit password replacement.
            return false;
        }
    }

    public bool ChangeRevocationPassword(
        string? currentPassword,
        string newPassword,
        out string error)
    {
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(newPassword) || newPassword.Length < MinimumPasswordLength)
        {
            error = $"Choose a password containing at least {MinimumPasswordLength} characters.";
            return false;
        }

        if (HasRevocationPassword)
        {
            if (!VerifyRevocationPassword(currentPassword ?? string.Empty))
            {
                error = "The current revocation password was not accepted.";
                return false;
            }
        }
        else if (!string.IsNullOrEmpty(currentPassword))
        {
            error = "A current password was supplied, but no revocation password is configured.";
            return false;
        }

        byte[] salt = RandomNumberGenerator.GetBytes(SaltSize);
        byte[] hash = DeriveHash(newPassword, salt);
        string oldHash = _settings.AdminRevocationPasswordHash ?? string.Empty;
        string oldSalt = _settings.AdminRevocationPasswordSalt ?? string.Empty;

        _settings.AdminRevocationPasswordSalt = Convert.ToBase64String(salt);
        _settings.AdminRevocationPasswordHash = Convert.ToBase64String(hash);
        CryptographicOperations.ZeroMemory(hash);

        try
        {
            _persistSettings();
            return true;
        }
        catch
        {
            _settings.AdminRevocationPasswordHash = oldHash;
            _settings.AdminRevocationPasswordSalt = oldSalt;
            throw;
        }
    }

    public bool RevokeAdminPrivileges()
    {
        if (string.IsNullOrWhiteSpace(_currentUserIdentity) ||
            !string.Equals(_settings.AdminVerifiedUserIdentity, _currentUserIdentity, StringComparison.Ordinal))
            return false;

        string previousIdentity = _settings.AdminVerifiedUserIdentity;
        _settings.AdminVerifiedUserIdentity = string.Empty;
        try
        {
            _persistSettings();
            return true;
        }
        catch
        {
            _settings.AdminVerifiedUserIdentity = previousIdentity;
            throw;
        }
    }

    private static byte[] DeriveHash(string password, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, PasswordIterations, HashAlgorithmName.SHA256, HashSize);

    /// <summary>
    /// Saves the current account identity. If persistence fails, the in-memory
    /// grant is rolled back so the caller cannot open a session on a failed save.
    /// </summary>
    public void GrantAdminPrivileges()
    {
        if (string.IsNullOrWhiteSpace(_currentUserIdentity))
            throw new InvalidOperationException("The current OS account identity could not be resolved.");

        if (IsAdminVerifiedForCurrentUser)
            return;

        string previousIdentity = _settings.AdminVerifiedUserIdentity;
        _settings.AdminVerifiedUserIdentity = _currentUserIdentity;

        try
        {
            _persistSettings();
        }
        catch
        {
            _settings.AdminVerifiedUserIdentity = previousIdentity;
            throw;
        }
    }
}

using System;
using navigationshurely.persistence;

namespace navigationshurely.security;

/// <summary>
/// Owns the persisted, per-OS-user administrator grant.
/// This is an application feature gate, not a replacement for OS security:
/// anyone who can edit the user's settings file can alter local app settings.
/// </summary>
public sealed class AdminSecurityService
{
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

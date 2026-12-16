using System;
using navigationshurely.security;

namespace navigationshurely.admininput;

/// <summary>
/// Drives the masked password prompts requested by sudo -k and passwd.
/// It owns the prompt sequence, while AdminSecurityService owns hashing and persistence.
/// </summary>
public sealed class AdminSecuritySession
{
    private enum Stage
    {
        None,
        VerifyForRevocation,
        VerifyCurrentPassword,
        EnterNewPassword,
        ConfirmNewPassword
    }

    private readonly AdminSecurityService _security;
    private Stage _stage;
    private string? _pendingCurrentPassword;
    private string? _pendingNewPassword;

    public bool IsPrompting => _stage != Stage.None;
    public string Prompt { get; private set; } = string.Empty;

    public event Action? PromptChanged;
    public event Action<string>? Response;
    public event Action? ExitRequested;

    public AdminSecuritySession(AdminSecurityService security)
    {
        _security = security ?? throw new ArgumentNullException(nameof(security));
    }

    public void Begin(string operation)
    {
        ClearPendingSecrets();
        if (operation.Equals("revoke", StringComparison.OrdinalIgnoreCase))
        {
            if (!_security.HasRevocationPassword)
            {
                Finish("No revocation password is configured. Run 'passwd' before using 'sudo -k'.");
                return;
            }

            SetPrompt(Stage.VerifyForRevocation, "Revocation password: ");
            return;
        }

        if (operation.Equals("passwd", StringComparison.OrdinalIgnoreCase))
        {
            SetPrompt(
                _security.HasRevocationPassword ? Stage.VerifyCurrentPassword : Stage.EnterNewPassword,
                _security.HasRevocationPassword ? "Current revocation password: " : "New revocation password: ");
            return;
        }

        Finish($"Unknown security operation: {operation}");
    }

    public void Submit(string suppliedSecret)
    {
        if (!IsPrompting)
        {
            Response?.Invoke("There is no active password operation.");
            return;
        }

        // Do not trim: spaces are valid password characters.
        string secret = suppliedSecret ?? string.Empty;
        try
        {
            switch (_stage)
            {
                case Stage.VerifyForRevocation:
                    Revoke(secret);
                    break;

                case Stage.VerifyCurrentPassword:
                    if (!_security.VerifyRevocationPassword(secret))
                    {
                        Finish("Authentication failed. The password was not changed.");
                        return;
                    }
                    _pendingCurrentPassword = secret;
                    SetPrompt(Stage.EnterNewPassword, "New revocation password: ");
                    break;

                case Stage.EnterNewPassword:
                    if (string.IsNullOrWhiteSpace(secret) || secret.Length < AdminSecurityService.MinimumPasswordLength)
                    {
                        Finish($"Choose a non-blank password containing at least {AdminSecurityService.MinimumPasswordLength} characters. Nothing was changed.");
                        return;
                    }
                    _pendingNewPassword = secret;
                    SetPrompt(Stage.ConfirmNewPassword, "Confirm new revocation password: ");
                    break;

                case Stage.ConfirmNewPassword:
                    if (!string.Equals(_pendingNewPassword, secret, StringComparison.Ordinal))
                    {
                        Finish("The passwords did not match. Nothing was changed.");
                        return;
                    }

                    if (_security.ChangeRevocationPassword(_pendingCurrentPassword, secret, out string error))
                        Finish("Revocation password saved.");
                    else
                        Finish(error);
                    break;
            }
        }
        catch
        {
            Finish("The security change could not be saved. Your current admin access was left unchanged.");
        }
    }

    public void Cancel()
    {
        if (!IsPrompting) return;
        Finish("Password operation cancelled.");
    }

    private void Revoke(string suppliedPassword)
    {
        if (!_security.VerifyRevocationPassword(suppliedPassword))
        {
            Finish("Authentication failed. Admin privileges were not changed.");
            return;
        }

        if (!_security.RevokeAdminPrivileges())
        {
            Finish("No matching saved admin identity was found; access was not changed.");
            return;
        }

        Finish("Admin privileges revoked for this account. Closing the terminal...");
        ExitRequested?.Invoke();
    }

    private void SetPrompt(Stage stage, string prompt)
    {
        _stage = stage;
        Prompt = prompt;
        PromptChanged?.Invoke();
    }

    private void Finish(string response)
    {
        _stage = Stage.None;
        Prompt = string.Empty;
        ClearPendingSecrets();
        if (!string.IsNullOrWhiteSpace(response)) Response?.Invoke(response);
        PromptChanged?.Invoke();
    }

    private void ClearPendingSecrets()
    {
        _pendingCurrentPassword = null;
        _pendingNewPassword = null;
    }
}

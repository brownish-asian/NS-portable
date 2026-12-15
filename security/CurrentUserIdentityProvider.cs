using System;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace navigationshurely.security;

/// <summary>
/// Produces a stable identifier for the current local OS account.
/// Windows uses the account SID (matching the WPF implementation); macOS and
/// Linux use the POSIX UID, which remains stable if the account is renamed. The app's settings path is also
/// scoped to the current user's normal per-user configuration directory.
/// </summary>
public static class CurrentUserIdentityProvider
{
    public static string GetCurrentIdentity()
    {
        if (OperatingSystem.IsWindows())
        {
            try
            {
                using WindowsIdentity identity = WindowsIdentity.GetCurrent();
                string? sid = identity.User?.Value;
                if (!string.IsNullOrWhiteSpace(sid))
                    return sid;
            }
            catch (Exception)
            {
                // Fall through to the account-name fallback if the process
                // cannot obtain its Windows token/SID.
            }
        }

        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            try
            {
                uint userId = GetUnixUserId();
                return $"posix:{userId}";
            }
            catch (Exception)
            {
                // libc/getuid should be available on both target platforms.
                // Retain a distinct account identity if an unusual runtime
                // prevents the native call.
            }
        }

        return $"fallback:{Environment.MachineName}:{Environment.UserDomainName}\\{Environment.UserName}";
    }

    [DllImport("libc", EntryPoint = "getuid", ExactSpelling = true)]
    private static extern uint GetUnixUserId();
}

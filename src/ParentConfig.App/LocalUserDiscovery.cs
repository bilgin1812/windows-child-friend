using System.IO;
using System.Security.Principal;
using Microsoft.Win32;

namespace ParentConfig.App;

// Enumere les comptes utilisateurs locaux Windows via HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList.
// Ne fait pas d IPC : s execute directement avec le token du parent (admin) dans ParentConfig.
public static class LocalUserDiscovery
{
    private const string ProfileListKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList";

    public sealed record LocalUser(string UserSid, string UserName, string DisplayName, string ProfilePath);

    public static IReadOnlyList<LocalUser> List()
    {
        var result = new List<LocalUser>();
        using var root = Registry.LocalMachine.OpenSubKey(ProfileListKey);
        if (root is null) return result;

        foreach (var sid in root.GetSubKeyNames())
        {
            // On ne garde que les SIDs de comptes locaux reels (S-1-5-21-...).
            if (!sid.StartsWith("S-1-5-21", StringComparison.Ordinal)) continue;

            using var key = root.OpenSubKey(sid);
            if (key is null) continue;

            var profilePath = key.GetValue("ProfileImagePath") as string;
            if (string.IsNullOrEmpty(profilePath)) continue;

            // Filtre les profils temporaires ou vides
            var username = Path.GetFileName(profilePath);
            if (string.IsNullOrWhiteSpace(username)) continue;

            // Filtre les comptes systeme connus
            if (IsSystemAccount(username)) continue;

            string displayName = username;
            try
            {
                var account = (NTAccount)new SecurityIdentifier(sid).Translate(typeof(NTAccount));
                var parts = account.Value.Split('\\');
                if (parts.Length == 2) displayName = parts[1];
            }
            catch
            {
                // Garde le username de base si translate echoue
            }

            result.Add(new LocalUser(sid, username, displayName, profilePath));
        }

        return result
            .GroupBy(u => u.UserSid)
            .Select(g => g.First())
            .OrderBy(u => u.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static bool IsSystemAccount(string username)
    {
        return username switch
        {
            "Administrator" => true,
            "Guest" => true,
            "DefaultAccount" => true,
            "WDAGUtilityAccount" => true,
            "systemprofile" => true,
            "LocalService" => true,
            "NetworkService" => true,
            _ => false,
        };
    }
}

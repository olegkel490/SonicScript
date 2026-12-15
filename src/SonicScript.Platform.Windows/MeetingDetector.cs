using Microsoft.Win32;
using SonicScript.Core.Meetings;

namespace SonicScript.Platform.Windows;

/// <summary>Welche Konferenz-Apps nutzen gerade das Mikrofon? Liest die Windows-Datenschutz-Protokollierung.</summary>
public static class MeetingDetector
{
    private const string Store = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";

    public static IReadOnlyList<string> ActiveApps()
    {
        var found = new HashSet<string>();
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(Store);
            if (root is null) return [];
            Scan(root, found);
            using var nonPackaged = root.OpenSubKey("NonPackaged");
            if (nonPackaged is not null) Scan(nonPackaged, found);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
        }
        return found.ToList();
    }

    private static void Scan(RegistryKey parent, HashSet<string> found)
    {
        foreach (var name in parent.GetSubKeyNames())
        {
            if (name == "NonPackaged" || MeetingApps.Identify(name) is not { } app || found.Contains(app)) continue;
            using var key = parent.OpenSubKey(name);
            if (key is null) continue;
            if (InUse(key)) { found.Add(app); continue; }
            // Manche gepackten Apps (z. B. Teams) protokollieren je Unterschlüssel.
            foreach (var sub in key.GetSubKeyNames())
            {
                using var k = key.OpenSubKey(sub);
                if (k is not null && InUse(k)) { found.Add(app); break; }
            }
        }
    }

    private static bool InUse(RegistryKey key) =>
        MeetingApps.InUse(Convert.ToInt64(key.GetValue("LastUsedTimeStart") ?? 0L), Convert.ToInt64(key.GetValue("LastUsedTimeStop") ?? 1L));
}

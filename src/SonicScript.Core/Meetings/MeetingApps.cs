namespace SonicScript.Core.Meetings;

/// <summary>
/// Erkennt Konferenz-Apps am Registry-Schlüssel der Windows-Mikrofonfreigabe (ConsentStore\microphone).
/// Gepackte Apps heißen nach ihrer Paketfamilie, andere nach dem Programmpfad mit '#' statt '\'.
/// </summary>
public static class MeetingApps
{
    private static readonly (string Needle, string Name)[] Known =
    [
        ("msteams", "Microsoft Teams"),
        ("ms-teams.exe", "Microsoft Teams"),
        ("#teams.exe", "Microsoft Teams"),
        ("#zoom.exe", "Zoom"),
        ("zoom.us", "Zoom"),
        ("ciscocollabhost", "Webex"),
        ("#webex", "Webex"),
        ("#atmgr.exe", "Webex"),
        ("#slack.exe", "Slack"),
        ("#discord.exe", "Discord"),
        ("skype", "Skype"),
        ("gotomeeting", "GoTo Meeting"),
        ("#g2mcomm.exe", "GoTo Meeting"),
    ];

    /// <summary>Name der Konferenz-App zu einem Schlüsselnamen, sonst null (auch für SonicScript selbst).</summary>
    public static string? Identify(string keyName)
    {
        var k = keyName.ToLowerInvariant();
        if (k.Contains("sonicscript")) return null;
        foreach (var (needle, name) in Known)
            if (k.Contains(needle)) return name;
        return null;
    }

    /// <summary>Mikrofon gerade in Benutzung: Start gesetzt, Ende noch nicht.</summary>
    public static bool InUse(long lastUsedStart, long lastUsedStop) => lastUsedStart > 0 && lastUsedStop == 0;
}

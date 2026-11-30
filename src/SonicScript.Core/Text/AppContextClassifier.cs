namespace SonicScript.Core.Text;

/// <summary>Art der Ziel-App – damit "SonicScript+" passend formatiert (E-Mail mit Anrede, Chat kurz, Code ohne Listen …).</summary>
public enum AppCategory { None, Email, Chat, Code, Document }

public static class AppContextClassifier
{
    private static readonly string[] EmailProcesses = ["outlook", "olk", "thunderbird", "hxoutlook", "mailspring", "em client", "mailclient"];
    private static readonly string[] EmailTitles = ["gmail", "outlook", "posteingang", "inbox", "web.de", "gmx", "proton mail", "neue e-mail", "new message", "nachricht verfassen", "antworten:", "re:", "aw:", "fw:", "wg:"];
    private static readonly string[] ChatProcesses = ["teams", "ms-teams", "slack", "whatsapp", "signal", "telegram", "discord", "element", "threema", "skype", "zoom", "mattermost"];
    private static readonly string[] ChatTitles = ["whatsapp", "slack", "microsoft teams", "| teams", "telegram", "discord", "messenger", "signal"];
    private static readonly string[] CodeProcesses = ["code", "cursor", "windsurf", "devenv", "rider64", "idea64", "pycharm64", "webstorm64", "sublime_text", "notepad++", "windowsterminal", "powershell", "cmd", "wt"];
    private static readonly string[] DocumentProcesses = ["winword", "soffice", "swriter", "obsidian", "notion", "onenote", "typora", "acrord32"];

    public static AppCategory Classify(string? processName, string? title)
    {
        var p = (processName ?? "").ToLowerInvariant();
        var t = (title ?? "").ToLowerInvariant();
        if (p.Length > 0 && EmailProcesses.Any(x => p == x)) return AppCategory.Email;
        if (p.Length > 0 && ChatProcesses.Any(x => p == x)) return AppCategory.Chat;
        if (p.Length > 0 && CodeProcesses.Any(x => p == x)) return AppCategory.Code;
        if (p.Length > 0 && DocumentProcesses.Any(x => p == x)) return AppCategory.Document;
        // Browser & Co.: am Fenstertitel erkennen (Gmail, Outlook Web, WhatsApp Web …)
        if (ChatTitles.Any(t.Contains)) return AppCategory.Chat;
        if (EmailTitles.Any(x => t.StartsWith(x) || t.Contains(" " + x) || t.Contains(x + " –") || t.Contains(x + " -"))) return AppCategory.Email;
        return AppCategory.None;
    }
}

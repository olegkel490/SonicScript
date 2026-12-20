using System.Text.RegularExpressions;

namespace SonicScript.Core.Text;

/// <summary>
/// Gesprochene Tastenbefehle: "neue Zeile" / "neuer Absatz" werden zu Umbrüchen, "Enter drücken" am Ende schickt
/// nach dem Einfügen Enter (z. B. Chat absenden). Die Umbrüche laufen als Platzhalter durchs Sprachmodell, damit es
/// sie nicht umformuliert.
/// </summary>
public static partial class SpokenCommands
{
    public const string LineToken = "[[NL]]";
    public const string ParagraphToken = "[[NP]]";

    [GeneratedRegex(@"\s*[,.;:]?\s*\b(?:neuer|nächster|new)\s+(?:absatz|paragraph)\b[\s,.;:!]*", RegexOptions.IgnoreCase)]
    private static partial Regex Paragraph();

    [GeneratedRegex(@"\s*[,.;:]?\s*\b(?:neue|nächste|new|next)\s+(?:zeile|line)\b[\s,.;:!]*", RegexOptions.IgnoreCase)]
    private static partial Regex Line();

    [GeneratedRegex(@"\s*,?\s*\b(?:(?:und\s+)?(?:enter|eingabe(?:taste)?)\s+(?:drücken|drücke|drück|tippen)|(?:drück|drücke|drücken)\s+(?:enter|eingabe(?:taste)?)|press\s+enter|hit\s+enter)\b[\s.!]*$", RegexOptions.IgnoreCase)]
    private static partial Regex Enter();

    [GeneratedRegex(@"\s*\[\[(NL|NP)\]\]\s*")]
    private static partial Regex Tokens();

    /// <summary>"… Enter drücken" am Ende entfernen. Liefert den Rest und ob Enter gedrückt werden soll.</summary>
    public static (string Text, bool PressEnter) StripEnter(string text)
    {
        var m = Enter().Match(text);
        return m.Success ? (text[..m.Index].TrimEnd(), true) : (text, false);
    }

    /// <summary>Gesprochene Umbrüche durch Platzhalter ersetzen (Satzzeichen vor dem Befehl bleiben).</summary>
    public static string MarkBreaks(string text)
    {
        var t = Paragraph().Replace(text, m => KeepLeadingPunctuation(m.Value) + ParagraphToken);
        return Line().Replace(t, m => KeepLeadingPunctuation(m.Value) + LineToken);
    }

    public static bool HasBreaks(string text) => text.Contains(LineToken, StringComparison.Ordinal) || text.Contains(ParagraphToken, StringComparison.Ordinal);

    /// <summary>Platzhalter in echte Umbrüche verwandeln; der Text nach einem Umbruch beginnt groß.</summary>
    public static string ResolveBreaks(string text)
    {
        if (!HasBreaks(text)) return text;
        var parts = Tokens().Split(text);
        var sb = new System.Text.StringBuilder(parts[0].TrimEnd());
        for (var i = 1; i + 1 < parts.Length; i += 2)
        {
            sb.Append(parts[i] == "NP" ? "\n\n" : "\n");
            var next = parts[i + 1].Trim();
            if (next.Length > 0) next = char.ToUpper(next[0]) + next[1..];
            sb.Append(next);
        }
        return sb.ToString().Trim('\n', ' ');
    }

    private static string KeepLeadingPunctuation(string match)
    {
        var t = match.TrimStart();
        return t.Length > 0 && ",.;:".Contains(t[0]) ? t[0].ToString() : "";
    }
}

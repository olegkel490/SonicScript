using System.Text.RegularExpressions;
using SonicScript.Core.Settings;

namespace SonicScript.Core.Text;

/// <summary>
/// Textbausteine per Sprache: "Baustein Bankverbindung" (oder nur der Name als ganzes Diktat) fügt den hinterlegten
/// Text ein. Platzhalter: {datum}/{date}, {uhrzeit}/{time}.
/// </summary>
public static partial class SnippetMatcher
{
    [GeneratedRegex(@"^\s*(?:text\s*baustein|baustein|snippet|vorlage)\s*[:,.]?\s*(?<name>.+?)\s*[.!?]*\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Trigger();

    public static Snippet? Match(string dictation, IEnumerable<Snippet> snippets)
    {
        if (string.IsNullOrWhiteSpace(dictation)) return null;
        var list = snippets.Where(s => !string.IsNullOrWhiteSpace(s.Name) && !string.IsNullOrEmpty(s.Text)).ToList();
        if (list.Count == 0) return null;
        var m = Trigger().Match(dictation);
        var spoken = Normalize(m.Success ? m.Groups["name"].Value : dictation);
        return list.FirstOrDefault(s => Normalize(s.Name) == spoken);
    }

    public static string Expand(string text, DateTime now) => text
        .Replace("{datum}", now.ToString("dd.MM.yyyy"), StringComparison.OrdinalIgnoreCase)
        .Replace("{date}", now.ToString("yyyy-MM-dd"), StringComparison.OrdinalIgnoreCase)
        .Replace("{uhrzeit}", now.ToString("HH:mm"), StringComparison.OrdinalIgnoreCase)
        .Replace("{time}", now.ToString("HH:mm"), StringComparison.OrdinalIgnoreCase);

    private static string Normalize(string s) =>
        new(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
}

using System.Text;

namespace SonicScript.Core.Meetings;

/// <summary>Mitschrift als Text/Markdown: aufeinanderfolgende Abschnitte desselben Sprechers zusammengefasst, mit Zeitmarke.</summary>
public static class MeetingDocument
{
    public sealed record Turn(string Speaker, TimeSpan Start, string Text);

    public static IReadOnlyList<Turn> Turns(IEnumerable<MeetingSegment> segments, IReadOnlyList<string> speakerNames)
    {
        var result = new List<Turn>();
        var lastEnd = TimeSpan.Zero;
        foreach (var s in segments.OrderBy(s => s.Start))
        {
            var name = s.Source < speakerNames.Count && !string.IsNullOrWhiteSpace(speakerNames[s.Source]) ? speakerNames[s.Source] : $"Sprecher {s.Source + 1}";
            // Gleicher Sprecher ohne lange Pause → ein Redebeitrag
            if (result.Count > 0 && result[^1].Speaker == name && s.Start - lastEnd < TimeSpan.FromSeconds(20))
                result[^1] = result[^1] with { Text = result[^1].Text + " " + s.Text };
            else
                result.Add(new Turn(name, s.Start, s.Text));
            lastEnd = s.End;
        }
        return result;
    }

    public static string Stamp(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"mm\:ss");

    public static string ToMarkdown(string title, DateTime started, TimeSpan duration, IReadOnlyList<Turn> turns, string? summary = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# {title}").AppendLine();
        sb.AppendLine($"{started:dd.MM.yyyy HH:mm} · {Stamp(duration)}").AppendLine();
        if (!string.IsNullOrWhiteSpace(summary)) sb.AppendLine(summary.Trim()).AppendLine().AppendLine("## Mitschrift").AppendLine();
        foreach (var t in turns) sb.AppendLine($"**{t.Speaker}** [{Stamp(t.Start)}]: {t.Text}").AppendLine();
        return sb.ToString();
    }

    public static string ToPlainText(IReadOnlyList<Turn> turns) =>
        string.Join(Environment.NewLine + Environment.NewLine, turns.Select(t => $"{t.Speaker} [{Stamp(t.Start)}]: {t.Text}"));
}

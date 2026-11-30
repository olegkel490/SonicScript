using System.Globalization;
using System.Text;

namespace SonicScript.Core.Export;

/// <summary>
/// Kleiner PDF-Schreiber für Text (A4, Helvetica, WinAnsi – deckt Deutsch/Westeuropa ab). Zeilen werden umbrochen,
/// Seiten automatisch angelegt. "**Fett**" am Zeilenanfang wird als fette Überschrift gesetzt.
/// </summary>
public static class SimplePdf
{
    private const double PageW = 595, PageH = 842, Margin = 56, FontSize = 10.5, Leading = 14.5;
    private static readonly Encoding WinAnsi = CodePagesEncoding();

    private static Encoding CodePagesEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(1252);
    }

    public static void Write(string path, string title, IEnumerable<string> paragraphs)
    {
        var maxChars = (int)((PageW - 2 * Margin) / (FontSize * 0.5)); // grob: Helvetica ~0,5 em je Zeichen
        var lines = new List<(string Text, bool Bold, double Size)> { (title, true, 15), ("", false, FontSize) };
        foreach (var p in paragraphs)
        {
            var text = p.Replace("\r", "");
            foreach (var raw in text.Split('\n'))
            {
                var bold = false;
                var line = raw;
                if (line.StartsWith("**") && line.IndexOf("**", 2, StringComparison.Ordinal) is var end and > 2)
                {
                    // "**Name** [00:12]: Text" → Name fett als eigene Zeile
                    lines.Add((line[2..end] + line[(end + 2)..].Split(':')[0], true, FontSize));
                    line = line.Contains(':') ? line[(line.IndexOf(':', end) + 1)..].Trim() : "";
                }
                else if (line.StartsWith("# ")) { line = line[2..]; bold = true; }
                else if (line.StartsWith("## ")) { line = line[3..]; bold = true; }
                foreach (var w in Wrap(line, maxChars)) lines.Add((w, bold, FontSize));
            }
            lines.Add(("", false, FontSize));
        }

        var pages = new List<string>();
        var sb = new StringBuilder();
        var y = PageH - Margin;
        foreach (var (t, bold, size) in lines)
        {
            if (y < Margin + Leading)
            {
                pages.Add(sb.ToString());
                sb.Clear();
                y = PageH - Margin;
            }
            if (t.Length > 0)
                sb.Append(CultureInfo.InvariantCulture, $"BT /{(bold ? "F2" : "F1")} {size:0.##} Tf {Margin:0.##} {y:0.##} Td ({Escape(t)}) Tj ET\n");
            y -= size > FontSize ? size + 6 : Leading;
        }
        pages.Add(sb.ToString());

        using var fs = File.Create(path);
        var offsets = new List<long>();
        void Raw(string s) { var b = WinAnsi.GetBytes(s); fs.Write(b); }
        void Obj(string body) { offsets.Add(fs.Position); Raw($"{offsets.Count} 0 obj\n{body}\nendobj\n"); }

        Raw("%PDF-1.4\n%âãÏÓ\n");
        var pageCount = pages.Count;
        // 1 Katalog, 2 Seitenbaum, 3/4 Schriften, dann je Seite: Seite + Inhalt
        var kids = string.Join(" ", Enumerable.Range(0, pageCount).Select(i => $"{5 + i * 2} 0 R"));
        Obj("<< /Type /Catalog /Pages 2 0 R >>");
        Obj($"<< /Type /Pages /Kids [{kids}] /Count {pageCount} >>");
        Obj("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        Obj("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>");
        for (var i = 0; i < pageCount; i++)
        {
            var content = pages[i];
            var len = WinAnsi.GetByteCount(content);
            Obj($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {PageW} {PageH}] /Resources << /Font << /F1 3 0 R /F2 4 0 R >> >> /Contents {6 + i * 2} 0 R >>");
            Obj($"<< /Length {len} >>\nstream\n{content}endstream");
        }
        var xref = fs.Position;
        var x = new StringBuilder($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) x.Append(CultureInfo.InvariantCulture, $"{o:D10} 00000 n \n");
        x.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        Raw(x.ToString());
    }

    private static IEnumerable<string> Wrap(string text, int max)
    {
        if (text.Length == 0) { yield return ""; yield break; }
        var line = new StringBuilder();
        foreach (var word in text.Split(' '))
        {
            if (line.Length > 0 && line.Length + 1 + word.Length > max)
            {
                yield return line.ToString();
                line.Clear();
            }
            if (line.Length > 0) line.Append(' ');
            line.Append(word);
        }
        if (line.Length > 0) yield return line.ToString();
    }

    private static string Escape(string s)
    {
        var sb = new StringBuilder();
        foreach (var c in s)
        {
            var ch = WinAnsi.GetString(WinAnsi.GetBytes(c.ToString()))[0] == c ? c : '?';
            if (ch is '(' or ')' or '\\') sb.Append('\\');
            sb.Append(ch);
        }
        return sb.ToString();
    }
}

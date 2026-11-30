namespace SonicScript.Core.Modes;

public sealed record QuickEditPreset(string Key, string LabelDe, string LabelEn, string InstructionDe, string InstructionEn)
{
    public string Label(bool de) => de ? LabelDe : LabelEn;
    public string Instruction(bool de) => de ? InstructionDe : InstructionEn;
}

/// <summary>Schnellmenü für markierten Text (Einstellungen → Tasten → "Schnellmenü").</summary>
public static class QuickEditPresets
{
    public static readonly IReadOnlyList<QuickEditPreset> All =
    [
        new("improve", "Besser formulieren", "Improve writing",
            "Formuliere den Text klarer und flüssiger, Inhalt und Sprache bleiben.", "Rewrite the text to be clearer and more fluent; keep content and language."),
        new("spelling", "Rechtschreibung & Grammatik", "Spelling & grammar",
            "Korrigiere nur Rechtschreibung, Grammatik und Zeichensetzung, sonst nichts ändern.", "Only fix spelling, grammar and punctuation; change nothing else."),
        new("shorten", "Kürzen", "Shorten",
            "Kürze den Text deutlich, das Wichtigste bleibt.", "Shorten the text significantly, keep what matters."),
        new("expand", "Ausführlicher", "Expand",
            "Formuliere den Text ausführlicher, ohne neue Fakten zu erfinden.", "Make the text more detailed without inventing facts."),
        new("professional", "Professionell", "Make professional",
            "Formuliere den Text professionell und höflich.", "Make the text professional and polite."),
        new("casual", "Locker", "Make casual",
            "Formuliere den Text locker und freundlich.", "Make the text casual and friendly."),
        new("bullets", "Aufzählung", "Bullet list",
            "Wandle den Text in eine Aufzählung mit „- “ um.", "Turn the text into a bullet list with \"- \"."),
        new("todo", "To-do-Liste", "To-do list",
            "Wandle den Text in eine To-do-Liste mit „- [ ] “ je Aufgabe um.", "Turn the text into a to-do list with \"- [ ] \" per task."),
        new("english", "Ins Englische", "Translate to English",
            "Übersetze den Text ins Englische.", "Translate the text into English."),
        new("german", "Ins Deutsche", "Translate to German",
            "Übersetze den Text ins Deutsche.", "Translate the text into German."),
    ];
}

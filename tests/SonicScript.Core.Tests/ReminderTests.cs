using SonicScript.Core.Transcription;
using SonicScript.Core.Hotkeys;
using SonicScript.Core.Modes;
using SonicScript.Core.Reminders;
using SonicScript.Core.Settings;

namespace SonicScript.Core.Tests;

public class ReminderParserTests
{
    // Dienstag, 24.11.2026, 12:00
    private static readonly DateTime Now = new(2026, 11, 24, 12, 0, 0);

    [Theory]
    [InlineData("morgen 9 Uhr Angebot an Müller", "2026-11-25 09:00")]
    [InlineData("Morgen um 14:30 Anruf bei Anna", "2026-11-25 14:30")]
    [InlineData("übermorgen Rechnung prüfen", "2026-11-26 09:00")]
    [InlineData("am Freitag um 10 Uhr Team-Meeting vorbereiten", "2026-11-27 10:00")]
    [InlineData("Montag Angebot nachfassen", "2026-11-30 09:00")]
    [InlineData("am Dienstag Bericht", "2026-12-01 09:00")]     // heute ist Dienstag → nächste Woche
    [InlineData("um 15 Uhr Paket abholen", "2026-11-24 15:00")]
    [InlineData("um 11 Uhr Paket abholen", "2026-11-25 11:00")] // schon vorbei → morgen
    [InlineData("heute 16:45 Uhr Zahnarzt", "2026-11-24 16:45")]
    [InlineData("in 2 Stunden Ofen ausmachen", "2026-11-24 14:00")]
    [InlineData("in zehn Minuten zurückrufen", "2026-11-24 12:10")]
    [InlineData("in einer halben Stunde Pause", "2026-11-24 12:30")]
    [InlineData("in 3 Tagen Rückmeldung", "2026-11-27 09:00")]
    [InlineData("24.12. 10 Uhr Geschenke", "2026-12-24 10:00")]
    [InlineData("am 3.1. Steuer", "2027-01-03 09:00")]
    [InlineData("tomorrow at 9 am call John", "2026-11-25 09:00")]
    [InlineData("call Lisa at 3 pm", "2026-11-24 15:00")]
    [InlineData("morgen um 9 Uhr 30 Termin", "2026-11-25 09:30")]
    public void FindsDueTimes(string text, string expected) =>
        Assert.Equal(DateTime.Parse(expected), ReminderParser.Parse(text, Now)!.Due);

    [Theory]
    [InlineData("Idee für den Newsletter: mehr Bilder")]
    [InlineData("Das Meeting war 14:00 ganz gut")]
    [InlineData("3 Äpfel und 5 Birnen kaufen")]
    [InlineData("Heute Morgen war es kalt")]
    [InlineData("")]
    public void IgnoresTextWithoutReminder(string text) => Assert.Null(ReminderParser.Parse(text, Now));
}

public class ReminderStoreTests
{
    [Fact]
    public void DueSnoozeCompleteAndIgnore()
    {
        using var dir = new TempDir();
        var store = new ReminderStore(Path.Combine(dir.Path, "r.json"));
        var now = new DateTime(2026, 11, 24, 12, 0, 0);
        var a = store.Add(now.AddMinutes(-1), "A");
        var b = store.Add(now.AddHours(1), "B");
        Assert.Equal(["A"], store.DueAt(now).Select(r => r.Text));

        store.Snooze(a.Id, now.AddMinutes(10));
        Assert.Empty(store.DueAt(now));
        Assert.Single(store.DueAt(now.AddMinutes(11)));

        store.Complete(a.Id);
        Assert.Equal(["B"], store.Pending().Select(r => r.Text));

        for (var i = 0; i < ReminderStore.MaxShown; i++) store.Ignored(b.Id, now);
        Assert.Empty(store.Pending());
    }
}

public class ContinueAndTemplateTests
{
    [Fact]
    public void ContinueHotkeyDefaultsAndIsRecordingBinding()
    {
        var s = new AppSettings();
        var b = Assert.Single(s.BuildHotkeyBindings(), b => b.Id == "continue");
        Assert.Equal(new KeyCombo(KeyModifiers.Ctrl | KeyModifiers.Alt, VirtualKeys.Oem2), b.Combo);
        var m = new HotkeyMatcher(s.BuildHotkeyBindings());
        m.OnKey(0x11, true);
        m.OnKey(0x12, true);
        var r = m.OnKey(VirtualKeys.Oem2, true);
        Assert.Equal(HotkeyEventKind.Start, r.Event!.Value.Kind);
        Assert.Equal(HotkeyAction.Continue, r.Event.Value.Binding!.Action);
    }

    [Fact]
    public void MigrationDropsContinueKeyIfTaken()
    {
        var s = new AppSettings { SchemaVersion = 6, EditHotkey = AppSettings.DefaultContinueHotkey };
        s.Normalize();
        Assert.Equal(KeyCombo.None, s.ContinueHotkey);
    }

    [Fact]
    public void MigrationKeepsTranslateKeyOnlyIfFree()
    {
        var free = new AppSettings { SchemaVersion = 8 };
        free.Normalize();
        Assert.Equal(AppSettings.DefaultTranslateHotkey, free.TranslateHotkey);

        var taken = new AppSettings { SchemaVersion = 8, EditHotkey = AppSettings.DefaultTranslateHotkey };
        taken.Normalize();
        Assert.Equal(KeyCombo.None, taken.TranslateHotkey);
    }

    [Fact]
    public void TranslateModeTargetsChosenLanguage()
    {
        var fr = BuiltInModes.TranslateTo("fr");
        Assert.Equal(ModeKind.Translate, fr.Kind);
        Assert.Contains("French", fr.Instruction);
        Assert.Contains("French", PromptBuilder.BuildSystemPrompt(fr, "de", []));
        var en = BuiltInModes.TranslateTo(null);
        Assert.Equal("", en.Instruction);
        Assert.Contains("Englische", PromptBuilder.BuildSystemPrompt(en, "de", []));
    }

    [Fact]
    public void TemplatesCreateCustomModesInBothLanguages()
    {
        Assert.True(ModeTemplates.All.Count >= 8);
        Assert.Equal(ModeTemplates.All.Count, ModeTemplates.All.Select(t => t.Key).Distinct().Count());
        foreach (var t in ModeTemplates.All)
        {
            var de = t.Create(true);
            var en = t.Create(false);
            Assert.Equal(ModeKind.Custom, de.Kind);
            Assert.Contains("Diktat", de.Instruction + "Diktat");
            Assert.NotEqual(de.Instruction, en.Instruction);
            Assert.NotEqual(de.Id, t.Create(true).Id); // jede Anlage eigene Id
            Assert.Contains(de.Instruction, PromptBuilder.BuildSystemPrompt(de, "de", []));
        }
    }
}

public class StaleKeyTests
{
    private const int LCtrl = VirtualKeys.LControl, LAlt = VirtualKeys.LMenu, Comma = VirtualKeys.OemComma;

    [Fact]
    public void LostModifierKeyUpStopsHoldRecording()
    {
        var m = new HotkeyMatcher(new Settings.AppSettings().BuildHotkeyBindings());
        m.OnKey(LCtrl, true);
        m.OnKey(LAlt, true);
        Assert.True(m.OnKey(Comma, true).Swallow); // Diktat startet
        // Sperrbildschirm: kein Loslassen kommt an. Danach ist physisch nichts gedrückt.
        var stop = m.ForgetReleasedKeys(_ => false);
        Assert.Equal(HotkeyEventKind.Stop, stop!.Value.Kind);
        Assert.Contains(LCtrl, m.LastForgotten);
        Assert.Null(m.ActiveBinding);
        Assert.Equal(KeyModifiers.None, m.CurrentModifiers);
    }

    [Fact]
    public void HeldSwallowedKeyIsNotForgottenDuringAutoRepeat()
    {
        // Regression 0.10.2: Das verschluckte "," gilt für Windows als nicht gedrückt – darf die Aufnahme nicht stoppen.
        var time = new FakeTime(DateTimeOffset.UnixEpoch);
        var m = new HotkeyMatcher(new Settings.AppSettings().BuildHotkeyBindings(), time: time);
        var down = new HashSet<int> { LCtrl, LAlt }; // "," fehlt absichtlich (verschluckt)
        m.OnKey(LCtrl, true);
        m.OnKey(LAlt, true);
        Assert.Equal(HotkeyEventKind.Start, m.OnKey(Comma, true).Event!.Value.Kind);
        for (var i = 0; i < 40; i++)
        {
            time.Advance(TimeSpan.FromMilliseconds(33));
            Assert.Null(m.ForgetReleasedKeys(down.Contains));
            var r = m.OnKey(Comma, true); // Auto-Repeat
            Assert.True(r.Swallow);
            Assert.Null(r.Event);
        }
        Assert.NotNull(m.ActiveBinding);
        time.Advance(TimeSpan.FromMilliseconds(400));
        Assert.Equal(HotkeyEventKind.Stop, m.OnKey(Comma, false).Event!.Value.Kind);
    }

    [Fact]
    public void LostKeyUpOfSwallowedKeyIsDetectedByRepeatGap()
    {
        var time = new FakeTime(DateTimeOffset.UnixEpoch);
        var m = new HotkeyMatcher(new Settings.AppSettings().BuildHotkeyBindings(), time: time);
        m.OnKey(LCtrl, true);
        m.OnKey(LAlt, true);
        m.OnKey(Comma, true);
        time.Advance(TimeSpan.FromSeconds(1));
        // Loslassen aller Tasten geht verloren; Strg/Alt werden über den Tastenzustand abgeglichen.
        Assert.Equal(HotkeyEventKind.Stop, m.ForgetReleasedKeys(_ => false)!.Value.Kind);
        time.Advance(TimeSpan.FromSeconds(5));
        // Später: "," allein → normal tippen, nicht verschlucken.
        var r = m.OnKey(Comma, true);
        Assert.False(r.Swallow);
        Assert.Null(r.Event);
    }

    [Fact]
    public void RecentlyPressedKeysAreKeptDespiteWrongKeyState()
    {
        // 0.15.0: GetAsyncKeyState meldete gehaltenes Strg/AltGr als losgelassen → Aufnahme brach sofort ab.
        var time = new FakeTime(DateTimeOffset.UnixEpoch);
        var m = new HotkeyMatcher(new Settings.AppSettings().BuildHotkeyBindings(), time: time);
        m.OnKey(LCtrl, true);
        m.OnKey(LAlt, true);
        time.Advance(TimeSpan.FromMilliseconds(300));
        Assert.Null(m.ForgetReleasedKeys(_ => false, minAge: TimeSpan.FromSeconds(2)));
        Assert.Empty(m.LastForgotten);
        Assert.Equal(HotkeyEventKind.Start, m.OnKey(Comma, true).Event!.Value.Kind);
        // Lange danach (ohne Loslassen) wird abgeglichen.
        m.OnKey(Comma, false);
        m.EndSession();
        time.Advance(TimeSpan.FromSeconds(3));
        m.ForgetReleasedKeys(_ => false, minAge: TimeSpan.FromSeconds(2));
        Assert.Equal(KeyModifiers.None, m.CurrentModifiers);
        // Nächster Abgleich ohne Befund meldet nichts mehr (keine Endlos-Logzeilen).
        m.ForgetReleasedKeys(_ => false, minAge: TimeSpan.FromSeconds(2));
        Assert.Empty(m.LastForgotten);
    }

    [Fact]
    public void KeysStillHeldAreKept()
    {
        var m = new HotkeyMatcher(new Settings.AppSettings().BuildHotkeyBindings());
        m.OnKey(LCtrl, true);
        m.OnKey(LAlt, true);
        m.OnKey(Comma, true);
        Assert.Null(m.ForgetReleasedKeys(_ => true));
        Assert.Empty(m.LastForgotten);
        Assert.NotNull(m.ActiveBinding);
    }
}

public class QuickEditSnippetAppTests
{
    [Theory]
    [InlineData("OUTLOOK", "Posteingang", Text.AppCategory.Email)]
    [InlineData("chrome", "Posteingang (3) - anna@firma.de - Gmail", Text.AppCategory.Email)]
    [InlineData("ms-teams", "Chat | Microsoft Teams", Text.AppCategory.Chat)]
    [InlineData("chrome", "WhatsApp", Text.AppCategory.Chat)]
    [InlineData("Code", "main.cs - Visual Studio Code", Text.AppCategory.Code)]
    [InlineData("WINWORD", "Bericht.docx", Text.AppCategory.Document)]
    [InlineData("chrome", "Wikipedia", Text.AppCategory.None)]
    public void ClassifiesApps(string process, string title, Text.AppCategory expected) =>
        Assert.Equal(expected, Text.AppContextClassifier.Classify(process, title));

    [Fact]
    public void ImprovePromptGetsAppHintOthersNot()
    {
        var s = new AppSettings();
        Assert.Contains("Chat", PromptBuilder.BuildSystemPrompt(s.FindMode(BuiltInModes.ImproveId)!, "de", [], Text.AppCategory.Chat));
        Assert.DoesNotContain("Chat (Teams", PromptBuilder.BuildSystemPrompt(s.FindMode(BuiltInModes.MailId)!, "de", [], Text.AppCategory.Chat));
    }

    [Theory]
    [InlineData("Baustein Bankverbindung.", true)]
    [InlineData("Textbaustein: bank verbindung", true)]
    [InlineData("Bankverbindung", true)]
    [InlineData("Schick mir die Bankverbindung", false)]
    public void MatchesSnippets(string dictation, bool expected)
    {
        var snippets = new[] { new Snippet { Name = "Bankverbindung", Text = "IBAN DE00 …" } };
        Assert.Equal(expected, Text.SnippetMatcher.Match(dictation, snippets) is not null);
    }

    [Fact]
    public async Task SnippetIsInsertedWithoutLanguageModel()
    {
        var s = new AppSettings();
        s.Snippets.Add(new Snippet { Name = "Gruß", Text = "Viele Grüße, {datum}" });
        var r = await new Pipeline.DictationPipeline(new NoopTranscriber(), null).RunTranscriptAsync(
            new TranscriptionResult("Baustein Gruß", "de"), s.FindMode(BuiltInModes.ImproveId)!, s, default);
        Assert.StartsWith("Viele Grüße, ", r.Final);
        Assert.Equal("Gruß", r.Snippet);
        Assert.Equal(Pipeline.DictationWarning.None, r.Warning);
    }

    [Fact]
    public void PresetsAreComplete()
    {
        Assert.True(QuickEditPresets.All.Count is >= 8 and <= 10);
        Assert.All(QuickEditPresets.All, p => Assert.False(string.IsNullOrWhiteSpace(p.Instruction(true)) || string.IsNullOrWhiteSpace(p.Instruction(false))));
    }

    private sealed class NoopTranscriber : ITranscriber
    {
        public Task<TranscriptionResult> TranscribeAsync(TranscriptionRequest request, CancellationToken ct) => throw new NotSupportedException();
    }
}

public class SpeakerTurnTests
{
    private static Meetings.SpeakerSpan S(double a, double b, int spk) => new(TimeSpan.FromSeconds(a), TimeSpan.FromSeconds(b), spk);

    [Fact]
    public void MergesSameSpeakerAndRenumbers()
    {
        var spans = new[] { S(0, 3, 4), S(3.5, 6, 4), S(7, 9, 1), S(12, 14, 4), S(14.2, 15, 1) };
        var t = Meetings.SpeakerTurns.Merge(spans, TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(30));
        Assert.Equal([0, 1, 0, 1], t.Select(x => x.Speaker));
        Assert.Equal(TimeSpan.FromSeconds(6), t[0].End);
        Assert.Equal(2, Meetings.SpeakerTurns.CountSpeakers(t));
    }

    [Fact]
    public void SplitsLongTurns()
    {
        var t = Meetings.SpeakerTurns.Merge([S(0, 70, 0)], TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(30));
        Assert.Equal(3, t.Count);
        Assert.All(t, x => Assert.True(x.End - x.Start <= TimeSpan.FromSeconds(30)));
        Assert.Equal(TimeSpan.FromSeconds(70), t[^1].End);
    }

    [Fact]
    public async Task SplitBySpeakerReplacesTrackSegments()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ss-diar-" + Guid.NewGuid().ToString("N"));
        using var mt = new Meetings.MeetingTranscriber(new EchoLengthTranscriber(), 16000, dir, null, null, tick: TimeSpan.FromHours(1));
        var tone = new short[16000 * 20];
        for (var i = 0; i < tone.Length; i++) tone[i] = (short)(8000 * Math.Sin(i * 0.05));
        mt.Append(1, tone);
        mt.Append(0, tone.AsSpan(0, 16000 * 3));
        await mt.FinishAsync(default);
        Assert.Contains(mt.Segments, s => s.Source == 1);
        var n = await mt.SplitBySpeakerAsync(new FakeDiarizer([S(0, 8, 7), S(9, 15, 2), S(16, 19, 7)]), 1, null, default);
        Assert.Equal(2, n);
        var others = mt.Segments.Where(s => s.Source >= 1).ToList();
        Assert.Equal([1, 2, 1], others.Select(s => s.Source));
        Assert.Contains(mt.Segments, s => s.Source == 0);
    }

    private sealed class FakeDiarizer(Meetings.SpeakerSpan[] spans) : Meetings.ISpeakerDiarizer
    {
        public IReadOnlyList<Meetings.SpeakerSpan> Diarize(short[] samples, CancellationToken ct) => spans;
    }

    private sealed class EchoLengthTranscriber : Transcription.ITranscriber
    {
        public Task<Transcription.TranscriptionResult> TranscribeAsync(Transcription.TranscriptionRequest r, CancellationToken ct) =>
            Task.FromResult(new Transcription.TranscriptionResult("Text " + new FileInfo(r.AudioPath).Length, "de"));
    }
}

public class MeetingAppTests
{
    [Theory]
    [InlineData("MSTeams_8wekyb3d8bbwe", "Microsoft Teams")]
    [InlineData(@"C:#Users#me#AppData#Roaming#Zoom#bin#Zoom.exe", "Zoom")]
    [InlineData(@"C:#Program Files#Cisco Spark#CiscoCollabHost.exe", "Webex")]
    [InlineData(@"C:#Users#me#AppData#Local#slack#app-4.41.0#slack.exe", "Slack")]
    [InlineData(@"C:#Program Files#SonicScript#SonicScript.exe", null)]
    [InlineData(@"C:#Program Files#Google#Chrome#Application#chrome.exe", null)]
    public void IdentifiesConferenceApps(string key, string? expected) => Assert.Equal(expected, SonicScript.Core.Meetings.MeetingApps.Identify(key));

    [Fact]
    public void InUseOnlyWhileNotStopped()
    {
        Assert.True(SonicScript.Core.Meetings.MeetingApps.InUse(133_000_000_000_000_000, 0));
        Assert.False(SonicScript.Core.Meetings.MeetingApps.InUse(133_000_000_000_000_000, 133_000_000_000_000_001));
        Assert.False(SonicScript.Core.Meetings.MeetingApps.InUse(0, 0));
    }
}

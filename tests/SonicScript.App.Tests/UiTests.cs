using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using SonicScript.App.Views;
using SonicScript.Core.Settings;

[assembly: AvaloniaTestApplication(typeof(SonicScript.App.Tests.TestAppBuilder))]

namespace SonicScript.App.Tests;

public sealed class TestApp : Application
{
    public override void Initialize()
    {
        // Gleiche Stile wie die App (Farben, Rundungen, Überschriften)
        Styles.Add(new Avalonia.Markup.Xaml.Styling.StyleInclude(new Uri("avares://SonicScript/"))
        {
            Source = new Uri("avares://SonicScript/Styles/SonicStyles.axaml"),
        });
    }
}

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<TestApp>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>
/// Startet die Fenster der App ohne Bildschirm (Avalonia Headless) und klickt sie durch. Fängt XAML-Fehler,
/// fehlende Ressourcen und Abstürze beim Anzeigen ab, bevor ein Release rausgeht.
/// </summary>
public class UiTests
{
    [AvaloniaFact]
    public void SettingsWindowOpensAndAllTabsRender()
    {
        var w = new SettingsWindow(null!);
        w.Show();
        var tabs = w.FindControl<TabControl>("Tabs")!;
        Assert.True(tabs.ItemCount >= 10);
        for (var i = 0; i < tabs.ItemCount; i++)
        {
            tabs.SelectedIndex = i;
            Dispatcher.UIThread.RunJobs();
        }
        foreach (var tab in new[] { "general", "dictation", "speech", "modes", "apps", "notes", "dictionary", "stats", "diagnose", "history" })
            w.SelectTab(tab);
        w.Close();
    }

    [AvaloniaFact]
    public void ModeBadgeShowsEveryCycleEntry()
    {
        var s = new AppSettings();
        var badge = new ModeBadge();
        badge.Show();
        foreach (var entry in s.BuildCycle())
        {
            badge.Update(entry, "idle");
            badge.Update(entry, "rec");
            Dispatcher.UIThread.RunJobs();
        }
        badge.Hide();
        badge.Show(); // nach Vollbild wieder einblenden
        badge.Close();
    }

    [AvaloniaFact]
    public void RecordingIndicatorHandlesPreviewAndProcessing()
    {
        var s = new AppSettings();
        var ind = new RecordingIndicator();
        ind.ShowRecording(s.DefaultMode, false);
        ind.SetLevel(0.5f);
        ind.SetPreview("Das ist eine sehr lange Vorschau " + new string('x', 400));
        ind.SetPreview(null);
        ind.ShowProcessing();
        Dispatcher.UIThread.RunJobs();
        ind.HideIndicator();
    }

    [AvaloniaFact]
    public void ModeSwitchOsdShowsEntry()
    {
        var s = new AppSettings();
        var osd = new ModeSwitchOsd();
        var cycle = s.BuildCycle();
        osd.ShowEntry(cycle[2], cycle, "Strg+Alt+.", "Strg+Alt+-");
        Dispatcher.UIThread.RunJobs();
        osd.Close();
    }

    [AvaloniaFact]
    public void ToastWithButtonsRuns()
    {
        var clicked = false;
        Toast.Show("Test", false, "OK", () => clicked = true, "Nein", null);
        Toast.Show("Fehler", isError: true);
        var timedOut = false;
        Toast.Show("Erinnerung", false, "Erledigt", null, "Später", null, TimeSpan.FromMilliseconds(1), () => timedOut = true);
        Dispatcher.UIThread.RunJobs();
        Assert.False(clicked);
    }

    [AvaloniaFact]
    public void LibraryWindowOpensWithNotes()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ss-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var s = new AppSettings();
            s.Notes.Folder = dir;
            new Core.Notes.NoteStore(dir).Append(DateTime.Now, "Testnotiz");
            var w = new LibraryWindow(s);
            w.Show();
            Dispatcher.UIThread.RunJobs();
            w.Close();
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [AvaloniaFact]
    public void QuickEditWindowChoosesPreset()
    {
        string? chosen = "unset";
        var w = new QuickEditWindow("hey anna could you send me the slides");
        w.Chosen += i => chosen = i;
        w.ShowNear(100, 100);
        Dispatcher.UIThread.RunJobs();
        w.KeyPressQwerty(Avalonia.Input.PhysicalKey.Digit3, Avalonia.Input.RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(Core.Modes.QuickEditPresets.All[2].Instruction(Core.Localization.Strings.Language == "de"), chosen);
    }

    [AvaloniaFact]
    public void FileTranscribeWindowQueuesFiles()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ss-files-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "a.mp3"), "x");
            File.WriteAllText(Path.Combine(dir, "b.pdf"), "x");
            var seen = new List<string>();
            var w = new FileTranscribeWindow
            {
                Transcribe = (p, _, _) => { seen.Add(p); return Task.FromResult(p + ".txt"); },
            };
            w.Show();
            w.Enqueue([dir]);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal([Path.Combine(dir, "a.mp3")], seen);
            w.Close();
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [AvaloniaFact]
    public void MeetingWindowShowsSegments()
    {
        var w = new MeetingWindow("Ich");
        w.Show();
        var segs = new[] { new Core.Meetings.MeetingSegment(1, TimeSpan.Zero, TimeSpan.FromSeconds(5), "Hallo.") };
        w.AddSegment(segs[0], segs);
        w.SetLevel(0, 0.5f);
        Dispatcher.UIThread.RunJobs();
        Assert.False(w.IsRecording);
        w.Close();
    }

    /// <summary>Bildschirmfotos für die Doku/Prüfung, nur wenn SCREENSHOT_DIR gesetzt ist.</summary>
    [AvaloniaFact]
    public void Screenshots()
    {
        var dir = Environment.GetEnvironmentVariable("SCREENSHOT_DIR");
        if (string.IsNullOrEmpty(dir)) return;
        Directory.CreateDirectory(dir);
        foreach (var variant in new[] { Avalonia.Styling.ThemeVariant.Dark, Avalonia.Styling.ThemeVariant.Light })
        {
            Application.Current!.RequestedThemeVariant = variant;
            var w = new SettingsWindow(null!) { Width = 900, Height = 640 };
            w.Show();
            foreach (var (tab, i) in new[] { ("general", 0), ("dictation", 1), ("speech", 2), ("modes", 3), ("diagnose", 8) })
            {
                w.SelectTab(tab);
                Dispatcher.UIThread.RunJobs();
                w.CaptureRenderedFrame()?.Save(Path.Combine(dir, $"settings-{variant}-{i}-{tab}.png"));
            }
            w.Close();
            var m = new MeetingWindow("Ich") { Width = 680, Height = 560 };
            m.Show();
            Dispatcher.UIThread.RunJobs();
            m.CaptureRenderedFrame()?.Save(Path.Combine(dir, $"meeting-{variant}.png"));
            m.Close();
        }
        Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
        var ind = new RecordingIndicator();
        ind.ShowRecording(new Core.Settings.AppSettings().FindMode("mail")!, false);
        for (var k = 0; k < 10; k++) { ind.SetLevel(0.6f); Avalonia.Threading.DispatcherTimer.RunOnce(() => { }, TimeSpan.Zero); Dispatcher.UIThread.RunJobs(); }
        ind.CaptureRenderedFrame()?.Save(Path.Combine(dir, "indicator.png"));
        var q = new QuickEditWindow("hey anna could you send me the slides by friday thanks");
        q.ShowNear(0, 0);
        Dispatcher.UIThread.RunJobs();
        q.CaptureRenderedFrame()?.Save(Path.Combine(dir, "quickedit.png"));
    }

    [Fact]
    public void SyncedFolderIsDetected()
    {
        Assert.True(AppLocation.IsSyncedFolder(@"C:\Users\a\OneDrive - Firma\Apps\SonicScript.exe"));
        Assert.True(AppLocation.IsSyncedFolder(@"C:\Users\a\Dropbox\SonicScript.exe"));
        Assert.False(AppLocation.IsSyncedFolder(@"C:\Users\a\AppData\Local\Programs\SonicScript\SonicScript.exe"));
    }
}

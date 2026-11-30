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
    public override void Initialize() => Styles.Add(new FluentTheme());
}

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<TestApp>().UseHeadless(new AvaloniaHeadlessPlatformOptions());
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

    [Fact]
    public void SyncedFolderIsDetected()
    {
        Assert.True(AppLocation.IsSyncedFolder(@"C:\Users\a\OneDrive - Firma\Apps\SonicScript.exe"));
        Assert.True(AppLocation.IsSyncedFolder(@"C:\Users\a\Dropbox\SonicScript.exe"));
        Assert.False(AppLocation.IsSyncedFolder(@"C:\Users\a\AppData\Local\Programs\SonicScript\SonicScript.exe"));
    }
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using SonicScript.Core.Export;
using SonicScript.Core.Localization;
using SonicScript.Core.Meetings;

namespace SonicScript.App.Views;

/// <summary>
/// Meeting-Mitschrift: Mikrofon und/oder PC-Ton aufnehmen, Live-Mitschrift mit Sprechern (Ich / Teilnehmer, Namen
/// änderbar), danach Zusammenfassung mit Aufgaben, Speichern als Markdown oder PDF.
/// </summary>
public sealed class MeetingWindow : Window
{
    private readonly CheckBox _mic = new() { IsChecked = true };
    private readonly CheckBox _system = new() { IsChecked = true };
    private readonly CheckBox _split = new() { IsChecked = true };
    private readonly List<TextBox> _names = [];
    private readonly StackPanel _namePanel = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    private readonly TextBox _title = new() { MinWidth = 260 };
    private readonly Button _start = new() { Classes = { "cta" } };
    private readonly TextBlock _time = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 16, FontWeight = FontWeight.SemiBold };
    private readonly TextBlock _status = new() { Opacity = 0.7, FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _transcript = new() { Spacing = 8 };
    private readonly ScrollViewer _scroll;
    private readonly ProgressBar _lvl0 = new() { Width = 80, Height = 6, MinHeight = 6, Maximum = 1 };
    private readonly ProgressBar _lvl1 = new() { Width = 80, Height = 6, MinHeight = 6, Maximum = 1 };
    private readonly StackPanel _after = new() { Orientation = Orientation.Horizontal, Spacing = 8, IsVisible = false };
    private readonly TextBox _summary = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, IsReadOnly = true, IsVisible = false, MaxHeight = 260 };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private DateTime _started;
    private TimeSpan _duration;
    private bool _recording;

    /// <summary>Vom Controller: Aufnahme starten (Mikrofon, PC-Ton).</summary>
    public Func<bool, bool, Task<bool>>? StartRequested { get; set; }
    /// <summary>Vom Controller: Aufnahme beenden; true = Teilnehmer per Sprecher-Erkennung unterscheiden.</summary>
    public Func<bool, Task<IReadOnlyList<MeetingSegment>>>? StopRequested { get; set; }
    public Func<string, Task<string?>>? SummarizeRequested { get; set; }
    public Func<string, string, Task<string?>>? SaveAsNoteRequested { get; set; }

    private IReadOnlyList<MeetingSegment> _segments = [];

    public MeetingWindow(string myName)
    {
        Title = Strings.Get("meeting.title");
        Width = 680;
        Height = 640;
        MinWidth = 480;
        MinHeight = 420;
        AddName(myName);
        AddName(Strings.Get("meeting.others"));
        _split.Content = Strings.Get("meeting.split_speakers");
        _title.Text = $"{Strings.Get("meeting.default_title")} {DateTime.Now:dd.MM.yyyy HH:mm}";
        _mic.Content = Strings.Get("meeting.source_mic");
        _system.Content = Strings.Get("meeting.source_system");
        _start.Content = "● " + Strings.Get("meeting.start");
        _start.Click += async (_, _) => await ToggleAsync();

        var summarize = new Button { Content = Strings.Get("meeting.summarize") };
        summarize.Click += async (_, _) => await SummarizeAsync(summarize);
        var saveMd = new Button { Content = Strings.Get("meeting.save_md") };
        saveMd.Click += async (_, _) => await SaveAsync("md");
        var savePdf = new Button { Content = Strings.Get("meeting.save_pdf") };
        savePdf.Click += async (_, _) => await SaveAsync("pdf");
        var copy = new Button { Content = Strings.Get("meeting.copy") };
        copy.Click += async (_, _) =>
        {
            await Platform.Windows.ClipboardService.SetTextAsync(Markdown());
            Toast.Show(Strings.Get("toast.copied"));
        };
        _after.Children.Add(summarize);
        _after.Children.Add(saveMd);
        _after.Children.Add(savePdf);
        _after.Children.Add(copy);

        _scroll = new ScrollViewer { Content = _transcript };
        Grid Row(string label, Control c) => new()
        {
            ColumnDefinitions = new ColumnDefinitions("140,*"),
            Children = { new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center }, Col(c, 1) },
        };
        var top = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Row(Strings.Get("meeting.name_title"), _title),
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { _mic, _lvl0, _system, _lvl1 } },
                _split,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8,
                    Children =
                    {
                        new TextBlock { Text = Strings.Get("meeting.speakers"), VerticalAlignment = VerticalAlignment.Center },
                        new ScrollViewer { Content = _namePanel, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, MaxWidth = 520 },
                    },
                },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { _start, _time } },
                _status,
                _after,
                _summary,
            },
        };
        // Soft Depth: Steuerung als erhabenes Panel, Mitschrift in einer Mulde
        var topPanel = new Border { Classes = { "panel" }, Child = top, Margin = new Thickness(0, 0, 0, 20) };
        var transcriptWell = new Border { Classes = { "well" }, Child = _scroll, Padding = new Thickness(16, 12) };
        DockPanel.SetDock(topPanel, Dock.Top);
        Content = new DockPanel { Margin = new Thickness(20), Children = { topPanel, transcriptWell } };
        _status.Text = Strings.Get("meeting.hint");
        _timer.Tick += (_, _) => _time.Text = Core.Meetings.MeetingDocument.Stamp(DateTime.Now - _started);
    }

    private static Control Col(Control c, int col)
    {
        Grid.SetColumn(c, col);
        return c;
    }

    public string[] SpeakerNames => _names.Select(n => n.Text ?? "").ToArray();

    /// <summary>Aufnahme sofort starten (z. B. nach erkanntem Teams-/Zoom-Meeting).</summary>
    public void StartNow()
    {
        if (!_recording && _start.IsEnabled) _ = ToggleAsync();
    }

    /// <summary>Statuszeile setzen (z. B. Fortschritt der Sprecher-Erkennung).</summary>
    public void ShowStatus(string text) => _status.Text = text;

    private void AddName(string text)
    {
        var box = new TextBox { Width = 130, Text = text };
        box.TextChanged += (_, _) => Render();
        _names.Add(box);
        _namePanel.Children.Add(box);
    }

    /// <summary>Für jeden erkannten Teilnehmer ein umbenennbares Namensfeld; bei mehreren heißt Quelle 1 "Teilnehmer 1".</summary>
    private void UpdateNameBoxes()
    {
        var max = _segments.Count == 0 ? 1 : _segments.Max(s => s.Source);
        if (max >= 2 && _names[1].Text == Strings.Get("meeting.others"))
            _names[1].Text = Strings.Format("meeting.participant", 1);
        while (_names.Count <= max) AddName(Strings.Format("meeting.participant", _names.Count));
    }

    private async Task ToggleAsync()
    {
        _start.IsEnabled = false;
        try
        {
            if (!_recording)
            {
                if (_mic.IsChecked != true && _system.IsChecked != true) return;
                if (StartRequested is null || !await StartRequested(_mic.IsChecked == true, _system.IsChecked == true)) return;
                _recording = true;
                _started = DateTime.Now;
                _segments = [];
                _transcript.Children.Clear();
                _summary.IsVisible = false;
                _after.IsVisible = false;
                _mic.IsEnabled = _system.IsEnabled = _split.IsEnabled = false;
                _start.Content = "■ " + Strings.Get("meeting.stop");
                _status.Text = Strings.Get("meeting.recording");
                _timer.Start();
            }
            else
            {
                _timer.Stop();
                _duration = DateTime.Now - _started;
                _status.Text = Strings.Get("meeting.finishing");
                _segments = StopRequested is null ? [] : await StopRequested(_split.IsChecked == true && _system.IsChecked == true);
                _recording = false;
                _start.Content = "● " + Strings.Get("meeting.start");
                _mic.IsEnabled = _system.IsEnabled = _split.IsEnabled = true;
                UpdateNameBoxes();
                Render();
                _after.IsVisible = _segments.Count > 0;
                _status.Text = _segments.Count > 0 ? Strings.Get("meeting.done") : Strings.Get("meeting.empty");
            }
        }
        finally
        {
            _start.IsEnabled = true;
        }
    }

    /// <summary>Neuer erkannter Abschnitt (UI-Thread).</summary>
    public void AddSegment(MeetingSegment s, IReadOnlyList<MeetingSegment> all)
    {
        _segments = all;
        Render();
    }

    public void SetLevel(int track, float level) => (track == 0 ? _lvl0 : _lvl1).Value = level;

    private void Render()
    {
        _transcript.Children.Clear();
        foreach (var t in MeetingDocument.Turns(_segments, SpeakerNames))
        {
            _transcript.Children.Add(new StackPanel
            {
                Spacing = 2,
                Children =
                {
                    new TextBlock { Text = $"{t.Speaker} · {MeetingDocument.Stamp(t.Start)}", FontWeight = FontWeight.SemiBold, FontSize = 12, Opacity = 0.8 },
                    new SelectableTextBlock { Text = t.Text, TextWrapping = TextWrapping.Wrap },
                },
            });
        }
        _scroll.ScrollToEnd();
    }

    private string Markdown() =>
        MeetingDocument.ToMarkdown(_title.Text ?? "Meeting", _started, _duration, MeetingDocument.Turns(_segments, SpeakerNames), _summary.IsVisible ? _summary.Text : null);

    private async Task SummarizeAsync(Button b)
    {
        if (SummarizeRequested is null) return;
        b.IsEnabled = false;
        _status.Text = Strings.Get("meeting.summarizing");
        try
        {
            var text = await SummarizeRequested(MeetingDocument.ToPlainText(MeetingDocument.Turns(_segments, SpeakerNames)));
            if (text is null) return;
            _summary.Text = text;
            _summary.IsVisible = true;
            if (SaveAsNoteRequested is not null && await SaveAsNoteRequested(_title.Text ?? "Meeting", Markdown()) is { } saved)
                _status.Text = Strings.Format("meeting.saved", saved);
            else
                _status.Text = Strings.Get("meeting.done");
        }
        finally
        {
            b.IsEnabled = true;
        }
    }

    private async Task SaveAsync(string kind)
    {
        var safe = string.Concat((_title.Text ?? "Meeting").Split(Path.GetInvalidFileNameChars()));
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = safe + "." + kind,
            DefaultExtension = kind,
            FileTypeChoices = [new FilePickerFileType(kind.ToUpperInvariant()) { Patterns = ["*." + kind] }],
        });
        if (file?.TryGetLocalPath() is not { } path) return;
        try
        {
            if (kind == "pdf")
            {
                var md = Markdown();
                SimplePdf.Write(path, _title.Text ?? "Meeting", md.Split("\n\n", StringSplitOptions.RemoveEmptyEntries).Skip(1));
            }
            else
            {
                await File.WriteAllTextAsync(path, Markdown());
            }
            _status.Text = Strings.Format("meeting.saved", path);
        }
        catch (Exception ex)
        {
            Log.Error("Meeting save", ex);
            _status.Text = Strings.Format("settings.transfer.failed", ex.Message);
        }
    }

    public bool IsRecording => _recording;
}

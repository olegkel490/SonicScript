using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using SonicScript.Core.Localization;
using SonicScript.Core.Transcription;

namespace SonicScript.App.Views;

/// <summary>
/// Audio- und Videodateien in Text umwandeln: Dateien/Ordner hineinziehen oder auswählen, Abarbeitung im Hintergrund,
/// eine Textdatei pro Aufnahme neben der Quelle.
/// </summary>
public sealed class FileTranscribeWindow : Window
{
    /// <summary>Wandelt eine Datei um und liefert den Pfad der Textdatei (Fortschritt 0..1).</summary>
    public Func<string, IProgress<double>, CancellationToken, Task<string>>? Transcribe { get; set; }

    private readonly StackPanel _jobs = new() { Spacing = 6 };
    private readonly Queue<(string Path, ProgressBar Bar, TextBlock Status)> _queue = new();
    private readonly CancellationTokenSource _cts = new();
    private bool _running;

    public FileTranscribeWindow()
    {
        Title = Strings.Get("files.title");
        Width = 560;
        Height = 460;
        MinWidth = 420;
        MinHeight = 300;
        var drop = new Border
        {
            BorderBrush = new SolidColorBrush(Color.Parse("#808080")),
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(16),
            Child = new StackPanel
            {
                Spacing = 6,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    new TextBlock { Text = "⇩", FontSize = 26, HorizontalAlignment = HorizontalAlignment.Center, Opacity = 0.6 },
                    new TextBlock { Text = Strings.Get("files.drop"), HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = Strings.Get("files.hint"), FontSize = 12, Opacity = 0.6, HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap },
                },
            },
        };
        DragDrop.SetAllowDrop(drop, true);
        drop.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            if (e.Data.GetFiles() is { } items) Enqueue(items.Select(i => i.TryGetLocalPath()).OfType<string>());
        });

        var pickFiles = new Button { Content = Strings.Get("files.pick") };
        pickFiles.Click += async (_, _) =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                AllowMultiple = true,
                FileTypeFilter = [new FilePickerFileType(Strings.Get("files.types")) { Patterns = FileTranscription.Extensions.Select(x => "*" + x).ToList() }],
            });
            Enqueue(files.Select(f => f.TryGetLocalPath()).OfType<string>());
        };
        var pickFolder = new Button { Content = Strings.Get("files.pick_folder") };
        pickFolder.Click += async (_, _) =>
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false });
            if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } dir) Enqueue([dir]);
        };

        Content = new DockPanel
        {
            Margin = new Thickness(16),
            Children =
            {
                Dock(new StackPanel { Spacing = 10, Children = { drop, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { pickFiles, pickFolder } } } }, Avalonia.Controls.Dock.Top),
                new ScrollViewer { Margin = new Thickness(0, 12, 0, 0), Content = _jobs },
            },
        };
        Closed += (_, _) => _cts.Cancel();
    }

    private static Control Dock(Control c, Avalonia.Controls.Dock d)
    {
        DockPanel.SetDock(c, d);
        return c;
    }

    public void Enqueue(IEnumerable<string> paths)
    {
        foreach (var p in paths)
        {
            var files = Directory.Exists(p)
                ? Directory.EnumerateFiles(p, "*", SearchOption.AllDirectories).Where(FileTranscription.IsSupported).OrderBy(f => f)
                : FileTranscription.IsSupported(p) ? [p] : Enumerable.Empty<string>();
            foreach (var f in files)
            {
                var bar = new ProgressBar { Minimum = 0, Maximum = 1, Height = 6, MinHeight = 6 };
                var status = new TextBlock { Text = Strings.Get("files.waiting"), FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap };
                _jobs.Children.Add(new StackPanel
                {
                    Spacing = 2,
                    Children = { new TextBlock { Text = Path.GetFileName(f), FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis }, bar, status },
                });
                _queue.Enqueue((f, bar, status));
            }
        }
        if (!_running) _ = RunAsync();
    }

    private async Task RunAsync()
    {
        _running = true;
        try
        {
            while (_queue.Count > 0 && !_cts.IsCancellationRequested)
            {
                var (path, bar, status) = _queue.Dequeue();
                status.Text = Strings.Get("files.working");
                try
                {
                    var progress = new Progress<double>(v => Dispatcher.UIThread.Post(() => bar.Value = v));
                    var output = await Transcribe!(path, progress, _cts.Token);
                    bar.Value = 1;
                    status.Text = "✓ " + output;
                    var open = new Button { Content = Strings.Get("files.open"), Padding = new Thickness(8, 2), FontSize = 12 };
                    open.Click += (_, _) => Services.AppController.OpenUrl(output);
                    ((StackPanel)status.Parent!).Children.Add(open);
                }
                catch (OperationCanceledException)
                {
                    status.Text = Strings.Get("files.cancelled");
                }
                catch (Exception ex)
                {
                    Log.Error("File transcription " + Path.GetFileName(path), ex);
                    status.Text = "✕ " + ex.Message;
                    status.Foreground = new SolidColorBrush(Color.Parse("#E5484D"));
                }
            }
        }
        finally
        {
            _running = false;
        }
    }
}

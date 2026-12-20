using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using SonicScript.Core.Localization;
using SonicScript.Core.Modes;

namespace SonicScript.App.Views;

/// <summary>
/// Schnellmenü für markierten Text: Vorgaben per Klick oder Zifferntaste, eigene Anweisung tippen (Enter) oder
/// sprechen (Mikrofon). Esc oder Klick daneben schließt.
/// </summary>
public sealed class QuickEditWindow : Window
{
    private readonly TextBox _input;
    private bool _done;

    /// <summary>Gewählte Anweisung (Text). null = abgebrochen.</summary>
    public event Action<string?>? Chosen;

    /// <summary>Anweisung lieber sprechen.</summary>
    public event Action? SpeakRequested;

    public QuickEditWindow(string selectionPreview)
    {
        Title = "SonicScript";
        SystemDecorations = SystemDecorations.None;
        ShowInTaskbar = false;
        Topmost = true;
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        var de = Strings.Language == "de";

        _input = new TextBox { Watermark = Strings.Get("quickedit.placeholder"), MinWidth = 300 };
        _input.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && !string.IsNullOrWhiteSpace(_input.Text)) { Finish(_input.Text!.Trim()); e.Handled = true; }
        };
        var mic = new Button { Content = "🎤", Padding = new Thickness(10, 4) };
        ToolTip.SetTip(mic, Strings.Get("quickedit.speak"));
        mic.Click += (_, _) => { _done = true; Close(); SpeakRequested?.Invoke(); };

        var inputRow = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(mic, Dock.Right);
        inputRow.Children.Add(mic);
        inputRow.Children.Add(new Border { Child = _input, Margin = new Thickness(0, 0, 6, 0) });

        var list = new StackPanel { Spacing = 2, Margin = new Thickness(0, 8, 0, 0) };
        for (var i = 0; i < QuickEditPresets.All.Count; i++)
        {
            var preset = QuickEditPresets.All[i];
            var number = (i + 1) % 10;
            var b = new Button
            {
                Classes = { "row" },
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Background = Brushes.Transparent,
                Padding = new Thickness(8, 4),
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 10,
                    Children =
                    {
                        new TextBlock { Text = number.ToString(), Opacity = 0.5, Width = 12 },
                        new TextBlock { Text = preset.Label(de) },
                    },
                },
            };
            b.Click += (_, _) => Finish(preset.Instruction(de));
            list.Children.Add(b);
        }

        var preview = selectionPreview.Replace('\n', ' ').Trim();
        if (preview.Length > 70) preview = preview[..70] + " …";
        var root = new Border
        {
            Padding = new Thickness(12),
            Child = new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    new TextBlock { Text = "✦ " + Strings.Get("quickedit.title"), FontWeight = FontWeight.SemiBold },
                    new TextBlock { Text = "„" + preview + "“", Opacity = 0.6, FontSize = 12, MaxWidth = 360, TextTrimming = TextTrimming.CharacterEllipsis },
                    inputRow,
                    list,
                },
            },
        };
        Content = root;
        // Kein Overlay-Stil: dieses Fenster muss Tastatureingaben annehmen.
        TransparencyLevelHint = [WindowTransparencyLevel.None];
        OverlayChrome.ApplyPalette(this, root, OverlayChrome.Palette);

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Finish(null); e.Handled = true; return; }
            // Ziffern wählen eine Vorgabe, solange nichts getippt wurde.
            if (string.IsNullOrEmpty(_input.Text) && e.Key is >= Key.D0 and <= Key.D9)
            {
                var n = e.Key == Key.D0 ? 10 : e.Key - Key.D0;
                if (n <= QuickEditPresets.All.Count) { Finish(QuickEditPresets.All[n - 1].Instruction(de)); e.Handled = true; }
            }
        };
        Deactivated += (_, _) => { if (!_done) Finish(null); };
        Opened += (_, _) => _input.Focus();
    }

    private void Finish(string? instruction)
    {
        if (_done) return;
        _done = true;
        Close();
        Chosen?.Invoke(instruction);
    }

    /// <summary>In der Nähe der Maus anzeigen (innerhalb des Bildschirms).</summary>
    public void ShowNear(int x, int y)
    {
        Show();
        var screen = Screens.ScreenFromPoint(new PixelPoint(x, y)) ?? Screens.Primary;
        if (screen is null) return;
        var a = screen.WorkingArea;
        var s = screen.Scaling;
        var w = (int)(Bounds.Width * s);
        var h = (int)(Bounds.Height * s);
        Position = new PixelPoint(Math.Clamp(x + 12, a.X, a.Right - w), Math.Clamp(y + 12, a.Y, a.Bottom - h));
        Activate();
    }
}

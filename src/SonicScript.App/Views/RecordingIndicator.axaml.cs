using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
using SonicScript.Core.Localization;
using SonicScript.Core.Modes;
using SonicScript.Platform.Windows;

namespace SonicScript.App.Views;

/// <summary>Kleine Pille unten in der Bildschirmmitte. Nimmt nie den Fokus. Klick = fertig.</summary>
public sealed partial class RecordingIndicator : Window
{
    private const int BarCount = 14;
    private readonly Rectangle[] _bars;
    private readonly double[] _heights = new double[BarCount];
    private readonly double[] _phase = new double[BarCount];
    private readonly DispatcherTimer _anim = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private double _level;
    private double _t;
    private bool _processing;

    public event Action? Clicked;

    public RecordingIndicator()
    {
        AvaloniaXamlLoader.Load(this);
        // Animierte Wellenform: Balken folgen dem Pegel weich, mit leichtem Eigenleben; beim Verarbeiten läuft eine ruhige Welle.
        var panel = this.FindControl<StackPanel>("Bars")!;
        var rnd = new Random(7);
        _bars = new Rectangle[BarCount];
        for (var i = 0; i < BarCount; i++)
        {
            _bars[i] = new Rectangle { Width = 3, Height = 3, RadiusX = 1.5, RadiusY = 1.5, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
            _phase[i] = rnd.NextDouble() * Math.PI * 2;
            panel.Children.Add(_bars[i]);
        }
        _anim.Tick += (_, _) => Animate();
        this.FindControl<Border>("Pill")!.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) Clicked?.Invoke();
        };
        ToolTip.SetTip(this.FindControl<Border>("Pill")!, Strings.Get("indicator.hint"));
        OverlayChrome.Apply(this, this.FindControl<Border>("Pill")!);
        SetBarColor(OverlayChrome.Palette.Accent);
    }

    public void ShowRecording(ModeDefinition mode, bool isNote)
    {
        this.FindControl<TextBlock>("Symbol")!.Text = isNote ? "✎" : mode.Symbol;
        this.FindControl<TextBlock>("Label")!.Text = isNote ? Strings.Get("indicator.note") : mode.Name;
        this.FindControl<Ellipse>("Dot")!.Fill = new SolidColorBrush(Color.Parse("#EF4444"));
        this.FindControl<StackPanel>("Bars")!.IsVisible = true;
        _processing = false;
        SetBarColor(OverlayChrome.Palette.Accent);
        _anim.Start();
        SetPreview(null);
        ShowAtBottom();
    }

    public void ShowProcessing()
    {
        this.FindControl<TextBlock>("Label")!.Text = Strings.Get("indicator.processing");
        this.FindControl<Ellipse>("Dot")!.Fill = new SolidColorBrush(Color.Parse("#F59E0B"));
        // Ruhige Welle in Bernstein statt Pegel
        _processing = true;
        SetBarColor(Color.Parse("#F5A524"));
        this.FindControl<StackPanel>("Bars")!.IsVisible = true;
        _anim.Start();
        ShowAtBottom();
    }

    /// <summary>Live-Vorschau des erkannten Texts (letzte ~160 Zeichen); null = ausblenden.</summary>
    public void SetPreview(string? text)
    {
        var preview = this.FindControl<TextBlock>("Preview")!;
        if (string.IsNullOrWhiteSpace(text))
        {
            if (!preview.IsVisible) return;
            preview.IsVisible = false;
        }
        else
        {
            var t = text.Trim();
            if (t.Length > 160) t = "…" + t[^160..].TrimStart();
            preview.Text = t;
            preview.IsVisible = true;
        }
        if (IsVisible) Dispatcher.UIThread.Post(ShowAtBottom, DispatcherPriority.Background); // Größe hat sich geändert
    }

    public void SetLevel(float level) => _level = Math.Max(level, _level * 0.6);

    private void SetBarColor(Color c)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(c, 0), new GradientStop(Color.FromArgb(170, c.R, c.G, c.B), 1) },
        };
        foreach (var bar in _bars) bar.Fill = brush;
    }

    private void Animate()
    {
        if (!IsVisible) { _anim.Stop(); return; }
        _t += 0.033;
        for (var i = 0; i < BarCount; i++)
        {
            // Mitte höher als die Ränder
            var shape = 0.45 + 0.55 * Math.Sin(Math.PI * (i + 0.5) / BarCount);
            double target;
            if (_processing)
                target = 3 + 7 * (0.5 + 0.5 * Math.Sin(_t * 5 - i * 0.55));
            else
                target = 3 + 19 * Math.Clamp(_level * shape * (0.7 + 0.3 * Math.Sin(_t * 9 + _phase[i])), 0, 1);
            _heights[i] += (target - _heights[i]) * (target > _heights[i] ? 0.55 : 0.18);
            _bars[i].Height = _heights[i];
        }
        _level *= 0.92;
    }

    public void HideIndicator()
    {
        _anim.Stop();
        if (IsVisible) Hide();
    }

    private void ShowAtBottom()
    {
        if (!IsVisible) Show();
        var screen = Screens.ScreenFromPoint(Position) ?? Screens.Primary;
        if (screen is null) return;
        var area = screen.WorkingArea;
        var scale = screen.Scaling;
        var w = (int)(Bounds.Width * scale);
        var h = (int)(Bounds.Height * scale);
        Position = new PixelPoint(area.X + (area.Width - w) / 2, area.Y + area.Height - h - (int)(24 * scale));
    }
}

using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;

namespace SonicScript.App;

/// <summary>Farben der Designsprache "Soft Depth" für Code (Overlays, Tray-Symbole, Statusfarben).</summary>
public sealed record SoftDepthColors(Color Bg, Color Glow, Color Line, Color Text, Color Muted, Color Accent, Color OnAccent, Color Hot, Color Hot2, Color Warn, Color Info);

public static class SoftDepth
{
    public static readonly SoftDepthColors Dark = new(
        Color.Parse("#16191F"), Color.Parse("#1D222B"), Color.Parse("#14FFFFFF"), Color.Parse("#E8EAEE"), Color.Parse("#8B93A3"),
        Color.Parse("#5CCFB4"), Color.Parse("#06201A"), Color.Parse("#FF6A3D"), Color.Parse("#FF9466"), Color.Parse("#F2B84B"), Color.Parse("#8AB7F7"));

    public static readonly SoftDepthColors Light = new(
        Color.Parse("#E6EAEF"), Color.Parse("#EEF1F5"), Color.Parse("#26141E32"), Color.Parse("#1A1F36"), Color.Parse("#5A6478"),
        Color.Parse("#129C80"), Color.Parse("#FFFFFF"), Color.Parse("#F0541F"), Color.Parse("#FF8452"), Color.Parse("#C98A12"), Color.Parse("#2F6FD0"));

    public static SoftDepthColors For(bool dark) => dark ? Dark : Light;

    /// <summary>Farben passend zum aktuell aktiven Hell/Dunkel der App.</summary>
    public static SoftDepthColors Current => For(Application.Current?.ActualThemeVariant != ThemeVariant.Light);

    public static IBrush Brush(Color c) => new SolidColorBrush(c);
}

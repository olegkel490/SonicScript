using System.Runtime.InteropServices;

namespace SonicScript.Platform.Windows;

/// <summary>Freigegebenen Speicher auch im Task-Manager sichtbar zurückgeben.</summary>
public static class MemoryTrim
{
    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessWorkingSetSize(IntPtr process, nint min, nint max);

    /// <summary>Arbeitsseiten abgeben (nur nach großen Freigaben, z. B. Modell entladen – nicht ständig).</summary>
    public static void TrimWorkingSet()
    {
        if (!OperatingSystem.IsWindows()) return;
        try { SetProcessWorkingSetSize(GetCurrentProcess(), -1, -1); }
        catch (Exception) { }
    }
}

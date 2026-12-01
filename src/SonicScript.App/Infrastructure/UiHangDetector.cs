using System.Diagnostics;
using Avalonia.Threading;

namespace SonicScript.App.Infrastructure;

/// <summary>
/// Meldet im Log, wenn die Oberfläche (UI-Thread) länger nicht reagiert, samt letztem Arbeitsschritt.
/// Hilft, "App hängt"-Berichte einer Ursache zuzuordnen (z. B. Audiogerät, Fremd-App per UI Automation).
/// </summary>
public static class UiHangDetector
{
    private static readonly TimeSpan Threshold = TimeSpan.FromSeconds(3);
    private static string _step = "idle";
    private static long _stepTicks = Environment.TickCount64;
    private static Thread? _thread;

    /// <summary>Aktuellen Arbeitsschritt merken (billig, von jedem Thread aufrufbar).</summary>
    public static void Step(string name)
    {
        Volatile.Write(ref _step, name);
        Volatile.Write(ref _stepTicks, Environment.TickCount64);
    }

    public static void Start()
    {
        if (_thread is not null) return;
        _thread = new Thread(Run) { IsBackground = true, Name = "SonicScript UI watchdog" };
        _thread.Start();
    }

    private static void Run()
    {
        while (true)
        {
            var answered = new ManualResetEventSlim();
            var sw = Stopwatch.StartNew();
            try { Dispatcher.UIThread.Post(() => answered.Set(), DispatcherPriority.Send); }
            catch (Exception) { return; }
            if (!answered.Wait(Threshold))
            {
                var step = Volatile.Read(ref _step);
                var since = TimeSpan.FromMilliseconds(Environment.TickCount64 - Volatile.Read(ref _stepTicks));
                Log.Info($"UI not responding for {Threshold.TotalSeconds:0} s (last step: {step}, {since.TotalSeconds:0.0} s ago)");
                answered.Wait();
                Log.Info($"UI responding again after {sw.Elapsed.TotalSeconds:0.0} s (last step: {Volatile.Read(ref _step)})");
            }
            answered.Dispose();
            Thread.Sleep(1000);
        }
    }
}

using System.Diagnostics;
using System.Runtime.InteropServices;
using SonicScript.Core.Hotkeys;
using static SonicScript.Platform.Windows.NativeMethods;

namespace SonicScript.Platform.Windows;

/// <summary>
/// Globaler Low-Level-Tastatur-Hook auf einem eigenen Thread mit eigener Nachrichtenschleife. So kommen Tastendrücke
/// (vor allem das Loslassen) auch dann an, wenn die Oberfläche kurz hängt – sonst überspringt Windows den Hook,
/// Tasten "hängen" und eine Halten-Aufnahme endet nie. Die Logik steckt im plattformneutralen
/// <see cref="HotkeyMatcher"/>; Ereignisse kommen über <see cref="HotkeyTriggered"/> auf dem Hook-Thread und müssen
/// sofort weitergereicht werden (z. B. per Dispatcher.Post).
/// </summary>
public sealed class KeyboardHook : IDisposable
{
    private readonly LowLevelKeyboardProc _proc; // Referenz halten, sonst sammelt der GC den Delegate ein
    private IntPtr _hook;
    private Thread? _thread;
    private uint _threadId;
    private const uint WM_QUIT = 0x0012;
    private const uint WM_APP_REINSTALL = 0x8000 + 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

    [DllImport("user32.dll")]
    private static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostThreadMessage(uint threadId, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG msg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(ref MSG msg);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    public KeyboardHook()
    {
        _proc = HookCallback;
    }

    /// <summary>Austauschbar, z. B. nach Änderung der Tastenbelegung.</summary>
    public HotkeyMatcher? Matcher { get; set; }

    /// <summary>Alle Tasten durchlassen (z. B. während im Einstellungsfenster eine Taste aufgenommen wird).</summary>
    public bool Suspended { get; set; }

    public event Action<HotkeyEvent>? HotkeyTriggered;

    /// <summary>Tasten galten als gedrückt, waren es aber nicht mehr (fürs Log).</summary>
    public event Action<IReadOnlyList<int>>? KeysResynced;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vk);

    public static bool IsPhysicallyDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    /// <summary>Auch ohne Tastendruck abgleichen (z. B. per Timer). Nicht während einer Aufnahme.</summary>
    public void Resync()
    {
        if (Matcher is not { } m) return;
        IReadOnlyList<int> forgotten;
        lock (m)
        {
            if (m.IsSessionActive) return;
            m.ForgetReleasedKeys(IsPhysicallyDown, minAge: ResyncMinAge);
            forgotten = m.LastForgotten;
        }
        if (forgotten.Count > 0) KeysResynced?.Invoke(forgotten);
    }

    /// <summary>Erst so lange nach dem Drücken darf eine Taste per Tastenzustand vergessen werden.</summary>
    public static readonly TimeSpan ResyncMinAge = TimeSpan.FromSeconds(2);

    /// <summary>Hook-Thread starten und Hook anmelden (wartet, bis er steht).</summary>
    public void Install()
    {
        if (_thread is { IsAlive: true } && _hook != IntPtr.Zero) return;
        if (_thread is { IsAlive: true }) { Reinstall(); return; }
        Exception? error = null;
        using var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            _threadId = GetCurrentThreadId();
            try { Hook(); }
            catch (Exception ex) { error = ex; }
            ready.Set();
            if (error is not null) return;
            Loop();
        })
        {
            IsBackground = true,
            Name = "SonicScript keyboard hook",
            Priority = ThreadPriority.AboveNormal,
        };
        _thread = thread;
        thread.Start();
        ready.Wait(TimeSpan.FromSeconds(5));
        if (error is not null) throw error;
    }

    private void Hook()
    {
        if (_hook != IntPtr.Zero) UnhookWindowsHookEx(_hook);
        using var module = Process.GetCurrentProcess().MainModule;
        _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(module?.ModuleName), 0);
        if (_hook == IntPtr.Zero) throw new InvalidOperationException("SetWindowsHookEx failed: " + Marshal.GetLastWin32Error());
    }

    private void Loop()
    {
        while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            if (msg.hwnd == IntPtr.Zero && msg.message == WM_APP_REINSTALL)
            {
                try { Hook(); }
                catch (Exception ex) { PlatformErrors.Report?.Invoke("Keyboard hook reinstall", ex); }
                LastEventTicks = Environment.TickCount64;
                continue;
            }
            TranslateMessage(ref msg);
            DispatchMessage(ref msg);
        }
        if (_hook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
    }

    /// <summary>Zeitpunkt (Environment.TickCount64) des letzten Tastenereignisses, das der Hook gesehen hat.</summary>
    public long LastEventTicks { get; private set; } = Environment.TickCount64;

    public bool IsInstalled => _hook != IntPtr.Zero;

    /// <summary>
    /// Hook neu anmelden. Windows entfernt Low-Level-Hooks stillschweigend, wenn ein Aufruf zu lange dauert
    /// (z. B. nach Ruhezustand oder unter Last) – danach reagieren die Tasten nicht mehr.
    /// </summary>
    public void Reinstall()
    {
        LastEventTicks = Environment.TickCount64;
        if (_thread is { IsAlive: true } && PostThreadMessage(_threadId, WM_APP_REINSTALL, IntPtr.Zero, IntPtr.Zero)) return;
        _thread = null;
        _hook = IntPtr.Zero;
        Install();
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        LastEventTicks = Environment.TickCount64;
        if (nCode >= 0 && !Suspended && Matcher is { } matcher)
        {
            HotkeyEvent? resyncStop = null;
            IReadOnlyList<int> forgotten = [];
            KeyResult result = KeyResult.PassThrough;
            var handled = false;
            try
            {
                var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                // Selbst erzeugte Tasten (eigenes Strg+V, getippter Text) ignorieren.
                if ((info.flags & LLKHF_INJECTED) == 0)
                {
                    var msg = (int)wParam;
                    var down = msg is WM_KEYDOWN or WM_SYSKEYDOWN;
                    var up = msg is WM_KEYUP or WM_SYSKEYUP;
                    if (down || up)
                    {
                        lock (matcher)
                        {
                            if (down && !matcher.IsSessionActive)
                            {
                                // Hängengebliebene Tasten (Loslassen nie angekommen, z. B. nach dem Sperrbildschirm) abgleichen.
                                // Nie während einer Aufnahme: GetAsyncKeyState meldet gehaltene Tasten manchmal fälschlich als
                                // losgelassen (Tastatur-Software, AltGr) – das hat Aufnahmen sofort wieder beendet.
                                resyncStop = matcher.ForgetReleasedKeys(IsPhysicallyDown, (int)info.vkCode, ResyncMinAge);
                                forgotten = matcher.LastForgotten;
                            }
                            result = matcher.OnKey((int)info.vkCode, down);
                        }
                        handled = true;
                        if (result.InjectMenuMask)
                        {
                            // Verhindert, dass das Loslassen von Win das Startmenü öffnet.
                            Send(Key(VirtualKeys.MenuMask, false), Key(VirtualKeys.MenuMask, true));
                        }
                        if (result.Replay is { } combo) Replay(combo);
                    }
                }
            }
            catch (Exception ex)
            {
                PlatformErrors.Report?.Invoke("Keyboard hook", ex);
            }
            try
            {
                if (forgotten.Count > 0) KeysResynced?.Invoke(forgotten);
                if (resyncStop is { } s) HotkeyTriggered?.Invoke(s);
                if (handled && result.Event is { } ev) HotkeyTriggered?.Invoke(ev);
            }
            catch (Exception ex)
            {
                PlatformErrors.Report?.Invoke("Keyboard hook", ex);
            }
            if (handled && result.Swallow) return 1;
        }
        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    /// <summary>
    /// Kombination an die Ziel-App nachreichen (kurz angetippt = normale Funktion). Bereits losgelassene
    /// Modifikatoren werden für die Dauer des Tastendrucks kurz mitgedrückt. Injizierte Tasten ignoriert der Hook.
    /// </summary>
    private static void Replay(KeyCombo combo)
    {
        var mods = new List<ushort>();
        void Need(KeyModifiers flag, int generic, int left)
        {
            if (combo.Modifiers.HasFlag(flag) && (GetAsyncKeyState(generic) & 0x8000) == 0) mods.Add((ushort)left);
        }
        Need(KeyModifiers.Ctrl, VirtualKeys.Control, VirtualKeys.LControl);
        Need(KeyModifiers.Shift, VirtualKeys.Shift, VirtualKeys.LShift);
        Need(KeyModifiers.Alt, VirtualKeys.Menu, VirtualKeys.LMenu);
        if (combo.Modifiers.HasFlag(KeyModifiers.Win) &&
            (GetAsyncKeyState(VirtualKeys.LWin) & 0x8000) == 0 && (GetAsyncKeyState(VirtualKeys.RWin) & 0x8000) == 0)
            mods.Add(VirtualKeys.LWin);

        var inputs = new List<INPUT>();
        inputs.AddRange(mods.Select(m => Key(m, false)));
        inputs.Add(Key((ushort)combo.Key, false));
        inputs.Add(Key((ushort)combo.Key, true));
        inputs.AddRange(mods.AsEnumerable().Reverse().Select(m => Key(m, true)));
        Send([.. inputs]);
    }

    public void Dispose()
    {
        if (_thread is { IsAlive: true } t && PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero))
        {
            t.Join(TimeSpan.FromSeconds(1));
        }
        else if (_hook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hook);
        }
        _hook = IntPtr.Zero;
        _thread = null;
    }
}

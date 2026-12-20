namespace SonicScript.Core.Hotkeys;

public enum TriggerMode
{
    /// <summary>Halten = aufnehmen, loslassen = fertig.</summary>
    Hold,
    /// <summary>Einmal drücken = Start, nochmal drücken = Stopp.</summary>
    Toggle,
}

public enum HotkeyAction
{
    /// <summary>Diktat; <see cref="HotkeyBinding.ModeId"/> = null heißt: Modus über App-Regel.</summary>
    Dictate,
    /// <summary>Blitznotiz in die Markdown-Ablage.</summary>
    Note,
    /// <summary>Notiz-Bibliothek ein-/ausblenden.</summary>
    ToggleLibrary,
    /// <summary>Markierten Text per gesprochener Anweisung bearbeiten.</summary>
    EditSelection,
    /// <summary>Nächsten Modus wählen.</summary>
    NextMode,
    /// <summary>Vorherigen Modus wählen.</summary>
    PreviousMode,
    /// <summary>Zum nächsten Mikrofon wechseln.</summary>
    NextMicrophone,
    /// <summary>Schnellmenü für markierten Text.</summary>
    QuickEdit,
    /// <summary>An das letzte Diktat anhängen (im KI-Modus wird der ganze Text neu geglättet).</summary>
    Continue,
    /// <summary>Letztes Diktat rückgängig: erst wortgetreue Fassung, dann ganz entfernen.</summary>
    Undo,
    /// <summary>Diktieren und in die eingestellte Zielsprache übersetzt einfügen.</summary>
    Translate,
}

public sealed record HotkeyBinding(string Id, KeyCombo Combo, TriggerMode Trigger, HotkeyAction Action, string? ModeId = null);

public enum HotkeyEventKind
{
    Start,
    Stop,
    /// <summary>Während einer Halten-Aufnahme wurde ein Modifikator ergänzt → anderer Modus.</summary>
    Switch,
    Cancel,
    ToggleLibrary,
    NextMode,
    PreviousMode,
    Undo,
    NextMicrophone,
    QuickEdit,
}

/// <param name="Session">Nummer der Aufnahme-Sitzung im Matcher (für <see cref="HotkeyMatcher.EndSession"/>); 0 = keine.</param>
public readonly record struct HotkeyEvent(HotkeyEventKind Kind, HotkeyBinding? Binding, int Session = 0);

/// <param name="Replay">
/// Kurz angetippte Halten-Kombi mit Haupttaste (z. B. Strg+-): Aufnahme verworfen, die Kombination soll
/// an die Ziel-App nachgereicht werden, damit deren normale Funktion (z. B. Herauszoomen) erhalten bleibt.
/// </param>
public readonly record struct KeyResult(bool Swallow, HotkeyEvent? Event, bool InjectMenuMask, KeyCombo? Replay = null)
{
    public static readonly KeyResult PassThrough = new(false, null, false);
}

/// <summary>
/// Reine Logik hinter dem globalen Tastatur-Hook. Bekommt jede physische Taste (down/up) und entscheidet,
/// ob eine Aufnahme startet/stoppt/abbricht und ob die Taste verschluckt wird.
/// Modifikatoren werden nie verschluckt; Haupttasten nur, wenn sie exakt zu einer Belegung passen.
/// </summary>
public sealed class HotkeyMatcher
{
    /// <summary>Andere Taste innerhalb dieser Zeit nach Start einer Nur-Modifikator-Kombi = Nutzer wollte ein Systemkürzel.</summary>
    public static readonly TimeSpan ShortcutGrace = TimeSpan.FromMilliseconds(600);

    /// <summary>Kürzer gehaltene Kombis mit Haupttaste gelten als normales Tippen (Antippen = Originalfunktion).</summary>
    public static readonly TimeSpan TapThreshold = TimeSpan.FromMilliseconds(350);

    /// <summary>
    /// Halten-Taste kurz antippen und innerhalb dieser Zeit erneut drücken = Aufnahme einrasten (freihändig);
    /// erneutes Drücken beendet sie.
    /// </summary>
    public static readonly TimeSpan DoubleTapWindow = TimeSpan.FromMilliseconds(450);

    private readonly IReadOnlyList<HotkeyBinding> _bindings;
    private readonly int _cancelKey;
    private readonly TimeProvider _time;
    private readonly HashSet<int> _held = [];
    private readonly HashSet<int> _swallowedDowns = [];
    private readonly Dictionary<int, long> _lastDown = [];

    /// <summary>
    /// Länger als das ohne Auto-Repeat, obwohl die Taste als gedrückt gilt → ihr Loslassen ging verloren,
    /// dies ist ein neuer Tastendruck (Windows wiederholt gehaltene Tasten spätestens nach ~1 s).
    /// </summary>
    public static readonly TimeSpan StaleRepeatGap = TimeSpan.FromMilliseconds(1500);
    private long _sessionStart;
    private bool _winConsumed;
    private HotkeyBinding? _tapBinding;
    private long _tapEnd;
    private bool _latched;
    private int _session;

    public HotkeyMatcher(IEnumerable<HotkeyBinding> bindings, int cancelKey = VirtualKeys.Escape, TimeProvider? time = null)
    {
        _bindings = bindings.Where(b => b.Combo.IsValid).ToList();
        _cancelKey = cancelKey;
        _time = time ?? TimeProvider.System;
    }

    public HotkeyBinding? ActiveBinding { get; private set; }
    public bool IsSessionActive => ActiveBinding is not null;

    /// <summary>Halten-Aufnahme per Doppeltippen eingerastet: Loslassen beendet sie nicht.</summary>
    public bool IsLatched => ActiveBinding is not null && _latched;

    /// <summary>Von außen beenden (z. B. Klick auf den Aufnahme-Indikator oder Fehler).</summary>
    /// <param name="session">
    /// Nur diese Sitzung beenden (aus <see cref="HotkeyEvent.Session"/>); 0 = die aktuelle. Verhindert, dass ein
    /// verspätet verarbeitetes Abbrechen (erstes Tippen eines Doppeltippens) die schon eingerastete Sitzung beendet.
    /// </param>
    /// <remarks>Der Tastatur-Hook läuft auf einem eigenen Thread und sperrt den Matcher während jeder Taste.</remarks>
    public void EndSession(int session = 0)
    {
        lock (this)
        {
            if (session != 0 && session != _session) return;
            ActiveBinding = null;
        }
    }

    public KeyModifiers CurrentModifiers
    {
        get
        {
            var m = KeyModifiers.None;
            foreach (var vk in _held) m |= VirtualKeys.ModifierOf(vk);
            return m;
        }
    }

    /// <summary>
    /// Tasten vergessen, deren Loslassen nie ankam – z. B. weil zwischendurch der Sperrbildschirm, Strg+Alt+Entf
    /// oder eine Administrator-Abfrage (UAC) aktiv war; dort sieht ein Tastatur-Hook nichts. Ohne Abgleich gälte
    /// Strg/Alt weiter als gedrückt bzw. eine Haupttaste würde als "Auto-Repeat" verschluckt ("Tasten hängen").
    /// </summary>
    /// <param name="isDown">Tatsächlicher Zustand einer Taste (GetAsyncKeyState).</param>
    /// <param name="except">Taste, die nicht abgeglichen werden soll.</param>
    /// <param name="minAge">
    /// Nur Tasten abgleichen, deren Drücken mindestens so lange her ist. GetAsyncKeyState ist nicht immer verlässlich
    /// (z. B. wenn ein anderes Programm Tasten umbelegt oder verschluckt) – frisch gedrückte Tasten bleiben deshalb.
    /// </param>
    /// <returns>Stopp-Ereignis, falls eine Halten-Aufnahme dadurch eigentlich schon beendet ist.</returns>
    public HotkeyEvent? ForgetReleasedKeys(Func<int, bool> isDown, int except = -1, TimeSpan minAge = default)
    {
        List<int>? stale = null;
        LastForgotten = [];
        var now = _time.GetTimestamp();
        foreach (var k in _held)
        {
            if (minAge > TimeSpan.Zero && _lastDown.TryGetValue(k, out var t) && _time.GetElapsedTime(t, now) < minAge) continue;
            // Verschluckte Tasten (z. B. das "," von Strg+Alt+,) aktualisieren den Windows-Tastenzustand nicht –
            // für sie ist GetAsyncKeyState immer "nicht gedrückt". Sie werden über die Auto-Repeat-Pause erkannt.
            if (k == except || _swallowedDowns.Contains(k)) continue;
            if (!isDown(k)) (stale ??= []).Add(k);
        }
        if (stale is null) return null;
        foreach (var k in stale)
        {
            _held.Remove(k);
            _swallowedDowns.Remove(k);
        }
        LastForgotten = stale;
        if (ActiveBinding is { Trigger: TriggerMode.Hold } active && !_latched && stale.Any(k => IsPartOf(active.Combo, k)))
        {
            ActiveBinding = null;
            return new HotkeyEvent(HotkeyEventKind.Stop, active, _session);
        }
        return null;
    }

    /// <summary>Beim letzten Abgleich vergessene Tasten (fürs Log).</summary>
    public IReadOnlyList<int> LastForgotten { get; private set; } = [];

    private bool NonModifierHeld(int except) => _held.Any(k => k != except && !VirtualKeys.IsModifier(k));

    public KeyResult OnKey(int vk, bool down) => down ? OnDown(vk) : OnUp(vk);

    private KeyResult OnDown(int vk)
    {
        var now = _time.GetTimestamp();
        var last = _lastDown.TryGetValue(vk, out var t) ? t : (long?)null;
        _lastDown[vk] = now;
        if (!_held.Add(vk))
        {
            var stale = last is { } l && _time.GetElapsedTime(l, now) > StaleRepeatGap;
            if (!stale)
            {
                // Auto-Repeat: Haupttaste einer aktiven Belegung weiter verschlucken.
                return new KeyResult(_swallowedDowns.Contains(vk), null, false);
            }
            // Loslassen ging verloren (Sperrbildschirm o. Ä.): wie Loslassen + neuer Druck behandeln.
            _swallowedDowns.Remove(vk);
            LastForgotten = [vk];
            if (ActiveBinding is { Trigger: TriggerMode.Hold } hold && !_latched && IsPartOf(hold.Combo, vk))
            {
                ActiveBinding = null;
                return Swallowed(vk, new HotkeyEvent(HotkeyEventKind.Stop, hold, _session));
            }
        }

        var mods = CurrentModifiers;
        var isMod = VirtualKeys.IsModifier(vk);

        if (ActiveBinding is { } active)
        {
            if (vk == _cancelKey)
            {
                ActiveBinding = null;
                return Swallowed(vk, new HotkeyEvent(HotkeyEventKind.Cancel, active, _session));
            }

            if (active.Trigger == TriggerMode.Toggle || _latched)
            {
                if (Matches(active.Combo, vk, mods, isMod))
                {
                    ActiveBinding = null;
                    return active.Combo.IsModifierOnly
                        ? new KeyResult(false, new HotkeyEvent(HotkeyEventKind.Stop, active, _session), false)
                        : Swallowed(vk, new HotkeyEvent(HotkeyEventKind.Stop, active, _session));
                }
                return KeyResult.PassThrough;
            }

            // Halten
            if (active.Combo.IsModifierOnly)
            {
                if (isMod)
                {
                    var upgrade = _bindings.FirstOrDefault(b =>
                        b != active && !IsCommand(b.Action) && b.Trigger == TriggerMode.Hold &&
                        b.Combo.IsModifierOnly && b.Combo.Modifiers == mods);
                    if (upgrade is not null)
                    {
                        ActiveBinding = upgrade;
                        if (mods.HasFlag(KeyModifiers.Win)) _winConsumed = true;
                        return new KeyResult(false, new HotkeyEvent(HotkeyEventKind.Switch, upgrade, _session), false);
                    }
                    return KeyResult.PassThrough;
                }

                if (_time.GetElapsedTime(_sessionStart) < ShortcutGrace)
                {
                    // Ctrl+Win+D o. Ä.: der Nutzer wollte ein Systemkürzel, keine Aufnahme.
                    ActiveBinding = null;
                    return new KeyResult(false, new HotkeyEvent(HotkeyEventKind.Cancel, active, _session), false);
                }
            }
            return KeyResult.PassThrough;
        }

        // Keine Sitzung: passende Belegung suchen.
        var match = _bindings.FirstOrDefault(b => Matches(b.Combo, vk, mods, isMod));
        if (match is null) return KeyResult.PassThrough;

        HotkeyEvent ev;
        if (IsCommand(match.Action))
        {
            ev = new HotkeyEvent(match.Action switch
            {
                HotkeyAction.NextMode => HotkeyEventKind.NextMode,
                HotkeyAction.PreviousMode => HotkeyEventKind.PreviousMode,
                HotkeyAction.Undo => HotkeyEventKind.Undo,
                HotkeyAction.NextMicrophone => HotkeyEventKind.NextMicrophone,
                HotkeyAction.QuickEdit => HotkeyEventKind.QuickEdit,
                _ => HotkeyEventKind.ToggleLibrary,
            }, match);
        }
        else
        {
            // Doppeltippen: dieselbe Halten-Taste kurz nach einem Antippen erneut gedrückt → einrasten.
            _latched = match.Trigger == TriggerMode.Hold && _tapBinding == match &&
                       _time.GetElapsedTime(_tapEnd, now) < DoubleTapWindow;
            _tapBinding = null;
            ActiveBinding = match;
            _sessionStart = _time.GetTimestamp();
            _session++;
            ev = new HotkeyEvent(HotkeyEventKind.Start, match, _session);
        }
        if (match.Combo.Modifiers.HasFlag(KeyModifiers.Win)) _winConsumed = true;

        return match.Combo.IsModifierOnly ? new KeyResult(false, ev, false) : Swallowed(vk, ev);
    }

    /// <summary>Einmalige Befehle ohne Aufnahme-Sitzung.</summary>
    private static bool IsCommand(HotkeyAction a) => a is HotkeyAction.ToggleLibrary or HotkeyAction.NextMode or HotkeyAction.PreviousMode or HotkeyAction.Undo or HotkeyAction.NextMicrophone or HotkeyAction.QuickEdit;

    private KeyResult OnUp(int vk)
    {
        _held.Remove(vk);
        var swallow = _swallowedDowns.Remove(vk);
        HotkeyEvent? ev = null;
        KeyCombo? replay = null;

        if (ActiveBinding is { Trigger: TriggerMode.Hold } active && !_latched && IsPartOf(active.Combo, vk))
        {
            ActiveBinding = null;
            var tapped = _time.GetElapsedTime(_sessionStart) < TapThreshold;
            if (tapped)
            {
                _tapBinding = active;
                _tapEnd = _time.GetTimestamp();
            }
            if (!active.Combo.IsModifierOnly && tapped)
            {
                ev = new HotkeyEvent(HotkeyEventKind.Cancel, active, _session);
                replay = active.Combo;
            }
            else
            {
                ev = new HotkeyEvent(HotkeyEventKind.Stop, active, _session);
            }
        }

        var injectMask = false;
        if (VirtualKeys.ModifierOf(vk) == KeyModifiers.Win && !CurrentModifiers.HasFlag(KeyModifiers.Win))
        {
            injectMask = _winConsumed;
            _winConsumed = false;
        }

        return new KeyResult(swallow, ev, injectMask, replay);
    }

    private bool IsPartOf(KeyCombo combo, int vk)
    {
        if (combo.Key == vk) return true;
        var mod = VirtualKeys.ModifierOf(vk);
        // Nur stoppen, wenn der Modifikator wirklich weg ist (z. B. nicht, wenn noch die rechte Strg-Taste gehalten wird).
        return mod != KeyModifiers.None && combo.Modifiers.HasFlag(mod) && !CurrentModifiers.HasFlag(mod);
    }

    private bool Matches(KeyCombo combo, int vk, KeyModifiers mods, bool isMod)
    {
        if (combo.IsModifierOnly)
            return isMod && mods == combo.Modifiers && !NonModifierHeld(-1);
        return vk == combo.Key && mods == combo.Modifiers;
    }

    private KeyResult Swallowed(int vk, HotkeyEvent ev)
    {
        _swallowedDowns.Add(vk);
        return new KeyResult(true, ev, false);
    }
}

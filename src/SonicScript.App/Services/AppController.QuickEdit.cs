using SonicScript.App.Views;
using SonicScript.Core.Hotkeys;
using SonicScript.Core.Localization;
using SonicScript.Core.Pipeline;
using SonicScript.Core.Settings;
using SonicScript.Platform.Windows;

namespace SonicScript.App.Services;

/// <summary>Schnellmenü für markierten Text (Vorgaben, getippte oder gesprochene Anweisung).</summary>
public sealed partial class AppController
{
    private QuickEditWindow? _quickEdit;

    private async Task ShowQuickEditAsync()
    {
        if (_recording is not null || _processing is not null || _quickEdit is not null) return;
        var target = ForegroundWindow.Capture();
        if (string.Equals(target.App.ProcessName, "SonicScript", StringComparison.OrdinalIgnoreCase)) return;

        var context = await FocusContextReader.CaptureAsync(TimeSpan.FromMilliseconds(600));
        var selected = context?.SelectedText;
        if (string.IsNullOrEmpty(selected) && ForegroundWindow.Current == target.Handle)
            selected = await TextInserter.CopySelectionAsync();
        if (string.IsNullOrWhiteSpace(selected))
        {
            Toast.Show(Strings.Get("toast.no_selection"), isError: true);
            return;
        }
        if (CreateChatClient(Settings) is null)
        {
            Toast.Show(Strings.Get("toast.mode_not_configured"), isError: true);
            return;
        }

        var (x, y) = ForegroundWindow.CursorPosition;
        var window = new QuickEditWindow(selected);
        _quickEdit = window;
        window.Closed += (_, _) => _quickEdit = null;
        window.Chosen += instruction =>
        {
            ForegroundWindow.Activate(target.Handle);
            if (instruction is not null) _ = ApplyQuickEditAsync(target, selected, instruction);
        };
        window.SpeakRequested += () =>
        {
            ForegroundWindow.Activate(target.Handle);
            var binding = new HotkeyBinding("quickedit", KeyCombo.None, TriggerMode.Toggle, HotkeyAction.EditSelection);
            StartRecording(binding, target, selected);
            Toast.Show(Strings.Format("toast.quickedit_speak", Controls.HotkeyBox.Display(Settings.QuickEditHotkey)));
        };
        Log.Info("Quick edit opened");
        window.ShowNear(x, y);
    }

    private async Task ApplyQuickEditAsync(ForegroundInfo target, string selected, string instruction)
    {
        var s = Settings;
        var transcriber = EnsureTranscriber();
        SetTrayState("busy");
        if (s.ShowRecordingIndicator) _indicator.ShowProcessing();
        try
        {
            var pipeline = new DictationPipeline(transcriber ?? new NoTranscriber(), CreateChatClient(s), CreateChatClient(s, fallback: true));
            var result = await Task.Run(() => pipeline.EditTextAsync(selected, instruction, Strings.Language, s, CancellationToken.None));
            if (result.IsEmpty)
            {
                ShowWarning(result);
                return;
            }
            await Task.Delay(80);
            var outcome = await _inserter.InsertAsync(result.Final, InsertionMethod.Paste, target, s.Insertion);
            ReportOutcome(outcome, InsertionMethod.Paste);
            _lastInsert = outcome == InsertOutcome.Inserted ? new LastInsert(target, result.Final, null, null, DateTime.UtcNow, false) : null;
            Log.Info($"Quick edit done, warning {result.Warning}");
            _last = result with { Verbatim = selected };
            RebuildTrayMenu();
        }
        catch (Exception ex)
        {
            Log.Error("Quick edit", ex);
            Toast.Show(Strings.Format("setup.error", Short(ex.Message)), isError: true);
        }
        finally
        {
            ResetUi();
        }
    }
}

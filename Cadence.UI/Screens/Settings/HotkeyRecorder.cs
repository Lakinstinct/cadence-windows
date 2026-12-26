using Cadence.DesignSystem.Settings;
using Cadence.UI.Components;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Windows.UI.Core;

namespace Cadence.UI.Screens.Settings;

/// <summary>
/// The shortcut recorder (the Mac's <c>HotkeyRecorder</c>): a chip that shows the shortcut, and while it is recording says
/// "Type a shortcut" and takes the next chord. Escape leaves the shortcut as it was, and so does losing focus, which is how
/// a recorder that was left open stops listening.
///
/// It decides nothing about whether a shortcut may be used. It reports the chord it saw and the pane asks
/// <see cref="Hotkeys.Set"/> - the rule the tests cover - so the refusal a person reads and the refusal a test asserts are
/// the same rule rather than two readings of it.
/// </summary>
public sealed class HotkeyRecorder : UserControl
{
    private readonly CadenceFilterChip _chip = new();
    private readonly HotkeyAction _action;
    private readonly Action<HotkeyBinding> _recorded;
    private bool _recording;
    private string _display;
    private readonly string _title;

    public HotkeyRecorder(HotkeyAction action, string title, string display, Action<HotkeyBinding> recorded)
    {
        ArgumentNullException.ThrowIfNull(title);
        _action = action;
        _recorded = recorded ?? throw new ArgumentNullException(nameof(recorded));
        _display = display;
        _title = title;

        _chip.Click += (_, _) =>
        {
            if (_recording) Stop();
            else Start();
        };

        // A Button takes Space and Enter for itself, so the handler is added with handled events too: while the recorder is
        // listening, a press is a press whether or not the button below it wanted it.
        _chip.AddHandler(KeyDownEvent, new KeyEventHandler(OnKeyDown), handledEventsToo: true);
        _chip.LostFocus += (_, _) => Stop();
        _chip.HorizontalAlignment = HorizontalAlignment.Left;
        // Named in Paint as well as here, because the chip renames itself every time its label is set and the label is the chord:
        // a screen reader heard "Ctrl+Alt+L" with no idea which shortcut it belonged to. The name is the title; what the chip
        // shows, and whether it is listening, is the item status.
        AutomationProperties.SetName(_chip, $"{_title} shortcut");
        AutomationProperties.SetHelpText(_chip, "Press to record a new shortcut");

        Content = _chip;
        Paint();
    }

    /// <summary>Whether the recorder is listening for a key. A capture shows it idle, which is what a person sees first.</summary>
    public bool IsRecording => _recording;

    /// <summary>Starts listening. Also used by a capture sheet that wants to show the listening state.</summary>
    public void Start()
    {
        if (_recording) return;
        _recording = true;
        _chip.Focus(FocusState.Programmatic);
        Paint();
    }

    /// <summary>Stops listening and shows the shortcut again. Called on every way out: Escape, a key, a click, losing focus.</summary>
    public void Stop()
    {
        if (!_recording) return;
        _recording = false;
        Paint();
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (!_recording) return;

        if (e.Key == VirtualKey.Escape)
        {
            Stop();
            e.Handled = true;
            return;
        }

        if (!HotkeyRows.Recordable((uint)e.Key, Modifiers(), out var chord)) return;

        e.Handled = true;
        var binding = HotkeyRows.Chord(_action, chord.VirtualKey, chord.Modifiers & ~Cadence.Platform.Hotkeys.NoRepeat);
        _display = binding.Display;
        Stop();
        _recorded(binding);
    }

    private void Paint()
    {
        _chip.Label = _recording ? "Type a shortcut" : _display;
        _chip.IsOn = !_recording;
        // After the label, never before: setting the label sets the chip's own name to the label, which would leave this control
        // announcing a chord instead of the shortcut it belongs to.
        AutomationProperties.SetName(_chip, $"{_title} shortcut");
        AutomationProperties.SetItemStatus(_chip, _recording ? "Recording" : _display);
    }

    /// <summary>The modifiers held right now. The Mac reads them off the event; Windows keeps them on the keyboard state.</summary>
    private static uint Modifiers()
    {
        uint modifiers = 0;
        if (Down(VirtualKey.Control)) modifiers |= Cadence.Platform.Hotkeys.Control;
        if (Down(VirtualKey.Menu)) modifiers |= Cadence.Platform.Hotkeys.Alt;
        if (Down(VirtualKey.Shift)) modifiers |= Cadence.Platform.Hotkeys.Shift;
        if (Down(VirtualKey.LeftWindows) || Down(VirtualKey.RightWindows)) modifiers |= Cadence.Platform.Hotkeys.Win;
        return modifiers;
    }

    private static bool Down(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);
}

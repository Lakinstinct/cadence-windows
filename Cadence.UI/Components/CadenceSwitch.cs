using Cadence.DesignSystem.Colour;
using Cadence.DesignSystem.Geometry;
using Cadence.DesignSystem.Settings;
using Cadence.UI.DesignSystem;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace Cadence.UI.Components;

/// <summary>
/// The design's switch: a 38 by 22 capsule with an 18 point knob inset two points, which is the Mac's <c>CadenceSwitch</c> in
/// <c>SettingsStyle.swift:190-230</c> and the prototype's <c>.sw i</c>.
///
/// It is drawn rather than styled, and that is the whole reason it exists. The platform's <c>ToggleSwitch</c> paints its track as a
/// Rectangle with a literal width of 40 and height of 20, and its knob at 20, out of its own template: no resource or size setting reaches
/// those numbers, so a pane using it draws Windows' switch at Windows' size and not the design's. This control keeps the platform behaviour
/// that matters - it is a <see cref="ToggleButton"/>, so it takes keyboard focus, answers Space, and reads to a screen reader as something
/// that turns on and off - and draws the track and the knob itself.
///
/// The colours are the Mac's: the track is the success colour when on and the track colour when off, both inside a hairline rule, and the
/// knob is white in both states. A disabled switch is dimmed to 0.45 rather than greyed, which is the Mac's <c>SettingsMetrics.disabled</c>.
/// </summary>
public sealed class CadenceSwitch : ToggleButton
{
    private readonly Border _track = new();
    private readonly Ellipse _knob = new();
    private bool _focused;

    public CadenceSwitch()
    {
        Width = SettingsMetrics.SwitchWidth;
        Height = SettingsMetrics.SwitchHeight;
        Padding = new Thickness(0);
        BorderThickness = new Thickness(0);
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        CornerRadius = new CornerRadius(SettingsMetrics.SwitchHeight / 2);
        HorizontalAlignment = HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Center;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        // The platform's focus visual is a rounded rectangle in the system accent colour, which on a capsule reads as a blue ring around a green
        // switch - the first run that drew it showed exactly that. The Mac draws its own: a two-point capsule in the focus colour, and only while
        // the switch has focus. So the platform's is off and this control draws the Mac's.
        UseSystemFocusVisuals = false;

        _track.Width = SettingsMetrics.SwitchWidth;
        _track.Height = SettingsMetrics.SwitchHeight;
        _track.CornerRadius = new CornerRadius(SettingsMetrics.SwitchHeight / 2);
        _track.BorderThickness = new Thickness(CadenceStroke.Hair);

        _knob.Width = SettingsMetrics.SwitchKnob;
        _knob.Height = SettingsMetrics.SwitchKnob;
        _knob.Margin = new Thickness(SettingsMetrics.SwitchInset);
        _knob.Fill = new SolidColorBrush(Microsoft.UI.Colors.White);

        var layer = new Grid();
        layer.Children.Add(_track);
        layer.Children.Add(_knob);
        Content = layer;

        NeutraliseTemplateChrome();
        GotFocus += (_, _) => { _focused = true; Paint(); };
        LostFocus += (_, _) => { _focused = false; Paint(); };
        RegisterPropertyChangedCallback(IsCheckedProperty, (_, _) =>
        {
            Paint();
            Toggled?.Invoke(this, EventArgs.Empty);
        });
        IsEnabledChanged += (_, _) => Paint();
        Paint();
    }

    /// <summary>
    /// The platform control's own event, so a pane that answered a <c>ToggleSwitch</c> answers this one the same way: it fires after the state
    /// has changed, not before, which is what a caller that reads <see cref="IsOn"/> inside the handler expects.
    /// </summary>
    public event EventHandler? Toggled;

    /// <summary>
    /// Whether the switch is on, under the name the panes already used for the platform control, so a pane does not have to know which
    /// control it was given.
    /// </summary>
    public bool IsOn
    {
        get => IsChecked == true;
        set => IsChecked = value;
    }

    /// <summary>
    /// The switch's name, which the row beside it already carries. A switch with no name is announced as "on, toggle button" with no
    /// indication of what it turns on, which is the commonest accessibility failure a settings pane has.
    /// </summary>
    public string Label
    {
        set => AutomationProperties.SetName(this, value ?? string.Empty);
    }

    /// <summary>
    /// The template's own background and border, made invisible: this control draws a rounded capsule, and a square template background
    /// behind it shows at the four corners the capsule does not cover.
    /// </summary>
    private void NeutraliseTemplateChrome()
    {
        var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);

        // Every state the template can paint, not just the resting one. The first attempt cleared the resting keys and left the ring: a
        // ToggleButton that is on is in its Checked state, and the Checked state's border brush is the accent, which is what drew a blue
        // ring around a green switch. Both families and every state are cleared here, because the one that was missed is the one that showed.
        var states = new[]
        {
            "", "PointerOver", "Pressed", "Disabled",
            "Checked", "CheckedPointerOver", "CheckedPressed", "CheckedDisabled",
            "Indeterminate", "IndeterminatePointerOver", "IndeterminatePressed", "IndeterminateDisabled",
        };
        foreach (var state in states)
        {
            Resources[$"ToggleButtonBackground{state}"] = clear;
            Resources[$"ToggleButtonBorderBrush{state}"] = clear;
            Resources[$"ButtonBackground{state}"] = clear;
            Resources[$"ButtonBorderBrush{state}"] = clear;
        }

        BorderBrush = clear;
        BorderThickness = new Thickness(0);
    }

    private void Paint()
    {
        var theme = CadenceTheme.Current;
        var on = IsOn;
        _track.Background = theme.Brush(on ? CadenceColor.Good : CadenceColor.Track);
        // The Mac's focus ring is the same capsule, stroked two points in the focus colour while focused, and a hairline rule otherwise.
        _track.BorderBrush = theme.Brush(_focused ? CadenceColor.Focus : CadenceColor.Line);
        _track.BorderThickness = new Thickness(_focused ? CadenceSpace.S2 : CadenceStroke.Hair);
        _knob.HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        Opacity = IsEnabled ? 1 : SettingsMetrics.DisabledOpacity;
    }
}

using Cadence.DesignSystem.Geometry;

namespace Cadence.DesignSystem.Settings;

/// <summary>
/// The two widths Settings keeps, taken from the Mac's <c>SettingsMetrics</c> rather than chosen here: the side list is the
/// prototype's four forty-point steps, and the body never grows past fifteen forty-eight-point steps. Both are computed from
/// the space tokens, so a token change moves them together instead of leaving one behind.
/// </summary>
public static class SettingsMetrics
{
    /// <summary>The side list, as the prototype's <c>.setwrap</c> column: four forty-point steps, 160.</summary>
    public const double NavWidth = CadenceSpace.S40 * 4;

    /// <summary>The body's widest line: the prototype's <c>.setwrap</c> width less the list, fifteen forty-eight-point steps, 720.</summary>
    public const double BodyMaxWidth = CadenceSpace.S48 * 15;

    /// <summary>
    /// The switch, as the Mac's <c>SettingsMetrics</c> has it (<c>SettingsStyle.swift:57-62</c>): 38 by 22, which is the prototype's <c>.sw i</c>,
    /// forty less two by twenty-four less two. The knob is the height less its inset twice, 18, and it sits two points in from the side it is on.
    /// These are the numbers a sized switch control draws to; the platform's own ToggleSwitch draws a 40 by 20 track with a 20 point knob and
    /// cannot be talked out of it, which is why this build draws its own.
    /// </summary>
    public const double SwitchWidth = CadenceSpace.S40 - CadenceSpace.S2;

    public const double SwitchHeight = CadenceSpace.S24 - CadenceSpace.S2;

    public const double SwitchInset = CadenceSpace.S2;

    /// <summary>The knob: the height less the inset at both ends, 18.</summary>
    public const double SwitchKnob = SwitchHeight - SwitchInset * 2;

    /// <summary>How a disabled control is dimmed (the Mac's <c>SettingsMetrics.disabled</c>).</summary>
    public const double DisabledOpacity = 0.45;
}

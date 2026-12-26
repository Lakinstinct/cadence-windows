using System.Numerics;
using Cadence.DesignSystem.Geometry;
using Cadence.UI.DesignSystem;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;

namespace Cadence.UI.Components;

/// <summary>
/// The shadow a floating surface carries, which until now was a token nothing read: <see cref="CadenceTheme.FloatingShadow"/>
/// held the Mac's own numbers (opacity 0.3, radius 28, offset 18) and no window and no surface asked for a shadow at all, so the
/// panel and the capture bar sat flat on the desktop while the Mac's floated. UI-PANEL-01 and UI-CAP-01 are the two rows that
/// say so.
/// <para>
/// The shadow is a composition drop shadow on a sprite the same size as the surface, sitting in the same cell and painted before
/// it, so the surface covers the sprite and only the blur that falls outside it is seen. The offset is downward only, which is the
/// Mac's, so the light comes from above on both platforms.
/// </para>
/// <para>
/// One thing it is not: the Mac's shadow follows the surface's rounded corners and this one is cast from a rectangle, so its four
/// corners are square where the Mac's curve. A rounded composition shadow needs a mask, and a mask needs a rendered surface, which
/// this build has no way to draw without taking on an imaging dependency. Written down here and on the two rows rather than left
/// for somebody to notice.
/// </para>
/// <para>
/// A sheet can never show any of this. The harness renders elements with <c>RenderTargetBitmap</c>, which carries neither a
/// composition shadow nor the frame the desktop manager draws, so the artifact looks the same with the shadow and without it. A
/// person looking at the running app is the verification for this one, and the two ledger rows say exactly that.
/// </para>
/// </summary>
public static class CadenceShadow
{
    /// <summary>
    /// The room a floating surface needs around it for its shadow to have somewhere to fall. A shadow drawn in a window that ends
    /// at the surface's own edge is clipped to nothing, which is why the Mac gives its bar 48 points of margin and why the two
    /// windows here are built that much larger than the surface inside them.
    /// </summary>
    public const double Margin = 48;

    /// <summary>
    /// Puts the floating shadow behind <paramref name="content"/>, carried by <paramref name="host"/>, which must sit in the same
    /// cell and be painted before it. The sprite follows the host's size, so a panel that grows with its rows keeps a shadow the
    /// same size as itself. Safe to call once per host: the shadow belongs to the sprite this creates.
    /// </summary>
    public static void Attach(Border host, FrameworkElement content)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(content);

        var layer = CadenceTheme.FloatingShadow;
        var visual = ElementCompositionPreview.GetElementVisual(host);
        var compositor = visual.Compositor;

        var shadow = compositor.CreateDropShadow();
        shadow.BlurRadius = (float)layer.Radius;
        shadow.Opacity = (float)layer.Opacity;
        shadow.Offset = new Vector3(0, (float)layer.OffsetY, 0);
        shadow.Color = Microsoft.UI.Colors.Black;

        var sprite = compositor.CreateSpriteVisual();
        sprite.Shadow = shadow;
        ElementCompositionPreview.SetElementChildVisual(host, sprite);

        // The sprite is the surface's size, so the blur that lands outside the surface is the shadow and the part underneath is
        // covered by the surface itself. A size of nothing draws nothing, which is the right answer before the first layout pass.
        void Follow()
        {
            var width = (float)content.ActualWidth;
            var height = (float)content.ActualHeight;
            if (width <= 0 || height <= 0) return;
            sprite.Size = new Vector2(width, height);
        }

        content.SizeChanged += (_, _) => Follow();
        Follow();
    }
}

/// <summary>
/// Wraps a floating surface in the room its shadow needs, and nothing else: the padding is transparent, so what a person sees
/// around the panel or the bar is the desktop showing through the margin. The two windows that float are sized from this
/// wrapper's desired size, which is why the surface inside keeps the width the design gives it.
/// </summary>
public sealed class ShadowHost : UserControl
{
    public ShadowHost(FrameworkElement content)
    {
        ArgumentNullException.ThrowIfNull(content);

        // Border is sealed in this framework, so the shadow's carrier and the margin are separate controls: the carrier and the
        // surface share one cell, in that order, and the margin is the padding around the cell.
        var carrier = new Border();
        var cell = new Grid();
        cell.Children.Add(carrier);
        cell.Children.Add(content);

        Content = new Border
        {
            Padding = new Thickness(CadenceShadow.Margin),
            Child = cell,
        };

        CadenceShadow.Attach(carrier, content);
    }
}

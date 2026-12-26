using Cadence.DesignSystem.Colour;
using Cadence.DesignSystem.Geometry;
using Cadence.DesignSystem.Type;
using Cadence.UI.DesignSystem;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Cadence.UI.Components;

/// <summary>A section label with an optional action on the right, which is how every list and settings group is introduced.</summary>
public sealed class CadenceSectionHead : Grid
{
    private readonly TextBlock _label = new();
    private readonly ContentPresenter _action = new();

    public CadenceSectionHead()
    {
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Margin = new Thickness(0, 0, 0, CadenceSpace.S8);
        Grid.SetColumn(_label, 0);
        Grid.SetColumn(_action, 1);
        _label.VerticalAlignment = VerticalAlignment.Center;
        Children.Add(_label);
        Children.Add(_action);
        Apply();
    }

    public string Label
    {
        get => _label.Text;
        set => _label.Text = value;
    }

    public UIElement? Action
    {
        get => _action.Content as UIElement;
        set => _action.Content = value;
    }

    private void Apply()
    {
        var token = CadenceType.Label;
        _label.FontFamily = new FontFamily(CadenceTypeface.Current.FamilyFor(token.Face));
        _label.FontSize = token.Size;
        _label.FontWeight = CadenceTypeface.Current.WeightFor(token.Weight);
        _label.CharacterSpacing = token.TrackingInThousandths;
        _label.LineHeight = token.LineHeight;
        _label.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        _label.Foreground = CadenceTheme.Current.Brush(CadenceColor.Ink3);
    }
}

/// <summary>
/// A tile: one figure with its unit, a sentence under it, and an optional row of marks. Delivery, reviews, day length and
/// the rest of the right-hand cards are all this shape, so they are one type with different words.
/// </summary>
public sealed class CadenceTile : StackPanel
{
    private readonly TextBlock _label = new();
    private readonly TextBlock _figure = new();
    private readonly TextBlock _unit = new();
    private readonly TextBlock _sentence = new();
    private readonly StackPanel _figureRow = new() { Orientation = Orientation.Horizontal, Spacing = 2 };

    public CadenceTile()
    {
        Spacing = CadenceSpace.S4;
        Children.Add(_label);
        _figureRow.Children.Add(_figure);
        _figureRow.Children.Add(_unit);
        Children.Add(_figureRow);
        Children.Add(_sentence);
        Apply();
    }

    public string Label
    {
        get => _label.Text;
        set => _label.Text = value;
    }

    /// <summary>The figure itself: "2", "7", "≥2".</summary>
    public string Figure
    {
        get => _figure.Text;
        set => _figure.Text = value;
    }

    /// <summary>The unit beside the figure: "of 5", "h", "PRs".</summary>
    public string Unit
    {
        get => _unit.Text;
        set => _unit.Text = value;
    }

    public string Sentence
    {
        get => _sentence.Text;
        set => _sentence.Text = value;
    }

    private void Apply()
    {
        var theme = CadenceTheme.Current;
        Set(_label, CadenceType.Label, CadenceColor.Ink3);
        Set(_sentence, CadenceType.Comparison, CadenceColor.Ink3);
        Set(_figure, CadenceType.Numeral, CadenceColor.Ink);
        Set(_unit, CadenceType.NumeralUnit, CadenceColor.Ink2);
        _figure.VerticalAlignment = VerticalAlignment.Bottom;
        _unit.VerticalAlignment = VerticalAlignment.Bottom;
        _unit.Margin = new Thickness(0, 0, 0, CadenceSpace.S6);
        _sentence.TextWrapping = TextWrapping.Wrap;
        _figure.TextWrapping = TextWrapping.NoWrap;
        _label.TextWrapping = TextWrapping.NoWrap;

        void Set(TextBlock block, TypeToken token, ColorToken colour)
        {
            block.FontFamily = new FontFamily(CadenceTypeface.Current.FamilyFor(token.Face));
            block.FontSize = token.Size;
            block.FontWeight = CadenceTypeface.Current.WeightFor(token.Weight);
            block.CharacterSpacing = token.TrackingInThousandths;
            block.LineHeight = token.LineHeight;
            block.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
            block.Foreground = theme.Brush(colour);
        }
    }
}

/// <summary>
/// The switch the panes ask for. It is the design's own control now rather than the platform's <c>ToggleSwitch</c>: the platform draws a
/// 40 by 20 track with a 20 point knob out of its template, and no resource or size setting reaches those numbers, so a pane using it draws
/// Windows' switch at Windows' size. <see cref="CadenceSwitch"/> keeps the platform behaviour and draws the Mac's 38 by 22.
/// </summary>
public static class CadenceToggle
{
    public static CadenceSwitch Create() => new();
}

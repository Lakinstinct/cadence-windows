using Cadence.DesignSystem.Colour;
using Cadence.DesignSystem.Geometry;
using Cadence.DesignSystem.Type;
using Cadence.UI.DesignSystem;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Cadence.UI.Components;

/// <summary>
/// A small capsule label: a ticket key, a count, a state word. It never holds an action and never takes a click; a thing
/// that looks like a chip and behaves like a button is the mistake this type exists to avoid.
/// </summary>
public sealed class CadenceChip : Grid
{
    private readonly TextBlock _text = new();
    private readonly Border _border = new();
    private readonly StackPanel _row = new()
    {
        Orientation = Orientation.Horizontal,
        VerticalAlignment = VerticalAlignment.Center,
    };

    public CadenceChip()
    {
        Height = CadenceSize.Chip;
        VerticalAlignment = VerticalAlignment.Center;
        IsHitTestVisible = false;
        _border.CornerRadius = new CornerRadius(CadenceRadius.Small);
        _border.Padding = new Thickness(CadenceSpace.S8, 0, CadenceSpace.S8, 0);
        // The dot and the words sit in one row, so the dot takes its place before the label and the chip's own width follows both.
        _row.Children.Add(_dot);
        _row.Children.Add(_text);
        _border.Child = _row;
        Children.Add(_border);
        Apply();
    }

    public string Text
    {
        get => _text.Text;
        set => _text.Text = value;
    }

    /// <summary>The family dot, built once and shown only for a chip that carries a family.</summary>
    private readonly Microsoft.UI.Xaml.Shapes.Ellipse _dot = new()
    {
        Width = 8,
        Height = 8,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, 0, CadenceSpace.S6, 0),
        Visibility = Visibility.Collapsed,
    };

    /// <summary>
    /// What a click on this chip does, or null for a chip that is not clickable. A chip is hit-testable only when it has one, so a
    /// chip that does nothing cannot swallow a click meant for the field behind it - which is what the bar relied on when every chip
    /// was inert (IsHitTestVisible false).
    /// </summary>
    public Action? Clickable
    {
        get => _click;
        set
        {
            _click = value;
            IsHitTestVisible = value is not null;
            if (value is null) return;
            Tapped += (_, args) =>
            {
                args.Handled = true;
                _click?.Invoke();
            };
        }
    }

    private Action? _click;

    /// <summary>A chip on the track colour is quiet; on the card colour it reads as a key.</summary>
    public bool Quiet { get; set; } = true;

    /// <summary>
    /// The work family a chip's dot carries, or null for a chip with no dot. The Mac draws an eight-point dot before the label when
    /// the chip names a family (CaptureBarView.swift:207-209), which is how the kind chip shows its colour without colouring its words.
    /// </summary>
    public WorkFamily? Family
    {
        get => _family;
        set
        {
            _family = value;
            // The dot is decided in Apply, and a chip is built with its text and then given its facts, so a property that does not
            // repaint is a property that draws nothing - which is what capture-bar-all-chips showed on run 51670909254.
            Apply();
        }
    }

    private WorkFamily? _family;

    /// <summary>
    /// Whether the chip's value is a figure - a ticket, a time - and so is set in the figure face. The Mac applies the face to the value
    /// alone (CaptureBarView.swift:214); this chip is one run of words, so the face is the whole chip's, which is a difference the row
    /// says out loud rather than a difference nobody notices.
    /// </summary>
    public bool IsFigure
    {
        get => _isFigure;
        set
        {
            _isFigure = value;
            Apply();
        }
    }

    private bool _isFigure;

    public void Refresh() => Apply();

    private void Apply()
    {
        var theme = CadenceTheme.Current;
        var token = IsFigure ? CadenceType.Figure : CadenceType.Label;
        _border.Background = theme.Brush(Quiet ? CadenceColor.Track : CadenceColor.Card);
        if (Family is { } family)
        {
            _dot.Fill = theme.Brush(CadenceColor.Family(family));
            _dot.Visibility = Visibility.Visible;
            // The dot is the only thing on this chip that says which family the words belong to, so it is named for the family
            // rather than left as decoration: a screen reader gets the same fact a sighted person gets from the colour, and a
            // sheet can require the name, which is the check that would have caught the dot drawing nothing at all.
            AutomationProperties.SetName(_dot, $"family {family}");
        }
        else
        {
            _dot.Visibility = Visibility.Collapsed;
            AutomationProperties.SetName(_dot, string.Empty);
        }
        _text.Foreground = theme.Brush(Quiet ? CadenceColor.Ink3 : CadenceColor.Ink2);
        _text.FontFamily = new FontFamily(CadenceTypeface.Current.FamilyFor(token.Face));
        _text.FontSize = token.Size;
        _text.FontWeight = CadenceTypeface.Current.WeightFor(token.Weight);
        _text.CharacterSpacing = token.TrackingInThousandths;
        _text.VerticalAlignment = VerticalAlignment.Center;
        _text.LineHeight = token.LineHeight;
        _text.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        _text.TextWrapping = TextWrapping.NoWrap;
    }
}

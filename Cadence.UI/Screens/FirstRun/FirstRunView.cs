using Cadence.Contracts;
using Cadence.DesignSystem.Colour;
using Cadence.DesignSystem.FirstRun;
using Cadence.DesignSystem.Geometry;
using Cadence.DesignSystem.Type;
using Cadence.UI.Components;
using Cadence.UI.DesignSystem;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace Cadence.UI.Screens.FirstRun;

/// <summary>
/// What first run shows that only the app can know: where the log lives, which map was found, whether the drive is
/// encrypted, and the GitHub source if there is one. Every member has an answer that is true when nothing is wired, so a
/// capture or a window built before the shell is up still draws - and says it could not tell rather than inventing a value.
/// </summary>
public sealed record FirstRunFacts(
    string Folder = "",
    string? Map = null,
    DiskEncryptionState Encryption = DiskEncryptionState.Unknown,
    FirstRunGitHub? GitHub = null,
    string? GitHubProblem = null,
    bool? OpenAtLogin = null);

/// <summary>The GitHub collector as the config declares it, with the exact command first run offers to approve.</summary>
public sealed record FirstRunGitHub(string Name, string Command, string Host, string Schedule, bool Approved);

/// <summary>
/// First run, drawn (the Mac's <c>FirstRunView</c>): Tempo's pose for the step on the lilac world to the left, the words to
/// the right, and one card that keeps its height so stepping through never moves it. Below the compact width the art steps
/// aside and the text takes the card.
///
/// The view decides nothing. The step, what was skipped and what may be skipped come from <see cref="FirstRunFlow"/>; the
/// facts come from the host; and every action is an event the host answers. That is what lets the same drawing appear in a
/// capture with no bridge and in the window with one.
/// </summary>
public sealed class FirstRunView : UserControl
{
    private const double ArtShare = 5;
    private const double MainShare = 7;
    private const double CardMinHeight = CadenceSpace.S40 * 14;
    private const double TopPadding = CadenceSpace.S48;
    private const double PoseSize = (CadenceSpace.S40 * 4) + CadenceSpace.S32 - CadenceSpace.S2;
    private const double BarHeight = CadenceSpace.S4;

    private readonly FirstRunFlow _flow;
    private readonly Grid _art = new();
    private readonly ContentControl _pose = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid _bars = new() { ColumnSpacing = CadenceSpace.S4 };
    private readonly TextBlock _headline;
    private readonly ContentControl _content = new();
    private readonly CadenceButton _back;
    private readonly CadenceButton _primary;
    private readonly CadenceButton _skip;
    private readonly HashSet<FirstRunStep> _copied = [];
    private FirstRunFacts _facts;
    private bool _approved;

    public FirstRunView(FirstRunFacts? facts = null, FirstRunFlow? flow = null)
    {
        _facts = facts ?? new FirstRunFacts();
        _flow = flow ?? new FirstRunFlow();
        _headline = Block(CadenceType.FirstRunHeadline, "");

        var card = new Grid
        {
            MinHeight = CardMinHeight,
            CornerRadius = new CornerRadius(CadenceRadius.Card),
            Background = CadenceTheme.Current.Brush(CadenceColor.Card),
            BorderThickness = new Thickness(0),
        };
        card.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ArtShare, GridUnitType.Star) });
        card.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(MainShare, GridUnitType.Star) });

        // The art column: the lilac world, with Tempo in the middle of it. Hidden from a screen reader, because the pose is
        // decoration and the step is already read out from the bars' own label.
        _art.Background = CadenceTheme.Current.Brush(ColorWorld.Lilac.Bg);
        _art.Children.Add(_pose);
        AutomationProperties.SetAccessibilityView(_art, AccessibilityView.Raw);
        card.Children.Add(_art);

        var main = new StackPanel
        {
            Padding = new Thickness(CadenceSpace.S32, TopPadding, CadenceSpace.S32, CadenceSpace.S32),
            Spacing = 0,
        };

        _bars.Margin = new Thickness(0, 0, 0, CadenceSpace.S16);
        main.Children.Add(_bars);

        AutomationProperties.SetHeadingLevel(_headline, AutomationHeadingLevel.Level1);
        main.Children.Add(_headline);

        _content.Margin = new Thickness(0, CadenceSpace.S8, 0, CadenceSpace.S20);
        main.Children.Add(_content);

        // Back on the left; Skip for now and the primary on the right, as the Mac lays it out.
        _back = new CadenceButton { Kind = ButtonKind.Quiet, Label = "Back", Height = CadenceSize.ControlSecondary };
        _back.Click += (_, _) => Back();
        _skip = new CadenceButton { Kind = ButtonKind.Quiet, Label = "Skip for now", Height = CadenceSize.ControlSecondary };
        _skip.Click += (_, _) => Skip();
        _primary = new CadenceButton { Kind = ButtonKind.Primary, Label = "Get started" };
        _primary.Click += (_, _) => Advance();

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = CadenceSpace.S8,
        };
        actions.Children.Add(_skip);
        actions.Children.Add(_primary);

        var navRow = new Grid { Margin = new Thickness(0, CadenceSpace.S20, 0, 0) };
        navRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        navRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(_back, 0);
        Grid.SetColumn(actions, 1);
        navRow.Children.Add(_back);
        navRow.Children.Add(actions);
        main.Children.Add(navRow);

        Grid.SetColumn(main, 1);
        card.Children.Add(main);
        Content = card;

        SizeChanged += (_, _) => ApplyWidth();
        Render();
    }

    /// <summary>The step's primary action was taken: continue, or finish on the last step.</summary>
    public event Action? Finished;

    /// <summary>A command was copied, by step.</summary>
    public event Action<FirstRunStep>? Copied;

    /// <summary>The GitHub command was asked to be approved. The host answers with the result through <see cref="Update"/>.</summary>
    public event Action? ApproveGitHub;

    /// <summary>Open at login was switched, with what it was switched to.</summary>
    public event Action<bool>? OpenAtLoginChanged;

    /// <summary>The flow, for a host that needs to know where the person is.</summary>
    public FirstRunFlow Flow => _flow;

    /// <summary>Replaces the facts and draws again. Called when a read comes back, or after an approval.</summary>
    public void Update(FirstRunFacts facts)
    {
        _facts = facts ?? throw new ArgumentNullException(nameof(facts));
        if (facts.GitHub is { Approved: true }) _approved = true;
        Render();
    }

    /// <summary>The step bars: done and current in ink, the rest on the track. Read out as "Step 3 of 6".</summary>
    private void DrawBars()
    {
        _bars.Children.Clear();
        _bars.ColumnDefinitions.Clear();
        var current = FirstRunFlow.Steps.ToList().IndexOf(_flow.Step);
        for (var index = 0; index < FirstRunFlow.Steps.Count; index++)
        {
            _bars.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var bar = new Rectangle
            {
                Height = BarHeight,
                RadiusX = BarHeight / 2,
                RadiusY = BarHeight / 2,
                Fill = CadenceTheme.Current.Brush(index <= current ? CadenceColor.Ink : CadenceColor.Track),
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            Grid.SetColumn(bar, index);
            _bars.Children.Add(bar);
        }
        AutomationProperties.SetName(_bars, _flow.Progress);
    }

    private void Render()
    {
        DrawBars();
        _headline.Text = FirstRunCopy.Headline(_flow.Step);
        _content.Content = StepContent();
        _back.Visibility = _flow.Step == FirstRunStep.Welcome ? Visibility.Collapsed : Visibility.Visible;
        _primary.Label = FirstRunCopy.PrimaryTitle(_flow.Step);
        _skip.Visibility = _flow.Step != FirstRunStep.Welcome && FirstRunFlow.IsSkippable(_flow.Step) && Pending() && !_flow.Finished
            ? Visibility.Visible
            : Visibility.Collapsed;
        _primary.Visibility = _flow.Finished ? Visibility.Collapsed : Visibility.Visible;
        DrawPose();
    }

    /// <summary>Whether the step has an action of its own that has not happened yet. While it waits, the step offers only Skip.</summary>
    private bool Pending() => _flow.Step switch
    {
        FirstRunStep.GitHub => _facts.GitHub is { Approved: false } && !_approved,
        FirstRunStep.ClaudeCode => !_copied.Contains(FirstRunStep.ClaudeCode),
        FirstRunStep.History => FirstRunFlow.ImportCommand(_facts.Map) is not null && !_copied.Contains(FirstRunStep.History),
        _ => false,
    };

    private void DrawPose()
    {
        // The lilac ground, not the card's: the pose is drawn into a bitmap, so the colour behind it is part of the picture.
        var image = TempoView.For(FirstRunFlow.Pose(_flow.Step), CadenceTheme.Current.IsDark, ColorWorld.Lilac.Bg.Value(CadenceTheme.Current.IsDark));
        _pose.Content = image is null ? null : new Border { Width = PoseSize, Height = PoseSize, Child = image };
        _pose.Visibility = image is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private UIElement StepContent()
    {
        var column = new StackPanel { Spacing = 0 };
        switch (_flow.Step)
        {
            case FirstRunStep.YourData:
                column.Children.Add(Paragraph(FirstRunCopy.PermissionsBody(FirstRunCopy.PermissionsOnThisSide)));
                column.Children.Add(Code(_facts.Folder));
                column.Children.Add(Strip(FirstRunCopy.Encryption(_facts.Encryption), FirstRunCopy.EncryptionIsGood(_facts.Encryption)));
                break;

            case FirstRunStep.GitHub:
                column.Children.Add(Paragraph(_facts.GitHub is null ? FirstRunCopy.GitHubWithoutOffer : FirstRunCopy.Body(_flow.Step)));
                if (_facts.GitHub is { } offer)
                {
                    column.Children.Add(Code(offer.Command));
                    var schedule = offer.Schedule.TrimEnd('.');
                    column.Children.Add(Hint($"{schedule}. Talks to {offer.Host}. Reads your PRs and reviews, and sends nothing from your log."));
                    if (offer.Approved || _approved)
                    {
                        column.Children.Add(Strip("Approved. GitHub syncs on the next run of the collector agent.", true));
                    }
                    else
                    {
                        if (_facts.GitHubProblem is { Length: > 0 } problem) column.Children.Add(Strip(problem, false));
                        column.Children.Add(Action("Approve this command", () => ApproveGitHub?.Invoke()));
                    }
                }
                else
                {
                    column.Children.Add(Hint(_facts.GitHubProblem is { Length: > 0 } problem
                        ? $"The GitHub source in config.json cannot run: {problem}"
                        : FirstRunCopy.GitHubNoSource));
                }
                break;

            case FirstRunStep.ClaudeCode:
                column.Children.Add(Paragraph(FirstRunCopy.Body(_flow.Step)));
                column.Children.Add(Code(FirstRunFlow.ClaudeCodeCommand));
                column.Children.Add(Hint(FirstRunCopy.Hint(_flow.Step)));
                column.Children.Add(CopiedOrAction(FirstRunStep.ClaudeCode, "Copy the command"));
                break;

            case FirstRunStep.History:
                column.Children.Add(Paragraph(FirstRunCopy.Body(_flow.Step)));
                if (FirstRunFlow.ImportCommand(_facts.Map) is { } import)
                {
                    column.Children.Add(Code(import));
                    column.Children.Add(Hint(FirstRunCopy.Hint(_flow.Step)));
                    column.Children.Add(CopiedOrAction(FirstRunStep.History, "Copy the import command"));
                }
                else
                {
                    column.Children.Add(Hint("No map yet. Once one is in the maps folder, cadence import genai brings October in from a terminal."));
                }
                break;

            case FirstRunStep.Permissions:
                column.Children.Add(Paragraph(FirstRunCopy.Body(_flow.Step)));
                column.Children.Add(LoginRow());
                // The Mac's reminders switch has no surface on this side yet: nothing schedules a reminder and nothing can
                // ask for notification permission. A switch that changes nothing is worse than a sentence that says so.
                column.Children.Add(Hint(
                    "Plan and wrap-up reminders do not run on Windows yet, so there is no switch for them here. On the Mac "
                    + "this asks for notification permission once and sends counts, never titles."));
                break;

            default:
                column.Children.Add(Paragraph(FirstRunCopy.Body(_flow.Step)));
                break;
        }
        return column;
    }

    private UIElement LoginRow()
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, CadenceSpace.S12) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var labels = new StackPanel { Spacing = 0 };
        labels.Children.Add(Block(CadenceType.SettingsRow, "Open Cadence at login"));
        var detail = Block(CadenceType.SettingsState, "So your day is tracked without you thinking about it.");
        detail.Foreground = CadenceTheme.Current.Brush(CadenceColor.Ink3);
        labels.Children.Add(detail);
        row.Children.Add(labels);

        // The designed switch: a bare ToggleSwitch paints Windows' accent blue, which is not this app's palette.
        var toggle = CadenceToggle.Create();
        toggle.Label = "Open Cadence when I sign in";
        toggle.IsOn = _facts.OpenAtLogin ?? false;
        // Windows did not say, so the switch is disabled rather than shown as off: an off switch would be a claim.
        toggle.IsEnabled = _facts.OpenAtLogin is not null;
        toggle.Margin = new Thickness(CadenceSpace.S12, 0, 0, 0);
        toggle.HorizontalAlignment = HorizontalAlignment.Left;
        AutomationProperties.SetName(toggle, "Open Cadence at login");
        toggle.Toggled += (_, _) => OpenAtLoginChanged?.Invoke(toggle.IsOn);
        Grid.SetColumn(toggle, 1);
        row.Children.Add(toggle);
        return row;
    }

    private UIElement CopiedOrAction(FirstRunStep step, string label) =>
        _copied.Contains(step)
            ? Strip("Copied. Paste it in a terminal, then carry on here.", true)
            : Action(label, () =>
            {
                _copied.Add(step);
                Copied?.Invoke(step);
                Render();
            });

    private UIElement Action(string label, Action action)
    {
        var button = new CadenceButton { Kind = ButtonKind.Secondary, Label = label, Height = CadenceSize.ControlSecondary, HorizontalAlignment = HorizontalAlignment.Left };
        button.Click += (_, _) => action();
        var row = new StackPanel { Margin = new Thickness(0, CadenceSpace.S12, 0, 0) };
        row.Children.Add(button);
        return row;
    }

    private void Advance()
    {
        if (_flow.Finished) return;
        _flow.Next();
        Render();
        if (_flow.Finished) Finished?.Invoke();
    }

    private void Back()
    {
        _flow.Back();
        Render();
    }

    private void Skip()
    {
        _flow.Skip();
        Render();
        if (_flow.Finished) Finished?.Invoke();
    }

    /// <summary>The card's two columns become one below the compact width, and Tempo steps aside with the art.</summary>
    private void ApplyWidth()
    {
        var compact = ActualWidth > 0 && ActualWidth < CadenceSize.CompactWidth;
        _art.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        if (Content is Grid card && card.ColumnDefinitions.Count == 2)
        {
            card.ColumnDefinitions[0].Width = compact ? new GridLength(0) : new GridLength(ArtShare, GridUnitType.Star);
            card.ColumnDefinitions[1].Width = compact ? new GridLength(1, GridUnitType.Star) : new GridLength(MainShare, GridUnitType.Star);
        }
    }

    private static TextBlock Paragraph(string text)
    {
        var block = Block(CadenceType.Body, text);
        block.Foreground = CadenceTheme.Current.Brush(CadenceColor.Ink2);
        block.Margin = new Thickness(0, 0, 0, CadenceSpace.S8);
        return block;
    }

    private static TextBlock Hint(string text)
    {
        var block = Block(CadenceType.SettingsState, text);
        block.Foreground = CadenceTheme.Current.Brush(CadenceColor.Ink3);
        block.Margin = new Thickness(0, CadenceSpace.S8, 0, 0);
        return block;
    }

    private static TextBlock Block(TypeToken token, string text)
    {
        var block = CadenceTypeface.Current.Block(token, text);
        block.TextWrapping = TextWrapping.Wrap;
        return block;
    }

    private static UIElement Code(string command) => new Border
    {
        Background = CadenceTheme.Current.Brush(CadenceColor.Track),
        CornerRadius = new CornerRadius(CadenceRadius.Small),
        Padding = new Thickness(CadenceSpace.S12),
        Child = new TextBlock
        {
            Text = command,
            FontFamily = new FontFamily(CadenceTypeface.Current.FamilyFor(CadenceType.SettingsCode.Face)),
            FontSize = CadenceType.SettingsCode.Size,
            Foreground = CadenceTheme.Current.Brush(CadenceColor.Ink),
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
        },
    };

    private static UIElement Strip(string text, bool good)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = CadenceSpace.S6, Margin = new Thickness(0, CadenceSpace.S8, 0, 0) };
        row.Children.Add(new FontIcon
        {
            Glyph = good ? "\uE73E" : "\uE7BA",
            FontSize = CadenceIcon.Small,
            Foreground = CadenceTheme.Current.Brush(good ? CadenceColor.Good : CadenceColor.Warn),
            VerticalAlignment = VerticalAlignment.Top,
        });
        var block = Block(CadenceType.SettingsState, text);
        block.Foreground = CadenceTheme.Current.Brush(good ? CadenceColor.Good : CadenceColor.Warn);
        row.Children.Add(block);
        return row;
    }
}

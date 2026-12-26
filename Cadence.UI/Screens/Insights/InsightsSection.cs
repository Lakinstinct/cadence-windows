using Cadence.Contracts;
using Cadence.DesignSystem.Insights;
using Cadence.DesignSystem.Colour;
using Cadence.DesignSystem.Geometry;
using Cadence.DesignSystem.Type;
using Cadence.UI.DesignSystem;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Cadence.UI.Screens.Insights;

/// <summary>
/// Insights, wired to the core: it asks for the last ninety days - the Mac's own default cycle - and draws the chapters the
/// core computed. The core decides whether there are enough workdays to say anything; this screen does not second-guess it,
/// it shows the note instead.
/// </summary>
public sealed class InsightsSection : UserControl, ISection
{
    private const int DaysBack = 90;

    private readonly ICadenceBridge _bridge;
    private readonly InsightsView _view = new();
    private readonly TextBlock _notice;
    private readonly InsightsSkeleton _skeleton = new() { Visibility = Visibility.Collapsed };
    private int _reads;

    /// <summary>The read that has answered, so a placeholder cannot appear over a page that is already drawn.</summary>
    private int _settled;

    public InsightsSection(ICadenceBridge bridge, Func<bool>? showStreak = null)
    {
        _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
        _view.ShowsStreak = showStreak?.Invoke() ?? true;
        _notice = CadenceTypeface.Current.Block(CadenceType.Body);
        _notice.Foreground = CadenceTheme.Current.Brush(CadenceColor.Warn);
        _notice.TextWrapping = TextWrapping.Wrap;
        _notice.Visibility = Visibility.Collapsed;
        _notice.Margin = new Thickness(CadenceSpace.WindowContent, CadenceSpace.S12, CadenceSpace.WindowContent, 0);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(_notice, 0);
        root.Children.Add(_notice);
        // The skeleton sits where the page will: a read that outlives a blink draws it, and a read that lands inside one never
        // does, so the page does not flash a placeholder it did not need (InsightsView.swift:415; the 100 ms threshold is the
        // Mac's own).
        var page = new Grid();
        page.Children.Add(_view);
        page.Children.Add(_skeleton);
        Grid.SetRow(page, 1);
        root.Children.Add(page);
        Content = root;

        // The segment asks for a range and the section reads it: the view draws, the bridge is asked, and the two cannot drift
        // apart because the range the page shows comes back from the core with its own label.
        _view.RangeChosen += (_, range) =>
        {
            _view.SetRange(range);
            _ = ShowAsync(range);
        };
    }

    /// <summary>
    /// Draws the skeleton when a read outlives a blink, and not before: a placeholder shown for a read that took forty
    /// milliseconds is a flicker, and the Mac's threshold for it is 100 ms.
    /// </summary>
    /// <summary>
    /// Shows the placeholder only while the read is still out. The token says which read this is; <see cref="_settled"/> says
    /// whether that read has already answered. Without the second check a fast read drew the page and then, a hundred
    /// milliseconds later, this threw the skeleton over it and left it there until the next read: a page stuck loading, which
    /// is exactly what a placeholder is meant to prevent.
    /// </summary>
    private async Task ShowSkeletonIfSlowAsync(int token)
    {
        await Task.Delay(Cadence.DesignSystem.Insights.InsightsPlaceholder.ThresholdMilliseconds);
        // The rule is the design system's, tested there: a placeholder stands only for the newest read and only while that
        // read has not answered.
        if (!Cadence.DesignSystem.Insights.InsightsPlaceholder.Stands(token, _reads, _settled)) return;
        _skeleton.Visibility = Visibility.Visible;
        _view.Visibility = Visibility.Collapsed;
    }

    /// <summary>The page showing, once the bridge has answered.</summary>
    public InsightsDto? Insights { get; private set; }

    /// <summary>The range the page is showing, from the segment's own choice. Month is the Mac's opening range.</summary>
    public Cadence.DesignSystem.Insights.InsightsRange Range { get; private set; } = Cadence.DesignSystem.Insights.InsightsRange.Month;

    /// <summary>Switches the range and reads it again, which is what the segment's three choices do.</summary>
    public Task ShowAsync(Cadence.DesignSystem.Insights.InsightsRange range)
    {
        Range = range;
        return LoadAsync();
    }

    public async Task LoadAsync()
    {
        // The range's own days are the core's rule, ported to InsightsRanges: a week from Monday, a month from the first, a
        // cycle from the review cycle's start. Nothing here counts back a number of days.
        var range = Range.ToRange(DateOnly.FromDateTime(DateTime.Now));
        var token = ++_reads;
        _ = ShowSkeletonIfSlowAsync(token);
        var result = await _bridge.GetInsightsAsync(new RangeRequest(Guid.NewGuid().ToString("N"), range));
        // The newest read that has answered, not merely the last one to: two reads can land out of order when a person
        // clicks through the ranges quickly, and the lower number must not overwrite the higher.
        _settled = Math.Max(_settled, token);
        // Whatever the read did, the page is what shows once it is back: a skeleton left up over a page is worse than the
        // blink it was there to cover.
        _skeleton.Visibility = Visibility.Collapsed;
        _view.Visibility = Visibility.Visible;
        if (result is { IsOk: true, Value: { } insights })
        {
            Insights = insights;
            _notice.Visibility = Visibility.Collapsed;
            _view.Show(insights);
            return;
        }

        Insights = null;
        _notice.Text = result.Error?.Message ?? "The core did not answer.";
        _notice.Visibility = Visibility.Visible;
    }
}

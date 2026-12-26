using Cadence.Contracts;
using Cadence.UI.Components;
using Cadence.UI.Screens.Capture;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace Cadence.App;

/// <summary>
/// The floating capture bar (the Mac's <c>CaptureBarWindow</c>): one line, the chips the core parsed from it, and Enter to
/// save. It is its own window rather than a section, because the whole point is that it appears over whatever the person is
/// doing without bringing the main window forward.
///
/// The Mac's bar is 620 wide and sits near the top of the screen. This one is the same size and is centred on the display the
/// app is on, inside the same 48 point margin the Mac gives it so its shadow has room to fall; the rest of the Mac's chrome -
/// the non-activating behaviour and the grow-downward rule - is not built yet and the row for it says so.
/// </summary>
public sealed class CaptureBarWindow : Window
{
    /// <summary>The Mac's bar width, from the design system's own constant so a capture and the window cannot disagree.</summary>
    public const int Width = Cadence.DesignSystem.Capture.CaptureBar.BarWidth;

    /// <summary>Tall enough for the field, one row of chips and the line under them, and no taller until there is more.</summary>
    public const int Height = 132;

    private readonly CaptureBarView _view = new();

    public CaptureBarWindow(ICadenceBridge bridge, Action<Cadence.DesignSystem.Sound.CadenceSound>? play = null)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        Title = "Cadence";
        // The bar sits inside the margin its shadow needs; the window is sized around this wrapper below.
        Content = new ShadowHost(_view);

        _view.Parse = async text =>
        {
            // The kind the bar was opened for travels with the parse, so a quick note's line reads as a note.
            var result = await bridge.ParseCaptureAsync(
                new ParseCaptureRequest(Guid.NewGuid().ToString("N"), text, _view.KindHint));
            return result.IsOk ? result.Value : null;
        };

        _view.Save = async text =>
        {
            var result = await bridge.LogEntryAsync(
                new CaptureRequestDto(
                    Guid.NewGuid().ToString("N"), text, _view.KindHint, Day: DateOnly.FromDateTime(DateTime.Now)));
            if (result is { IsOk: false }) return result.Error?.Message ?? "The line was not saved.";

            // The capture's own sound: it is the one cue that confirms a write landed.
            play?.Invoke(Cadence.DesignSystem.Sound.CadenceSound.CaptureSaved);
            return null;
        };

        // The up arrow's line: the last entry logged today, as words the parser reads the same way. It is the store's own
        // answer, so the bar cannot invent a line the log does not have.
        _view.LastLine = async () =>
        {
            var last = await LastLoggedTodayAsync(bridge);
            return last is null ? null : Cadence.DesignSystem.Capture.CaptureBar.LineFor(last);
        };

        // A line brought back by the up arrow replaces the entry it came from, which is the Mac's rule: the edit is a new
        // version, and the old one is dismissed rather than left as a second copy.
        _view.DismissRecalled = async () =>
        {
            var last = await LastLoggedTodayAsync(bridge);
            if (last is null) return;
            await bridge.SetEntryStatusAsync(
                new SetEntryStatusRequest(Guid.NewGuid().ToString("N"), last.Id, EntryStatus.Dismissed));
        };

        _view.Closed += Hide;
        // The bar grows downward as its chips wrap, which is the Mac's rule and the one thing this window has to do after it is
        // placed: the top edge never moves, so the bar's own top stays where the person saw it open. A height that has not changed
        // is not a resize, which is what keeps this from looping on every layout pass.
        _view.HeightWanted += (_, _) => FitToContent();

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = false;
            presenter.IsAlwaysOnTop = true;
        }
    }

    /// <summary>
    /// Shows the bar near the top of the display and puts the caret in the field. The mode is how it was opened: the
    /// quick-note shortcut opens it as a note, a capture opens it with no kind at all.
    /// </summary>
    public void ShowBar(Cadence.DesignSystem.Capture.CaptureMode mode = Cadence.DesignSystem.Capture.CaptureMode.Capture)
    {
        _view.KindHint = Cadence.DesignSystem.Capture.CaptureBar.StartKind(mode);

        var display = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        var area = display.WorkArea;
        // The window is the bar plus the shadow's margin on every side: the bar keeps its 620 width and lands where it did, and
        // the shadow has somewhere to fall instead of being clipped at the window's edge.
        var margin = (int)CadenceShadow.Margin;
        AppWindow.MoveAndResize(new RectInt32(
            area.X + ((area.Width - Width) / 2) - margin,
            area.Y + (area.Height / 6) - margin,
            Width + (2 * margin),
            Height + (2 * margin)));
        Activate();
        _view.FocusField();
        FitToContent();
    }

    /// <summary>
    /// Grows or shrinks the window to the bar's own content, keeping the top edge where it is. The content is measured at the bar's
    /// width, and the window is the bar plus the shadow's margin on every side, so the arithmetic is the same one ShowBar does.
    /// Nothing happens before the first layout, when the content has no height to offer.
    /// </summary>
    private void FitToContent()
    {
        var content = _view.WantedHeight;
        if (content <= 0) return;

        var margin = (int)CadenceShadow.Margin;
        var wanted = (int)Math.Ceiling(content) + (2 * margin);
        // The size and the position are two different values on this API: SizeInt32 has a width and a height, PointInt32 has where the
        // window is. Reading X and Y off the size does not compile, which is how the native shell job failed on run 51666952624 - and the
        // local check did not catch it because it never built this project.
        var size = AppWindow.Size;
        if (Math.Abs(size.Height - wanted) < 1) return;

        var at = AppWindow.Position;
        AppWindow.MoveAndResize(new RectInt32(at.X, at.Y, size.Width, wanted));
    }

    /// <summary>
    /// The last entry this person logged today, which is what the up arrow brings back. Read from the store rather than kept
    /// here, so a line logged from the panel or the CLI is the one that comes back.
    /// </summary>
    private static async Task<EntryDto?> LastLoggedTodayAsync(ICadenceBridge bridge)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var page = await bridge.QueryEntriesAsync(
            // A concrete list rather than a collection expression: the WinRT source generator cannot name a type for one here,
            // and refuses under trimming and AOT (CsWinRT1032).
            new QueryEntriesRequest(
                Guid.NewGuid().ToString("N"), today, today, Origins: new List<Origin> { Origin.SelfReported }, Limit: 50));
        if (page is not { IsOk: true, Value: { } entries }) return null;

        return entries.Items
            .Where(entry => entry.Status == EntryStatus.Accepted)
            .OrderByDescending(entry => entry.OccurredAt ?? DateTimeOffset.MinValue)
            .FirstOrDefault();
    }

    /// <summary>Puts the bar away without saving. The line is kept, as the Mac keeps it, so the next open continues it.</summary>
    public void Hide() => AppWindow.Hide();
}

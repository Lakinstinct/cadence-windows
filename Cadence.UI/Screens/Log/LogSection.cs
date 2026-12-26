using Cadence.Contracts;
using Cadence.DesignSystem.Colour;
using Cadence.DesignSystem.Geometry;
using Cadence.DesignSystem.Type;
using Cadence.UI.DesignSystem;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Cadence.UI.Screens.Log;

/// <summary>
/// Log, wired to the core: it asks for the entries in the last thirty days and draws what came back. A refusal is shown
/// in the core's own words rather than as an empty list, because an empty list reads as "you logged nothing" and that is
/// a different fact.
/// </summary>
public sealed class LogSection : UserControl, ISection
{
    /// <summary>How far back the screen reads when it opens. The Mac's Log opens on the current cycle.</summary>
    private const int DaysBack = 30;

    private readonly ICadenceBridge _bridge;
    private readonly LogView _view = new();
    private readonly TextBlock _notice;
    private readonly LogDetail _detail;

    public LogSection(ICadenceBridge bridge, Func<bool>? discreet = null)
    {
        _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
        // Read once, when the section is built: the frame rebuilds a section on every open, so turning the mode on and coming
        // back is a fresh build rather than a list that has to remember to redraw itself.
        Discreet = discreet?.Invoke() ?? false;
        _notice = CadenceTypeface.Current.Block(CadenceType.Body);
        _notice.Foreground = CadenceTheme.Current.Brush(CadenceColor.Ink2);
        _notice.TextWrapping = TextWrapping.Wrap;
        _notice.Visibility = Visibility.Collapsed;
        _notice.Margin = new Thickness(CadenceSpace.WindowContent, CadenceSpace.S12, CadenceSpace.WindowContent, 0);

        // The parameter is named rather than left as `_`: a lambda parameter called `_` is a real variable of the event's
        // own type, so `_ = LoadAsync()` tried to assign a Task to it.
        _view.FilterChanged += filter => _ = LoadAsync();

        // The list on the left and the open entry's detail on the right, which is the Mac's own arrangement. The detail is
        // only there once an entry is opened: an empty pane would claim the entry was opened and had nothing to say.
        _detail = new LogDetail { Visibility = Visibility.Collapsed, Discreet = Discreet };
        // A link change is a version, not a deletion: the write goes through the same entry.update the title edit uses, with the
        // list it should now have, and the history keeps what was there before (LogView.swift:560-590).
        _detail.LinkAddRequested += address => _ = ChangeLinksAsync(links => [.. links, new LinkDto(address)]);
        _detail.LinkRemoveRequested += link => _ = ChangeLinksAsync(links => [.. links.Where(l => l.Url != link.Url)]);
        // A title edit is the same write as a link edit with a different field set: entry.update carries a title, so an edit is
        // a version and the old words stay in the history.
        _detail.TitleSaved += title => _ = ChangeTitleAsync(title);
        _view.Discreet = Discreet;
        _view.EntrySelected += entry => _ = OpenAsync(entry);
        // A search asked for from another page arrives before this section is in a window, and a focus on a field that is not
        // loaded does nothing, so the request waits here until the section is loaded and then puts the keyboard in the field.
        Loaded += (_, _) => TakeSearch();

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.Children.Add(_view);
        Grid.SetColumn(_detail, 1);
        body.Children.Add(_detail);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(_notice, 0);
        root.Children.Add(_notice);
        Grid.SetRow(body, 1);
        root.Children.Add(body);
        Content = root;
    }

    /// <summary>Whether the list and the detail redact: discreet mode, read when the section was built.</summary>
    public bool Discreet { get; }

    /// <summary>The entry the detail is showing, so a link change is written against the right one.</summary>
    private EntryDto? _open;

    /// <summary>The entries showing, once the bridge has answered.</summary>
    public IReadOnlyList<EntryDto> Entries { get; private set; } = [];

    public async Task LoadAsync()
    {
        var to = DateOnly.FromDateTime(DateTime.Now);
        // The filter becomes the query: the core decides what matches, so the screen and the CLI agree by construction.
        var filter = _view.Filter;
        var request = new QueryEntriesRequest(
            Guid.NewGuid().ToString("N"), to.AddDays(-DaysBack), to,
            // Written as arrays rather than collection expressions: a conditional whose other branch is null has no
            // natural type for a collection expression to take.
            Families: filter.Family is { } family ? new[] { family } : null,
            Origins: filter.Origin is { } origin ? new[] { origin } : null,
            Search: filter.SearchText);
        var result = await _bridge.QueryEntriesAsync(request);
        if (result is { IsOk: true, Value: { } page })
        {
            Entries = page.Items;
            _notice.Visibility = Visibility.Collapsed;
            _view.Show(page.Items);
            return;
        }

        Entries = [];
        _notice.Text = result.Error?.Message ?? "The core did not answer.";
        _notice.Visibility = Visibility.Visible;
    }

    private bool _searchPending;

    /// <summary>
    /// Puts the keyboard in the search field, which is what Ctrl+F does on the Log (LogView.swift:188) and what it asks for
    /// from another page (WindowRoot.swift:232, where the Mac switches to the Log and lets it take the search).
    /// </summary>
    public void FocusSearch()
    {
        _searchPending = true;
        if (IsLoaded) TakeSearch();
    }

    private void TakeSearch()
    {
        if (!_searchPending) return;
        _searchPending = false;
        _view.FocusSearch();
    }

    /// <summary>
    /// Opens one entry: the entry itself, then its versions from the core. A history the core refuses is said in its own
    /// words beside the entry rather than shown as an entry with no past.
    /// </summary>
    /// <summary>
    /// Writes the entry's links as <paramref name="change"/> makes them. A refusal is the section's notice rather than a field
    /// that quietly kept what was typed: the person has to know the link is not on the entry.
    /// </summary>
    private async Task ChangeLinksAsync(Func<IReadOnlyList<LinkDto>, IReadOnlyList<LinkDto>> change)
    {
        if (_open is not { } entry) return;
        var result = await _bridge.UpdateEntryAsync(new UpdateEntryRequest(
            Guid.NewGuid().ToString("N"), entry.Id, Links: change(entry.Links)));
        if (result is { IsOk: true, Value: { } updated })
        {
            _notice.Visibility = Visibility.Collapsed;
            await OpenAsync(updated);
            await LoadAsync();
            return;
        }

        _notice.Text = result.Error?.Message ?? "The link was not saved.";
        _notice.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// Writes the entry's new title. A refusal is the section's notice, and the field has already closed: the person is told
    /// the words did not land rather than being left with a field that looks saved.
    /// </summary>
    private async Task ChangeTitleAsync(string title)
    {
        if (_open is not { } entry) return;
        if (!Cadence.DesignSystem.Log.TitleEdit.Changes(entry.Title, title)) return;
        var result = await _bridge.UpdateEntryAsync(new UpdateEntryRequest(
            Guid.NewGuid().ToString("N"), entry.Id, Title: title));
        if (result is { IsOk: true, Value: { } updated })
        {
            _notice.Visibility = Visibility.Collapsed;
            await OpenAsync(updated);
            await LoadAsync();
            return;
        }

        _notice.Text = result.Error?.Message ?? "The title was not saved.";
        _notice.Visibility = Visibility.Visible;
    }

    private async Task OpenAsync(EntryDto entry)
    {
        _open = entry;
        _detail.Visibility = Visibility.Visible;
        // A discreet title counts within its day, so the detail is given the row's own place rather than a zero.
        _detail.RowIndex = Entries.Where(e => e.Day == entry.Day).OrderByDescending(e => e.OccurredAt).ToList().FindIndex(e => e.Id == entry.Id);
        _detail.Show(entry, []);
        var result = await _bridge.GetEntryHistoryAsync(new EntryRequest(Guid.NewGuid().ToString("N"), entry.Id));
        if (result is { IsOk: true, Value: { } versions })
        {
            _detail.Show(entry, versions);
            return;
        }
        _notice.Text = result.Error?.Message ?? "The core did not answer with this entry's versions.";
        _notice.Visibility = Visibility.Visible;
    }
}

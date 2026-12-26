using System.Runtime.InteropServices.WindowsRuntime;
using Cadence.Contracts;
using Cadence.DesignSystem.Colour;
using Cadence.DesignSystem.Geometry;
using Cadence.DesignSystem.Proof;
using Cadence.DesignSystem.Type;
using Cadence.UI.DesignSystem;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Cadence.UI.Screens.Proof;

/// <summary>
/// Proof, wired to the core: it asks for the range's coverage and the witness codes, draws the four cards from the answer,
/// and runs Export and check or Check a file through the bridge when the person asks for one.
///
/// The core owns every number and the whole verification. This section owns the two choices a person makes - which days,
/// and which file - and nothing else.
/// </summary>
public sealed class ProofSection : UserControl, ISection
{
    private readonly ICadenceBridge _bridge;
    private readonly ProofView _view = new();
    private readonly TextBlock _notice;
    private RangeDto _range = new(RangeKind.Month, DateOnly.FromDateTime(DateTime.Now), DateOnly.FromDateTime(DateTime.Now), "");

    public ProofSection(ICadenceBridge bridge, Func<bool>? discreet = null)
    {
        _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
        _view.Discreet = discreet?.Invoke() ?? false;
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
        Grid.SetRow(_view, 1);
        root.Children.Add(_view);
        Content = root;

        _view.PresetChosen += async preset =>
        {
            _view.Select(preset);
            _range = RangeFor(preset);
            await LoadAsync();
        };
        _view.ExportRequested += async () => await ExportAsync();

        // The codes card's own button: the codes as text, so they can be pasted where they are needed. The clipboard is the
        // host's, so the section does it and the view only asks.
        _view.CopyCodesRequested += (_, _) => ProofCodes.Copy(_witnesses, Clipboard);
        _view.CheckFileRequested += async () => await CheckAsync();
    }

    /// <summary>
    /// Where the codes card's text goes. The platform's clipboard by default, and replaceable so a test can hold one: the
    /// button used to reach Windows.ApplicationModel.DataTransfer.Clipboard directly, which meant nothing in this tree could
    /// assert what it put there.
    /// </summary>
    public IClipboard Clipboard { get; set; } = new WindowsClipboard();

    /// <summary>The coverage the core last answered, or null before the first answer.</summary>
    public ProofCoverageDto? Coverage { get; private set; }

    public async Task LoadAsync()
    {
        var result = await _bridge.GetProofCoverageAsync(new RangeRequest(Guid.NewGuid().ToString("N"), _range));
        if (result is not { IsOk: true, Value: { } coverage })
        {
            Coverage = null;
            _view.ShowFailure(result.Error?.Message ?? "The core did not answer.");
            return;
        }

        Coverage = coverage;
        var witnesses = await _bridge.ListWitnessesAsync(new RangeRequest(Guid.NewGuid().ToString("N"), _range));
        _witnesses = witnesses is { IsOk: true, Value: { } list } ? list : [];
        _view.Show(coverage, _witnesses);

        // What leaves this Mac names the collectors the core says are on, from the config it holds.
        var config = await _bridge.GetConfigAsync(new PlainRequest(Guid.NewGuid().ToString("N")));
        if (config is { IsOk: true, Value: { } held })
        {
            _view.ShowSources(held.Collectors.Where(c => c.Enabled).Select(c => c.Name).ToList());
        }
    }

    /// <summary>The codes the page is showing, kept so the card's button can copy them without reading the range again.</summary>
    private IReadOnlyList<WitnessDto> _witnesses = [];

    /// <summary>
    /// Export and check, run from the key the Mac gives it (WindowRoot.swift:235 and section 4.8: on the Proof page the page's
    /// own shortcut takes over and the key is the Export and check button). Nothing happens when no coverage has been read
    /// yet, which is the same state that leaves the button with nothing to act on.
    /// </summary>
    public void ExportAndCheck() => _ = ExportAsync();

    /// <summary>Exports the range to the file the person picks, then reports what the core's own verifier said.</summary>
    private async Task ExportAsync()
    {
        if (Coverage is not { } coverage) return;
        var name = $"{coverage.Range.From:yyyy-MM-dd}_{coverage.Range.To:yyyy-MM-dd}.cadence-proof.json";
        var path = FileDialogs.SaveJson(name);
        if (path is null) return;

        _notice.Visibility = Visibility.Collapsed;
        var result = await _bridge.ExportProofAsync(
            new ExportProofRequest(Guid.NewGuid().ToString("N"), coverage.Range.From, coverage.Range.To, path));
        if (result is { IsOk: true, Value: { } exported })
        {
            _view.ShowOutcome("Exported and checked.", exported.Summary, true, null, false);
            return;
        }
        _view.ShowOutcome("Nothing you can share was written.", result.Error?.Message ?? "The core did not answer.", false, null, true);
    }

    /// <summary>Checks a proof file the person picks, without touching the ledger.</summary>
    private async Task CheckAsync()
    {
        var path = FileDialogs.OpenJson();
        if (path is null) return;

        _notice.Visibility = Visibility.Collapsed;
        var result = await _bridge.VerifyProofAsync(new VerifyProofRequest(Guid.NewGuid().ToString("N"), path));
        if (result is { IsOk: true, Value: { } checkedFile })
        {
            var head = checkedFile.Pass ? $"Checked {Path.GetFileName(path)}." : checkedFile.Message;
            var body = checkedFile.Pass
                ? "Chain intact, and every check the file carries passed."
                : string.Join(" ", checkedFile.Failures.Take(3));
            _view.ShowOutcome(head, body, checkedFile.Pass, null, false);
            return;
        }
        _view.ShowOutcome("This file did not pass its check.", result.Error?.Message ?? "The core did not answer.", false, null, false);
    }

    /// <summary>
    /// The days a preset covers, resolved here from today in the profile's zone. The core checks the range it is given, so
    /// a wrong range is refused rather than written.
    /// </summary>
    private static RangeDto RangeFor(ProofPreset preset)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var (from, kind, label) = preset switch
        {
            ProofPreset.Week => (today.AddDays(-6), RangeKind.Week, "This week"),
            ProofPreset.Cycle => (today.AddDays(-90), RangeKind.Cycle, "This cycle"),
            _ => (new DateOnly(today.Year, today.Month, 1), RangeKind.Month, "This month"),
        };
        return new RangeDto(kind, from, today, label);
    }
}

/// <summary>
/// Where the window handle comes from: the shell sets it once at startup, because a WinUI picker cannot be shown without
/// one and the design-system project cannot see the app that owns the window.
/// </summary>
public static class ProofFileDialogs
{
    /// <summary>The main window's handle, set by the shell when the window is created.</summary>
    public static IntPtr Window { get; set; }
}

/// <summary>
/// The two file choices, as real Windows pickers. WinUI needs a window handle to show one, so the handle is taken from the
/// control that asked; a picker that cannot be shown returns null and the section then does nothing, which is what
/// cancelling does too.
/// </summary>
internal static class FileDialogs
{
    public static string? SaveJson(string suggestedName) =>
        Pick(suggestedName, save: true);

    public static string? OpenJson() =>
        Pick(null, save: false);

    private static string? Pick(string? suggestedName, bool save)
    {
        try
        {
            var window = ProofFileDialogs.Window;
            if (window == IntPtr.Zero) return null;

            if (save)
            {
                var picker = new Windows.Storage.Pickers.FileSavePicker
                {
                    SuggestedFileName = Path.GetFileNameWithoutExtension(suggestedName),
                };
                picker.FileTypeChoices.Add("Cadence proof", new List<string> { ".json" });
                WinRT.Interop.InitializeWithWindow.Initialize(picker, window);
                var file = picker.PickSaveFileAsync().AsTask().GetAwaiter().GetResult();
                return file?.Path;
            }
            else
            {
                var picker = new Windows.Storage.Pickers.FileOpenPicker();
                picker.FileTypeFilter.Add(".json");
                WinRT.Interop.InitializeWithWindow.Initialize(picker, window);
                var file = picker.PickSingleFileAsync().AsTask().GetAwaiter().GetResult();
                return file?.Path;
            }
        }
        catch (Exception)
        {
            // A picker that cannot open is a person who did not choose a file: nothing is written, and nothing is claimed.
            return null;
        }
    }
}

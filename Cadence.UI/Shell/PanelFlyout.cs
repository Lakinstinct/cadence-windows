using System.Runtime.InteropServices;
using Cadence.DesignSystem.Geometry;
using Cadence.DesignSystem.Panel;
using Cadence.UI.Components;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.Graphics;

namespace Cadence.UI.Shell;

/// <summary>
/// The window the panel opens in: a tray flyout, which is the Windows surface that corresponds to the Mac's menu-bar
/// popover. No border, no title bar, not resizable, always on top, and deliberately absent from the taskbar and from
/// alt-tab, because a panel that appears in the switcher is a window and not a panel.
/// <para>
/// Focus, which is the part worth being exact about. The window opens with <c>SW_SHOWNOACTIVATE</c>, so it does not take
/// focus from whatever the user was doing - that is the parent's requirement and it is the Mac's behaviour too. It is not
/// marked <c>WS_EX_NOACTIVATE</c>, because a window that can never activate cannot take a keystroke: the log field would
/// be untypable and Escape could never reach it. So the sequence is: it opens without focus; the user's click gives it
/// focus, as clicking the Mac's popover does; from then on a click away or Escape closes it, and so does clicking the tray
/// icon again.
/// </para>
/// <para>
/// The click that the panel cannot be told about, because it was never activated, is caught by a low-level mouse hook
/// that lives exactly as long as the panel is open. If Windows refuses the hook the panel still opens, still closes on
/// Escape, on a click inside it and on the tray icon, and the refusal is written to <see cref="Log"/> rather than lost.
/// </para>
/// </summary>
public sealed class PanelFlyout : Window
{
    private const uint SW_SHOWNOACTIVATE = 4;
    private const uint SPI_GETWORKAREA = 0x0030;
    private const uint ABM_GETTASKBARPOS = 0x0005;
    private const int ABE_BOTTOM = 3;
    private const int ABE_TOP = 1;
    private const int ABE_LEFT = 0;
    private const int ABE_RIGHT = 2;

    private readonly FrameworkElement _content;
    private readonly KeyboardAccelerator _escape = new() { Key = Windows.System.VirtualKey.Escape };
    private readonly DispatcherQueue _queue = DispatcherQueue.GetForCurrentThread();
    private ClickAwayHook? _hook;
    private ScreenRect? _anchor;
    private FrameworkElement? _sheet;

    public PanelFlyout(FrameworkElement content)
    {
        _content = content ?? throw new ArgumentNullException(nameof(content));
        Title = "Cadence";

        // The panel inside the room its shadow needs: the window is built around this wrapper, so the surface keeps the width the
        // design gives it and the shadow has somewhere to fall.
        Content = new ShadowHost(_content);
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsAlwaysOnTop = true;
            presenter.SetBorderAndTitleBar(false, false);
        }

        AppWindow.IsShownInSwitchers = false;

        // Escape closes the panel whenever the panel has the keyboard, which is after the user has clicked into it.
        _escape.Invoked += (_, args) =>
        {
            args.Handled = true;
            Hide();
        };

        Activated += OnActivated;
        Closed += (_, _) => RemoveClickAway();
    }

    /// <summary>
    /// Where the panel's problems are written. The app points this at its own log; until it does, a failure is only known
    /// to the caller that asked. A refused hook is reported here rather than swallowed.
    /// </summary>
    public Action<string> Log { get; set; } = _ => { };

    /// <summary>Raised after the panel has been hidden, however it was dismissed.</summary>
    public event Action? Dismissed;

    public bool IsOpen => AppWindow.IsVisible;

    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        // Once the panel has been used, losing the keyboard means the user has gone elsewhere: that is the click-away.
        if (args.WindowActivationState == WindowActivationState.Deactivated) Hide();
    }

    /// <summary>Opens the panel against the tray icon, or closes it if it is already open.</summary>
    public void Toggle(ScreenRect? anchor)
    {
        if (IsOpen)
        {
            Hide();
            return;
        }

        Show(anchor);
    }

    /// <summary>Opens the panel against the tray icon. A null anchor falls back to the work area's near corner.</summary>
    public void Show(ScreenRect? anchor)
    {
        if (anchor is { } given) _anchor = given;
        Place();

        AppWindow.Show();
        ShowWindow(WinRT.Interop.WindowNative.GetWindowHandle(this), SW_SHOWNOACTIVATE);
        InstallClickAway();
    }

    /// <summary>
    /// Puts a sheet over the panel in the same window: the sheet replaces the panel's content and the window takes the
    /// sheet's own width, still against the tray icon. The Mac shows a sheet over the popover, and a second window here
    /// would take the keyboard away from the surface the sheet belongs to.
    /// </summary>
    public void ShowSheet(FrameworkElement sheet)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        _sheet = sheet;
        Content = new ShadowHost(sheet);
        Place();
        if (!IsOpen) Show(_anchor);
    }

    /// <summary>Takes the sheet down and puts the panel back, at the panel's own width.</summary>
    public void HideSheet()
    {
        if (_sheet is null) return;
        _sheet = null;
        Content = new ShadowHost(_content);
        Place();
    }

    /// <summary>Whether a sheet is showing over the panel.</summary>
    public bool SheetShowing => _sheet is not null;

    /// <summary>
    /// Sizes and places the window around whatever is in it: the panel at its own width, or a sheet at the sheet's. Called
    /// on open, on a sheet going up or down, and never with a size that was guessed.
    /// </summary>
    private void Place()
    {
        var work = WorkArea();
        var edge = EdgeOfTaskbar();

        // The host sets Content to a freshly read panel each time it opens, so the accelerator and the measurement both
        // follow the content that is there now rather than the one the window was built with. The element measured is the one a
        // person sees - the sheet when one is up, otherwise the panel - not the wrapper around it, whose padding is the shadow's.
        var shown = _sheet ?? _content;
        if (!shown.KeyboardAccelerators.Contains(_escape)) shown.KeyboardAccelerators.Add(_escape);
        shown.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;

        // A sheet sets its own width; the panel does not, and takes the panel's.
        var width = double.IsNaN(shown.Width) || shown.Width <= 0 ? PanelMetrics.Width : shown.Width;
        shown.Measure(new Windows.Foundation.Size(width, double.PositiveInfinity));
        var height = shown.DesiredSize.Height;

        var icon = _anchor ?? new ScreenRect(work.Right - 24, work.Bottom, 24, 24);
        _anchor = icon;
        var placed = PanelPlacement.Place(icon, work, width, height, edge);

        // The window is the surface plus the shadow's margin on every side, so the surface lands exactly where PanelPlacement put
        // it and the shadow has room to fall. Without the margin the shadow is clipped at the window's edge and there is none.
        var margin = CadenceShadow.Margin;
        AppWindow.MoveAndResize(new RectInt32(
            (int)Math.Round(placed.X - margin),
            (int)Math.Round(placed.Y - margin),
            (int)Math.Round(placed.Width + (2 * margin)),
            (int)Math.Round(placed.Height + (2 * margin))));
    }

    /// <summary>
    /// Watches for the click the panel cannot be told about, because it was never activated. It is installed with the
    /// panel and removed with it, on every close path, so a machine-wide hook is never left running behind a closed panel.
    /// </summary>
    private void InstallClickAway()
    {
        RemoveClickAway();

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var installed = ClickAwayHook.TryInstall(
            (x, y) => !InsideWindow(hwnd, x, y) && !InsideAnchor(x, y),
            () => _queue.TryEnqueue(Hide),
            out var hook,
            out var error);

        if (installed)
        {
            _hook = hook;
            return;
        }

        Log($"The panel's click-away hook could not be installed ({error}). The panel still closes on Escape, on a click inside it, and on the tray icon.");
    }

    private void RemoveClickAway()
    {
        _hook?.Dispose();
        _hook = null;
    }

    /// <summary>Whether a screen point is over the panel's own window.</summary>
    private static bool InsideWindow(IntPtr hwnd, int x, int y)
    {
        if (!GetWindowRect(hwnd, out var rect)) return false;
        return x >= rect.left && x < rect.right && y >= rect.top && y < rect.bottom;
    }

    /// <summary>
    /// Whether a screen point is over the tray icon. A click there is the toggle, and dismissing on it would close the
    /// panel only for the icon's own click to open it again.
    /// </summary>
    private bool InsideAnchor(int x, int y) => _anchor is { } anchor
        && x >= anchor.X && x < anchor.Right && y >= anchor.Y && y < anchor.Bottom;

    public void Hide()
    {
        if (!IsOpen) return;
        RemoveClickAway();
        AppWindow.Hide();
        Dismissed?.Invoke();
    }

    // MARK: where it is allowed to be

    /// <summary>The screen the icon is on, less the taskbar.</summary>
    private static ScreenRect WorkArea()
    {
        if (!SystemParametersInfo(SPI_GETWORKAREA, 0, out var rect, 0)) return new ScreenRect(0, 0, 1920, 1080);
        return new ScreenRect(rect.left, rect.top, rect.right - rect.left, rect.bottom - rect.top);
    }

    /// <summary>Which edge the taskbar is on, which is the edge the icon sits against.</summary>
    private static TaskbarEdge EdgeOfTaskbar()
    {
        var data = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>() };
        if (SHAppBarMessage(ABM_GETTASKBARPOS, ref data) == nint.Zero) return TaskbarEdge.Bottom;

        return data.uEdge switch
        {
            ABE_TOP => TaskbarEdge.Top,
            ABE_LEFT => TaskbarEdge.Left,
            ABE_RIGHT => TaskbarEdge.Right,
            _ => TaskbarEdge.Bottom,
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int left;
        public int top;
        public int right;
        public int bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct APPBARDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public RECT rc;
        public IntPtr lParam;
    }

    [DllImport("user32.dll")]
    private static extern bool SystemParametersInfo(uint action, uint param, out RECT rect, uint update);

    [DllImport("shell32.dll")]
    private static extern IntPtr SHAppBarMessage(uint message, ref APPBARDATA data);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, uint command);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
}

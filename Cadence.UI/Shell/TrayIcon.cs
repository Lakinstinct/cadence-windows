using Cadence.Contracts;
using System.Runtime.InteropServices;
using Cadence.DesignSystem.Panel;

namespace Cadence.UI.Shell;

/// <summary>
/// The tray icon and the messages it sends back. WinUI has no tray of its own, so this is the shell's own interop:
/// a message-only window that receives the icon's callbacks, and <c>Shell_NotifyIcon</c> to put the icon there.
/// <para>
/// It lives in this project rather than in the app so that it is compiled on every build, including the ones made on a
/// machine that cannot run the XAML compiler. The app supplies the icon and decides what a click means.
/// </para>
/// <para>
/// The icon itself: this build has no product icon file yet, so <see cref="Stock"/> uses the Windows application icon and
/// that is a named gap rather than a hidden one. <see cref="FromFile"/> is the route the product icon takes once it exists.
/// </para>
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private const int WM_APP = 0x8000;
    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_RBUTTONUP = 0x0205;
    private const int WM_LBUTTONDBLCLK = 0x0203;
    private const int WM_CONTEXTMENU = 0x007B;

    private const uint NIM_ADD = 0;
    private const uint NIM_MODIFY = 1;
    private const uint NIM_DELETE = 2;
    private const uint NIM_SETVERSION = 4;
    private const uint NIF_MESSAGE = 0x01;
    private const uint NIF_ICON = 0x02;
    private const uint NIF_TIP = 0x04;
    private const uint NIF_INFO = 0x10;

    /// <summary>The balloon's own flag: information, not a warning or an error.</summary>
    private const uint NIIF_INFO = 0x01;

    /// <summary>The callback version that makes the shell report the pointer entering and leaving the icon.</summary>
    private const uint NotifyVersion = 4;

    /// <summary>Sent under <see cref="NotifyVersion"/> when the pointer enters the icon, and when it leaves.</summary>
    private const int NIN_POPUPOPEN = 0x0401;
    private const int NIN_POPUPCLOSE = 0x0402;

    private const uint IDI_APPLICATION = 32512;
    private const uint IMAGE_ICON = 1;
    private const uint LR_LOADFROMFILE = 0x0010;
    private const uint LR_DEFAULTSIZE = 0x0040;

    private const uint MF_STRING = 0;
    private const uint MF_SEPARATOR = 0x00000800;
    private const uint MF_POPUP = 0x00000010;
    private const uint TPM_RIGHTBUTTON = 0x0002;
    private const uint TPM_RETURNCMD = 0x0100;

    private const uint SW_SHOWNOACTIVATE = 4;

    private static readonly string ClassName = "Cadence.TrayIcon." + Guid.NewGuid().ToString("N");
    private static WndProcDelegate? _wndProc;

    private readonly IntPtr _hwnd;
    private readonly uint _callback = (uint)(WM_APP + 1);
    private string _tip;
    private IntPtr _icon;
    private bool _ownsIcon;
    private bool _added;
    private bool _disposed;

    private TrayIcon(IntPtr hwnd, IntPtr icon, bool ownsIcon, string tip)
    {
        _hwnd = hwnd;
        _icon = icon;
        _ownsIcon = ownsIcon;
        _tip = Cadence.DesignSystem.Tray.TrayTip.Cut(tip);
    }

    /// <summary>The tray icon was clicked with the left button. The host toggles the panel.</summary>
    public event Action? Clicked;

    /// <summary>
    /// The pointer entered the icon (true) or left it (false). The host redraws the mark, because the hover lift is a change of
    /// ink inside the drawing rather than something the shell paints: Windows' highlight is a shape behind the icon, and the
    /// Mac's hover is the neutral ring going from 55 to 90 percent ink.
    /// </summary>
    public event Action<bool>? HoverChanged;

    /// <summary>The icon's menu asked for the app to come forward.</summary>
    public event Action? OpenRequested;

    /// <summary>The icon's menu asked the app to quit.</summary>
    public event Action? QuitRequested;

    /// <summary>A tray icon using the Windows application icon, for a build that has no product icon yet.</summary>
    public static TrayIcon Stock(string tip) => Create(LoadIcon(IntPtr.Zero, (IntPtr)IDI_APPLICATION), ownsIcon: false, tip);

    /// <summary>
    /// Shows a mark in the tray: the drawing is rasterised into an icon and swapped in, with the tooltip's words. The icon this
    /// creates is this object's to destroy, and the one it replaces is destroyed as it goes, so a state change does not leak a
    /// handle every time the day moves.
    /// </summary>
    public void ShowMark(Cadence.DesignSystem.Mark.MarkDrawing drawing, string tip)
    {
        ArgumentNullException.ThrowIfNull(drawing);
        var pixels = Cadence.Capture.MarkRasteriser.ToBgra(drawing, IconSize);
        var icon = IconFromBgra(pixels, IconSize);
        if (icon == IntPtr.Zero) return;

        var previous = _icon;
        var ownedPreviously = _ownsIcon;
        _icon = icon;
        _ownsIcon = true;
        Tip = tip;
        AddOrModify();

        if (ownedPreviously && previous != IntPtr.Zero) DestroyIcon(previous);
    }

    /// <summary>The tray's own size, large enough for the 200 percent scaling Windows allows.</summary>
    private const int IconSize = 32;

    /// <summary>The tooltip's words, cut to what a tray tooltip holds.</summary>
    private string Tip
    {
        set
        {
            var text = Cadence.DesignSystem.Tray.TrayTip.Cut(value);
            if (text == _tip) return;
            _tip = text;
        }
    }

    /// <summary>
    /// An HICON from premultiplied BGRA. The bytes go into a 32-bit icon image built in memory, which is the one route that
    /// keeps the alpha: a bitmap and a mask would lose the soft edge the rasteriser works to produce.
    /// </summary>
    private static IntPtr IconFromBgra(byte[] bgra, int size)
    {
        var maskStride = ((size + 31) / 32) * 4;
        var imageSize = 40 + (size * size * 4) + (maskStride * size);
        var blob = new byte[6 + 16 + imageSize];

        // ICONDIR: reserved, type 1 (icon), one image.
        blob[2] = 1;
        blob[4] = 1;
        // ICONDIRENTRY: width, height, colours, reserved, planes, bit count, bytes, offset.
        blob[6] = (byte)(size == 256 ? 0 : size);
        blob[7] = (byte)(size == 256 ? 0 : size);
        BitConverter.GetBytes((ushort)1).CopyTo(blob, 10);
        BitConverter.GetBytes((ushort)32).CopyTo(blob, 12);
        BitConverter.GetBytes((uint)imageSize).CopyTo(blob, 14);
        BitConverter.GetBytes((uint)22).CopyTo(blob, 18);

        // BITMAPINFOHEADER: height doubled, as an icon's colour and mask images are stacked.
        var header = 22;
        BitConverter.GetBytes((uint)40).CopyTo(blob, header);
        BitConverter.GetBytes(size).CopyTo(blob, header + 4);
        BitConverter.GetBytes(size * 2).CopyTo(blob, header + 8);
        BitConverter.GetBytes((ushort)1).CopyTo(blob, header + 12);
        BitConverter.GetBytes((ushort)32).CopyTo(blob, header + 14);

        // The colour image is bottom-up, and the rasteriser writes top-down.
        var colour = header + 40;
        for (var y = 0; y < size; y++)
        {
            Buffer.BlockCopy(bgra, (size - 1 - y) * size * 4, blob, colour + (y * size * 4), size * 4);
        }

        // The mask is empty where anything is drawn: the alpha channel does the shaping, and a set mask bit would punch a hole.
        var mask = colour + (size * size * 4);
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var alpha = bgra[((size - 1 - y) * size + x) * 4 + 3];
                if (alpha != 0) continue;
                var bit = mask + (y * maskStride) + (x / 8);
                blob[bit] |= (byte)(0x80 >> (x % 8));
            }
        }

        var handle = GCHandle.Alloc(blob, GCHandleType.Pinned);
        try
        {
            return CreateIconFromResourceEx(
                handle.AddrOfPinnedObject() + 22, (uint)imageSize, true, 0x00030000, size, size, 0);
        }
        finally
        {
            handle.Free();
        }
    }

    /// <summary>A tray icon from an .ico file. The handle is this object's to destroy.</summary>
    public static TrayIcon FromFile(string path, string tip)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var icon = LoadImage(IntPtr.Zero, path, IMAGE_ICON, 0, 0, LR_LOADFROMFILE | LR_DEFAULTSIZE);
        if (icon == IntPtr.Zero) throw new InvalidOperationException($"The tray icon could not be loaded from {path}.");
        return Create(icon, ownsIcon: true, tip);
    }

    private static TrayIcon Create(IntPtr icon, bool ownsIcon, string tip)
    {
        var instance = GetModuleHandle(null);
        _wndProc ??= WindowProc;

        var windowClass = new WINDOWCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<WINDOWCLASSEX>(),
            lpfnWndProc = _wndProc,
            hInstance = instance,
            lpszClassName = ClassName,
        };

        if (RegisterClassEx(ref windowClass) == 0)
        {
            var error = Marshal.GetLastWin32Error();
            // 1410 is "class already registered", which happens when a second instance creates an icon in the same process.
            if (error != 1410) throw new InvalidOperationException($"RegisterClassEx failed with {error}.");
        }

        // A message-only window: it has no size, is never shown, and exists only to receive the icon's callbacks.
        var hwnd = CreateWindowEx(0, ClassName, "Cadence", 0, 0, 0, 0, 0, HWND_MESSAGE, IntPtr.Zero, instance, IntPtr.Zero);
        if (hwnd == IntPtr.Zero) throw new InvalidOperationException($"CreateWindowEx failed with {Marshal.GetLastWin32Error()}.");

        var tray = new TrayIcon(hwnd, icon, ownsIcon, tip);
        Current = tray;
        tray.Add();
        return tray;
    }

    /// <summary>The live icon, so the window procedure can find the object a message belongs to.</summary>
    private static TrayIcon? Current { get; set; }

    /// <summary>Puts the icon in the tray, or tells the shell it changed, so a new mark reaches the tray without a flicker.</summary>
    /// <summary>
    /// Puts the icon back after the shell that held it went away, with the mark it was last given. This runs inside a window
    /// procedure, where a throw has nowhere to go, so a shell that refuses the icon is recorded rather than thrown: the next
    /// state change tries again through <see cref="AddOrModify"/>.
    /// </summary>
    private void Restore()
    {
        _added = false;
        var data = Data();
        _added = Shell_NotifyIcon(NIM_ADD, ref data);
    }

    private void AddOrModify()
    {
        if (!_added)
        {
            Add();
            return;
        }

        var data = Data();
        Shell_NotifyIcon(NIM_MODIFY, ref data);
    }

    private void Add()
    {
        var data = Data();
        if (!Shell_NotifyIcon(NIM_ADD, ref data)) throw new InvalidOperationException($"Shell_NotifyIcon(NIM_ADD) failed with {Marshal.GetLastWin32Error()}.");
        _added = true;

        // The version is asked for after the icon exists, which is the only order the shell accepts. A shell that refuses it
        // keeps the icon and simply never reports hover, so this is not a reason to fail: the tray works without the lift.
        var version = Data();
        version.uFlags = 0;
        version.uTimeoutOrVersion = NotifyVersion;
        Shell_NotifyIcon(NIM_SETVERSION, ref version);
    }

    /// <summary>
    /// Shows a balloon: a title and a body from the notification area. The fallback for a machine that cannot show a real
    /// notification, and honest about what it is - it carries no buttons, so nothing here claims to. Returns whether the shell
    /// took it, so a caller can log a balloon the system refused instead of assuming it appeared.
    /// </summary>
    public bool Balloon(string title, string body)
    {
        if (!_added) return false;
        var data = Data();
        data.uFlags = NIF_INFO;
        data.szInfoTitle = Clip(title, 63);
        data.szInfo = Clip(body, 255);
        // A warning icon rather than none: a balloon with no icon is easy to miss, and this one is about work waiting.
        data.dwInfoFlags = NIIF_INFO;
        return Shell_NotifyIcon(NIM_MODIFY, ref data);
    }

    private static string Clip(string text, int limit) =>
        text.Length <= limit ? text : string.Concat(text.AsSpan(0, limit - 1), "\u2026");

    private NOTIFYICONDATA Data() => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
        hWnd = _hwnd,
        uID = 1,
        uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
        uCallbackMessage = _callback,
        hIcon = _icon,
        szTip = _tip,
        szInfo = string.Empty,
        szInfoTitle = string.Empty,
    };

    /// <summary>
    /// Where the icon is on screen, in screen pixels, or null when the shell will not say (the icon is in the overflow
    /// area, or the taskbar has been rebuilt). The panel then falls back to the work area's corner.
    /// </summary>
    public ScreenRect? Rect()
    {
        var identifier = new NOTIFYICONIDENTIFIER
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONIDENTIFIER>(),
            hWnd = _hwnd,
            uID = 1,
        };

        var hr = Shell_NotifyIconGetRect(ref identifier, out var rect);
        if (hr != 0) return null;
        return new ScreenRect(rect.left, rect.top, rect.right - rect.left, rect.bottom - rect.top);
    }

    /// <summary>
    /// The message Explorer broadcasts after it starts or restarts. A tray icon does not survive its taskbar: the shell forgets
    /// every icon when it goes down, and the only way back is to put it there again when this arrives. Registered once, because
    /// the id is the shell's and asking twice is how two ids end up compared against one message.
    /// </summary>
    private static uint TaskbarCreatedMessage
    {
        get
        {
            if (_taskbarCreated == 0) _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
            return _taskbarCreated;
        }
    }

    private static uint _taskbarCreated;

    private static IntPtr WindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        var tray = Current;

        // Explorer restarted: the icon is gone from the tray even though this object still believes it is there, so the
        // "already added" state is cleared and the same icon is put back. This is the one message that arrives without being
        // asked for and that has to be answered.
        if (message != 0 && message == TaskbarCreatedMessage)
        {
            tray?.Restore();
            return IntPtr.Zero;
        }

        if (tray is not null && message == tray._callback)
        {
            switch ((int)lParam)
            {
                case WM_LBUTTONUP:
                case WM_LBUTTONDBLCLK:
                    tray.Clicked?.Invoke();
                    return IntPtr.Zero;
                case WM_RBUTTONUP:
                case WM_CONTEXTMENU:
                    tray.ShowMenu();
                    return IntPtr.Zero;
                case NIN_POPUPOPEN:
                    tray.HoverChanged?.Invoke(true);
                    return IntPtr.Zero;
                case NIN_POPUPCLOSE:
                    tray.HoverChanged?.Invoke(false);
                    return IntPtr.Zero;
            }
        }

        return DefWindowProc(hwnd, message, wParam, lParam);
    }

    /// <summary>
    /// The menu's contents, asked for at the moment it opens so it shows the day as it is rather than as it was. The app
    /// supplies it from the design system's own <see cref="StatusMenu"/>, so the menu and the panel cannot disagree.
    /// </summary>
    public Func<IReadOnlyList<StatusMenuEntry>>? Menu { get; set; }

    /// <summary>Raised with the entry a person picked, except the day-off entries, which come through <see cref="DayOffChosen"/>.</summary>
    public event Action<StatusMenuEntry>? Chosen;

    /// <summary>Raised when a day off is declared from the submenu: the kind to declare and the label it carries, if any.</summary>
    public event Action<DayKind, string?>? DayOffChosen;

    /// <summary>
    /// The icon's own menu, built from the entries the app supplies: the same items, in the same order, with the same gaps as
    /// the Mac's, including the Not working today submenu.
    /// </summary>
    private void ShowMenu()
    {
        var entries = Menu?.Invoke() ?? [];
        var menu = CreatePopupMenu();
        if (menu == IntPtr.Zero || entries.Count == 0) return;

        try
        {
            // Each entry gets an id of its own; the day-off entries get ids past the end of the list so the submenu can be
            // told apart from the items beside it.
            var ids = new Dictionary<uint, StatusMenuEntry>();
            var dayOffs = new Dictionary<uint, (DayKind Kind, string? Label)>();
            uint next = 1;
            var submenu = IntPtr.Zero;

            foreach (var entry in entries)
            {
                if (entry.Kind == StatusMenuKind.Separator)
                {
                    AppendMenu(menu, MF_SEPARATOR, 0, string.Empty);
                    continue;
                }

                if (entry.Kind == StatusMenuKind.NotWorkingToday)
                {
                    submenu = CreatePopupMenu();
                    foreach (var (label, kind, dayLabel) in StatusMenu.DaysOff)
                    {
                        var id = 1000 + next++;
                        dayOffs[id] = (kind, dayLabel);
                        AppendMenu(submenu, MF_STRING, id, label);
                    }

                    // A popup entry: the submenu's handle goes where the id would.
                    AppendMenu(menu, MF_STRING | MF_POPUP, (uint)submenu, entry.Title);
                    continue;
                }

                var entryId = next++;
                ids[entryId] = entry;
                var text = entry.Shortcut is { Length: > 0 } shortcut ? $"{entry.Title}\t{shortcut}" : entry.Title;
                AppendMenu(menu, MF_STRING, entryId, text);
            }

            GetCursorPos(out var point);

            // The menu takes the foreground so a click anywhere dismisses it, which is what the shell's own menus do.
            SetForegroundWindow(_hwnd);
            var chosen = TrackPopupMenu(menu, TPM_RIGHTBUTTON | TPM_RETURNCMD, point.x, point.y, 0, _hwnd, IntPtr.Zero);
            if (ids.TryGetValue((uint)chosen, out var picked)) Chosen?.Invoke(picked);
            else if (dayOffs.TryGetValue((uint)chosen, out var dayOff)) DayOffChosen?.Invoke(dayOff.Kind, dayOff.Label);
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_added)
        {
            var data = Data();
            Shell_NotifyIcon(NIM_DELETE, ref data);
            _added = false;
        }

        if (_hwnd != IntPtr.Zero) DestroyWindow(_hwnd);
        if (_ownsIcon && _icon != IntPtr.Zero) DestroyIcon(_icon);
        _icon = IntPtr.Zero;
        if (ReferenceEquals(Current, this)) Current = null;
    }

    // MARK: the shell's own types

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NOTIFYICONIDENTIFIER
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public Guid guidItem;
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
    private struct POINT
    {
        public int x;
        public int y;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINDOWCLASSEX
    {
        public uint cbSize;
        public uint style;
        public WndProcDelegate lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    private static readonly IntPtr HWND_MESSAGE = new(-3);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RegisterWindowMessage(string message);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassEx(ref WINDOWCLASSEX windowClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(int exStyle, string className, string windowName, int style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? name);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Shell_NotifyIcon(uint message, ref NOTIFYICONDATA data);

    [DllImport("shell32.dll")]
    private static extern int Shell_NotifyIconGetRect(ref NOTIFYICONIDENTIFIER identifier, out RECT rect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadImage(IntPtr instance, string name, uint type, int cx, int cy, uint load);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadIcon(IntPtr instance, IntPtr name);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CreateIconFromResourceEx(IntPtr bits, uint size, bool icon, uint version, int width, int height, uint flags);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenu(IntPtr menu, uint flags, uint id, string text);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr menu);

    [DllImport("user32.dll")]
    private static extern int TrackPopupMenu(IntPtr menu, uint flags, int x, int y, int reserved, IntPtr hwnd, IntPtr rect);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);
}

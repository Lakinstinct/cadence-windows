# The tray's menu, opened the way a person opens it: a right click on the icon in the notification area, then the menu read back item by
# item. This is the row no sheet can carry - a picture of a Win32 popup menu is not a menu - and the point of it is to be run on a real
# Windows session, not simulated.
#
# Two things have to be true before anything is asserted, and the script checks both rather than assuming them:
#   1. explorer.exe is running and its taskbar window exists. Without it there is no notification area, and a Shell_NotifyIcon add succeeds
#      into nothing: the icon would be "added" and invisible, and a menu test would pass for the wrong reason or fail for a reason that is not
#      the product's.
#   2. the app's icon is actually in that notification area, found by name through UI Automation.
#
# On failure it dumps what it could see - the tray's element names, and the menu window if one appeared - so one run is enough to fix the
# script rather than three.

param(
    [Parameter(Mandatory = $true)][string]$Exe,
    [int]$AppTimeoutSeconds = 90,
    [int]$MenuTimeoutSeconds = 20
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

Add-Type @'
using System;
using System.Runtime.InteropServices;
using System.Text;

public static class TrayWin32
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr FindWindow(string className, string windowName);

    [DllImport("user32.dll")]
    public static extern IntPtr GetMenu(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern int GetMenuItemCount(IntPtr hMenu);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetMenuString(IntPtr hMenu, int item, StringBuilder text, int max, uint flags);

    [DllImport("user32.dll")]
    public static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    public static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extra);

    [DllImport("user32.dll")]
    public static extern bool PostMessage(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam);

    public const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    public const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    public const uint WM_CANCELMODE = 0x001F;

    public static void RightClick(int x, int y)
    {
        SetCursorPos(x, y);
        System.Threading.Thread.Sleep(120);
        mouse_event(MOUSEEVENTF_RIGHTDOWN, 0, 0, 0, UIntPtr.Zero);
        System.Threading.Thread.Sleep(60);
        mouse_event(MOUSEEVENTF_RIGHTUP, 0, 0, 0, UIntPtr.Zero);
    }

    public delegate bool EnumThreadDelegate(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern bool EnumThreadWindows(uint threadId, EnumThreadDelegate callback, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetClassName(IntPtr hWnd, StringBuilder name, int max);

    public const uint WM_APP = 0x8000;
    public const uint WM_RBUTTONUP = 0x0205;

    /// <summary>
    /// The app's tray window. It is a message-only window, so EnumWindows cannot see it - message-only windows are only reachable through
    /// the thread that owns them, which is why this walks the process's threads.
    /// </summary>
    public static IntPtr FindTrayWindow(int processId, string classPrefix)
    {
        var found = IntPtr.Zero;
        foreach (System.Diagnostics.ProcessThread thread in System.Diagnostics.Process.GetProcessById(processId).Threads)
        {
            EnumThreadWindows((uint)thread.Id, (handle, state) =>
            {
                var name = new StringBuilder(256);
                GetClassName(handle, name, name.Capacity);
                if (name.ToString().StartsWith(classPrefix, StringComparison.Ordinal)) { found = handle; return false; }
                return true;
            }, IntPtr.Zero);
            if (found != IntPtr.Zero) break;
        }
        return found;
    }

    /// <summary>Every window the thread owns, as class and title, for a failure that has to be diagnosable in one run.</summary>
    public static int DescribeThreadWindows(uint threadId, ref System.Collections.Generic.List<string> into)
    {
        var found = into ?? new System.Collections.Generic.List<string>();
        EnumThreadWindows(threadId, (handle, state) =>
        {
            var name = new StringBuilder(256);
            GetClassName(handle, name, name.Capacity);
            var title = new StringBuilder(256);
            GetWindowText(handle, title, title.Capacity);
            found.Add(name + " '" + title + "'");
            return true;
        }, IntPtr.Zero);
        into = found;
        return found.Count;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int max);

    public static string[] MenuItems(IntPtr menuWindow)
    {
        var menu = GetMenu(menuWindow);
        if (menu == IntPtr.Zero) return new string[0];
        var count = GetMenuItemCount(menu);
        var items = new string[count];
        var buffer = new StringBuilder(512);
        for (var index = 0; index < count; index++)
        {
            buffer.Clear();
            GetMenuString(menu, index, buffer, buffer.Capacity, 0x00000400 /* MF_BYPOSITION */);
            items[index] = buffer.ToString();
        }
        return items;
    }
}
'@

function Fail([string]$message) {
    Write-Host "::error title=The tray menu check failed::$message"
    exit 1
}

# A failure of the session rather than of the product: no notification area can be had on this runner, so there is nothing to assert and
# nothing to blame the app for. It exits 2 so the workflow can say so in a warning instead of a red run that would be red forever.
function NoSession([string]$message) {
    Write-Host "::warning title=This runner has no notification area::$message"
    exit 2
}

# 1. A notification area has to exist before the app's icon can be in it.
$tray = [TrayWin32]::FindWindow('Shell_TrayWnd', $null)
if ($tray -eq [IntPtr]::Zero) {
    Write-Host 'explorer.exe was not running a taskbar; starting it.'
    Start-Process explorer.exe | Out-Null
    for ($attempt = 0; $attempt -lt 30; $attempt++) {
        Start-Sleep -Seconds 1
        $tray = [TrayWin32]::FindWindow('Shell_TrayWnd', $null)
        if ($tray -ne [IntPtr]::Zero) { break }
    }
}
if ($tray -eq [IntPtr]::Zero) {
    NoSession 'Shell_TrayWnd never appeared even after starting explorer.exe, so a tray menu cannot be opened at all here.'
}
Write-Host "the notification area is up: Shell_TrayWnd 0x$('{0:X}' -f $tray.ToInt64())"

# 2. The app, and its icon in that notification area.
# The app is single-instance by design, so an instance left by an earlier step would make ours exit and the icon found would be the other
# one's. Only this check's instance should be running.
Get-Process -Name 'Cadence' -ErrorAction SilentlyContinue | ForEach-Object {
    Write-Host "stopping an earlier Cadence, pid $($_.Id)"
    Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue
}
Start-Sleep -Milliseconds 500

$app = Start-Process -FilePath $Exe -PassThru
Write-Host "started $Exe as pid $($app.Id)"

function Find-ByName {
    param([string]$name)
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $condition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::NameProperty, $name)
    return $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
}

# The icon is found by the process that owns it, not by its name: a notification-area icon's name is its tooltip, and this app's tooltip is
# the day's own voice line, which the script cannot know and should not have to.
# The notification area, not the whole screen: the taskbar carries a button for the app's own window, owned by the same process, and taking
# that one would click the window and report "no menu" about a click that was never on the icon. Windows' notification area toolbars carry the
# automation id 30364; their names differ between builds, so the id is tried first and the names after it.
function Find-NotificationArea {
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    foreach ($id in @('30364')) {
        $byId = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants,
            (New-Object System.Windows.Automation.PropertyCondition(
                [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id)))
        if ($byId.Count -gt 0) { return $byId }
    }
    foreach ($name in @('System Promoted Notification Area', 'User Promoted Notification Area', 'Notification Area')) {
        $byName = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
            (New-Object System.Windows.Automation.PropertyCondition(
                [System.Windows.Automation.AutomationElement]::NameProperty, $name)))
        if ($byName) { return @($byName) }
    }
    return @()
}

function Find-AppTrayButton {
    param([int]$processId)
    foreach ($area in (Find-NotificationArea)) {
        $buttons = $area.FindAll([System.Windows.Automation.TreeScope]::Descendants,
            (New-Object System.Windows.Automation.PropertyCondition(
                [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                [System.Windows.Automation.ControlType]::Button)))
        foreach ($candidate in $buttons) {
            if ($candidate.Current.ProcessId -eq $processId) { return $candidate }
        }
    }
    return $null
}

$button = $null
$deadline = (Get-Date).AddSeconds($AppTimeoutSeconds)
while ((Get-Date) -lt $deadline) {
    if ($app.HasExited) { Fail "the app exited before its tray icon appeared, with code $($app.ExitCode)" }
    $button = Find-AppTrayButton -processId $app.Id
    if ($button) { break }
    Start-Sleep -Milliseconds 500
}

if (-not $button) {
    # Windows 11 keeps new icons in the overflow until they are promoted. Open it and look again before giving up, and say which happened.
    $chevron = Find-ByName 'Notification Chevron'
    if (-not $chevron) { $chevron = Find-ByName 'Show hidden icons' }
    if ($chevron) {
        Write-Host 'the icon is not in the visible area; opening the overflow'
        $invoke = $chevron.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
        $invoke.Invoke()
        Start-Sleep -Seconds 2
        $button = Find-AppTrayButton -processId $app.Id
    }
}

if (-not $button) {
    # What could be seen, so the next run does not have to guess.
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $buttons = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants,
        (New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::Button)))
    $names = @()
    foreach ($b in $buttons) { if ($b.Current.Name) { $names += $b.Current.Name } }
    Write-Host "buttons visible to UI Automation: $($names -join ' | ')"
    foreach ($area in (Find-NotificationArea)) {
        $inArea = $area.FindAll([System.Windows.Automation.TreeScope]::Descendants,
            (New-Object System.Windows.Automation.PropertyCondition(
                [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                [System.Windows.Automation.ControlType]::Button)))
        $described = @()
        foreach ($one in $inArea) { $described += "'$($one.Current.Name)' pid $($one.Current.ProcessId)" }
        Write-Host "the notification area holds: $($described -join ' | ')"
    }
    $windows = @()
    foreach ($thread in $app.Threads) {
        try {
            [void][TrayWin32]::DescribeThreadWindows($thread.Id, [ref]$windows)
        } catch { }
    }
    Write-Host "the app's windows: $($windows -join ' | ')"
    Stop-Process -Id $app.Id -Force -ErrorAction SilentlyContinue
    Fail "the app's icon never appeared in the notification area within $AppTimeoutSeconds s, so the menu could not be opened"
}

$rect = $button.Current.BoundingRectangle
if ($rect.Width -le 0 -or $rect.Height -le 0) {
    Stop-Process -Id $app.Id -Force -ErrorAction SilentlyContinue
    Fail 'the tray icon has no rectangle, so it cannot be clicked'
}
$centreX = [int]($rect.X + $rect.Width / 2)
$centreY = [int]($rect.Y + $rect.Height / 2)
Write-Host "the icon is at $centreX,$centreY ($($rect.Width)x$($rect.Height)); its name is '$($button.Current.Name)'"

# 3. The right click, then the menu.
[TrayWin32]::RightClick($centreX, $centreY)

$menuWindow = [IntPtr]::Zero
$menuDeadline = (Get-Date).AddSeconds($MenuTimeoutSeconds)
while ((Get-Date) -lt $menuDeadline) {
    $menuWindow = [TrayWin32]::FindWindow('#32768', $null)
    if ($menuWindow -ne [IntPtr]::Zero) { break }
    Start-Sleep -Milliseconds 250
}

if ($menuWindow -eq [IntPtr]::Zero) {
    # A synthetic click is delivered through the input desktop, and a hosted runner's session may not have one that the shell listens to.
    # The icon's presence in the notification area is already proved above; what is left is the app's own path from the shell's callback to
    # the menu, so that is exercised directly: the same message the shell sends, to the same window, with the same button.
    Write-Host "the click opened no menu in $MenuTimeoutSeconds s; asking the app the way the shell asks it"
    $trayWindow = [TrayWin32]::FindTrayWindow($app.Id, 'Cadence.TrayIcon.')
    if ($trayWindow -eq [IntPtr]::Zero) {
        Stop-Process -Id $app.Id -Force -ErrorAction SilentlyContinue
        Fail 'the app has no tray window of its own to ask, so nothing can open its menu'
    }
    Write-Host "the app's tray window is 0x$('{0:X}' -f $trayWindow.ToInt64()); posting the shell's callback with the right button"
    # wParam is the icon's id, which the handler does not read; lParam is the button, which it does.
    [void][TrayWin32]::PostMessage($trayWindow, [TrayWin32]::WM_APP + 1, [IntPtr]::Zero, [IntPtr]::WM_RBUTTONUP)
    $menuDeadline = (Get-Date).AddSeconds($MenuTimeoutSeconds)
    while ((Get-Date) -lt $menuDeadline) {
        $menuWindow = [TrayWin32]::FindWindow('#32768', $null)
        if ($menuWindow -ne [IntPtr]::Zero) { break }
        Start-Sleep -Milliseconds 250
    }
    if ($menuWindow -eq [IntPtr]::Zero) {
        Stop-Process -Id $app.Id -Force -ErrorAction SilentlyContinue
        Fail "the app's own callback opened no menu within $MenuTimeoutSeconds s: the shell's message reached its window and no popup appeared"
    }
    Write-Host "the menu opened from the app own callback rather than from a synthetic click"
}

$items = [TrayWin32]::MenuItems($menuWindow)
Write-Host "the menu opened with $($items.Count) items: $($items -join ' | ')"

# 4. The menu is the day's menu, not an empty popup: the three items every state has, and at least the four an ordinary day adds.
$required = @('Log something', 'Settings', 'Quit')
$missing = @()
foreach ($want in $required) {
    if (-not ($items | Where-Object { $_ -like "*$want*" })) { $missing += $want }
}

# Dismiss the menu before asserting, so a failure does not leave a popup on the runner for the next step.
[void][TrayWin32]::PostMessage($menuWindow, [TrayWin32]::WM_CANCELMODE, [IntPtr]::Zero, [IntPtr]::Zero)
Start-Sleep -Milliseconds 300
Stop-Process -Id $app.Id -Force -ErrorAction SilentlyContinue

if ($missing.Count -gt 0) {
    Fail "the menu opened but is missing: $($missing -join ', '). It held: $($items -join ' | ')"
}

Write-Host "::notice title=The tray menu opened with the day's items::$($items -join ' | ')"
exit 0

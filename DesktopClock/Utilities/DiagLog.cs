using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace DesktopClock.Utilities;

/// <summary>
/// Temporary diagnostics for finding out what closes or hides the clock: logs close requests, hiding, showing, cloaking and moving off every screen, with the app in front at the time.
/// </summary>
/// <remarks>
/// Alt+F4 and Close on the taskbar arrive as SC_CLOSE before WM_CLOSE, while another app closing the window usually sends WM_CLOSE alone.
/// A clock that disappears without any entry here, and without a crash log, was ended from outside.
/// Cloaking (virtual desktops, some shell transitions) hides a window without any message to it and leaves IsWindowVisible true, so it is caught with a WinEvent hook and the periodic check.
/// </remarks>
public static class DiagLog
{
    private const long MaxLogSize = 1024 * 1024;

    private const int WM_SIZE = 0x0005;
    private const int WM_CLOSE = 0x0010;
    private const int WM_QUERYENDSESSION = 0x0011;
    private const int WM_ENDSESSION = 0x0016;
    private const int WM_SHOWWINDOW = 0x0018;
    private const int WM_WINDOWPOSCHANGED = 0x0047;
    private const int WM_SYSCOMMAND = 0x0112;

    private const uint SWP_SHOWWINDOW = 0x0040;
    private const uint SWP_HIDEWINDOW = 0x0080;

    private const uint EVENT_OBJECT_CLOAKED = 0x8017;
    private const uint EVENT_OBJECT_UNCLOAKED = 0x8018;
    private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
    private const int OBJID_WINDOW = 0;

    private const int DWMWA_CLOAKED = 14;
    private const uint MONITOR_DEFAULTTONULL = 0;

    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromHours(1);

    private const int SC_MINIMIZE = 0xF020;
    private const int SC_CLOSE = 0xF060;
    private const int SC_RESTORE = 0xF120;

    private const int SIZE_RESTORED = 0;
    private const int SIZE_MINIMIZED = 1;

    private static bool _minimized;
    private static bool? _offScreen;
    private static Window _window;
    private static IntPtr _hwnd;
    private static string _lastState;
    private static DateTime _lastHeartbeat;
    private static DispatcherTimer _checkTimer;
    private static IntPtr _winEventHook;

    // Kept in a field so the garbage collector doesn't free the callback while Windows still calls it.
    private static WinEventDelegate _winEventCallback;

    /// <summary>
    /// Starts logging the window's close, hide, show, minimize, restore, cloak and off-screen changes, and checking its state every few seconds.
    /// </summary>
    public static void Attach(Window window)
    {
        _window = window;
        _hwnd = new WindowInteropHelper(window).Handle;
        var source = HwndSource.FromHwnd(_hwnd);
        source?.AddHook(WndProc);
        Write($"Started {App.MainFileDisplayText}");

        try
        {
            _winEventCallback = OnWinEvent;
            _winEventHook = SetWinEventHook(EVENT_OBJECT_CLOAKED, EVENT_OBJECT_UNCLOAKED, IntPtr.Zero, _winEventCallback, (uint)Process.GetCurrentProcess().Id, 0, WINEVENT_OUTOFCONTEXT);
            if (_winEventHook == IntPtr.Zero)
                Write("Couldn't watch for cloaking");
        }
        catch (Exception ex)
        {
            Write($"Couldn't watch for cloaking ({ex.GetType().Name})");
        }

        _lastHeartbeat = DateTime.UtcNow;
        _checkTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = CheckInterval };
        _checkTimer.Tick += (_, _) => CheckState();
        _checkTimer.Start();
        CheckState();
    }

    /// <summary>
    /// Logs the window's state when it changes, and once an hour regardless so silence in the log means nothing changed rather than that the check stopped.
    /// </summary>
    private static void CheckState()
    {
        try
        {
            var state = DescribeState(out var looksHidden);
            // Compare without the position, so moving the clock by hand doesn't count as a change.
            var positionStart = state.IndexOf(" at ", StringComparison.Ordinal);
            var key = positionStart >= 0 ? state.Substring(0, positionStart) : state;

            if (key != _lastState)
            {
                Write($"{(looksHidden ? "Check: NOT SHOWING" : "Check: showing")} - {state}");
                _lastState = key;
                _lastHeartbeat = DateTime.UtcNow;
            }
            else if (DateTime.UtcNow - _lastHeartbeat >= HeartbeatInterval)
            {
                Write($"Check alive, unchanged - {state}");
                _lastHeartbeat = DateTime.UtcNow;
            }
        }
        catch (Exception ex)
        {
            Write($"Check failed ({ex.GetType().Name}: {ex.Message})");
        }
    }

    /// <summary>
    /// Describes everything that decides whether the clock can be seen, with the window's position last.
    /// </summary>
    private static string DescribeState(out bool looksHidden)
    {
        var visible = IsWindowVisible(_hwnd);
        var minimized = IsIconic(_hwnd);
        var cloaked = GetCloaked();
        var offScreen = IsOffScreen(out var rect);
        var wpfVisibility = _window?.Visibility.ToString() ?? "?";
        var opacity = _window?.Opacity ?? 1;

        looksHidden = !visible || minimized || cloaked != 0 || offScreen || wpfVisibility != nameof(Visibility.Visible) || opacity < 0.05;

        return $"visible={visible} minimized={minimized} cloaked={DescribeCloaked(cloaked)} offScreen={offScreen} wpf={wpfVisibility} opacity={opacity.ToString("0.##", CultureInfo.InvariantCulture)} at ({rect.Left},{rect.Top})-({rect.Right},{rect.Bottom})";
    }

    private static int GetCloaked()
    {
        try
        {
            return DwmGetWindowAttribute(_hwnd, DWMWA_CLOAKED, out var cloaked, sizeof(int)) == 0 ? cloaked : -1;
        }
        catch
        {
            return -1;
        }
    }

    private static string DescribeCloaked(int cloaked) => cloaked switch
    {
        0 => "no",
        -1 => "unknown",
        _ => $"yes(0x{cloaked:X}{((cloaked & 1) != 0 ? " by app" : "")}{((cloaked & 2) != 0 ? " by shell" : "")}{((cloaked & 4) != 0 ? " inherited" : "")})",
    };

    /// <summary>
    /// Tells whether no part of the window is on any monitor.
    /// </summary>
    private static bool IsOffScreen(out RECT rect)
    {
        if (!GetWindowRect(_hwnd, out rect))
            return false;

        return MonitorFromRect(ref rect, MONITOR_DEFAULTTONULL) == IntPtr.Zero;
    }

    private static void OnWinEvent(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint eventThread, uint eventTime)
    {
        if (hwnd != _hwnd || idObject != OBJID_WINDOW)
            return;

        Write($"{(eventType == EVENT_OBJECT_CLOAKED ? "Cloaked" : "Uncloaked")} cloaked={DescribeCloaked(GetCloaked())}");
    }

    /// <summary>
    /// Appends a line with the time, this process and the app in front to a log next to the app.
    /// </summary>
    public static void Write(string message)
    {
        try
        {
            var path = Path.Combine(App.MainFileInfo.DirectoryName, Path.GetFileNameWithoutExtension(App.MainFileInfo.Name) + ".diag.log");

            if (File.Exists(path) && new FileInfo(path).Length > MaxLogSize)
                File.Delete(path);

            var time = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture);
            File.AppendAllText(path, $"{time} [pid {Process.GetCurrentProcess().Id}] {message} | in front: {DescribeForegroundWindow()}\r\n");
        }
        catch
        {
        }
    }

    private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case WM_SYSCOMMAND:
                var command = (int)(wParam.ToInt64() & 0xFFF0);
                if (command == SC_CLOSE)
                    Write($"WM_SYSCOMMAND SC_CLOSE {DescribeSender()}");
                else if (command == SC_MINIMIZE)
                    Write($"WM_SYSCOMMAND SC_MINIMIZE {DescribeSender()}");
                else if (command == SC_RESTORE)
                    Write($"WM_SYSCOMMAND SC_RESTORE {DescribeSender()}");
                break;

            case WM_CLOSE:
                Write($"WM_CLOSE {DescribeSender()}");
                break;

            case WM_SHOWWINDOW:
                Write($"WM_SHOWWINDOW {(wParam != IntPtr.Zero ? "show" : "HIDE")} because {DescribeShowReason((int)lParam.ToInt64())} {DescribeSender()}");
                break;

            case WM_WINDOWPOSCHANGED:
                var flags = (uint)Marshal.ReadInt32(lParam, (2 * IntPtr.Size) + (4 * sizeof(int)));
                if ((flags & SWP_HIDEWINDOW) != 0)
                    Write($"WM_WINDOWPOSCHANGED SWP_HIDEWINDOW {DescribeSender()}");
                if ((flags & SWP_SHOWWINDOW) != 0)
                    Write($"WM_WINDOWPOSCHANGED SWP_SHOWWINDOW {DescribeSender()}");

                var offScreen = IsOffScreen(out var rect);
                if (offScreen != _offScreen)
                {
                    if (offScreen || _offScreen == true)
                        Write($"WM_WINDOWPOSCHANGED {(offScreen ? "moved OFF every screen" : "back on screen")} to ({rect.Left},{rect.Top})-({rect.Right},{rect.Bottom}) {DescribeSender()}");
                    _offScreen = offScreen;
                }
                break;

            case WM_QUERYENDSESSION:
                Write("WM_QUERYENDSESSION");
                break;

            case WM_ENDSESSION:
                Write($"WM_ENDSESSION ending={wParam != IntPtr.Zero}");
                break;

            case WM_SIZE:
                var type = (int)wParam.ToInt64();
                if (type == SIZE_MINIMIZED && !_minimized)
                {
                    _minimized = true;
                    Write("Minimized");
                }
                else if (type == SIZE_RESTORED && _minimized)
                {
                    _minimized = false;
                    Write("Restored");
                }
                break;
        }

        return IntPtr.Zero;
    }

    /// <summary>
    /// Names why WM_SHOWWINDOW arrived: zero means someone called ShowWindow, the rest come from an owner window opening, closing, maximizing or restoring.
    /// </summary>
    private static string DescribeShowReason(int status) => status switch
    {
        0 => "ShowWindow call",
        1 => "SW_PARENTCLOSING (owner minimized)",
        2 => "SW_OTHERZOOM (another window maximized)",
        3 => "SW_PARENTOPENING (owner restored)",
        4 => "SW_OTHERUNZOOM (another window restored)",
        _ => $"status {status}",
    };

    /// <summary>
    /// Tells a message another thread or app sent with SendMessage apart from one posted or sent by the clock itself.
    /// </summary>
    private static string DescribeSender()
    {
        var flags = InSendMessageEx(IntPtr.Zero);
        return flags == ISMEX_NOSEND ? "(posted, or sent by the clock itself)" : $"(sent by another thread or app, flags 0x{flags:X})";
    }

    private static string DescribeForegroundWindow()
    {
        try
        {
            var hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero)
                return "nothing";

            GetWindowThreadProcessId(hwnd, out var processId);
            var className = new StringBuilder(256);
            GetClassName(hwnd, className, className.Capacity);

            string processName;
            try
            {
                using var process = Process.GetProcessById((int)processId);
                processName = process.ProcessName;
            }
            catch
            {
                processName = "?";
            }

            return $"{processName}.exe (pid {processId}, window class {className})";
        }
        catch (Exception ex)
        {
            return $"unknown ({ex.GetType().Name})";
        }
    }

    private const uint ISMEX_NOSEND = 0;

    [DllImport("user32.dll")]
    private static extern uint InSendMessageEx(IntPtr reserved);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder className, int maxCount);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromRect(ref RECT rect, uint flags);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);

    private delegate void WinEventDelegate(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint eventThread, uint eventTime);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr module, WinEventDelegate callback, uint processId, uint threadId, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }
}

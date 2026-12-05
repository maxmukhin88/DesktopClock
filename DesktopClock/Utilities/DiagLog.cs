using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace DesktopClock.Utilities;

/// <summary>
/// Temporary diagnostics for finding out what closes the clock: logs how each close request arrived and which app was in front at the time.
/// </summary>
/// <remarks>
/// Alt+F4 and Close on the taskbar arrive as SC_CLOSE before WM_CLOSE, while another app closing the window usually sends WM_CLOSE alone.
/// A clock that disappears without any entry here, and without a crash log, was ended from outside.
/// </remarks>
public static class DiagLog
{
    private const long MaxLogSize = 1024 * 1024;

    private const int WM_SIZE = 0x0005;
    private const int WM_CLOSE = 0x0010;
    private const int WM_QUERYENDSESSION = 0x0011;
    private const int WM_ENDSESSION = 0x0016;
    private const int WM_SYSCOMMAND = 0x0112;

    private const int SC_MINIMIZE = 0xF020;
    private const int SC_CLOSE = 0xF060;
    private const int SC_RESTORE = 0xF120;

    private const int SIZE_RESTORED = 0;
    private const int SIZE_MINIMIZED = 1;

    private static bool _minimized;

    /// <summary>
    /// Starts logging the window's close, minimize and restore messages.
    /// </summary>
    public static void Attach(Window window)
    {
        var source = HwndSource.FromHwnd(new WindowInteropHelper(window).Handle);
        source?.AddHook(WndProc);
        Write($"Started {App.MainFileDisplayText}");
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
}

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace AgentWake.Core.Launching;

internal static class NativeWindows
{
    private const int SwRestore = 9;
    private const int SwShow = 5;
    private const uint MouseEventLeftDown = 0x0002;
    private const uint MouseEventLeftUp = 0x0004;
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int maxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int command);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extraInfo);

    public static IntPtr FindMainWindow(params string[] processNames)
    {
        foreach (var processName in processNames)
        {
            foreach (var process in Process.GetProcessesByName(processName))
            {
                using (process)
                {
                    if (process.MainWindowHandle != IntPtr.Zero && process.MainWindowTitle.Length > 0)
                    {
                        return process.MainWindowHandle;
                    }

                    var fallback = FindVisibleWindowForProcess(process.Id);
                    if (fallback != IntPtr.Zero)
                    {
                        return fallback;
                    }
                }
            }
        }

        return IntPtr.Zero;
    }

    public static IntPtr FindVisibleWindowForProcess(int processId)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows((window, _) =>
        {
            if (!IsWindowVisible(window) || GetWindowTextLength(window) == 0)
            {
                return true;
            }

            GetWindowThreadProcessId(window, out var owner);
            if (owner != (uint)processId)
            {
                return true;
            }

            found = window;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    public static HashSet<IntPtr> GetVisibleWindowHandles()
    {
        var handles = new HashSet<IntPtr>();
        EnumWindows((window, _) =>
        {
            if (IsWindowVisible(window) && GetWindowTextLength(window) > 0)
            {
                handles.Add(window);
            }

            return true;
        }, IntPtr.Zero);
        return handles;
    }

    public static IntPtr WaitForNewWindow(
        HashSet<IntPtr> before,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var handle in GetVisibleWindowHandles())
            {
                if (before.Contains(handle))
                {
                    continue;
                }

                if (GetWindowTextLength(handle) > 0)
                {
                    return handle;
                }
            }

            Thread.Sleep(100);
        }

        return IntPtr.Zero;
    }

    public static bool IsForeground(IntPtr window)
    {
        return window != IntPtr.Zero && GetForegroundWindow() == window;
    }

    public static bool Activate(IntPtr window)
    {
        if (window == IntPtr.Zero || !IsWindow(window))
        {
            return false;
        }

        if (GetForegroundWindow() == window && !IsIconic(window))
        {
            return true;
        }

        if (IsIconic(window))
        {
            ShowWindow(window, SwRestore);
        }
        else
        {
            ShowWindow(window, SwShow);
        }

        var foreground = GetForegroundWindow();
        var foregroundThread = foreground == IntPtr.Zero
            ? 0
            : GetWindowThreadProcessId(foreground, out _);
        var targetThread = GetWindowThreadProcessId(window, out _);
        var currentThread = GetCurrentThreadId();

        if (foregroundThread != 0)
        {
            AttachThreadInput(currentThread, foregroundThread, true);
        }

        if (targetThread != 0)
        {
            AttachThreadInput(currentThread, targetThread, true);
        }

        try
        {
            BringWindowToTop(window);
            ShowWindow(window, SwRestore);
            SetForegroundWindow(window);
        }
        finally
        {
            if (targetThread != 0)
            {
                AttachThreadInput(currentThread, targetThread, false);
            }

            if (foregroundThread != 0)
            {
                AttachThreadInput(currentThread, foregroundThread, false);
            }
        }

        var deadline = DateTimeOffset.UtcNow.AddSeconds(2);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (GetForegroundWindow() == window)
            {
                return true;
            }

            Thread.Sleep(50);
        }

        return GetForegroundWindow() == window;
    }

    public static void Click(int x, int y)
    {
        SetCursorPos(x, y);
        mouse_event(MouseEventLeftDown, 0, 0, 0, UIntPtr.Zero);
        Thread.Sleep(40);
        mouse_event(MouseEventLeftUp, 0, 0, 0, UIntPtr.Zero);
    }

    public static string GetTitle(IntPtr window)
    {
        var length = GetWindowTextLength(window);
        if (length <= 0)
        {
            return "";
        }

        var builder = new StringBuilder(length + 1);
        GetWindowText(window, builder, builder.Capacity);
        return builder.ToString();
    }
}

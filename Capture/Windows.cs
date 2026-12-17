using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace DeskCast.Capture;

/// <summary>A top-level window that can be followed.</summary>
public sealed record WindowInfo(IntPtr Handle, string Title, string Process)
{
    public string Label => string.IsNullOrEmpty(Process) ? Title : $"{Title}  ·  {Process}";
}

/// <summary>
///     Lists the windows Alt+Tab would show and tells where a window's content is on screen. Window mode
///     captures that part of the screen, so whatever covers the window covers it on the wall too.
/// </summary>
public static class WindowFinder
{
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc proc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] private static extern int GetWindowTextLength(IntPtr h);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr h, out Rect r);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr h, ref Point p);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr h, int idx);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int val, int size);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int L, T, R, B;
    }

    private const int GwlExStyle = -20;
    private const long WsExToolWindow = 0x00000080;
    private const uint GwOwner = 4;
    private const int DwmwaCloaked = 14;

    public static List<WindowInfo> List(IntPtr exclude)
    {
        var list = new List<WindowInfo>();
        var self = Environment.ProcessId;
        EnumWindows((h, _) =>
        {
            if (h == exclude || !IsWindowVisible(h) || GetWindowTextLength(h) == 0) return true;
            if (GetWindow(h, GwOwner) != IntPtr.Zero) return true;
            if (((long)GetWindowLongPtr(h, GwlExStyle) & WsExToolWindow) != 0) return true;
            if (DwmGetWindowAttribute(h, DwmwaCloaked, out var cloaked, sizeof(int)) == 0 && cloaked != 0) return true;

            var sb = new StringBuilder(256);
            GetWindowTextW(h, sb, sb.Capacity);
            var title = sb.ToString().Trim();
            if (title.Length == 0) return true;

            GetWindowThreadProcessId(h, out var pid);
            if (pid == self) return true;
            var proc = "";
            try { proc = System.Diagnostics.Process.GetProcessById((int)pid).ProcessName; }
            catch (Exception) { /* gone or not ours to ask */ }
            if (proc is "TextInputHost" or "ApplicationFrameHost" && title is "Microsoft Text Input Application") return true;

            list.Add(new WindowInfo(h, title, proc));
            return true;
        }, IntPtr.Zero);
        return list.OrderBy(w => w.Process, StringComparer.OrdinalIgnoreCase)
            .ThenBy(w => w.Title, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Find a window again by title (exact, then same process with a title that starts the same).</summary>
    public static IntPtr Find(string title, string process, IntPtr exclude)
    {
        if (string.IsNullOrWhiteSpace(title)) return IntPtr.Zero;
        var all = List(exclude);
        var hit = all.FirstOrDefault(w => w.Title == title)
                  ?? all.FirstOrDefault(w => w.Process == process && process.Length > 0);
        return hit?.Handle ?? IntPtr.Zero;
    }

    /// <summary>Screen rectangle of the window's content (physical pixels); null while it is gone or minimised.</summary>
    public static Rectangle? ClientArea(IntPtr h)
    {
        if (h == IntPtr.Zero || !IsWindow(h) || !IsWindowVisible(h) || IsIconic(h)) return null;
        if (!GetClientRect(h, out var r) || r.R < 2 || r.B < 2) return null;
        var p = new Point(0, 0);
        if (!ClientToScreen(h, ref p)) return null;
        return new Rectangle(p.X, p.Y, r.R, r.B);
    }
}

/// <summary>
///     Sleeps to an absolute deadline with a high-resolution waitable timer (Windows 10 1803+), so frame pacing is
///     accurate to about half a millisecond without spinning. Falls back to <see cref="Thread.Sleep(int)" />.
/// </summary>
public sealed class FrameClock : IDisposable
{
    private const uint CreateWaitableTimerHighResolution = 0x00000002;
    private const uint TimerAllAccess = 0x1F0003;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWaitableTimerExW(IntPtr attributes, string? name, uint flags, uint access);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetWaitableTimer(IntPtr timer, ref long dueTime, int period, IntPtr completion, IntPtr arg, bool resume);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr handle, uint ms);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    private readonly IntPtr _timer = CreateWaitableTimerExW(IntPtr.Zero, null, CreateWaitableTimerHighResolution, TimerAllAccess);
    private readonly Stopwatch _sw = Stopwatch.StartNew();
    private WaitHandle[]? _waits;
    private CancellationToken _waitsFor;

    public double NowMs => _sw.Elapsed.TotalMilliseconds;

    /// <summary>Sleep until <paramref name="deadlineMs" /> on <see cref="NowMs" />, or until cancelled.</summary>
    public void SleepUntil(double deadlineMs, CancellationToken ct)
    {
        var wait = deadlineMs - NowMs;
        if (wait <= 0.2 || ct.IsCancellationRequested) return;
        if (_timer != IntPtr.Zero)
        {
            var due = -(long)(wait * 10_000); // relative, 100 ns units
            if (SetWaitableTimer(_timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false))
            {
                if (_waits == null || _waitsFor != ct)
                {
                    _waits = [ct.WaitHandle, new TimerHandle(_timer)];
                    _waitsFor = ct;
                }

                WaitHandle.WaitAny(_waits);
                return;
            }
        }

        ct.WaitHandle.WaitOne(TimeSpan.FromMilliseconds(wait));
    }

    public void Dispose()
    {
        if (_timer != IntPtr.Zero) CloseHandle(_timer);
    }

    private sealed class TimerHandle : WaitHandle
    {
        public TimerHandle(IntPtr h)
        {
            SafeWaitHandle = new Microsoft.Win32.SafeHandles.SafeWaitHandle(h, ownsHandle: false);
        }
    }
}

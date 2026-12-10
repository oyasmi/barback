using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Interop;
using Barback.Storage;
using Forms = System.Windows.Forms;
namespace Barback.App;

public static class WindowPlacement
{
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeWindowPlacement
    {
        public int Length, Flags, ShowCmd;
        public Point MinPosition, MaxPosition;
        public Rect NormalPosition;
    }
    private sealed record Placement(int X, int Y, int Width, int Height, string Monitor, uint Dpi = 96, bool Maximized = false);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(nint window, ref NativeWindowPlacement placement);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")] private static extern nint MonitorFromRect(ref Rect rect, uint flags);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(nint monitor, int dpiType, out uint dpiX, out uint dpiY);

    private static double MonitorDpiScale(System.Drawing.Rectangle work, nint fallbackWindow)
    {
        try
        {
            var rect = new Rect { Left = work.Left, Top = work.Top, Right = work.Right, Bottom = work.Bottom };
            var monitor = MonitorFromRect(ref rect, 2 /* MONITOR_DEFAULTTONEAREST */);
            if (monitor != 0 && GetDpiForMonitor(monitor, 0 /* MDT_EFFECTIVE_DPI */, out var dpiX, out _) == 0 && dpiX >= 96)
                return dpiX / 96d;
        }
        catch { }
        return Math.Max(96u, fallbackWindow != 0 ? GetDpiForWindow(fallbackWindow) : 96u) / 96d;
    }

    public static async Task RestoreAsync(Window window, SqliteStore store)
    {
        var saved = await store.GetSettingAsync("window_placement"); if (saved is null) return;
        Placement? p; try { p = JsonSerializer.Deserialize<Placement>(saved); } catch (JsonException) { return; }
        if (p is null) return;
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == 0) return;
        var screen = Forms.Screen.AllScreens.FirstOrDefault(s => s.DeviceName == p.Monitor)
            ?? Forms.Screen.FromRectangle(new System.Drawing.Rectangle(p.X, p.Y, Math.Max(1, p.Width), Math.Max(1, p.Height)));
        var work = screen.WorkingArea;
        double targetDpi = MonitorDpiScale(work, handle);
        double sourceDpi = p.Dpi >= 96 ? p.Dpi / 96d : targetDpi;
        double scale = targetDpi / sourceDpi;
        window.MinWidth = Math.Min(800, work.Width / targetDpi); window.MinHeight = Math.Min(560, work.Height / targetDpi);
        int scaledWidth = (int)Math.Round(p.Width * scale), scaledHeight = (int)Math.Round(p.Height * scale);
        var width = Math.Clamp(scaledWidth, Math.Min((int)(800 * targetDpi), work.Width), work.Width);
        var height = Math.Clamp(scaledHeight, Math.Min((int)(560 * targetDpi), work.Height), work.Height);
        var x = Math.Clamp(p.X, work.Left, Math.Max(work.Left, work.Right - width));
        var y = Math.Clamp(p.Y, work.Top, Math.Max(work.Top, work.Bottom - height));
        SetWindowPos(handle, 0, x, y, width, height, 0x14);
        if (p.Maximized) window.WindowState = WindowState.Maximized;
    }

    /// <summary>Brings a previously hidden window back inside currently attached monitors (e.g. after undocking a laptop).</summary>
    public static void EnsureOnScreen(Window window)
    {
        if (window.WindowState == WindowState.Maximized) return;
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == 0 || !GetWindowRect(handle, out var rect)) return;
        var bounds = new System.Drawing.Rectangle(rect.Left, rect.Top, Math.Max(1, rect.Right - rect.Left), Math.Max(1, rect.Bottom - rect.Top));
        if (Forms.Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(bounds))) return;
        var work = Forms.Screen.FromRectangle(bounds).WorkingArea;
        int width = Math.Min(bounds.Width, work.Width), height = Math.Min(bounds.Height, work.Height);
        int x = Math.Clamp(bounds.Left, work.Left, Math.Max(work.Left, work.Right - width));
        int y = Math.Clamp(bounds.Top, work.Top, Math.Max(work.Top, work.Bottom - height));
        SetWindowPos(handle, 0, x, y, width, height, 0x14);
    }

    public static Task SaveAsync(Window window, SqliteStore store)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == 0) return Task.CompletedTask;
        bool maximized = window.WindowState == WindowState.Maximized;
        Rect rect;
        if (maximized)
        {
            var wp = new NativeWindowPlacement { Length = Marshal.SizeOf<NativeWindowPlacement>() };
            if (!GetWindowPlacement(handle, ref wp)) return Task.CompletedTask;
            rect = wp.NormalPosition;
        }
        else if (window.WindowState == WindowState.Normal)
        {
            if (!GetWindowRect(handle, out rect)) return Task.CompletedTask;
        }
        else return Task.CompletedTask;
        uint dpi = Math.Max(96u, GetDpiForWindow(handle));
        return store.SetSettingAsync("window_placement", JsonSerializer.Serialize(new Placement(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top, Forms.Screen.FromHandle(handle).DeviceName, dpi, maximized)));
    }
}

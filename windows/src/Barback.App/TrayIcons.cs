using System.Runtime.InteropServices;
using Microsoft.Win32;
using D = System.Drawing;
using Forms = System.Windows.Forms;

namespace Barback.App;

public enum TrayState { Normal, Busy, Attention }

/// <summary>
/// The brand icon with a small status dot. The tray used to swap in the system Warning / Information icons, which replaced the
/// app's identity with a large generic glyph; a badge keeps the icon recognisable and still reads at a glance. The dot gets a
/// ring in the taskbar's own colour so it stays separate from the icon on light and dark taskbars alike.
/// </summary>
internal sealed class TrayIcons : IDisposable
{
    private readonly D.Icon brand;
    private D.Icon? normal, busy, attention;
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);
    [DllImport("user32.dll")] private static extern int GetSystemMetricsForDpi(int index, uint dpi);
    [DllImport("user32.dll")] private static extern uint GetDpiForSystem();

    public TrayIcons(D.Icon brand) { this.brand = brand; Rebuild(); }

    public D.Icon For(TrayState state) => state switch { TrayState.Attention => attention!, TrayState.Busy => busy!, _ => normal ?? brand };

    /// <summary>Builds replacement icons first and returns the previous instances so callers can swap NotifyIcon.Icon before disposing them.</summary>
    public IDisposable[] Rebuild()
    {
        var previous = new List<IDisposable>(3);
        if (normal is not null) previous.Add(normal);
        if (busy is not null) previous.Add(busy);
        if (attention is not null) previous.Add(attention);
        var size = SmallIconSize();
        var highContrast = SystemParameters.HighContrast;
        var ring = highContrast ? D.SystemColors.Window : TaskbarIsLight() ? D.Color.FromArgb(243, 243, 243) : D.Color.FromArgb(32, 32, 32);
        var nextNormal = new D.Icon(brand, size);
        var nextBusy = Badge(size, highContrast ? D.SystemColors.Highlight : D.Color.FromArgb(0xE5, 0xA4, 0x3B), ring);
        var nextAttention = Badge(size, highContrast ? D.SystemColors.HotTrack : D.Color.FromArgb(0xD2, 0x41, 0x3D), ring);
        normal = nextNormal; busy = nextBusy; attention = nextAttention;
        return [.. previous];
    }

    private static D.Size SmallIconSize()
    {
        try
        {
            uint dpi = Math.Max(96u, GetDpiForSystem());
            int w = GetSystemMetricsForDpi(49 /* SM_CXSMICON */, dpi);
            int h = GetSystemMetricsForDpi(50 /* SM_CYSMICON */, dpi);
            if (w > 0 && h > 0) return new D.Size(w, h);
        }
        catch { }
        return Forms.SystemInformation.SmallIconSize;
    }

    private static bool TaskbarIsLight()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("SystemUsesLightTheme") is int value && value != 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return false; }
    }

    private D.Icon Badge(D.Size size, D.Color dot, D.Color ring)
    {
        using var bitmap = new D.Bitmap(size.Width, size.Height, D.Imaging.PixelFormat.Format32bppArgb);
        using (var graphics = D.Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = D.Drawing2D.SmoothingMode.AntiAlias;
            graphics.PixelOffsetMode = D.Drawing2D.PixelOffsetMode.HighQuality;
            graphics.InterpolationMode = D.Drawing2D.InterpolationMode.HighQualityBicubic;
            using (var source = new D.Icon(brand, size)) graphics.DrawIcon(source, new D.Rectangle(D.Point.Empty, size));
            float diameter = size.Width * 0.5f;
            var area = new D.RectangleF(size.Width - diameter, size.Height - diameter, diameter, diameter);
            using (var ringBrush = new D.SolidBrush(ring)) graphics.FillEllipse(ringBrush, area);
            float inset = Math.Max(1.5f, diameter * 0.16f); area.Inflate(-inset, -inset);
            using (var dotBrush = new D.SolidBrush(dot)) graphics.FillEllipse(dotBrush, area);
        }
        var handle = bitmap.GetHicon();
        try { using var temporary = D.Icon.FromHandle(handle); return (D.Icon)temporary.Clone(); } // Clone copies the handle
        finally { DestroyIcon(handle); }
    }

    public void Dispose() { normal?.Dispose(); busy?.Dispose(); attention?.Dispose(); }
}

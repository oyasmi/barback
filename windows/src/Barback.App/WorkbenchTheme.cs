using System.ComponentModel;
using System.Windows.Interop;
using System.Windows.Media;
using Barback.Windows;
using Microsoft.Win32;
using D = System.Drawing;
using Forms = System.Windows.Forms;

namespace Barback.App;

public static class WorkbenchTheme
{
    public static event Action? Changed;

    private static string preference = "System";
    private static int applyQueued;
    private static bool? lastTaskbarLight;
    private static bool? lastHighContrast;
    private static bool? lastDark;

    public static string Preference => preference;
    public static bool IsHighContrast => SystemParameters.HighContrast;
    public static bool SystemUsesDarkApps => !ReadPersonalizeFlag("AppsUseLightTheme", true);
    public static bool IsDark => preference == "Dark" || (preference == "System" && SystemUsesDarkApps);

    public static void Initialize()
    {
        SystemEvents.UserPreferenceChanged += PreferenceChanged;
        SystemParameters.StaticPropertyChanged += SystemChanged;
        Apply();
    }

    public static void Set(string value)
    {
        preference = value is "Light" or "Dark" or "System" ? value : "System";
        Apply();
    }

    public static void Dispose()
    {
        SystemEvents.UserPreferenceChanged -= PreferenceChanged;
        SystemParameters.StaticPropertyChanged -= SystemChanged;
    }

    /// <summary>
    /// Ensures a WPF window's native Win32 title bar tracks Barback's active dark/light mode
    /// from its first paint (including when the user overrides the Windows system theme).
    /// </summary>
    public static void TrackWindow(Window window)
    {
        ApplyWindowFrame(window);
        window.SourceInitialized += (_, _) => ApplyWindowFrame(window);
    }

    public static void ApplyWindowFrame(Window window)
    {
        if (SystemParameters.HighContrast) return;
        var handle = new WindowInteropHelper(window).Handle;
        if (handle != 0) Native.SetWindowDarkTitleBar(handle, IsDark);
    }

    /// <summary>
    /// Themes a WinForms tray context menu to match Barback's active palette so dark mode never
    /// pops a bright white menu; falls back to the native system renderer in High Contrast.
    /// </summary>
    public static void ApplyTrayMenuTheme(Forms.ContextMenuStrip menu)
    {
        if (SystemParameters.HighContrast)
        {
            menu.RenderMode = Forms.ToolStripRenderMode.System;
            menu.BackColor = D.SystemColors.Menu;
            menu.ForeColor = D.SystemColors.MenuText;
            return;
        }
        bool dark = IsDark;
        var bg = dark ? D.Color.FromArgb(0x25, 0x28, 0x30) : D.Color.FromArgb(0xFF, 0xFF, 0xFF);
        var fg = dark ? D.Color.FromArgb(0xEC, 0xEE, 0xF2) : D.Color.FromArgb(0x1C, 0x1F, 0x24);
        var hover = dark ? D.Color.FromArgb(0x2B, 0x2E, 0x37) : D.Color.FromArgb(0xEE, 0xF1, 0xF6);
        var border = dark ? D.Color.FromArgb(0x38, 0x3C, 0x48) : D.Color.FromArgb(0xD9, 0xDE, 0xE7);
        var sep = dark ? D.Color.FromArgb(0x2E, 0x31, 0x3B) : D.Color.FromArgb(0xE5, 0xE8, 0xEE);

        menu.BackColor = bg;
        menu.ForeColor = fg;
        foreach (Forms.ToolStripItem item in menu.Items) item.ForeColor = fg;
        menu.Renderer = new ThemedToolStripRenderer(bg, hover, border, sep, fg);
    }

    private static void PreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is not (UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle or UserPreferenceCategory.Accessibility)) return;
        ScheduleApply();
    }

    private static void SystemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(SystemParameters.HighContrast) or nameof(SystemParameters.WindowGlassColor) or nameof(SystemParameters.WindowGlassBrush))) return;
        ScheduleApply();
    }

    private static void ScheduleApply()
    {
        if (Interlocked.Exchange(ref applyQueued, 1) != 0) return;
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted) { Interlocked.Exchange(ref applyQueued, 0); return; }
        dispatcher.BeginInvoke(() => { Interlocked.Exchange(ref applyQueued, 0); Apply(); });
    }

    private static bool ReadPersonalizeFlag(string valueName, bool defaultValue)
    {
        try
        {
            using var settings = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return settings?.GetValue(valueName) is int value ? value != 0 : defaultValue;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return defaultValue; }
    }

    private static void Apply()
    {
        if (Application.Current is not { } application) return;
        bool highContrast = SystemParameters.HighContrast;
        bool taskbarLight = ReadPersonalizeFlag("SystemUsesLightTheme", false);
        bool dark = IsDark;
        bool anyChanged = lastTaskbarLight != taskbarLight || lastHighContrast != highContrast || lastDark != dark;
        lastTaskbarLight = taskbarLight; lastHighContrast = highContrast; lastDark = dark;

        // Official Fluent API is experimental; this application pins its WPF SDK.
#pragma warning disable WPF0001
        var mode = preference == "System" ? ThemeMode.System : dark ? ThemeMode.Dark : ThemeMode.Light;
        if (application.ThemeMode != mode) { application.ThemeMode = mode; anyChanged = true; }
#pragma warning restore WPF0001

        // Barback Palette v2 (docs/appearance-theme-spec.md §6.1) — WCAG 2.1 AA verified,
        // dark surfaces strictly follow Elevation = Lighter (Log < Shell < Surface < Detail < Hover/Elevated).
        var names = new[]
        {
            "ShellBrush", "SurfaceBrush", "DetailBrush", "ElevatedBrush", "HoverBrush", "LogSurfaceBrush",
            "PrimaryTextBrush", "SecondaryTextBrush", "TertiaryTextBrush",
            "LineBrush", "SubtleBorderBrush",
            "AccentBrush", "AccentHoverBrush", "AccentForegroundBrush",
            "SelectedBrush", "SelectedForegroundBrush", "SelectedSecondaryBrush",
            "SuccessBrush", "SuccessSoftBrush", "ExecutingBrush",
            "WarningBrush", "NoticeBrush", "WarningBorderBrush",
            "DangerBrush", "DangerHoverBrush", "DangerFillBrush", "DangerFillHoverBrush", "DangerForegroundBrush",
            "ErrorSurfaceBrush", "DangerBorderBrush"
        };

        var light = new[]
        {
            "#F3F4F6", "#FFFFFF", "#F8F9FB", "#FFFFFF", "#EEF1F6", "#FAFBFD",
            "#1C1F24", "#575E6B", "#69707E",
            "#E5E8EE", "#D9DEE7",
            "#0B66C3", "#0954A5", "#FFFFFF",
            "#E8F2FC", "#1C1F24", "#575E6B",
            "#157347", "#ECFDF3", "#0B66C3",
            "#9A5B04", "#FEF7E6", "#F5D693",
            "#C22E2A", "#A62420", "#C22E2A", "#A62420", "#FFFFFF",
            "#FDF2F2", "#F3C2C0"
        };

        var night = new[]
        {
            "#18191D", "#1F2127", "#252830", "#2B2E37", "#2B2E37", "#16181D",
            "#ECEEF2", "#A4ABB8", "#868E9E",
            "#2E313B", "#383C48",
            "#5EB0FF", "#78BEFF", "#0E1722",
            "#21364D", "#ECEEF2", "#C5CCD9",
            "#4ADE97", "#183026", "#60B5FF",
            "#F5BA54", "#33291A", "#5E4826",
            "#FF7B78", "#FF9693", "#C43632", "#D2413D", "#FFFFFF",
            "#382124", "#66363B"
        };

        for (int i = 0; i < names.Length; i++)
        {
            Color color;
            if (highContrast)
            {
                color = names[i] switch
                {
                    "AccentBrush" or "AccentHoverBrush" or "SelectedBrush" or "ExecutingBrush" => SystemColors.HighlightColor,
                    "AccentForegroundBrush" or "SelectedForegroundBrush" or "SelectedSecondaryBrush" or "DangerForegroundBrush" => SystemColors.HighlightTextColor,
                    "DangerBrush" or "DangerHoverBrush" or "DangerFillBrush" or "DangerFillHoverBrush" or "DangerBorderBrush" => SystemColors.HotTrackColor,
                    "PrimaryTextBrush" or "SecondaryTextBrush" or "TertiaryTextBrush" or "LineBrush" or "SubtleBorderBrush" or "SuccessBrush" or "WarningBrush" or "WarningBorderBrush" => SystemColors.WindowTextColor,
                    _ => SystemColors.WindowColor
                };
            }
            else
            {
                color = (Color)ColorConverter.ConvertFromString((dark ? night : light)[i]);
            }

            if (application.Resources[names[i]] is SolidColorBrush existing && existing.Color == color) continue;
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            application.Resources[names[i]] = brush;
            anyChanged = true;
        }

        if (!highContrast)
        {
            foreach (Window window in application.Windows) ApplyWindowFrame(window);
        }

        if (anyChanged) Changed?.Invoke();
    }

    private sealed class ThemedColorTable(D.Color bg, D.Color hover, D.Color border, D.Color sep) : Forms.ProfessionalColorTable
    {
        public override D.Color ToolStripDropDownBackground => bg;
        public override D.Color ImageMarginGradientBegin => bg;
        public override D.Color ImageMarginGradientMiddle => bg;
        public override D.Color ImageMarginGradientEnd => bg;
        public override D.Color MenuBorder => border;
        public override D.Color MenuItemBorder => hover;
        public override D.Color MenuItemSelected => hover;
        public override D.Color MenuItemSelectedGradientBegin => hover;
        public override D.Color MenuItemSelectedGradientEnd => hover;
        public override D.Color SeparatorDark => sep;
        public override D.Color SeparatorLight => sep;
    }

    private sealed class ThemedToolStripRenderer(D.Color bg, D.Color hover, D.Color border, D.Color sep, D.Color fg)
        : Forms.ToolStripProfessionalRenderer(new ThemedColorTable(bg, hover, border, sep))
    {
        protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = fg;
            base.OnRenderItemText(e);
        }
    }
}

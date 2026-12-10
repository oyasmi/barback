using System.ComponentModel;
using System.Windows.Media;
using Microsoft.Win32;

namespace Barback.App;

public static class WorkbenchTheme
{
    public static event Action? Changed;
    private static string preference = "System";
    private static int applyQueued;
    private static bool? lastTaskbarLight;
    private static bool? lastHighContrast;
    public static void Initialize()
    {
        SystemEvents.UserPreferenceChanged += PreferenceChanged;
        SystemParameters.StaticPropertyChanged += SystemChanged;
        Apply();
    }
    public static void Set(string value) { preference = value; Apply(); }
    public static void Dispose()
    {
        SystemEvents.UserPreferenceChanged -= PreferenceChanged;
        SystemParameters.StaticPropertyChanged -= SystemChanged;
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
        bool dark = preference == "Dark" || (preference == "System" && !ReadPersonalizeFlag("AppsUseLightTheme", true));
        bool anyChanged = lastTaskbarLight != taskbarLight || lastHighContrast != highContrast;
        lastTaskbarLight = taskbarLight; lastHighContrast = highContrast;
        // Official Fluent API is experimental; this application pins its WPF SDK.
#pragma warning disable WPF0001
        var mode = preference == "System" ? ThemeMode.System : dark ? ThemeMode.Dark : ThemeMode.Light;
        if (application.ThemeMode != mode) { application.ThemeMode = mode; anyChanged = true; }
#pragma warning restore WPF0001
        var light = new[] { "#F3F4F7", "#FFFFFF", "#F8F9FB", "#25282E", "#656B77", "#E7E9EE", "#0067B8", "#005A9E", "#FFFFFF", "#EAF3FC", "#16794D", "#996718", "#B63C36", "#992D28", "#FFF8E8", "#FFF2EF" };
        var night = new[] { "#202126", "#28292F", "#23242A", "#F2F2F5", "#B2B5BF", "#3B3D45", "#77BFFF", "#5CAEFF", "#102638", "#273D51", "#79D4A3", "#E9C17D", "#FF9C95", "#F07A73", "#40372A", "#422F30" };
        var names = new[] { "ShellBrush", "SurfaceBrush", "DetailBrush", "PrimaryTextBrush", "SecondaryTextBrush", "LineBrush", "AccentBrush", "AccentHoverBrush", "AccentForegroundBrush", "SelectedBrush", "SuccessBrush", "WarningBrush", "DangerBrush", "DangerHoverBrush", "NoticeBrush", "ErrorSurfaceBrush" };
        for (int i = 0; i < names.Length; i++)
        {
            Color color;
            if (highContrast)
                color = names[i] switch
                {
                    "AccentBrush" or "AccentHoverBrush" or "SelectedBrush" => SystemColors.HighlightColor,
                    "AccentForegroundBrush" => SystemColors.HighlightTextColor,
                    "DangerBrush" or "DangerHoverBrush" => SystemColors.HotTrackColor,
                    "PrimaryTextBrush" or "SecondaryTextBrush" or "LineBrush" or "SuccessBrush" or "WarningBrush" => SystemColors.WindowTextColor,
                    _ => SystemColors.WindowColor
                };
            else color = (Color)ColorConverter.ConvertFromString((dark ? night : light)[i]);
            if (application.Resources[names[i]] is SolidColorBrush existing && existing.Color == color) continue;
            var brush = new SolidColorBrush(color); brush.Freeze(); application.Resources[names[i]] = brush;
            anyChanged = true;
        }
        if (anyChanged) Changed?.Invoke();
    }
}

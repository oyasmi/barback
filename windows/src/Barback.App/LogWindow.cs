namespace Barback.App;

public sealed class LogWindow : Window
{
    public LogWindow(string directory, int encoding, bool isLive = true)
    {
        Title = Text.Get("Output"); Width = 900; Height = 600; MinWidth = 480; MinHeight = 360;
        FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI"); FontSize = 14;
        SetResourceReference(BackgroundProperty, "DetailBrush"); SetResourceReference(ForegroundProperty, "PrimaryTextBrush");
        WorkbenchTheme.TrackWindow(this);
        var view = new LogView(directory, encoding, isLive) { Margin = new(20) }; Content = view;
        StateChanged += (_, _) => view.SetHostMinimized(WindowState == WindowState.Minimized);
        Closed += (_, _) => view.Dispose();
    }
}

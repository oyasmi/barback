using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using Barback.Core;
using Barback.Storage;
using Barback.Windows;
namespace Barback.App;

public sealed class EnvironmentWindow : Window
{
    private readonly TextBox draft = new() { AcceptsReturn = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new(16, 12, 16, 12) };
    private readonly StackPanel secretPanel = new() { Margin = new(16, 4, 16, 4) };
    private readonly List<(WrapPanel Row, TextBox Key, PasswordBox Value, CheckBox Remove)> secretRows = [];
    private readonly HashSet<PasswordBox> unresolvedSecrets = [];
    private readonly TextBlock error = new() { Margin = new(16, 4, 16, 8), TextWrapping = TextWrapping.Wrap };
    private readonly SqliteStore store;
    private readonly WindowsProcessHost host;
    private string baseline = "";
    private bool loaded, busy, allowClose;
    public EnvironmentWindow(SqliteStore store, WindowsProcessHost host)
    {
        this.store = store; this.host = host; Title = Text.Get("Environment"); Width = 720; Height = 620; MinWidth = 520; MinHeight = 420; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI"); FontSize = 14;
        SetResourceReference(BackgroundProperty, "SurfaceBrush"); SetResourceReference(ForegroundProperty, "PrimaryTextBrush");
        WorkbenchTheme.TrackWindow(this);
        draft.Style = (Style)FindResource("WorkbenchInput");
        var root = new DockPanel(); Content = root;
        var controls = new WrapPanel { Margin = new(16, 8, 16, 16), HorizontalAlignment = HorizontalAlignment.Right }; DockPanel.SetDock(controls, Dock.Bottom); root.Children.Add(controls);
        var addSecret = MainWindow.Button("AddSecret", () => { Secret(new("", "", true)); return Task.CompletedTask; });
        var close = MainWindow.Button("Cancel", () => { Close(); return Task.CompletedTask; });
        var save = MainWindow.Button("Save", SaveAsync); save.Style = (Style)FindResource("AccentButton");
        controls.Children.Add(addSecret); controls.Children.Add(close); controls.Children.Add(save);
        error.SetValue(System.Windows.Automation.AutomationProperties.LiveSettingProperty, System.Windows.Automation.AutomationLiveSetting.Polite);
        DockPanel.SetDock(error, Dock.Bottom); root.Children.Add(error);
        var secretScroll = new ScrollViewer { Content = secretPanel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, MaxHeight = 200 };
        DockPanel.SetDock(secretScroll, Dock.Bottom); root.Children.Add(secretScroll);
        var hint = new TextBlock { Text = Text.Get("EnvironmentSyntax"), Style = (Style)FindResource("Caption"), Margin = new(16, 16, 16, 0) };
        DockPanel.SetDock(hint, Dock.Top); root.Children.Add(hint);
        root.Children.Add(draft);
        draft.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, Text.Get("Environment"));
        Loaded += async (_, _) => await MainWindow.RunGuardedAsync(async () =>
        {
            // Undecryptable values come back as NeedsInput placeholders, so the window always opens and can repair them.
            var entries = await ApplicationEnvironment.LoadAsync(store, new DpapiProtector());
            draft.Text = string.Join("\n", entries.Where(e => !e.Sensitive).Select(e => e.Remove ? "-" + e.Key : e.Key + "=" + e.Value));
            foreach (var e in entries.Where(e => e.Sensitive)) Secret(e);
            if (entries.Any(e => e.NeedsInput)) error.Text = Text.Get("ApplicationEnvironmentNeedsInput");
            loaded = true; baseline = Fingerprint();
        });
        Closing += OnClosing;
    }
    private void Secret(EnvironmentEntry entry)
    {
        var row = new WrapPanel { Margin = new(0, 4, 0, 4) };
        var key = new TextBox { Text = entry.Key, Width = 180, Style = (Style)FindResource("WorkbenchInput") };
        var password = new PasswordBox { Password = entry.Value ?? "", Width = 220, Margin = new(8, 0, 8, 0), Padding = new(8, 6, 8, 6) };
        var remove = new CheckBox { Content = Text.Get("RemoveVariable"), IsChecked = entry.Remove, VerticalAlignment = VerticalAlignment.Center };
        var hint = new TextBlock { Text = Text.Get("NeedsReentry"), VerticalAlignment = VerticalAlignment.Center, Margin = new(8, 0, 8, 0) };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
        var delete = new Button { Content = Text.Get("RemoveRow"), Style = (Style)FindResource("WorkbenchButton"), Margin = new(8, 0, 0, 0) };
        key.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, Text.Get("VariableName"));
        password.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, Text.Get("Secrets"));
        row.Children.Add(key); row.Children.Add(password); row.Children.Add(remove); row.Children.Add(hint); row.Children.Add(delete);
        secretPanel.Children.Add(row); secretRows.Add((row, key, password, remove));
        if (entry.NeedsInput) unresolvedSecrets.Add(password); else hint.Visibility = Visibility.Collapsed;
        password.PasswordChanged += (_, _) => { unresolvedSecrets.Remove(password); hint.Visibility = Visibility.Collapsed; };
        delete.Click += (_, _) =>
        {
            secretPanel.Children.Remove(row); unresolvedSecrets.Remove(password);
            secretRows.RemoveAll(r => r.Row == row);
        };
    }
    private string Fingerprint()
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Feed(string value) { var bytes = Encoding.UTF8.GetBytes(value); hash.AppendData(BitConverter.GetBytes(bytes.Length)); hash.AppendData(bytes); }
        Feed(draft.Text);
        foreach (var r in secretRows)
        {
            Feed(r.Key.Text); Feed(r.Value.Password);
            Feed(r.Remove.IsChecked == true ? "1" : "0");
            Feed(unresolvedSecrets.Contains(r.Value) ? "1" : "0");
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
    private async Task SaveAsync()
    {
        if (busy || !loaded) return; busy = true;
        try
        {
            var parsed = EnvironmentDraft.Parse(draft.Text); if (parsed.Errors.Length > 0) throw new ArgumentException(string.Join("\n", parsed.Errors.Select(e => Text.Format("EnvironmentError", e.Line ?? 0, e.Message))));
            var secrets = secretRows.Where(r => r.Key.Text.Length > 0)
                .Select(r => new EnvironmentEntry(r.Key.Text, r.Value.Password, true, r.Remove.IsChecked == true, unresolvedSecrets.Contains(r.Value) && r.Remove.IsChecked != true));
            var entries = parsed.Entries.Concat(secrets).ToArray();
            var check = ConfigurationValidator.Validate(new() { Name = "application environment", Enabled = false, Launch = new() { Environment = entries } }, false); if (check.Count > 0) throw new ArgumentException(string.Join("\n", check.Select(e => e.Message)));
            await ApplicationEnvironment.SaveAsync(store, new DpapiProtector(), entries);
            host.SetApplicationEnvironment(entries.Select(e => e.NeedsInput ? e with { Value = null } : e).ToArray());
            baseline = Fingerprint(); error.Text = entries.Any(e => e.NeedsInput) ? Text.Get("ApplicationEnvironmentNeedsInput") : Text.Get("Pending");
        }
        catch (Exception ex) { error.Text = ex.Message; }
        finally { busy = false; }
    }
    public async Task<bool> RequestCloseAsync()
    {
        if (allowClose) return true;
        if (!loaded || Fingerprint() == baseline) { allowClose = true; Close(); return true; }
        if (busy) return false;
        var answer = Dialog.SaveChanges(this);
        if (answer is null) return false;
        if (answer == true) { await SaveAsync(); if (Fingerprint() != baseline) return false; }
        allowClose = true;
        Close();
        return true;
    }
    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (allowClose || !loaded || Fingerprint() == baseline) return; e.Cancel = true; if (busy) return;
        var answer = Dialog.SaveChanges(this);
        if (answer is null) return; if (answer == true) { await SaveAsync(); if (Fingerprint() != baseline) return; }
        allowClose = true;
        // Defer Close() out of the active OnClosing frame so synchronous "Discard" is not swallowed by WPF.
        _ = Dispatcher.BeginInvoke(() => Close());
    }
}

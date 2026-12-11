using Barback.Core;
using Barback.Storage;
using Microsoft.Win32;
namespace Barback.App;
/// <summary>Explicit recovery preserves the source database and imports configuration only, disabled.</summary>
public sealed class RecoveryWindow : Window
{
    private readonly string root;
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 12) };
    private readonly TextBox source = new() { Margin = new(0, 0, 0, 12), IsReadOnly = true };
    private readonly CheckBox confirm = new() { Margin = new(0, 0, 0, 16), Content = Text.Get("RecoveryConfirm") };
    private readonly Button restoreButton;
    public bool Restored { get; private set; }
    public RecoveryWindow(string root, Exception error)
    {
        this.root = root; Title = Text.Get("RecoveryTitle"); Width = 760; Height = 440; MinWidth = 540; MinHeight = 360; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI"); FontSize = 14;
        SetResourceReference(BackgroundProperty, "SurfaceBrush"); SetResourceReference(ForegroundProperty, "PrimaryTextBrush");
        WorkbenchTheme.TrackWindow(this);
        source.Style = (Style)FindResource("WorkbenchInput");
        source.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, Text.Get("BackupFile"));
        var panel = new StackPanel { Margin = new(24) }; Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        status.Text = Text.Get("RecoveryStatus") + "\n" + error.Message + "\n" + root; panel.Children.Add(status); panel.Children.Add(source); panel.Children.Add(confirm);
        var actions = new WrapPanel { Margin = new(0, 8, 0, 0) };
        actions.Children.Add(MainWindow.Button("OpenData", () => { ShellIntegration.Open(root); return Task.CompletedTask; }));
        actions.Children.Add(MainWindow.Button("Browse", () => { var dialog = new OpenFileDialog { Filter = "Barback configuration backup|*.json", InitialDirectory = Path.Combine(root, "backups") }; if (dialog.ShowDialog(this) == true) { source.Text = dialog.FileName; UpdateRestoreEnabled(); } return Task.CompletedTask; }));
        restoreButton = new Button { Content = Text.Get("Restore"), Style = (Style)FindResource("AccentButton"), Margin = new(0, 4, 8, 4), IsEnabled = false };
        restoreButton.Click += async (_, _) => { restoreButton.IsEnabled = false; try { await MainWindow.RunGuardedAsync(RestoreAsync); } finally { UpdateRestoreEnabled(); } };
        actions.Children.Add(restoreButton);
        var cancel = MainWindow.Button("Cancel", () => { Close(); return Task.CompletedTask; }); cancel.IsCancel = true;
        actions.Children.Add(cancel);
        panel.Children.Add(actions);
        confirm.Click += (_, _) => UpdateRestoreEnabled();
    }
    private void UpdateRestoreEnabled() => restoreButton.IsEnabled = confirm.IsChecked.GetValueOrDefault() && File.Exists(source.Text);
    private async Task RestoreAsync()
    {
        if (!confirm.IsChecked.GetValueOrDefault() || !File.Exists(source.Text)) return;
        var configs = ConfigurationBackupReader.Read(await File.ReadAllTextAsync(source.Text), new DpapiProtector());
        var evidence = Path.Combine(root, "backups", "recovery-source-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss") + "-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(evidence);
        foreach (var name in new[] { "barback.db", "barback.db-wal", "barback.db-shm" }) { var original = Path.Combine(root, name); if (File.Exists(original)) File.Move(original, Path.Combine(evidence, name)); }
        try
        {
            await using var store = await SqliteStore.OpenAsync(root); await store.ImportAsync(configs); await store.MarkCleanAsync(); Restored = true; DialogResult = true;
        }
        catch
        {
            // Preserve both the failed new database and the original before allowing another attempt.
            foreach (var name in new[] { "barback.db", "barback.db-wal", "barback.db-shm" }) { var file = Path.Combine(root, name); if (File.Exists(file)) File.Move(file, Path.Combine(evidence, "failed-new-" + name)); var original = Path.Combine(evidence, name); if (File.Exists(original)) File.Copy(original, file); }
            throw;
        }
    }
}

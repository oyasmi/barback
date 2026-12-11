using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Data;
using Barback.Core;
using Microsoft.Win32;
namespace Barback.App;

public sealed class ImportWindow : Window
{
    private sealed class Row(ImportDraft draft, Action changed) : INotifyPropertyChanged
    {
        private bool include = true;
        private string name = draft.Config.Name, status = "";
        public ImportDraft Draft { get; } = draft;
        public bool Include { get => include; set { if (include == value) return; include = value; Raise(); changed(); } }
        public string Name { get => name; set { if (name == value) return; name = value; Raise(); changed(); } }
        /// <summary>Name collision (with an existing program or another selected row); empty when the row can be imported.</summary>
        public string Status { get => status; set { if (status == value) return; status = value; Raise(); } }
        public string OriginalCommand => Draft.OriginalCommand;
        public string Issues => string.Join("; ", Draft.Issues.Select(i => $"{i.Field}: {i.Reason}"));
        public event PropertyChangedEventHandler? PropertyChanged;
        private void Raise([CallerMemberName] string? property = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    }
    private readonly TextBox input = new() { AcceptsReturn = true, AcceptsTab = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, TextWrapping = TextWrapping.Wrap, Margin = new(16, 8, 16, 8) };
    private readonly DataGrid preview = new() { AutoGenerateColumns = false, Margin = new(16, 8, 16, 8), CanUserAddRows = false };
    private readonly TextBlock feedback = new() { TextWrapping = TextWrapping.Wrap, Margin = new(16, 4, 16, 4) };
    private readonly Supervisor supervisor;
    private readonly Button importButton;
    private Row[] rows = [];
    public ImportWindow(Supervisor supervisor)
    {
        this.supervisor = supervisor;
        Title = Text.Get("Import"); Width = 900; Height = 700; MinWidth = 640; MinHeight = 460; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI"); FontSize = 14;
        SetResourceReference(BackgroundProperty, "SurfaceBrush"); SetResourceReference(ForegroundProperty, "PrimaryTextBrush");
        WorkbenchTheme.TrackWindow(this);
        input.Style = (Style)FindResource("WorkbenchInput"); preview.Style = (Style)FindResource("WorkbenchTable"); preview.IsReadOnly = false;
        input.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, Text.Get("Import"));
        preview.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, Text.Get("Preview"));
        feedback.SetValue(System.Windows.Automation.AutomationProperties.LiveSettingProperty, System.Windows.Automation.AutomationLiveSetting.Polite);
        preview.Columns.Add(new DataGridCheckBoxColumn { Header = Text.Get("ImportColumn"), Binding = new Binding(nameof(Row.Include)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged } });
        preview.Columns.Add(new DataGridTextColumn { Header = Text.Get("Name"), Binding = new Binding(nameof(Row.Name)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }, Width = 150 });
        preview.Columns.Add(new DataGridTextColumn { Header = Text.Get("Status"), Binding = new Binding(nameof(Row.Status)), Width = 170, IsReadOnly = true });
        preview.Columns.Add(new DataGridTextColumn { Header = Text.Get("ScriptText"), Binding = new Binding(nameof(Row.OriginalCommand)), Width = 200, IsReadOnly = true });
        preview.Columns.Add(new DataGridTextColumn { Header = Text.Get("Detail"), Binding = new Binding(nameof(Row.Issues)), Width = new DataGridLength(1, DataGridLengthUnitType.Star), IsReadOnly = true });
        var root = new DockPanel(); Content = root;
        var controls = new WrapPanel { Margin = new(16, 8, 16, 16), HorizontalAlignment = HorizontalAlignment.Right }; DockPanel.SetDock(controls, Dock.Bottom); root.Children.Add(controls);
        controls.Children.Add(MainWindow.Button("ImportOpenFile", async () =>
        {
            var dialog = new OpenFileDialog { Filter = "Supervisor INI|*.ini;*.conf;*.txt|All files|*.*" };
            if (dialog.ShowDialog(this) == true) { input.Text = await File.ReadAllTextAsync(dialog.FileName); RunPreview(); }
        }));
        controls.Children.Add(MainWindow.Button("Preview", () => { RunPreview(); return Task.CompletedTask; }));
        importButton = new Button { Content = Text.Get("ImportSelected"), Style = (Style)FindResource("AccentButton"), Margin = new(0, 4, 8, 4), IsEnabled = false };
        importButton.Click += async (_, _) =>
        {
            importButton.IsEnabled = false;
            try
            {
                await MainWindow.RunGuardedAsync(async () =>
                {
                    preview.CommitEdit(DataGridEditingUnit.Cell, true); preview.CommitEdit(DataGridEditingUnit.Row, true);
                    Revalidate(); if (!CanImport()) return;
                    var selected = rows.Where(r => r.Include).Select(r => r.Draft.Config with { Name = r.Name }).ToArray(); if (selected.Length == 0) return;
                    await supervisor.ImportAsync(selected); Close();
                });
            }
            finally { Revalidate(); }
        };
        controls.Children.Add(importButton);
        var hint = new TextBlock { Text = Text.Get("ImportHint") + "\n" + Text.Get("ImportRenameHint"), Style = (Style)FindResource("Caption"), Margin = new(16, 16, 16, 8) }; DockPanel.SetDock(hint, Dock.Top); root.Children.Add(hint);
        DockPanel.SetDock(feedback, Dock.Bottom); root.Children.Add(feedback);
        var layout = new Grid(); layout.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) }); layout.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) }); layout.Children.Add(input); Grid.SetRow(preview, 1); layout.Children.Add(preview); root.Children.Add(layout);
        input.TextChanged += (_, _) => { rows = []; preview.ItemsSource = null; Revalidate(); };
    }
    private void RunPreview()
    {
        rows = SupervisorImporter.Preview(input.Text).Select(d => new Row(d, Revalidate)).ToArray();
        preview.ItemsSource = rows;
        Revalidate();
        if (rows.Length == 0) feedback.Text = Text.Get("ImportEmpty");
    }
    private bool CanImport() => rows.Any(r => r.Include) && rows.All(r => !r.Include || r.Status.Length == 0);
    /// <summary>Re-evaluates name collisions after any rename or selection change; importing stays disabled while a selected row collides.</summary>
    private void Revalidate()
    {
        var existing = supervisor.Snapshot.Select(s => s.Config.NameKey).ToHashSet();
        var seen = new HashSet<string>(); int conflicts = 0;
        foreach (var row in rows)
        {
            if (!row.Include) { row.Status = ""; continue; }
            var key = ProgramNames.Key(row.Name);
            row.Status = row.Name.Trim().Length == 0 ? Text.Get("ImportNameRequired") : existing.Contains(key) ? Text.Get("ImportConflictExisting") : !seen.Add(key) ? Text.Get("ImportConflictBatch") : "";
            if (row.Status.Length > 0) conflicts++;
        }
        importButton.IsEnabled = rows.Any(r => r.Include) && conflicts == 0;
        feedback.Text = conflicts > 0 ? Text.Format("ImportBlocked", conflicts) : "";
    }
}

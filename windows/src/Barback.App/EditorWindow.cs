using System.ComponentModel;
using Barback.Core;

namespace Barback.App;

// Auxiliary callers use the same editor as the workbench, including draft protection.
public sealed class EditorWindow : Window
{
    private readonly EditorView editor;
    private bool allowClose;
    public EditorWindow(Supervisor supervisor, ProgramConfig config)
    {
        Title = Text.Get("Edit") + " — " + config.Name; Width = 920; Height = 740; MinWidth = 640; MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        WorkbenchTheme.TrackWindow(this);
        editor = new(supervisor, config); Content = editor; editor.CancelRequested += (_, _) => Close();
        Closing += OnClosing; Closed += (_, _) => editor.Dispose();
    }
    public async Task<bool> RequestCloseAsync()
    {
        if (allowClose) return true;
        if (!await editor.RequestLeaveAsync()) return false;
        allowClose = true;
        Close();
        return true;
    }
    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (allowClose) return;
        if (!editor.IsBusy && !editor.HasUnsavedChanges) return;
        e.Cancel = true;
        if (editor.IsBusy) return;
        if (await editor.RequestLeaveAsync())
        {
            allowClose = true;
            // Defer Close() out of the active OnClosing frame so synchronous returns (e.g. "Discard")
            // are not ignored by WPF while _isClosing is true.
            _ = Dispatcher.BeginInvoke(() => Close());
        }
    }
}

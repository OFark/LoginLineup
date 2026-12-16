namespace LoginLineup;

public partial class Form1
{
    private readonly ScheduledTaskSelectionStore scheduledTaskSelections = new();
    private readonly Button scheduledTasksButton = new() { Text = "Scheduled Tasks", AutoSize = true, Dock = DockStyle.Bottom };
    private HashSet<string> shownTaskPaths = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<LogonTask> listedTasks = [];
    private string? scheduledTasksWarning;
    private string? activeScheduledTaskDrag;

    private void InitializeScheduledTasks()
    {
        startupSplit.Panel1.Controls.Add(scheduledTasksButton);
        scheduledTasksButton.SendToBack();
        scheduledTasksButton.Click += async (_, _) => await ShowScheduledTasksAsync();
        Shown += async (_, _) => await LoadScheduledTasksAsync();
    }

    private async Task LoadScheduledTasksAsync()
    {
        scheduledTasksButton.Enabled = false;
        try
        {
            shownTaskPaths = scheduledTaskSelections.Load();
            if (shownTaskPaths.Count > 0)
            {
                var inventory = await ScheduledLogonTasks.ReadAsync();
                UpdateListedTasks(inventory);
            }
        }
        catch (Exception error) when (IsScheduledTaskError(error))
        {
            scheduledTasksWarning = $"Couldn’t load your scheduled tasks. {error.Message}";
            UpdateListedTasks(new LogonTaskInventory([], false));
        }
        finally
        {
            if (!IsDisposed)
            {
                scheduledTasksButton.Enabled = true;
                RenderStartupRows();
            }
        }
    }

    private async Task ShowScheduledTasksAsync()
    {
        scheduledTasksButton.Enabled = false;
        scheduledTasksButton.Text = "Reading scheduled tasks…";
        try
        {
            var inventory = await ScheduledLogonTasks.ReadAsync();
            if (IsDisposed)
            {
                return;
            }

            using var picker = new ScheduledTasksDialog(inventory, shownTaskPaths);
            if (picker.ShowDialog(this) == DialogResult.OK)
            {
                var selection = new HashSet<string>(picker.SelectedPaths, StringComparer.OrdinalIgnoreCase);
                scheduledTaskSelections.Save(selection);
                shownTaskPaths = selection;
            }

            UpdateListedTasks(picker.Inventory);
            scheduledTasksWarning = null;
            RenderStartupRows();
        }
        catch (Exception error) when (IsScheduledTaskError(error))
        {
            if (!IsDisposed)
            {
                MessageBox.Show(this, error.Message, "Scheduled Tasks", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        finally
        {
            if (!IsDisposed)
            {
                scheduledTasksButton.Text = "Scheduled Tasks";
                scheduledTasksButton.Enabled = true;
            }
        }
    }

    private void UpdateListedTasks(LogonTaskInventory inventory) =>
        listedTasks = inventory.Tasks.Where(task => task.CanShowInMainWindow && shownTaskPaths.Contains(task.Path)).ToArray();

    private bool CanChangeScheduledTaskState(string path, bool enabled) =>
        scheduledTasksButton.Enabled && listedTasks.Any(task =>
            string.Equals(task.Path, path, StringComparison.OrdinalIgnoreCase) &&
            task.HasEnabledLogonTrigger && task.Enabled != enabled);

    private async Task ChangeScheduledTaskStateAsync(string path, bool enabled)
    {
        if (!CanChangeScheduledTaskState(path, enabled))
        {
            return;
        }

        scheduledTasksButton.Enabled = false;
        try
        {
            var updated = await ScheduledLogonTasks.SetEnabledAsync(path, enabled);
            if (!IsDisposed)
            {
                listedTasks = listedTasks.Select(task => string.Equals(task.Path, path, StringComparison.OrdinalIgnoreCase)
                    ? updated : task).Where(task => task.CanShowInMainWindow).ToArray();
                RenderStartupRows(path);
            }
        }
        catch (Exception error) when (IsScheduledTaskError(error))
        {
            if (!IsDisposed)
            {
                string message = error.HResult == unchecked((int)0x80070005)
                    ? "Windows denied access to this scheduled task. Changing it may require administrator rights."
                    : error.Message;
                MessageBox.Show(this, message, "Scheduled task couldn’t be changed", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        finally
        {
            if (!IsDisposed)
            {
                scheduledTasksButton.Enabled = true;
            }
        }
    }

    private DataGridViewRow? RenderScheduledTaskRows(string? selectedPath)
    {
        DataGridViewRow? selectedRow = null;
        foreach (var task in listedTasks)
        {
            var grid = task.Enabled ? startupList : disabledStartupList;
            var row = grid.Rows[grid.Rows.Add()];
            row.Tag = task;
            row.ReadOnly = true;
            row.Cells[appNameColumn.Name].Value = task.Name;
            row.Cells[appNameColumn.Name].ToolTipText = task.Path;
            row.Cells[publisherColumn.Name].Value = "—";
            row.Cells[sourceColumn.Name].Value = "Scheduled Task";
            row.Cells[sourceColumn.Name].ToolTipText = task.Path;
            row.Cells[BenchmarkColumnName].Value = "—";
            ScheduledTasksDialog.ApplyStatus(row.Cells[RunningStatusColumnName], task);
            if (string.Equals(task.Path, selectedPath, StringComparison.OrdinalIgnoreCase))
            {
                selectedRow = row;
            }
        }

        return selectedRow;
    }

    private static bool IsScheduledTaskError(Exception error) =>
        ScheduledLogonTasks.IsReadError(error) || StartupListStore.IsStartupError(error);
}

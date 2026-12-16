using System.ComponentModel;
using System.Diagnostics;

namespace LoginLineup;

internal sealed class ScheduledTasksDialog : Form
{
    private readonly Label description = new() { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8) };
    private readonly Button refresh = new() { Text = "Refresh", AutoSize = true };
    private readonly DataGridView grid = new()
    {
        AccessibleName = "Scheduled logon tasks",
        Dock = DockStyle.Fill,
        AllowUserToAddRows = false,
        AllowUserToDeleteRows = false,
        AllowUserToResizeRows = false,
        BackgroundColor = SystemColors.Window,
        MultiSelect = false,
        RowHeadersVisible = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect
    };

    public LogonTaskInventory Inventory { get; private set; }

    public ScheduledTasksDialog(LogonTaskInventory inventory, IReadOnlySet<string> selected)
    {
        Text = "Scheduled Tasks";
        Icon = Program.WindowIcon;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Font;
        ClientSize = new Size(940, 510);
        MinimumSize = new Size(640, 330);
        ShowInTaskbar = false;

        grid.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "Show", Width = 58 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Task path", ReadOnly = true, Width = 290 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Runs as", ReadOnly = true, Width = 150 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Status", ReadOnly = true, Width = 125 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Running status", ReadOnly = true, Width = 111 });
        grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "Details", ReadOnly = true, AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, MinimumWidth = 140
        });
        grid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (grid.IsCurrentCellDirty && grid.CurrentCell is DataGridViewCheckBoxCell)
            {
                grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            }
        };
        grid.CellValueChanged += (_, e) =>
        {
            if (e.RowIndex >= 0 && e.ColumnIndex == 0)
            {
                UpdateShowCell(grid.Rows[e.RowIndex]);
            }
        };

        Inventory = inventory;
        ShowTasks(selected);
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(6)
        };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        var save = new Button { Text = "Save", AutoSize = true };
        var taskScheduler = new Button { Text = "Open Task Scheduler", AutoSize = true };
        taskScheduler.Click += (_, _) => OpenTaskScheduler();
        refresh.Click += async (_, _) => await RefreshTasksAsync();
        save.Click += (_, _) =>
        {
            if (grid.EndEdit())
            {
                DialogResult = DialogResult.OK;
            }
        };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(save);
        buttons.Controls.Add(taskScheduler);
        buttons.Controls.Add(refresh);
        AcceptButton = save;
        CancelButton = cancel;
        Controls.Add(grid);
        Controls.Add(buttons);
        Controls.Add(description);
    }

    public IEnumerable<string> SelectedPaths => grid.Rows.Cast<DataGridViewRow>()
        .Where(row => row.Cells[0].Value is true).Select(row => ((LogonTask)row.Tag!).Path);

    private async Task RefreshTasksAsync()
    {
        refresh.Enabled = false;
        refresh.Text = "Refreshing…";
        try
        {
            var inventory = await ScheduledLogonTasks.ReadAsync();
            if (IsDisposed || DialogResult != DialogResult.None || !grid.EndEdit())
            {
                return;
            }

            var selected = new HashSet<string>(SelectedPaths, StringComparer.OrdinalIgnoreCase);
            Inventory = inventory;
            ShowTasks(selected);
        }
        catch (Exception error) when (ScheduledLogonTasks.IsReadError(error))
        {
            if (!IsDisposed && DialogResult == DialogResult.None)
            {
                MessageBox.Show(this, error.Message, "Couldn’t refresh scheduled tasks", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        finally
        {
            if (!IsDisposed)
            {
                refresh.Text = "Refresh";
                refresh.Enabled = true;
            }
        }
    }

    private void ShowTasks(IReadOnlySet<string> selected)
    {
        var focusedTask = grid.CurrentRow?.Tag as LogonTask;
        var sortedColumn = grid.SortedColumn;
        var sortOrder = grid.SortOrder;
        grid.Rows.Clear();
        DataGridViewRow? focusedRow = null;
        foreach (var task in Inventory.WithSelectedPaths(selected))
        {
            string details = DescribeTask(task);
            var row = grid.Rows[grid.Rows.Add(selected.Contains(task.Path), task.Path, task.Account, task.Status, task.RunningStatus, details)];
            row.Tag = task;
            UpdateShowCell(row);
            if (task.AccountSid is { } sid)
            {
                row.Cells[2].ToolTipText = task.Account == sid ? $"Windows couldn’t resolve {sid}." : sid;
            }

            ApplyStatus(row.Cells[3], task);
            row.Cells[5].ToolTipText = details;
            if (string.Equals(focusedTask?.Path, task.Path, StringComparison.OrdinalIgnoreCase))
            {
                focusedRow = row;
            }
        }

        if (sortedColumn is not null && sortOrder != SortOrder.None)
        {
            grid.Sort(sortedColumn, sortOrder == SortOrder.Ascending ? ListSortDirection.Ascending : ListSortDirection.Descending);
        }

        if (focusedRow is not null)
        {
            grid.CurrentCell = focusedRow.Cells[1];
        }

        description.Text = Inventory.IsComplete ? "Choose which logon tasks appear in the main window."
            : "Choose which logon tasks appear in the main window. Some tasks couldn’t be read.";
    }

    private static void UpdateShowCell(DataGridViewRow row)
    {
        if (row.Tag is LogonTask { CanShowInMainWindow: false } task)
        {
            var cell = row.Cells[0];
            cell.ReadOnly = cell.Value is not true;
            cell.Style.BackColor = SystemColors.Control;
            cell.ToolTipText = $"Hidden from the main window.{Environment.NewLine}{task.Details}";
        }
    }

    private void OpenTaskScheduler()
    {
        string console = Path.Combine(Environment.SystemDirectory, "taskschd.msc");
        try
        {
            using var process = Process.Start(new ProcessStartInfo(console) { UseShellExecute = true });
        }
        catch (Win32Exception error)
        {
            MessageBox.Show(this, error.Message, "Couldn’t open Task Scheduler", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private static string DescribeTask(LogonTask task)
    {
        var lines = new List<string>();
        if (task.Details.Length > 0)
        {
            lines.Add(task.Details);
        }

        if (task.LastRunAt is { } lastRun)
        {
            lines.Add($"Last run: {lastRun:G}");
        }
        else if (task.LastResult == 0x00041303)
        {
            lines.Add("Task Scheduler has no recorded run for this task.");
            return string.Join(Environment.NewLine, lines);
        }

        if (task.LastResult is uint result)
        {
            lines.Add($"Last run result: 0x{result:X8}.");
        }

        return string.Join(Environment.NewLine, lines);
    }

    internal static void ApplyStatus(DataGridViewCell cell, LogonTask task)
    {
        cell.Value = task.Status;
        cell.ToolTipText = task.Details;
        if (task.State == LogonTaskState.Error)
        {
            cell.Style.ForeColor = Color.DarkRed;
            cell.Style.SelectionForeColor = Color.DarkRed;
            cell.Style.SelectionBackColor = Color.MistyRose;
        }
    }
}

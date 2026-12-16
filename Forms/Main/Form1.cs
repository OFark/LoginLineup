namespace LoginLineup;

public partial class Form1 : Form
{
    private readonly WindowsStartupService startupService = new();
    private readonly HashSet<string> pendingStartupChanges = new(StringComparer.OrdinalIgnoreCase);
    private StartupApp? contextApp;
    private (Guid ListId, int Index)? contextListSelection;
    private string? startupWarnings;
    private bool startupInventoryLoaded;
    private DataGridView disabledStartupList = null!;

    public Form1()
    {
        InitializeComponent();
        InitializeStartupGroups();
        InitializeStartupLists();
        InitializeScheduledTasks();
    }

    private void InitializeStartupGroups()
    {
        disabledStartupList = new DataGridView
        {
            Name = nameof(disabledStartupList),
            AccessibleName = "Disabled Windows startup apps",
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            BackgroundColor = startupList.BackgroundColor,
            BorderStyle = startupList.BorderStyle,
            ColumnHeadersHeightSizeMode = startupList.ColumnHeadersHeightSizeMode,
            Dock = DockStyle.Fill,
            MultiSelect = false,
            RowHeadersVisible = false,
            SelectionMode = startupList.SelectionMode
        };
        foreach (DataGridViewColumn column in startupList.Columns)
        {
            disabledStartupList.Columns.Add((DataGridViewColumn)column.Clone());
        }

        disabledStartupList.CellMouseDown += StartupList_CellMouseDown;
        disabledStartupList.CellValueChanged += StartupList_CellValueChanged;
        disabledStartupList.CurrentCellDirtyStateChanged += StartupList_CurrentCellDirtyStateChanged;
        startupList.AccessibleName = "Enabled Windows startup apps";

        var groups = new SplitContainer
        {
            Name = "startupGroups",
            Orientation = Orientation.Horizontal,
            Dock = DockStyle.Fill,
            Size = startupList.Size,
            Panel1MinSize = 55,
            Panel2MinSize = 55,
            SplitterDistance = startupList.Height / 2
        };
        var enabledGroup = new GroupBox { Text = "Enabled", Dock = DockStyle.Fill };
        var disabledGroup = new GroupBox { Text = "Disabled", Dock = DockStyle.Fill };
        startupSplit.Panel1.SuspendLayout();
        enabledGroup.Controls.Add(startupList);
        disabledGroup.Controls.Add(disabledStartupList);
        groups.Panel1.Controls.Add(enabledGroup);
        groups.Panel2.Controls.Add(disabledGroup);
        startupSplit.Panel1.Controls.Add(groups);
        groups.BringToFront();
        startupSplit.Panel1.ResumeLayout(true);

        AttachStartupStateDrop(enabledGroup, true);
        AttachStartupStateDrop(startupList, true);
        AttachStartupStateDrop(disabledGroup, false);
        AttachStartupStateDrop(disabledStartupList, false);
    }

    private async void Form1_Shown(object? sender, EventArgs e)
    {
        startupSplit.SplitterDistance = startupSplit.ClientSize.Width / 3;
        LoadStartupLists();
        var entries = new List<StartupApp>();
        var warnings = new List<string>();

        var (desktopEntries, isComplete) = await Task.Run(startupService.ListEntries);
        entries.AddRange(desktopEntries);
        if (!isComplete)
        {
            warnings.Add("Some startup locations couldn’t be read.");
        }

        if (IsDisposed)
        {
            return;
        }

        ShowEntries(entries);

        try
        {
            entries.AddRange(await startupService.ListPackagedAppsAsync());
        }
        catch (Exception error) when (error is IOException or TimeoutException or
            System.ComponentModel.Win32Exception or System.Text.Json.JsonException)
        {
            warnings.Add("Couldn’t read packaged startup apps.");
        }

        if (IsDisposed)
        {
            return;
        }

        startupWarnings = warnings.Count > 0 ? string.Join(Environment.NewLine, warnings) : null;
        startupInventoryLoaded = true;
        enabledColumn.ReadOnly = false;
        disabledStartupList.Columns[enabledColumn.Name]!.ReadOnly = false;
        ShowEntries(entries);
    }

    private void ShowEntries(IEnumerable<StartupApp> entries)
    {
        startupApps.Clear();
        foreach (var entry in entries)
        {
            startupApps[StartupListItem.FromApp(entry).Key] = entry;
        }

        RenderStartupRows();
        RenderCards();
        _ = RefreshRunningStatusAsync();
    }

    private void RenderStartupRows(string? selectedKey = null)
    {
        var assigned = GetAssignedStartupKeys(startupLists);
        startupList.Rows.Clear();
        disabledStartupList.Rows.Clear();
        DataGridViewRow? selectedRow = null;
        foreach (var (key, entry) in startupApps.OrderBy(pair => pair.Value.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            if (assigned.Contains(key))
            {
                continue;
            }

            var grid = entry.IsEnabled ? startupList : disabledStartupList;
            DataGridViewRow row = grid.Rows[grid.Rows.Add()];
            DataGridViewCellCollection cells = row.Cells;
            var (sourceName, sourceDetails) = DescribeSource(entry);

            cells[appNameColumn.Name].Value = entry.Name;
            cells[publisherColumn.Name].Value = string.IsNullOrWhiteSpace(entry.Publisher) ? "Unknown" : entry.Publisher;
            cells[sourceColumn.Name].Value = sourceName;
            cells[sourceColumn.Name].ToolTipText = sourceDetails;
            cells[RunningStatusColumnName].Value = RunningStatusText(key);
            var benchmark = benchmarkResults.GetValueOrDefault(key);
            cells[BenchmarkColumnName].Value = benchmark?.Summary ?? "—";
            cells[BenchmarkColumnName].ToolTipText = benchmark?.Details ?? "No saved benchmark";
            cells[enabledColumn.Name].Value = entry.IsEnabled;
            row.Tag = entry;
            row.ContextMenuStrip = startupMenu;
            if (entry.StartupPolicyLocked)
            {
                cells[enabledColumn.Name].ReadOnly = true;
            }

            if (string.Equals(key, selectedKey, StringComparison.OrdinalIgnoreCase))
            {
                selectedRow = row;
            }
        }

        var selectedTaskRow = RenderScheduledTaskRows(selectedKey);
        selectedRow ??= selectedTaskRow;
        startupList.ClearSelection();
        disabledStartupList.ClearSelection();
        if (selectedRow?.DataGridView is { } selectedGrid)
        {
            selectedGrid.CurrentCell = selectedRow.Cells[appNameColumn.Name];
            selectedRow.Selected = true;
            selectedGrid.Focus();
        }

        if (startupInventoryLoaded)
        {
            string[] warnings = new[] { startupWarnings, scheduledTasksWarning }.OfType<string>().ToArray();
            startupStatus.Text = warnings.Length > 0 ? string.Join(Environment.NewLine, warnings)
                : startupApps.Count == 0 ? "No startup apps found." : "All startup apps are assigned to lists.";
            startupStatus.Visible = warnings.Length > 0 ||
                startupList.Rows.Count == 0 && disabledStartupList.Rows.Count == 0;
        }
    }

    private void StartupList_CellMouseDown(object? sender, DataGridViewCellMouseEventArgs e)
    {
        if (sender is DataGridView grid && e.Button == MouseButtons.Right && e.RowIndex >= 0 && e.ColumnIndex >= 0)
        {
            grid.CurrentCell = grid.Rows[e.RowIndex].Cells[e.ColumnIndex];
        }
    }

    private void StartupMenu_Opening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        contextListSelection = null;
        bool fromCard = startupMenu.SourceControl is ListView;
        bool managed = false;
        if (startupMenu.SourceControl is ListView { Tag: StartupList list } appList && appList.SelectedItems.Count > 0 &&
            appList.SelectedItems[0] is { Tag: StartupListItem item } selected)
        {
            contextListSelection = (list.Id, selected.Index);
            managed = item.Ownership is not null;
            contextApp = startupApps.GetValueOrDefault(item.Key);
        }
        else
        {
            contextApp = fromCard ? null : (startupMenu.SourceControl as DataGridView ?? startupList).CurrentRow?.Tag as StartupApp;
        }

        e.Cancel = contextApp is null;
        openLocationMenuItem.Enabled = !string.IsNullOrWhiteSpace(contextApp?.FilePath);
        runNowMenuItem.Enabled = contextApp is StartupEntry ||
            contextApp is PackagedStartupApp packaged && !string.IsNullOrWhiteSpace(packaged.AppUserModelId);
        PopulateAddToListMenu();
        windowsStartupMenuItem.Visible = true;
        windowsStartupMenuItem.Checked = contextApp?.IsEnabled == true;
        windowsStartupMenuItem.Enabled = !managed && startupInventoryLoaded && contextApp is { StartupPolicyLocked: false } app &&
            !pendingStartupChanges.Contains(StartupListItem.FromApp(app).Key);
    }

    private void RunNowMenuItem_Click(object? sender, EventArgs e)
    {
        if (contextApp is not StartupApp app)
        {
            return;
        }

        try
        {
            startupService.RunNow(app);
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException or
            UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException)
        {
            MessageBox.Show(this, error.Message, $"Couldn’t run {app.Name}", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void LookupMenuItem_Click(object? sender, EventArgs e)
    {
        if (contextApp is not StartupApp app)
        {
            return;
        }

        string query = $"What is {app.Name} Windows startup?";
        if (WebSearch.TryOpenDefaultSearch(query))
        {
            return;
        }

        if (MessageBox.Show(this, "Search Google in your default browser instead?",
            "Default search unavailable", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2) != DialogResult.Yes)
        {
            return;
        }

        try
        {
            WebSearch.OpenGoogle(query);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            MessageBox.Show(this, "Windows couldn’t open the default browser.", "Search unavailable",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void OpenLocationMenuItem_Click(object? sender, EventArgs e)
    {
        if (contextApp?.FilePath is not { Length: > 0 } path)
        {
            return;
        }

        try
        {
            StartupFileInfo.ShowInExplorer(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            System.Runtime.InteropServices.COMException)
        {
            MessageBox.Show(this, "Windows couldn’t open this item’s location.", "File location unavailable",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void StartupList_CurrentCellDirtyStateChanged(object? sender, EventArgs e)
    {
        if (sender is DataGridView { IsCurrentCellDirty: true } grid &&
            grid.CurrentCell?.OwningColumn?.Name == enabledColumn.Name)
        {
            grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        }
    }

    private async void StartupList_CellValueChanged(object? sender, DataGridViewCellEventArgs e)
    {
        if (sender is not DataGridView grid || e.RowIndex < 0 || e.ColumnIndex < 0 ||
            grid.Columns[e.ColumnIndex] is not { ReadOnly: false } column || column.Name != enabledColumn.Name)
        {
            return;
        }

        DataGridViewRow row = grid.Rows[e.RowIndex];
        DataGridViewCell cell = row.Cells[enabledColumn.Name];
        if (row.Tag is not StartupApp app || cell.ReadOnly || cell.Value is not bool enabled || enabled == app.IsEnabled)
        {
            return;
        }

        cell.ReadOnly = true;
        var updated = await UpdateWindowsStartupAsync(app, enabled);
        // Let the DataGridView finish committing the checkbox before moving its row.
        await Task.Yield();
        if (IsDisposed)
        {
            return;
        }

        if (updated is not null)
        {
            RenderStartupRows(StartupListItem.FromApp(updated).Key);
            RenderCards();
        }
        else if (row.DataGridView == grid)
        {
            cell.Value = app.IsEnabled;
            cell.ReadOnly = false;
        }
    }

    private void AttachStartupStateDrop(Control control, bool enabled)
    {
        control.AllowDrop = true;
        control.DragEnter += (_, e) => e.Effect = GetStartupStateDropEffect(enabled);
        control.DragOver += (_, e) => e.Effect = GetStartupStateDropEffect(enabled);
        control.DragDrop += (_, e) =>
        {
            e.Effect = GetStartupStateDropEffect(enabled);
            if (e.Effect != DragDropEffects.Move)
            {
                return;
            }

            if (activeScheduledTaskDrag is { } taskPath)
            {
                BeginInvoke(async () => await ChangeScheduledTaskStateAsync(taskPath, enabled));
            }
            else if (activeDrag is { } drag)
            {
                BeginInvoke(async () => await ChangeStartupGroupAsync(drag.Item.Key, enabled));
            }
        };
    }

    private DragDropEffects GetStartupStateDropEffect(bool enabled)
    {
        if (activeScheduledTaskDrag is { } path)
        {
            return CanChangeScheduledTaskState(path, enabled) ? DragDropEffects.Move : DragDropEffects.None;
        }

        return activeDrag is { ListId: null } drag && CanChangeStartupGroup(drag.Item.Key, enabled)
            ? DragDropEffects.Move : DragDropEffects.None;
    }

    private bool CanChangeStartupGroup(string key, bool enabled) =>
        startupInventoryLoaded && !pendingStartupChanges.Contains(key) &&
        startupApps.TryGetValue(key, out var app) && app.IsEnabled != enabled && !app.StartupPolicyLocked;

    private async Task ChangeStartupGroupAsync(string key, bool enabled)
    {
        if (CanChangeStartupGroup(key, enabled) &&
            await UpdateWindowsStartupAsync(startupApps[key], enabled) is not null && !IsDisposed)
        {
            RenderStartupRows(key);
            RenderCards();
        }
    }

    private async Task<StartupApp?> UpdateWindowsStartupAsync(StartupApp app, bool enabled)
    {
        string key = StartupListItem.FromApp(app).Key;
        if (!pendingStartupChanges.Add(key))
        {
            return null;
        }

        try
        {
            await Task.Run(() => startupService.SetEnabled(app, enabled));
            var updated = app with { IsEnabled = enabled };
            startupApps[key] = updated;
            return updated;
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or
            UnauthorizedAccessException or System.Security.SecurityException)
        {
            if (IsDisposed)
            {
                return null;
            }

            string message = error is UnauthorizedAccessException or System.Security.SecurityException
                ? app is StartupEntry { Location: StartupLocation.MachineRun or StartupLocation.MachineRun32 or StartupLocation.CommonStartupFolder }
                    ? "Windows denied access. Run LoginLineup as an administrator to change this startup entry."
                    : "Windows denied access to this startup setting."
                : error.Message;
            MessageBox.Show(this, message, "Startup setting couldn’t be changed", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return null;
        }
        finally
        {
            pendingStartupChanges.Remove(key);
        }
    }

    private static (string Name, string Details) DescribeSource(StartupApp app)
    {
        if (app is PackagedStartupApp packaged)
        {
            return ("User App", $"{packaged.PackageFamilyName}{Environment.NewLine}Startup task: {packaged.TaskId}");
        }

        var entry = (StartupEntry)app;
        string name = entry.Location switch
        {
            StartupLocation.UserRun => "Current User",
            StartupLocation.MachineRun => "All Users",
            StartupLocation.MachineRun32 => "All Users(32bit)",
            StartupLocation.UserStartupFolder => "User Startup folder",
            StartupLocation.CommonStartupFolder => "System",
            _ => throw new ArgumentOutOfRangeException(nameof(app))
        };
        return (name, WindowsStartupService.GetEntryLocation(entry));
    }
}

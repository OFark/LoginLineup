using System.Diagnostics;

namespace LoginLineup;

public partial class Form1
{
    private readonly FlowLayoutPanel cards = new()
    {
        Dock = DockStyle.Fill,
        FlowDirection = FlowDirection.TopDown,
        WrapContents = false,
        AutoScroll = true,
        Padding = new Padding(14, 6, 14, 6)
    };
    private readonly Button newListButton = new() { Text = "New List", AutoSize = true, Anchor = AnchorStyles.Right };
    private readonly CalmSettingsStore calmSettingsStore = new();
    private const string BenchmarkColumnName = "benchmarkColumn";
    private readonly Dictionary<string, BenchmarkResult> benchmarkResults = new BenchmarkResults().Load();
    private readonly ToolStripMenuItem addToListMenuItem = new("Add to list") { Name = "addToListMenuItem" };
    private readonly ToolStripMenuItem windowsStartupMenuItem = new("Start with Windows") { Name = "windowsStartupMenuItem" };
    private readonly Dictionary<string, StartupApp> startupApps = new(StringComparer.OrdinalIgnoreCase);
    private StartupListStore listStore = null!;
    private IReadOnlyList<StartupList> startupLists = [];
    private ListDrag? activeDrag;
    private Guid? activeCardDrag;
    private bool listActionInProgress;
    private bool refreshAfterDrag;
    private Point? startupDragStart;
    private object? startupDragItem;

    private sealed record ListDrag(StartupListItem Item, Guid? ListId);

    private sealed class CardAppList : ListView
    {
        public CardAppList() => DoubleBuffered = true;
    }

    private void InitializeStartupLists()
    {
        InitializeWindowPresentation();
        InitializeRunningStatus();
        foreach (var grid in new[] { startupList, disabledStartupList })
        {
            grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = BenchmarkColumnName, HeaderText = "Benchmark", ReadOnly = true, Width = 103
            });
        }

        listStore = new StartupListStore(startupService);
        startupMenu.Items.Insert(startupMenu.Items.IndexOf(runNowMenuItem) + 1, addToListMenuItem);
        startupMenu.Items.Add(windowsStartupMenuItem);
        windowsStartupMenuItem.Click += WindowsStartupMenuItem_Click;
        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 4,
            Padding = new Padding(14, 8, 14, 2)
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.Controls.Add(new Label { Text = "Startup lists", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        header.Controls.Add(newListButton, 1, 0);
        var optionsButton = new Button { Text = "Options", AutoSize = true, Anchor = AnchorStyles.Right };
        optionsButton.Click += (_, _) =>
        {
            using var options = new CalmOptionsDialog(calmSettingsStore);
            options.ShowDialog(this);
        };
        header.Controls.Add(optionsButton, 2, 0);
        var benchmarkButton = new Button { Text = "Benchmark", AutoSize = true, Anchor = AnchorStyles.Right };
        benchmarkButton.Click += BenchmarkButton_Click;
        header.Controls.Add(benchmarkButton, 3, 0);
        newListButton.Click += NewListButton_Click;
        cards.ClientSizeChanged += (_, _) => FitCards();
        cards.AllowDrop = true;
        cards.DragEnter += (_, e) => e.Effect = GetCardDropEffect();
        cards.DragOver += (_, e) => e.Effect = GetCardDropEffect();
        cards.DragDrop += (_, e) =>
        {
            e.Effect = GetCardDropEffect();
            if (e.Effect == DragDropEffects.Move && activeCardDrag is Guid id)
            {
                int y = cards.PointToClient(new Point(e.X, e.Y)).Y;
                var target = cards.Controls.OfType<GroupBox>().FirstOrDefault(card => y < card.Bottom);
                if (target?.Tag is Guid targetId)
                {
                    bool after = y >= target.Top + target.Height / 2;
                    BeginInvoke(() => DropStartupList(id, targetId, after));
                }
                else
                {
                    BeginInvoke(() => MoveStartupList(id, startupLists.Count - 1));
                }
            }
        };
        startupSplit.Panel2.Controls.Add(cards);
        startupSplit.Panel2.Controls.Add(header);
        startupList.CellMouseDown += StartupList_BeginDrag;
        startupList.MouseMove += StartupList_DragMove;
        disabledStartupList.CellMouseDown += StartupList_BeginDrag;
        disabledStartupList.MouseMove += StartupList_DragMove;
    }

    private async void BenchmarkButton_Click(object? sender, EventArgs e)
    {
        if (!startupLists.Any(list => list.Items.Count > 0))
        {
            MessageBox.Show(this, "Add an app to a LoginLineup list before scheduling a benchmark.",
                "Benchmark", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        try
        {
            startupService.ScheduleBenchmark();
        }
        catch (Exception error) when (StartupListStore.IsStartupError(error))
        {
            MessageBox.Show(this, error.Message, "Couldn’t schedule benchmark", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        const string message = "The benchmark is scheduled for your next sign-in. It will launch eligible apps from your " +
            "LoginLineup lists one at a time.\n\nRestart Windows now?";
        if (MessageBox.Show(this, message, "Benchmark scheduled", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2) != DialogResult.Yes)
        {
            return;
        }

        var button = (Button)sender!;
        button.Enabled = false;
        try
        {
            using var restart = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), "/r /t 0")
            {
                UseShellExecute = false, CreateNoWindow = true
            });
            if (restart is null)
            {
                throw new InvalidOperationException("Windows couldn’t start the restart command.");
            }

            await restart.WaitForExitAsync();
            if (restart.ExitCode != 0)
            {
                throw new InvalidOperationException($"Windows declined the restart (exit code {restart.ExitCode}).");
            }
        }
        catch (Exception error) when (StartupListStore.IsStartupError(error))
        {
            if (!IsDisposed)
            {
                MessageBox.Show(this, $"{error.Message}\n\nThe benchmark is still scheduled for your next sign-in.",
                    "Couldn’t restart Windows", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        finally
        {
            if (!button.IsDisposed)
            {
                button.Enabled = true;
            }
        }
    }

    private void LoadStartupLists()
    {
        try
        {
            startupLists = listStore.Load();
        }
        catch (Exception error) when (StartupListStore.IsStartupError(error))
        {
            newListButton.Enabled = false;
            MessageBox.Show(this, error.Message, "Couldn’t load startup lists", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        RenderCards();
        try
        {
            listStore.EnsureSignInRegistration(startupLists);
        }
        catch (Exception error) when (StartupListStore.IsStartupError(error))
        {
            MessageBox.Show(this, error.Message, "Couldn’t set up the sign-in prompt", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void NewListButton_Click(object? sender, EventArgs e)
    {
        int number = 1;
        while (startupLists.Any(list => list.Name.Equals($"List {number}", StringComparison.OrdinalIgnoreCase)))
        {
            number++;
        }

        string name = Microsoft.VisualBasic.Interaction.InputBox("Name your startup list.", "New List", $"List {number}").Trim();
        if (name.Length > 0)
        {
            var list = new StartupList(Guid.NewGuid(), name, false, []);
            SaveLists([.. startupLists, list], list.Id);
        }
    }

    private void PopulateAddToListMenu()
    {
        foreach (var item in addToListMenuItem.DropDownItems.Cast<ToolStripItem>().ToArray())
        {
            item.Dispose();
        }

        addToListMenuItem.Enabled = contextApp is not null && startupLists.Count > 0;
        if (contextApp is not { } app)
        {
            return;
        }

        var drag = new ListDrag(StartupListItem.FromApp(app), null);
        foreach (var list in startupLists)
        {
            var menuItem = new ToolStripMenuItem(list.Name)
            {
                Enabled = !list.Items.Any(item => item.Key.Equals(drag.Item.Key, StringComparison.OrdinalIgnoreCase))
            };
            menuItem.Click += (_, _) => DropListItem(list.Id, drag, list.Items.Count, DragDropEffects.Copy);
            addToListMenuItem.DropDownItems.Add(menuItem);
        }
    }

    private async void WindowsStartupMenuItem_Click(object? sender, EventArgs e)
    {
        if (contextApp is not { } app)
        {
            return;
        }

        var selection = contextListSelection;
        var updated = await UpdateWindowsStartupAsync(app, !app.IsEnabled);
        if (!IsDisposed && updated is not null)
        {
            if (selection is { } row)
            {
                RenderCards(row.ListId, row.Index);
            }
            else
            {
                RenderStartupRows(StartupListItem.FromApp(updated).Key);
                RenderCards();
            }
        }
    }

    private void RenderCards(Guid? focusList = null, int? selectedIndex = null)
    {
        if (activeDrag is not null || activeCardDrag is not null)
        {
            refreshAfterDrag = true;
            return;
        }

        Point scroll = cards.AutoScrollPosition;
        cards.SuspendLayout();
        foreach (Control control in cards.Controls.Cast<Control>().ToArray())
        {
            control.Dispose();
        }

        ListView? focusControl = null;
        if (startupLists.Count == 0)
        {
            cards.Controls.Add(new Label { AutoSize = true, Text = "Create a list, then drag apps here from the left." });
        }

        for (int position = 0; position < startupLists.Count; position++)
        {
            StartupList list = startupLists[position];
            var (card, appList) = CreateCard(list, position);
            cards.Controls.Add(card);
            if (list.Id == focusList)
            {
                focusControl = appList;
            }
        }

        FitCards();
        cards.ResumeLayout(true);
        cards.AutoScrollPosition = new Point(-scroll.X, -scroll.Y);
        if (focusControl is not null)
        {
            cards.ScrollControlIntoView(focusControl);
            focusControl.Focus();
            if (selectedIndex is int index && index >= 0 && index < focusControl.Items.Count)
            {
                var item = focusControl.Items[index];
                item.Selected = true;
                item.Focused = true;
                item.EnsureVisible();
            }
        }

        cards.Invalidate(invalidateChildren: true);
    }

    private (GroupBox Card, ListView Apps) CreateCard(StartupList list, int position)
    {
        var card = new GroupBox
        {
            Text = $"{position + 1}. {list.Name}",
            Tag = list.Id,
            Padding = new Padding(10),
            Margin = new Padding(0, 0, 0, 12)
        };
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1
        };
        void FitCardHeight()
        {
            int height = layout.Bottom + card.Padding.Bottom;
            if (card.Height != height)
            {
                card.Height = height;
            }
        }

        layout.SizeChanged += (_, _) => FitCardHeight();
        layout.LocationChanged += (_, _) => FitCardHeight();
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var listActions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        var signIn = new CheckBox
        {
            Text = "Run at sign-in",
            AutoSize = true,
            Checked = list.RunAtSignIn,
            Enabled = list.Items.Count > 0
        };
        var waitForCalm = new CheckBox
        {
            Text = "Wait for Calm",
            AutoSize = true,
            Checked = list.WaitForCalm,
            Enabled = list.Items.Count > 0
        };
        var listUp = new Button { Text = "List up", AccessibleName = $"Move {list.Name} up", AutoSize = true, Enabled = position > 0 };
        var listDown = new Button { Text = "List down", AccessibleName = $"Move {list.Name} down", AutoSize = true, Enabled = position < startupLists.Count - 1 };
        var deleteList = new Button { Text = "Delete list", AccessibleName = $"Delete list {list.Name}", AutoSize = true };
        listUp.Click += (_, _) => MoveStartupList(list.Id, position - 1);
        listDown.Click += (_, _) => MoveStartupList(list.Id, position + 1);
        deleteList.Click += (_, _) =>
        {
            if (MessageBox.Show(this, $"Delete “{list.Name}” and remove all apps from this list?", "Delete list",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
            {
                SaveLists(startupLists.Where(candidate => candidate.Id != list.Id).ToArray());
            }
        };
        listActions.Controls.AddRange([signIn, waitForCalm, listUp, listDown, deleteList]);
        waitForCalm.CheckedChanged += (_, _) =>
        {
            var updated = list with { WaitForCalm = waitForCalm.Checked };
            if (SaveList(updated, render: false))
            {
                list = updated;
            }
            else
            {
                RenderCards(list.Id);
            }
        };
        signIn.CheckedChanged += (_, _) =>
        {
            var updated = list with
            {
                RunAtSignIn = signIn.Checked,
                AutoStartSeconds = signIn.Checked ? null : list.AutoStartSeconds
            };
            if (!SaveList(updated))
            {
                RenderCards(list.Id);
            }
        };

        var autoStartOptions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        var autoStart = new CheckBox
        {
            Text = "Auto-start in",
            AutoSize = true,
            Checked = list.AutoStartSeconds.HasValue,
            Enabled = list.IsSignInChoice
        };
        var delay = new NumericUpDown
        {
            AccessibleName = $"Auto-start delay in seconds for {list.Name}",
            Minimum = 1,
            Maximum = StartupList.MaxAutoStartSeconds,
            Value = Math.Clamp(list.AutoStartSeconds ?? StartupList.DefaultAutoStartSeconds, 1, StartupList.MaxAutoStartSeconds),
            Width = 66,
            Enabled = autoStart.Enabled && autoStart.Checked
        };
        var delayLabel = new Label { Text = "seconds if no list is chosen", AutoSize = true, Anchor = AnchorStyles.Left };
        autoStartOptions.Controls.AddRange([autoStart, delay, delayLabel]);
        autoStart.CheckedChanged += (_, _) =>
        {
            var updated = list with { AutoStartSeconds = autoStart.Checked ? (int)delay.Value : null };
            if (!SaveList(updated))
            {
                RenderCards(list.Id);
            }
        };
        delay.ValueChanged += (_, _) =>
        {
            var updated = list with { AutoStartSeconds = (int)delay.Value };
            if (autoStart.Checked && SaveList(updated, render: false))
            {
                list = updated;
            }
            else if (autoStart.Checked)
            {
                RenderCards(list.Id);
            }
        };

        var appList = new CardAppList
        {
            Name = CardAppListName,
            AccessibleName = $"Apps in {list.Name}",
            Dock = DockStyle.Fill,
            View = View.Details,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            FullRowSelect = true,
            MultiSelect = false,
            HideSelection = false,
            ShowItemToolTips = true,
            AllowDrop = true,
            ContextMenuStrip = startupMenu,
            Tag = list
        };
        var nameColumn = appList.Columns.Add("Startup app");
        var statusColumn = appList.Columns.Add("Status");
        var benchmarkColumn = appList.Columns.Add("Benchmark", TextRenderer.MeasureText("99.9 s · 9999 MB", appList.Font).Width + 12);
        statusColumn.Width = TextRenderer.MeasureText("Not running", appList.Font).Width + 12;
        appList.ClientSizeChanged += (_, _) => nameColumn.Width = Math.Max(75,
            appList.ClientSize.Width - statusColumn.Width - benchmarkColumn.Width - SystemInformation.VerticalScrollBarWidth);
        appList.MouseDown += (_, e) =>
        {
            if (e.Button == MouseButtons.Right)
            {
                appList.SelectedItems.Clear();
                if (appList.HitTest(e.Location).Item is { } clicked)
                {
                    clicked.Selected = true;
                }
            }
        };
        appList.ItemDrag += (_, e) =>
        {
            if (e.Button == MouseButtons.Left && e.Item is ListViewItem { Tag: StartupListItem item })
            {
                BeginListDrag(appList, new ListDrag(item, list.Id), DragDropEffects.Move | DragDropEffects.Copy);
            }
        };
        foreach (var item in list.Items)
        {
            string description = DescribeListItem(item);
            var row = new ListViewItem(description) { Tag = item, ToolTipText = description };
            row.SubItems.Add(RunningStatusText(item.Key));
            var benchmark = benchmarkResults.GetValueOrDefault(item.Key);
            row.SubItems.Add(benchmark?.Summary ?? "—");
            if (benchmark is not null)
            {
                row.ToolTipText = $"{description}\n{benchmark.Details}";
            }

            appList.Items.Add(row);
        }

        int appListHeight = (appList.Font.Height + 4) * Math.Clamp(list.Items.Count, 3, 9) + 24;
        int SelectedIndex() => appList.SelectedIndices.Count == 0 ? -1 : appList.SelectedIndices[0];
        var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        var up = new Button { Text = "Move up", AutoSize = true, Enabled = false };
        var down = new Button { Text = "Move down", AutoSize = true, Enabled = false };
        var remove = new Button { Text = "Remove app", AutoSize = true, Enabled = false };
        bool canRunListActions = startupInventoryLoaded && list.Items.Count > 0 && !listActionInProgress;
        var runAll = new Button { Text = "Run All", AutoSize = true, Enabled = canRunListActions };
        var stopAll = new Button { Text = "Stop All", AutoSize = true, Enabled = canRunListActions };
        runAll.Click += async (_, _) => await PerformListActionAsync(list, stop: false);
        stopAll.Click += async (_, _) => await PerformListActionAsync(list, stop: true);
        actions.Controls.AddRange([runAll, stopAll, up, down, remove]);
        appList.SelectedIndexChanged += (_, _) =>
        {
            int index = SelectedIndex();
            up.Enabled = index > 0;
            down.Enabled = index >= 0 && index < list.Items.Count - 1;
            remove.Enabled = index >= 0;
        };
        up.Click += (_, _) => MoveListItem(list, SelectedIndex(), SelectedIndex() - 1);
        down.Click += (_, _) => MoveListItem(list, SelectedIndex(), SelectedIndex() + 1);
        remove.Click += (_, _) =>
        {
            int index = SelectedIndex();
            if (index >= 0)
            {
                var items = list.Items.ToList();
                items.RemoveAt(index);
                SaveList(list with { Items = items }, index: Math.Min(index, items.Count - 1));
            }
        };

        int appRow = list.Items.Count == 0 ? 3 : 2;
        layout.RowCount = appRow + 2;
        for (int row = 0; row < layout.RowCount; row++)
        {
            layout.RowStyles.Add(row == appRow ? new RowStyle(SizeType.Absolute, appListHeight) : new RowStyle(SizeType.AutoSize));
        }

        layout.Controls.Add(listActions, 0, 0);
        layout.Controls.Add(autoStartOptions, 0, 1);
        if (list.Items.Count == 0)
        {
            var hint = new Label { Text = "Drop apps here", AutoSize = true };
            layout.Controls.Add(hint, 0, 2);
            AttachCardDrop(hint, card, list.Id, appList);
        }

        layout.Controls.Add(appList, 0, appRow);
        layout.Controls.Add(actions, 0, appRow + 1);
        card.Controls.Add(layout);
        FitCardHeight();
        AttachCardDrop(card, card, list.Id, appList);
        AttachCardDrop(layout, card, list.Id, appList);
        AttachCardDrop(appList, card, list.Id, appList);
        AttachCardDrop(listActions, card, list.Id, appList);
        AttachCardDrop(autoStartOptions, card, list.Id, appList);
        AttachCardDrop(actions, card, list.Id, appList);
        foreach (Control action in listActions.Controls.Cast<Control>()
            .Concat(autoStartOptions.Controls.Cast<Control>()).Concat(actions.Controls.Cast<Control>()))
        {
            AttachCardDrop(action, card, list.Id, appList);
        }

        AttachCardDrag(card, list);
        return (card, appList);
    }

    private async Task PerformListActionAsync(StartupList list, bool stop)
    {
        if (listActionInProgress || list.Items.Count == 0)
        {
            return;
        }

        var targets = list.Items.Select(item =>
            new StartupListActions.Target(item.Name, startupApps.GetValueOrDefault(item.Key))).ToArray();
        listActionInProgress = true;
        RenderCards(list.Id);
        try
        {
            var result = await StartupListActions.RunOnStaAsync(() => stop
                ? StartupListActions.StopAll(targets)
                : StartupListActions.RunAll(startupService.RunNow, targets, list.WaitForCalm,
                    calmSettingsStore.Load(), benchmarkResults));
            if (IsDisposed)
            {
                return;
            }

            string caption = stop ? "Stop All" : "Run All";
            IReadOnlyList<string> issues = result.Issues;
            if (stop && result.BackgroundProcesses.Count > 0)
            {
                var background = result.BackgroundProcesses;
                var appNames = background.Select(process => process.Name).Distinct().ToArray();
                string names = string.Join(Environment.NewLine, appNames.Take(10));
                if (appNames.Length > 10)
                {
                    names += Environment.NewLine + "…";
                }

                string subject = background.Count == 1
                    ? "the remaining background process"
                    : $"the {background.Count} remaining background processes";
                string message = $"End {subject}? Unsaved work may be lost."
                    + Environment.NewLine + Environment.NewLine + names;
                if (MessageBox.Show(this, message, caption, MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                {
                    var failures = await Task.Run(() => StartupListActions.EndBackgroundProcesses(background));
                    if (IsDisposed)
                    {
                        return;
                    }

                    issues = [.. issues, .. failures];
                }
            }

            if (issues.Count > 0)
            {
                MessageBox.Show(this, string.Join(Environment.NewLine, issues),
                    caption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            else if (stop && result.CloseRequests == 0 && result.BackgroundProcesses.Count == 0)
            {
                MessageBox.Show(this, "No matching apps are running.",
                    caption, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }
        catch (Exception error) when (StartupListStore.IsStartupError(error))
        {
            if (!IsDisposed)
            {
                MessageBox.Show(this, error.Message, stop ? "Stop All" : "Run All",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        finally
        {
            listActionInProgress = false;
            if (!IsDisposed)
            {
                RenderCards(list.Id);
                _ = RefreshRunningStatusAsync();
            }
        }
    }

    private string DescribeListItem(StartupListItem item)
    {
        if (!startupApps.TryGetValue(item.Key, out var app))
        {
            return $"{item.Name} (registration unavailable)";
        }

        if (app.IsEnabled)
        {
            return $"{app.Name} (Windows starts this app)";
        }

        if (app.StartupPolicyLocked)
        {
            return $"{app.Name} (Windows controls startup)";
        }

        return item.Ownership is not null ? $"{app.Name} (Managed by LoginLineup)" : app.Name;
    }

    private void FitCards()
    {
        int width = cards.ClientSize.Width - cards.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth;
        foreach (GroupBox card in cards.Controls.OfType<GroupBox>())
        {
            card.Width = Math.Max(80, width - card.Margin.Horizontal);
        }
    }

    private bool SaveList(StartupList updated, int? index = null, bool render = true) =>
        SaveLists(startupLists.Select(list => list.Id == updated.Id ? updated : list).ToArray(),
            updated.Id, index, render);

    private bool SaveLists(IReadOnlyList<StartupList> updated, Guid? focus = null, int? index = null, bool render = true)
    {
        var previouslyAssigned = GetAssignedStartupKeys(startupLists);
        var changedAssignments = GetAssignedStartupKeys(updated);
        changedAssignments.SymmetricExceptWith(previouslyAssigned);
        try
        {
            if (changedAssignments.Overlaps(pendingStartupChanges))
            {
                throw new InvalidOperationException("Wait for the Windows startup change to finish, then try again.");
            }

            var saved = listStore.Save(updated, startupApps);
            startupLists = saved.Lists;
            foreach (var change in saved.Changes)
            {
                string key = StartupListItem.FromApp(change.App).Key;
                if (startupApps.TryGetValue(key, out var app))
                {
                    startupApps[key] = app with { IsEnabled = change.After };
                }
            }
        }
        catch (Exception error) when (StartupListStore.IsStartupError(error))
        {
            MessageBox.Show(this, error.Message, "Couldn’t save startup lists", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        if (!previouslyAssigned.SetEquals(GetAssignedStartupKeys(startupLists)))
        {
            RenderStartupRows();
        }

        if (render)
        {
            RenderCards(focus, index);
        }

        return true;
    }

    private static HashSet<string> GetAssignedStartupKeys(IEnumerable<StartupList> lists) =>
        lists.SelectMany(list => list.Items).Select(item => item.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private void StartupList_BeginDrag(object? sender, DataGridViewCellMouseEventArgs e)
    {
        startupDragStart = null;
        if (sender is DataGridView grid && e.Button == MouseButtons.Left && e.RowIndex >= 0 && e.ColumnIndex >= 0 &&
            grid.Rows[e.RowIndex].Tag is StartupApp or LogonTask)
        {
            startupDragStart = grid.PointToClient(Cursor.Position);
            startupDragItem = grid.Rows[e.RowIndex].Tag;
        }
    }

    private void StartupList_DragMove(object? sender, MouseEventArgs e)
    {
        if (sender is DataGridView grid && e.Button == MouseButtons.Left && startupDragStart is Point start && startupDragItem is { } item &&
            DragThresholdPassed(start, e.Location))
        {
            startupDragStart = null;
            if (item is StartupApp app)
            {
                BeginListDrag(grid, new ListDrag(StartupListItem.FromApp(app), null), DragDropEffects.Copy | DragDropEffects.Move);
            }
            else if (item is LogonTask task && CanChangeScheduledTaskState(task.Path, !task.Enabled))
            {
                activeScheduledTaskDrag = task.Path;
                PerformStartupDrag(grid, task.Name, DragDropEffects.Move);
            }
        }
    }

    private void BeginListDrag(Control source, ListDrag drag, DragDropEffects effects)
    {
        activeDrag = drag;
        PerformStartupDrag(source, drag.Item.Name, effects);
    }

    private void AttachCardDrag(GroupBox card, StartupList list)
    {
        Point? start = null;
        card.MouseDown += (_, e) =>
        {
            start = e.Button == MouseButtons.Left && e.Y < card.Font.Height ? e.Location : null;
        };
        card.MouseMove += (_, e) =>
        {
            card.Cursor = e.Y < card.Font.Height ? Cursors.Hand : Cursors.Default;
            if (e.Button == MouseButtons.Left && start is Point origin && DragThresholdPassed(origin, e.Location))
            {
                start = null;
                activeCardDrag = list.Id;
                PerformStartupDrag(card, list.Name, DragDropEffects.Move);
            }
        };
    }

    private void PerformStartupDrag(Control source, string text, DragDropEffects effects)
    {
        try
        {
            // The payload is only used within this window. The native drag data carries plain text.
            source.DoDragDrop(text, effects);
        }
        finally
        {
            activeDrag = null;
            activeScheduledTaskDrag = null;
            activeCardDrag = null;
            if (refreshAfterDrag)
            {
                refreshAfterDrag = false;
                RenderCards();
            }
        }
    }

    private void AttachCardDrop(Control control, GroupBox card, Guid listId, ListView appList)
    {
        control.AllowDrop = true;
        control.DragEnter += (_, e) => e.Effect = DropEffect(listId, e.KeyState);
        control.DragOver += (_, e) =>
        {
            e.Effect = DropEffect(listId, e.KeyState);
            Point point = appList.PointToClient(new Point(e.X, e.Y));
            if (activeDrag is not null && e.Effect != DragDropEffects.None &&
                appList.ClientRectangle.Contains(point) && appList.TopItem is { } first)
            {
                int rowHeight = first.Bounds.Height;
                if (point.Y < first.Bounds.Top + rowHeight / 2 && first.Index > 0)
                {
                    appList.TopItem = appList.Items[first.Index - 1];
                }
                else if (point.Y >= appList.ClientSize.Height - rowHeight / 2 &&
                    first.Index + 1 < appList.Items.Count &&
                    appList.Items[appList.Items.Count - 1].Bounds.Bottom > appList.ClientSize.Height)
                {
                    appList.TopItem = appList.Items[first.Index + 1];
                }

                if (appList.HitTest(point).Item is { } hovered)
                {
                    hovered.Selected = true;
                }
            }
        };
        control.DragDrop += (_, e) =>
        {
            var effect = DropEffect(listId, e.KeyState);
            e.Effect = effect;
            if (effect == DragDropEffects.None)
            {
                return;
            }

            if (activeCardDrag is Guid cardId)
            {
                bool after = card.PointToClient(new Point(e.X, e.Y)).Y >= card.Height / 2;
                BeginInvoke(() => DropStartupList(cardId, listId, after));
                return;
            }

            if (activeDrag is not { } drag)
            {
                return;
            }

            Point point = appList.PointToClient(new Point(e.X, e.Y));
            ListViewItem? hit = appList.ClientRectangle.Contains(point) ? appList.HitTest(point).Item : null;
            int insertion = hit?.Index ?? appList.Items.Count;
            if (hit is not null)
            {
                Rectangle row = hit.Bounds;
                if (point.Y >= row.Top + row.Height / 2)
                {
                    insertion++;
                }
            }

            BeginInvoke(() => DropListItem(listId, drag, insertion, effect));
        };
    }

    private DragDropEffects DropEffect(Guid listId, int keyState)
    {
        if (activeCardDrag is not null)
        {
            return GetCardDropEffect(listId);
        }

        if (activeDrag is not { } drag)
        {
            return DragDropEffects.None;
        }

        const int controlKey = 8;
        if (drag.ListId == listId || drag.ListId.HasValue && (keyState & controlKey) != 0)
        {
            return DragDropEffects.Move;
        }

        var target = startupLists.First(list => list.Id == listId);
        return target.Items.Any(item => item.Key.Equals(drag.Item.Key, StringComparison.OrdinalIgnoreCase))
            ? DragDropEffects.None : DragDropEffects.Copy;
    }

    private DragDropEffects GetCardDropEffect(Guid? target = null) =>
        activeCardDrag is Guid id && id != target ? DragDropEffects.Move : DragDropEffects.None;

    private void DropStartupList(Guid listId, Guid targetId, bool after)
    {
        var order = startupLists.Select(list => list.Id).ToList();
        int source = order.IndexOf(listId);
        int target = order.IndexOf(targetId);
        if (source < 0 || target < 0 || source == target)
        {
            return;
        }

        int insertion = target + (after ? 1 : 0);
        MoveStartupList(listId, insertion > source ? insertion - 1 : insertion);
    }

    private void MoveStartupList(Guid listId, int position)
    {
        var ordered = startupLists.ToList();
        int current = ordered.FindIndex(list => list.Id == listId);
        if (current < 0 || position < 0 || position >= ordered.Count || current == position)
        {
            return;
        }

        StartupList list = ordered[current];
        ordered.RemoveAt(current);
        ordered.Insert(position, list);
        SaveLists(ordered, listId);
    }

    private void DropListItem(Guid listId, ListDrag drag, int insertion, DragDropEffects effect)
    {
        var list = startupLists.First(candidate => candidate.Id == listId);
        var items = list.Items.ToList();
        int existing = items.FindIndex(item => string.Equals(item.Key, drag.Item.Key, StringComparison.OrdinalIgnoreCase));
        if (drag.ListId == listId && existing >= 0)
        {
            MoveListItem(list, existing, insertion > existing ? insertion - 1 : insertion);
            return;
        }

        if (existing < 0)
        {
            insertion = Math.Clamp(insertion, 0, items.Count);
            items.Insert(insertion, drag.Item);
        }

        if (effect == DragDropEffects.Move && drag.ListId is Guid sourceId && sourceId != listId)
        {
            var updated = startupLists.Select(candidate =>
                candidate.Id == listId ? candidate with { Items = items } :
                candidate.Id == sourceId ? candidate with
                {
                    Items = candidate.Items.Where(item => !item.Key.Equals(drag.Item.Key, StringComparison.OrdinalIgnoreCase)).ToArray()
                } : candidate).ToArray();
            SaveLists(updated, listId, existing >= 0 ? existing : insertion);
        }
        else if (existing < 0)
        {
            SaveList(list with { Items = items }, index: insertion);
        }
    }

    private void MoveListItem(StartupList list, int from, int to)
    {
        if (from < 0 || to < 0 || to >= list.Items.Count || from == to)
        {
            return;
        }

        var items = list.Items.ToList();
        var item = items[from];
        items.RemoveAt(from);
        items.Insert(to, item);
        SaveList(list with { Items = items }, index: to);
    }

    private static bool DragThresholdPassed(Point start, Point current)
    {
        Size threshold = SystemInformation.DragSize;
        var bounds = new Rectangle(start.X - threshold.Width / 2, start.Y - threshold.Height / 2,
            threshold.Width, threshold.Height);
        return !bounds.Contains(current);
    }
}

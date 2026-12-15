using System.Diagnostics;

namespace LoginLineup;

public partial class Form1
{
    private const string RunningStatusColumnName = "runningStatusColumn";
    private const string CardAppListName = "cardAppList";
    private readonly System.Windows.Forms.Timer runningStatusTimer = new() { Interval = 2500 };
    private IReadOnlyDictionary<string, bool?> runningStatuses = new Dictionary<string, bool?>();
    private bool readingRunningStatus;

    private void InitializeRunningStatus()
    {
        foreach (var grid in new[] { startupList, disabledStartupList })
        {
            grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = RunningStatusColumnName,
                HeaderText = "Status",
                ReadOnly = true,
                AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells,
                SortMode = DataGridViewColumnSortMode.NotSortable
            });
        }

        runningStatusTimer.Tick += async (_, _) =>
        {
            if (WindowState != FormWindowState.Minimized)
            {
                await RefreshRunningStatusAsync();
            }
        };
        Shown += (_, _) => runningStatusTimer.Start();
        Disposed += (_, _) => runningStatusTimer.Dispose();
    }

    private async Task RefreshRunningStatusAsync()
    {
        if (readingRunningStatus || IsDisposed || startupApps.Count == 0)
        {
            return;
        }

        readingRunningStatus = true;
        var apps = startupApps.Values.ToArray();
        try
        {
            runningStatuses = await Task.Run(() => StartupListActions.ReadRunningStatus(apps));
        }
        catch (Exception error) when (StartupListStore.IsStartupError(error))
        {
            Trace.TraceWarning($"Couldn’t read running app status. {error.Message}");
            runningStatuses = apps.ToDictionary(app => StartupListItem.FromApp(app).Key, _ => (bool?)null,
                StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            readingRunningStatus = false;
        }

        if (!IsDisposed)
        {
            UpdateRunningStatusCells();
        }
    }

    private string RunningStatusText(string key)
    {
        if (runningStatuses.TryGetValue(key, out bool? running))
        {
            return running switch { true => "Running", false => "Not running", null => "Unknown" };
        }

        return startupApps.ContainsKey(key) ? "Checking…" : "Unknown";
    }

    private void UpdateRunningStatusCells()
    {
        foreach (var grid in new[] { startupList, disabledStartupList })
        {
            foreach (DataGridViewRow row in grid.Rows)
            {
                if (row.Tag is StartupApp app)
                {
                    var cell = row.Cells[RunningStatusColumnName];
                    string status = RunningStatusText(StartupListItem.FromApp(app).Key);
                    if (!Equals(cell.Value, status))
                    {
                        cell.Value = status;
                    }
                }
            }
        }

        foreach (var list in cards.Controls.Find(CardAppListName, true).OfType<ListView>())
        {
            foreach (ListViewItem row in list.Items)
            {
                if (row.Tag is StartupListItem item)
                {
                    string status = RunningStatusText(item.Key);
                    if (row.SubItems[1].Text != status)
                    {
                        row.SubItems[1].Text = status;
                    }
                }
            }
        }
    }
}

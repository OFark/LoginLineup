using System.Diagnostics;

namespace LoginLineup;

internal sealed class StartupModePrompt : Form
{
    private sealed record Choice(StartupList List, Button Button, int? Delay)
    {
        public bool Queued { get; set; }
    }

    private sealed record Launch(StartupApp App, bool WaitForCalm, ListViewItem Row);

    private static readonly TimeSpan CloseDelay = TimeSpan.FromSeconds(2);
    private readonly IReadOnlyList<StartupList> lists;
    private readonly Dictionary<string, StartupApp> available = new(StringComparer.OrdinalIgnoreCase);
    private readonly Action<StartupApp> runApp;
    private readonly CalmSettings calmSettings;
    private readonly StartupPacing pacing;
    private readonly List<Choice> choices = [];
    private readonly HashSet<string> queuedKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<Launch> pending = new();
    private readonly CancellationTokenSource closing = new();
    private readonly Stopwatch elapsed = new();
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 100 };
    private readonly Font choiceFont;
    private readonly ListView queue = new()
    {
        AccessibleName = "Startup queue", Dock = DockStyle.Fill, View = View.Details,
        HeaderStyle = ColumnHeaderStyle.Nonclickable, FullRowSelect = true, ShowItemToolTips = true
    };
    private readonly CheckBox automaticallyClose = new() { Text = "Automatically close", AutoSize = true };
    private TimeSpan? finishedAt;
    private bool processing;
    private bool choiceMade;

    public bool AutomaticallyClose => automaticallyClose.Checked;

    public StartupModePrompt(IReadOnlyList<StartupList> lists, IEnumerable<StartupApp> apps,
        Action<StartupApp> runApp, bool closeAutomatically, CalmSettings calmSettings,
        IReadOnlyDictionary<string, BenchmarkResult> results)
    {
        this.lists = lists;
        this.runApp = runApp;
        this.calmSettings = calmSettings;
        pacing = new StartupPacing(calmSettings, results);
        foreach (var app in apps)
        {
            available.TryAdd(StartupListItem.FromApp(app).Key, app);
        }

        Text = "LoginLineup Startup";
        Icon = Program.WindowIcon;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(830, 420);
        MinimumSize = new Size(660, 310);
        AutoScaleMode = AutoScaleMode.Font;
        choiceFont = new Font(Font, Font.Style | FontStyle.Bold);

        var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Padding = new Padding(12) };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        body.Controls.Add(new Label { Text = "Startup queue", AutoSize = true }, 0, 0);
        body.Controls.Add(new Label { Text = "What are you doing today?", AutoSize = true }, 1, 0);
        body.Controls.Add(queue, 0, 1);
        var appColumn = queue.Columns.Add("App");
        var statusColumn = queue.Columns.Add("Status");
        var waitColumn = calmSettings.UseBenchmark ? queue.Columns.Add("Calm wait", 115) : null;
        queue.ClientSizeChanged += (_, _) =>
        {
            int width = queue.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - (waitColumn?.Width ?? 0);
            string progress = SystemCalm.ProgressText(TimeSpan.FromMilliseconds(calmSettings.CpuWaitMs), calmSettings);
            statusColumn.Width = Math.Max(TextRenderer.MeasureText(progress, queue.Font).Width + 12, width / 2);
            appColumn.Width = Math.Max(50, width - statusColumn.Width);
        };

        var optionsPanel = new Panel { AutoScroll = true, Dock = DockStyle.Fill };
        var options = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1
        };
        options.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var list in lists.Where(list => list.IsSignInChoice))
        {
            int? delay = list.AutoStartSeconds is >= 1 and <= StartupList.MaxAutoStartSeconds ? list.AutoStartSeconds : null;
            var button = new Button
            {
                Height = 46,
                Dock = DockStyle.Fill,
                Font = choiceFont,
                AutoEllipsis = true,
                TextAlign = ContentAlignment.MiddleLeft,
                UseVisualStyleBackColor = true,
                Margin = new Padding(3, 3, 3, 6),
                Padding = new Padding(10, 0, 10, 0)
            };
            var choice = new Choice(list, button, delay);
            choice.Button.Text = ChoiceText(choice, delay);
            button.Click += (_, _) => QueueChoice(choice);
            choices.Add(choice);
            options.Controls.Add(button);
        }

        if (choices.Count == 0)
        {
            options.Controls.Add(new Label { Text = "No optional lists", AutoSize = true });
        }

        optionsPanel.Controls.Add(options);
        body.Controls.Add(optionsPanel, 1, 1);

        var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(12, 0, 12, 10) };
        automaticallyClose.Checked = closeAutomatically;
        footer.Controls.Add(automaticallyClose);
        Controls.Add(body);
        Controls.Add(footer);
        timer.Tick += (_, _) => UpdateCountdowns();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        elapsed.Start();
        foreach (var list in lists.Where(list => list.RunAtSignIn))
        {
            AddToQueue(list);
        }

        timer.Start();
        _ = ProcessQueueAsync();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        timer.Stop();
        closing.Cancel();
        base.OnFormClosed(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed)
        {
            closing.Cancel();
            closing.Dispose();
            timer.Dispose();
            choiceFont.Dispose();
        }

        base.Dispose(disposing);
    }

    private void UpdateCountdowns()
    {
        if (!choiceMade)
        {
            // If several deadlines pass together, use the earliest, breaking ties by list order.
            var timers = choices.Where(choice => choice.Delay.HasValue).OrderBy(choice => choice.Delay);
            double seconds = elapsed.Elapsed.TotalSeconds;
            foreach (var choice in timers)
            {
                int remaining = (int)Math.Ceiling(choice.Delay!.Value - seconds);
                if (remaining <= 0)
                {
                    QueueChoice(choice);
                    break;
                }

                choice.Button.Text = ChoiceText(choice, remaining);
            }
        }

        if (AutomaticallyClose && !processing && finishedAt is { } finished && elapsed.Elapsed - finished >= CloseDelay &&
            (choices.Count == 0 || choiceMade))
        {
            Close();
        }
    }

    private static string ChoiceText(Choice choice, int? seconds) => seconds is int remaining
        ? $"{remaining}s · {choice.List.Name}"
        : choice.List.Name;

    private void QueueChoice(Choice choice)
    {
        if (choice.Queued)
        {
            return;
        }

        if (!choiceMade)
        {
            choiceMade = true;
            foreach (var option in choices.Where(option => option.Delay.HasValue))
            {
                option.Button.Text = ChoiceText(option, null);
            }
        }

        choice.Queued = true;
        choice.Button.Text = $"{choice.List.Name} (queued)";
        choice.Button.Enabled = false;
        AddToQueue(choice.List);
        _ = ProcessQueueAsync();
    }

    private void AddToQueue(StartupList list)
    {
        foreach (var item in list.Items)
        {
            if (!queuedKeys.Add(item.Key))
            {
                continue;
            }

            var row = queue.Items.Add(item.Name);
            var status = row.SubItems.Add("Not started");
            if (calmSettings.UseBenchmark)
            {
                row.SubItems.Add("—");
            }
            if (!available.TryGetValue(item.Key, out var app) || app is PackagedStartupApp { AppUserModelId: null or "" })
            {
                status.Text = "Unavailable";
            }
            else if (app.IsEnabled || app.StartupPolicyLocked)
            {
                status.Text = app.IsEnabled ? "Managed by Windows" : "Blocked by policy";
            }
            else
            {
                if (calmSettings.UseBenchmark)
                {
                    row.SubItems[2].Text = pacing.Describe(app, list.WaitForCalm);
                }

                pending.Enqueue(new Launch(app, list.WaitForCalm, row));
            }
        }
    }

    private async Task ProcessQueueAsync()
    {
        if (processing)
        {
            return;
        }

        processing = true;
        var cancellationToken = closing.Token;
        try
        {
            while (!cancellationToken.IsCancellationRequested && pending.TryDequeue(out var launch))
            {
                var status = launch.Row.SubItems[1];
                try
                {
                    await pacing.BeforeLaunchAsync(launch.App, launch.WaitForCalm, message => status.Text = message, cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                    status.Text = "Starting";
                    long launchTimestamp = Stopwatch.GetTimestamp();
                    await StartupListActions.RunOnStaAsync(() =>
                    {
                        runApp(launch.App);
                        return true;
                    });
                    pacing.Launched(launch.App, launch.WaitForCalm, launchTimestamp);
                    if (!cancellationToken.IsCancellationRequested)
                    {
                        status.Text = "Started";
                    }
                }
                catch (Exception error) when (StartupListStore.IsStartupError(error))
                {
                    status.Text = "Failed to start";
                    launch.Row.ToolTipText = error.Message;
                    Trace.TraceWarning($"Could not start {launch.App.Name}. {error.Message}");
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Closing the window cancels work that has not yet been handed off to Windows.
        }
        finally
        {
            finishedAt = elapsed.Elapsed;
            processing = false;
        }
    }
}

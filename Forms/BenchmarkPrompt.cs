namespace LoginLineup;

internal sealed class BenchmarkPrompt : Form
{
    private readonly IReadOnlyList<StartupBenchmark.Target> targets;
    private readonly Func<StartupApp, int?> launch;
    private readonly CalmSettings settings;
    private readonly BenchmarkResults store;
    private readonly CancellationTokenSource cancellation = new();
    private readonly ListView rows = new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, ShowItemToolTips = true,
        HeaderStyle = ColumnHeaderStyle.Nonclickable, AccessibleName = "Benchmark progress"
    };
    private readonly Label progress = new() { AutoSize = true, Text = "Preparing benchmark…", Anchor = AnchorStyles.Left };
    private readonly Button cancel = new() { Text = "Cancel", AutoSize = true };
    private bool running;

    public BenchmarkPrompt(IReadOnlyList<StartupBenchmark.Target> targets, Func<StartupApp, int?> launch,
        CalmSettings settings, BenchmarkResults store)
    {
        this.targets = targets;
        this.launch = launch;
        this.settings = settings;
        this.store = store;
        Text = "LoginLineup Benchmark";
        Icon = Program.WindowIcon;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(855, 450);
        MinimumSize = new Size(680, 300);
        AutoScaleMode = AutoScaleMode.Font;
        rows.Columns.Add("Startup app", 205);
        rows.Columns.Add("Status", 270);
        rows.Columns.Add("Time to calm", 100);
        rows.Columns.Add("Private RAM", 90);
        rows.Columns.Add("Peak RAM", 90);
        rows.Columns.Add("CPU time", 77);
        foreach (var target in targets)
        {
            var row = rows.Items.Add(target.App.Name);
            row.SubItems.AddRange([target.SkipReason ?? "Not started", "—", "—", "—", "—"]);
        }

        var footer = new TableLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, ColumnCount = 2, Padding = new Padding(8) };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.Controls.Add(progress, 0, 0);
        footer.Controls.Add(cancel, 1, 0);
        cancel.Click += (_, _) => Close();
        Controls.Add(rows);
        Controls.Add(footer);
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        running = true;
        CancellationToken token = cancellation.Token;
        try
        {
            var results = store.Load();
            int count = targets.Count(target => target.SkipReason is null);
            int number = 0;
            for (int i = 0; i < targets.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var target = targets[i];
                if (target.SkipReason is not null)
                {
                    continue;
                }

                var row = rows.Items[i];
                row.EnsureVisible();
                progress.Text = $"App {++number} of {count}";
                var result = await StartupBenchmark.MeasureAsync(target.App, launch, settings,
                    message => row.SubItems[1].Text = message, token);
                if (result is null)
                {
                    row.SubItems[1].Text = "Already running";
                    continue;
                }

                row.SubItems[1].Text = result.Outcome switch
                {
                    BenchmarkOutcome.Calm when !result.ProcessObserved => "Calm · process unconfirmed",
                    BenchmarkOutcome.Calm when !result.CalmBaseline => "Calm · baseline timed out",
                    BenchmarkOutcome.Calm when result.Rebounds > 0 => "Calm · rebound observed",
                    BenchmarkOutcome.Calm => "Calm confirmed",
                    BenchmarkOutcome.TimedOut => "Timed out · RAM at timeout",
                    _ => "Launch failed"
                };
                if (result.Outcome == BenchmarkOutcome.Calm)
                {
                    row.SubItems[2].Text = $"{result.ElapsedMs / 1000.0:F1} s";
                }

                row.SubItems[3].Text = BenchmarkResult.MemoryText(result.PrivateRamBytes);
                row.SubItems[4].Text = BenchmarkResult.MemoryText(result.PeakPrivateRamBytes);
                row.SubItems[5].Text = result.CpuSeconds is double seconds ? $"{seconds:F2} s" : "—";
                row.ToolTipText = result.Details;
                results[target.Key] = result;
                store.Save(results);
            }

            progress.Text = count > 0 ? "Benchmark complete. Opening LoginLineup…" : "No eligible apps. Opening LoginLineup…";
            await Task.Delay(1200, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Completed rows have already been saved.
        }
        catch (Exception error) when (StartupListStore.IsStartupError(error))
        {
            if (!IsDisposed)
            {
                MessageBox.Show(this, error.Message, "Benchmark interrupted", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        finally
        {
            running = false;
            if (!IsDisposed)
            {
                Close();
            }
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (running && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            cancel.Enabled = false;
            cancellation.Cancel();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed)
        {
            cancellation.Cancel();
            cancellation.Dispose();
        }

        base.Dispose(disposing);
    }
}

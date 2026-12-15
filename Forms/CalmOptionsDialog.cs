namespace LoginLineup;

internal sealed class CalmOptionsDialog : Form
{
    public CalmOptionsDialog(CalmSettingsStore store)
    {
        CalmSettings settings = store.Load();
        Text = "Options";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MaximizeBox = false;
        MinimizeBox = false;
        AutoScaleMode = AutoScaleMode.Font;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        var layout = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill, Padding = new Padding(14) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var description = new Label
        {
            Text = "The live test checks CPU usage every 250 ms and averages it over one second. " +
                "Available RAM must meet the minimum throughout that window.",
            AutoSize = true,
            MaximumSize = new Size(360, 0),
            Margin = new Padding(3, 3, 3, 10)
        };
        layout.Controls.Add(description, 0, 0);
        layout.SetColumnSpan(description, 2);

        var cpuWait = new NumericUpDown
        {
            AccessibleName = "CPU calm duration in milliseconds",
            Minimum = CalmSettings.MinimumCpuWaitMs,
            Maximum = CalmSettings.MaximumCpuWaitMs,
            Increment = 100,
            ThousandsSeparator = true,
            Width = 114,
            Value = settings.CpuWaitMs
        };
        var cpuThreshold = new NumericUpDown
        {
            AccessibleName = "CPU usage threshold in percent",
            Minimum = 1,
            Maximum = 100,
            Width = 114,
            Value = settings.CpuThresholdPercent
        };
        var minimumMemory = new NumericUpDown
        {
            AccessibleName = "Minimum available RAM in megabytes",
            Maximum = CalmSettings.MaximumMemoryMb,
            Increment = 64,
            ThousandsSeparator = true,
            Width = 114,
            Value = settings.MinimumMemoryMb
        };
        var timeout = new NumericUpDown
        {
            AccessibleName = "Maximum wait per app in seconds",
            Minimum = CalmSettings.MinimumTimeoutSeconds,
            Maximum = CalmSettings.MaximumTimeoutSeconds,
            ThousandsSeparator = true,
            Width = 114,
            Value = settings.TimeoutSeconds
        };
        layout.Controls.Add(new Label { Text = "CPU usage &threshold (%)", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
        layout.Controls.Add(cpuThreshold, 1, 1);
        layout.Controls.Add(new Label { Text = "&Calm duration (ms)", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 2);
        layout.Controls.Add(cpuWait, 1, 2);
        layout.Controls.Add(new Label { Text = "Minimum available &RAM (MB)", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 3);
        layout.Controls.Add(minimumMemory, 1, 3);
        layout.Controls.Add(new Label { Text = "&Maximum wait per app (seconds)", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 4);
        layout.Controls.Add(timeout, 1, 4);

        var timeoutDescription = new Label
        {
            Text = "If the CPU and RAM conditions haven’t been met when this time runs out, LoginLineup launches " +
                "the app anyway. The next app gets its own wait.",
            AutoSize = true,
            MaximumSize = new Size(360, 0),
            Margin = new Padding(3, 6, 3, 10)
        };
        layout.Controls.Add(timeoutDescription, 0, 5);
        layout.SetColumnSpan(timeoutDescription, 2);

        var modeLabel = new Label { Text = "Wait for Calm &method", AutoSize = true, Anchor = AnchorStyles.Left };
        var mode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 184, AccessibleName = "Wait for Calm method" };
        mode.Items.AddRange(["Live test (default)", "Use benchmark results"]);
        mode.SelectedIndex = settings.UseBenchmark ? 1 : 0;
        layout.Controls.Add(modeLabel, 0, 6);
        layout.Controls.Add(mode, 1, 6);
        var modeDescription = new Label
        {
            Text = "Benchmark mode waits the measured time after each app launches. " +
                "Apps without a usable result use the live test.",
            AutoSize = true, MaximumSize = new Size(360, 0), Margin = new Padding(3, 6, 3, 10)
        };
        layout.Controls.Add(modeDescription, 0, 7);
        layout.SetColumnSpan(modeDescription, 2);

        var buttons = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.Right, WrapContents = false };
        var restoreDefaults = new Button { Text = "Default", AutoSize = true };
        var save = new Button { Text = "Save", AutoSize = true };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        restoreDefaults.Click += (_, _) =>
        {
            var defaults = new CalmSettings();
            cpuThreshold.Value = defaults.CpuThresholdPercent;
            cpuWait.Value = defaults.CpuWaitMs;
            minimumMemory.Value = defaults.MinimumMemoryMb;
            timeout.Value = defaults.TimeoutSeconds;
            mode.SelectedIndex = defaults.UseBenchmark ? 1 : 0;
        };
        save.Click += (_, _) =>
        {
            if (cpuWait.Value >= timeout.Value * 1000)
            {
                MessageBox.Show(this, "The calm duration must be shorter than the maximum wait per app.",
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                cpuWait.Focus();
                return;
            }

            try
            {
                store.Save(new CalmSettings
                {
                    CpuThresholdPercent = (int)cpuThreshold.Value,
                    CpuWaitMs = (int)cpuWait.Value,
                    MinimumMemoryMb = (int)minimumMemory.Value,
                    TimeoutSeconds = (int)timeout.Value,
                    UseBenchmark = mode.SelectedIndex == 1
                });
                DialogResult = DialogResult.OK;
            }
            catch (Exception error) when (StartupListStore.IsStartupError(error))
            {
                MessageBox.Show(this, error.Message, "Couldn’t save options", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        buttons.Controls.AddRange([restoreDefaults, save, cancel]);
        layout.Controls.Add(buttons, 0, 8);
        layout.SetColumnSpan(buttons, 2);
        Controls.Add(layout);
        AcceptButton = save;
        CancelButton = cancel;
    }
}

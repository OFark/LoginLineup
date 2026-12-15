namespace LoginLineup;

public partial class Form1
{
    private readonly WindowPlacementStore windowPlacement = new();
    private FormWindowState lastVisibleWindowState;

    private void InitializeWindowPresentation()
    {
        Text = $"{Text} {ThisAssembly.AssemblyInformationalVersion}";
        Icon = Program.WindowIcon;

        if (startupSplit.Panel1.Controls["startupGroups"] is SplitContainer groups)
        {
            groups.FixedPanel = FixedPanel.Panel1;
        }

        disabledStartupList.DefaultCellStyle.ForeColor = SystemColors.GrayText;

        // Older designer layouts can still generate this column. The two
        // startup groups now communicate the state and provide the drop targets.
        foreach (var grid in new[] { startupList, disabledStartupList })
        {
            if (grid.Columns["enabledColumn"] is { } legacyCheckbox)
            {
                legacyCheckbox.Visible = false;
            }
        }

        Load += (_, _) => windowPlacement.Restore(this);
        Resize += (_, _) =>
        {
            if (WindowState != FormWindowState.Minimized)
            {
                lastVisibleWindowState = WindowState;
            }
        };
        FormClosing += (_, e) =>
        {
            if (!e.Cancel)
            {
                windowPlacement.Save(this, lastVisibleWindowState);
            }
        };
    }
}

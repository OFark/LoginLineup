namespace LoginLineup;

partial class Form1
{
    /// <summary>
    ///  Required designer variable.
    /// </summary>
    private System.ComponentModel.IContainer components = null;

    /// <summary>
    ///  Clean up any resources being used.
    /// </summary>
    /// <param name="disposing">true if managed resources should be disposed; otherwise, false.</param>
    protected override void Dispose(bool disposing)
    {
        if (disposing && (components != null))
        {
            components.Dispose();
        }
        base.Dispose(disposing);
    }

    #region Windows Form Designer generated code

    /// <summary>
    ///  Required method for Designer support - do not modify
    ///  the contents of this method with the code editor.
    /// </summary>
    private void InitializeComponent()
    {
        components = new System.ComponentModel.Container();
        startupSplit = new SplitContainer();
        startupList = new DataGridView();
        appNameColumn = new DataGridViewTextBoxColumn();
        publisherColumn = new DataGridViewTextBoxColumn();
        sourceColumn = new DataGridViewTextBoxColumn();
        enabledColumn = new DataGridViewCheckBoxColumn();
        startupStatus = new Label();
        startupMenu = new ContextMenuStrip(components);
        runNowMenuItem = new ToolStripMenuItem();
        lookupMenuItem = new ToolStripMenuItem();
        openLocationMenuItem = new ToolStripMenuItem();
        ((System.ComponentModel.ISupportInitialize)startupSplit).BeginInit();
        startupSplit.Panel1.SuspendLayout();
        startupSplit.SuspendLayout();
        ((System.ComponentModel.ISupportInitialize)startupList).BeginInit();
        startupMenu.SuspendLayout();
        SuspendLayout();
        // 
        // startupSplit
        // 
        startupSplit.Dock = DockStyle.Fill;
        startupSplit.Location = new Point(0, 0);
        startupSplit.Name = "startupSplit";
        // 
        // startupSplit.Panel1
        // 
        startupSplit.Panel1.Controls.Add(startupList);
        startupSplit.Panel1.Controls.Add(startupStatus);
        startupSplit.Panel1MinSize = 150;
        startupSplit.Panel2MinSize = 150;
        startupSplit.Size = new Size(1310, 730);
        startupSplit.SplitterDistance = 436;
        startupSplit.SplitterWidth = 6;
        startupSplit.TabIndex = 0;
        // 
        // startupList
        // 
        startupList.AccessibleName = "Windows startup apps";
        startupList.AllowUserToAddRows = false;
        startupList.AllowUserToDeleteRows = false;
        startupList.AllowUserToResizeRows = false;
        startupList.BackgroundColor = SystemColors.Window;
        startupList.BorderStyle = BorderStyle.None;
        startupList.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
        startupList.Columns.AddRange(new DataGridViewColumn[] { appNameColumn, publisherColumn, sourceColumn, enabledColumn });
        startupList.Dock = DockStyle.Fill;
        startupList.Location = new Point(0, 0);
        startupList.MultiSelect = false;
        startupList.Name = "startupList";
        startupList.RowHeadersVisible = false;
        startupList.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        startupList.Size = new Size(436, 703);
        startupList.TabIndex = 0;
        startupList.CellMouseDown += StartupList_CellMouseDown;
        startupList.CellValueChanged += StartupList_CellValueChanged;
        startupList.CurrentCellDirtyStateChanged += StartupList_CurrentCellDirtyStateChanged;
        // 
        // appNameColumn
        // 
        appNameColumn.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
        appNameColumn.FillWeight = 115F;
        appNameColumn.HeaderText = "Startup app";
        appNameColumn.MinimumWidth = 80;
        appNameColumn.Name = "appNameColumn";
        appNameColumn.ReadOnly = true;
        appNameColumn.SortMode = DataGridViewColumnSortMode.NotSortable;
        // 
        // publisherColumn
        // 
        publisherColumn.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
        publisherColumn.HeaderText = "Publisher";
        publisherColumn.MinimumWidth = 80;
        publisherColumn.Name = "publisherColumn";
        publisherColumn.ReadOnly = true;
        publisherColumn.SortMode = DataGridViewColumnSortMode.NotSortable;
        // 
        // sourceColumn
        // 
        sourceColumn.AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells;
        sourceColumn.HeaderText = "Source";
        sourceColumn.Name = "sourceColumn";
        sourceColumn.ReadOnly = true;
        sourceColumn.SortMode = DataGridViewColumnSortMode.NotSortable;
        sourceColumn.Width = 49;
        // 
        // enabledColumn
        // 
        enabledColumn.AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells;
        enabledColumn.HeaderText = "Enabled";
        enabledColumn.Name = "enabledColumn";
        enabledColumn.ReadOnly = true;
        enabledColumn.Width = 55;
        // 
        // startupStatus
        // 
        startupStatus.AutoSize = true;
        startupStatus.Dock = DockStyle.Bottom;
        startupStatus.Location = new Point(0, 703);
        startupStatus.Name = "startupStatus";
        startupStatus.Padding = new Padding(6);
        startupStatus.Size = new Size(139, 27);
        startupStatus.TabIndex = 1;
        startupStatus.Text = "Loading startup apps…";
        // 
        // startupMenu
        // 
        startupMenu.Items.AddRange(new ToolStripItem[] { runNowMenuItem, lookupMenuItem, openLocationMenuItem });
        startupMenu.Name = "startupMenu";
        startupMenu.Size = new Size(169, 70);
        startupMenu.Opening += StartupMenu_Opening;
        // 
        // runNowMenuItem
        // 
        runNowMenuItem.Name = "runNowMenuItem";
        runNowMenuItem.Size = new Size(168, 22);
        runNowMenuItem.Text = "Run now";
        runNowMenuItem.Click += RunNowMenuItem_Click;
        // 
        // lookupMenuItem
        // 
        lookupMenuItem.Name = "lookupMenuItem";
        lookupMenuItem.Size = new Size(168, 22);
        lookupMenuItem.Text = "What is this?";
        lookupMenuItem.Click += LookupMenuItem_Click;
        // 
        // openLocationMenuItem
        // 
        openLocationMenuItem.Name = "openLocationMenuItem";
        openLocationMenuItem.Size = new Size(168, 22);
        openLocationMenuItem.Text = "Open file location";
        openLocationMenuItem.Click += OpenLocationMenuItem_Click;
        // 
        // Form1
        // 
        AutoScaleDimensions = new SizeF(7F, 15F);
        AutoScaleMode = AutoScaleMode.Font;
        ClientSize = new Size(1310, 730);
        Controls.Add(startupSplit);
        MinimumSize = new Size(430, 280);
        Name = "Form1";
        Text = "LoginLineup";
        Shown += Form1_Shown;
        startupSplit.Panel1.ResumeLayout(false);
        startupSplit.Panel1.PerformLayout();
        ((System.ComponentModel.ISupportInitialize)startupSplit).EndInit();
        startupSplit.ResumeLayout(false);
        ((System.ComponentModel.ISupportInitialize)startupList).EndInit();
        startupMenu.ResumeLayout(false);
        ResumeLayout(false);
    }

    #endregion

    private SplitContainer startupSplit;
    private DataGridView startupList;
    private DataGridViewTextBoxColumn appNameColumn;
    private DataGridViewTextBoxColumn publisherColumn;
    private DataGridViewTextBoxColumn sourceColumn;
    private DataGridViewCheckBoxColumn enabledColumn;
    private ContextMenuStrip startupMenu;
    private ToolStripMenuItem runNowMenuItem;
    private ToolStripMenuItem lookupMenuItem;
    private ToolStripMenuItem openLocationMenuItem;
    private Label startupStatus;
}

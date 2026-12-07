namespace SoulLink.Player;

internal sealed class GameSidebar : TableLayoutPanel
{
    private const int MinArena = 62;
    private const int MinBattle = 68;
    private const int MinTeam = 108;
    private const int DividerHeight = 9;
    private readonly RowStyle arenaRow = new(SizeType.Absolute, 82);
    private readonly RowStyle catchRow = new(SizeType.Absolute, 0);
    private readonly RowStyle arenaDividerRow = new(SizeType.Absolute, DividerHeight);
    private readonly RowStyle battleRow = new(SizeType.Absolute, 0);
    private readonly RowStyle battleDividerRow = new(SizeType.Absolute, 0);
    private readonly SectionDivider battleDivider;
    private readonly Control battleSection;
    private int arenaPreference = 82;
    private int? battlePreference;
    private int catchHeight;
    private int battleContentHeight;
    private int availablePanelHeight;

    public GameSidebar(Control arena, Control encounter, Control battles, Control team)
    {
        this.Dock = DockStyle.Fill;
        this.Margin = Padding.Empty;
        this.ColumnCount = 1;
        this.RowCount = 6;
        this.RowStyles.Add(this.arenaRow);
        this.RowStyles.Add(this.catchRow);
        this.RowStyles.Add(this.arenaDividerRow);
        this.RowStyles.Add(this.battleRow);
        this.RowStyles.Add(this.battleDividerRow);
        this.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var arenaDivider = new SectionDivider("Höhe der Arena");
        this.battleDivider = new SectionDivider("Höhe der Live-Kämpfe") { Visible = false };
        this.battleSection = battles;
        this.battleSection.Visible = false;
        arenaDivider.Moved += this.ResizeArena;
        this.battleDivider.Moved += this.ResizeBattle;
        this.Controls.Add(arena, 0, 0);
        this.Controls.Add(encounter, 0, 1);
        this.Controls.Add(arenaDivider, 0, 2);
        this.Controls.Add(battles, 0, 3);
        this.Controls.Add(this.battleDivider, 0, 4);
        this.Controls.Add(team, 0, 5);
    }

    public void SetContent(int encounterHeight, int battlesHeight)
    {
        if (this.catchHeight == encounterHeight && this.battleContentHeight == battlesHeight) return;
        this.catchHeight = encounterHeight;
        this.battleContentHeight = battlesHeight;
        this.ApplyHeights();
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        this.ApplyHeights();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        this.ApplyHeights();
    }

    private bool ShowsBattles => this.battleContentHeight > 0;

    private void ApplyHeights()
    {
        if (this.battleSection is null || this.IsDisposed || this.Disposing) return;

        int divider = this.LogicalToDeviceUnits(DividerHeight);
        int available = Math.Max(0, this.ClientSize.Height - this.LogicalToDeviceUnits(MinTeam) - divider * (this.ShowsBattles ? 2 : 1));
        int minArena = Math.Min(this.LogicalToDeviceUnits(MinArena), available);
        int minBattle = this.ShowsBattles ? Math.Min(this.LogicalToDeviceUnits(MinBattle), available - minArena) : 0;
        int encounter = Math.Min(this.LogicalToDeviceUnits(this.catchHeight), available - minArena - minBattle);
        this.availablePanelHeight = available - encounter;
        int arena = Math.Clamp(this.LogicalToDeviceUnits(this.arenaPreference), minArena, this.availablePanelHeight - minBattle);
        int preferredBattle = this.battlePreference is int preference ? this.LogicalToDeviceUnits(preference)
            : Math.Min(this.LogicalToDeviceUnits(160), this.battleContentHeight + this.LogicalToDeviceUnits(38));
        int battles = this.ShowsBattles ? Math.Clamp(preferredBattle, minBattle, this.availablePanelHeight - arena) : 0;

        this.SuspendLayout();
        SetHeight(this.arenaRow, arena);
        SetHeight(this.catchRow, encounter);
        SetHeight(this.arenaDividerRow, divider);
        SetHeight(this.battleRow, battles);
        SetHeight(this.battleDividerRow, this.ShowsBattles ? divider : 0);
        this.battleSection.Visible = this.battleDivider.Visible = this.ShowsBattles;
        this.ResumeLayout();
    }

    private static void SetHeight(RowStyle row, int height)
    {
        if (row.Height != height) row.Height = height;
    }

    private void ResizeArena(int delta)
    {
        int arena = (int)this.arenaRow.Height;
        int battles = (int)this.battleRow.Height;
        int maximum = this.ShowsBattles ? arena + Math.Max(0, battles - this.LogicalToDeviceUnits(MinBattle)) : this.availablePanelHeight;
        int newHeight = Math.Clamp(arena + delta, Math.Min(this.LogicalToDeviceUnits(MinArena), maximum), maximum);
        if (newHeight == arena) return;
        this.arenaPreference = this.ToLogical(newHeight);
        if (this.ShowsBattles) this.battlePreference = this.ToLogical(battles + arena - newHeight);
        this.ApplyHeights();
    }

    private void ResizeBattle(int delta)
    {
        if (!this.ShowsBattles) return;
        int maximum = this.availablePanelHeight - (int)this.arenaRow.Height;
        int newHeight = Math.Clamp((int)this.battleRow.Height + delta, Math.Min(this.LogicalToDeviceUnits(MinBattle), maximum), maximum);
        this.battlePreference = this.ToLogical(newHeight);
        this.ApplyHeights();
    }

    private int ToLogical(int pixels) => (int)Math.Round(pixels * 96d / this.DeviceDpi);

    private sealed class SectionDivider : Control
    {
        private int dragY;

        public SectionDivider(string name)
        {
            this.AccessibleName = name;
            this.AccessibleDescription = "Ziehen oder mit den Pfeiltasten nach oben und unten verschieben.";
            this.AccessibleRole = AccessibleRole.Grip;
            this.Dock = DockStyle.Fill;
            this.Margin = Padding.Empty;
            this.Cursor = Cursors.HSplit;
            this.TabStop = true;
            this.DoubleBuffered = true;
        }

        public event Action<int>? Moved;

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            this.Focus();
            this.dragY = this.PointToScreen(e.Location).Y;
            this.Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!this.Capture || (e.Button & MouseButtons.Left) == 0) return;
            int current = this.PointToScreen(e.Location).Y;
            int delta = current - this.dragY;
            this.dragY = current;
            if (delta != 0) this.Moved?.Invoke(delta);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left) this.Capture = false;
        }

        protected override bool IsInputKey(Keys keyData) => keyData is Keys.Up or Keys.Down || base.IsInputKey(keyData);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode is not (Keys.Up or Keys.Down)) return;
            this.Moved?.Invoke(this.LogicalToDeviceUnits(e.KeyCode == Keys.Up ? -8 : 8));
            e.Handled = true;
        }

        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            this.Invalidate();
        }

        protected override void OnLostFocus(EventArgs e)
        {
            base.OnLostFocus(e);
            this.Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            int width = this.LogicalToDeviceUnits(28);
            int height = this.LogicalToDeviceUnits(3);
            DashboardTheme.Fill(e.Graphics, new Rectangle((this.Width - width) / 2, (this.Height - height) / 2, width, height),
                this.Focused ? DashboardTheme.Accent : DashboardTheme.Border, 2);
        }
    }
}

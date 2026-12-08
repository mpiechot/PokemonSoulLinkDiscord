using System.Globalization;

namespace SoulLink.Player;

internal sealed record QuickActionOption(QuickAction Id, string Title, bool Enabled, Keys Shortcut)
{
    public override string ToString() => this.Title;
}

internal sealed class QuickActionsForm : ToolWindow
{
    private static readonly CompareInfo German = CultureInfo.GetCultureInfo("de-DE").CompareInfo;
    private readonly TextBox filter = RunDialogs.TextInput("Schnellaktion suchen", 80);
    private readonly ListBox results = new()
    {
        Dock = DockStyle.Fill,
        BorderStyle = BorderStyle.None,
        IntegralHeight = false,
        DrawMode = DrawMode.OwnerDrawFixed,
        BackColor = DashboardTheme.Background,
        ForeColor = DashboardTheme.Text,
        AccessibleName = "Schnellaktionen",
    };

    public QuickActionsForm(QuickActionOption[] actions) : base("Schnellaktionen", new Size(494, 324))
    {
        this.filter.Dock = DockStyle.Top;
        this.filter.PlaceholderText = "Schnellaktion suchen";
        this.results.ItemHeight = this.LogicalToDeviceUnits(30);
        this.results.DrawItem += this.DrawAction;
        var launch = Action("Ausführen", DashboardTheme.Accent);
        var settings = Action("Kürzel bearbeiten …");
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 40, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
        buttons.Controls.AddRange([launch, settings]);
        launch.Click += (_, _) => this.RunSelected();
        settings.Click += (_, _) => this.DialogResult = DialogResult.Retry;
        this.results.DoubleClick += (_, _) => this.RunSelected();
        this.results.SelectedIndexChanged += (_, _) => launch.Enabled = this.results.SelectedItem is QuickActionOption { Enabled: true };
        var card = new ToolCard { Dock = DockStyle.Fill };
        var empty = new Label
        {
            Dock = DockStyle.Fill,
            ForeColor = DashboardTheme.Muted,
            Text = "Keine passende Aktion.",
            TextAlign = ContentAlignment.MiddleCenter,
        };
        card.Controls.Add(empty);
        card.Controls.Add(this.results);
        card.Controls.Add(buttons);
        card.Controls.Add(this.filter);
        this.Body.Controls.Add(card);
        this.filter.TextChanged += (_, _) => Filter();
        this.AcceptButton = launch;
        this.Shown += (_, _) => this.filter.Focus();
        Filter();

        void Filter()
        {
            this.results.BeginUpdate();
            this.results.Items.Clear();
            string query = this.filter.Text.Trim();
            var matches = actions.Where(action => Matches(action.Title, query)).ToArray();
            this.results.Items.AddRange(matches);
            this.results.SelectedIndex = Array.FindIndex(matches, action => action.Enabled);
            this.results.Visible = matches.Length > 0;
            empty.Visible = matches.Length == 0;
            launch.Enabled = this.results.SelectedItem is QuickActionOption { Enabled: true };
            this.results.EndUpdate();
        }
    }

    public QuickAction? SelectedAction { get; private set; }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape)
        {
            this.DialogResult = DialogResult.Cancel;
            return true;
        }
        if (this.filter.Focused && (keyData is Keys.Down or Keys.Up) && this.results.Items.Count > 0)
        {
            this.results.SelectedIndex = Math.Clamp(this.results.SelectedIndex + (keyData == Keys.Down ? 1 : -1), 0, this.results.Items.Count - 1);
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private static bool Matches(string title, string query) => query.Length == 0 ||
        German.IndexOf(title, query, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace | CompareOptions.IgnoreSymbols) >= 0;

    private void RunSelected()
    {
        if (this.results.SelectedItem is not QuickActionOption { Enabled: true } action) return;
        this.SelectedAction = action.Id;
        this.DialogResult = DialogResult.OK;
    }

    private void DrawAction(object? sender, DrawItemEventArgs args)
    {
        if (args.Index < 0 || this.results.Items[args.Index] is not QuickActionOption action) return;
        bool selected = args.State.HasFlag(DrawItemState.Selected);
        using var fill = new SolidBrush(selected ? DashboardTheme.Border : DashboardTheme.Background);
        args.Graphics.FillRectangle(fill, args.Bounds);
        var bounds = Rectangle.Inflate(args.Bounds, -9, 0);
        const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
        string shortcut = PlayerShortcuts.Describe(action.Shortcut);
        int width = shortcut.Length == 0 ? 0 : TextRenderer.MeasureText(args.Graphics, shortcut, this.results.Font).Width + 7;
        TextRenderer.DrawText(args.Graphics, action.Title, this.results.Font, bounds with { Width = bounds.Width - width },
            action.Enabled ? DashboardTheme.Text : DashboardTheme.Muted, flags);
        if (width > 0)
            TextRenderer.DrawText(args.Graphics, shortcut, this.results.Font, bounds, DashboardTheme.Muted, flags | TextFormatFlags.Right);
        args.DrawFocusRectangle();
    }
}

internal sealed class ShortcutSettingsForm : ToolWindow
{
    public ShortcutSettingsForm(PlayerShortcuts settings, QuickActionOption[] actions) : base("Kürzel für Schnellaktionen", new Size(560, 365))
    {
        var card = new ToolCard { Dock = DockStyle.Fill };
        var list = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = actions.Length };
        list.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 54));
        list.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46));
        var fields = new Dictionary<QuickAction, ShortcutField>();
        for (int i = 0; i < actions.Length; i++)
        {
            var action = actions[i];
            list.RowStyles.Add(new RowStyle(SizeType.Absolute, 31));
            list.Controls.Add(new Label { Text = action.Title, AutoSize = true, Anchor = AnchorStyles.Left }, 0, i);
            var field = new ShortcutField(action.Title, action.Shortcut) { Dock = DockStyle.Fill };
            fields.Add(action.Id, field);
            list.Controls.Add(field, 1, i);
        }

        var feedback = new Label
        {
            Dock = DockStyle.Top,
            Height = 67,
            ForeColor = DashboardTheme.Muted,
            Text = "Strg oder Alt mit Buchstabe oder Ziffer, oder F1 bis F11. Entf entfernt ein Kürzel. Strg+K öffnet immer die Schnellaktionen.",
        };
        var save = Action("Speichern", DashboardTheme.Accent);
        var cancel = Action("Abbrechen");
        cancel.DialogResult = DialogResult.Cancel;
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 38, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
        buttons.Controls.AddRange([save, cancel]);
        save.Click += (_, _) =>
        {
            try
            {
                settings.Save(fields.Where(pair => pair.Value.Shortcut != Keys.None).ToDictionary(pair => pair.Key, pair => pair.Value.Shortcut),
                    PlayerHotkeys.IsAvailable);
                this.DialogResult = DialogResult.OK;
            }
            catch (Exception error) when (RunDialogs.IsActionError(error))
            {
                feedback.ForeColor = DashboardTheme.Danger;
                feedback.Text = error is InvalidDataException ? error.Message : "Die Kürzel konnten nicht gespeichert werden.";
            }
        };
        this.CancelButton = cancel;
        card.Controls.Add(list);
        card.Controls.Add(buttons);
        card.Controls.Add(feedback);
        this.Body.Controls.Add(card);
    }

    private sealed class ShortcutField : TextBox
    {
        public ShortcutField(string action, Keys shortcut)
        {
            this.AccessibleName = $"Kürzel für {action}";
            this.TextAlign = HorizontalAlignment.Center;
            this.BackColor = DashboardTheme.Background;
            this.ForeColor = DashboardTheme.Text;
            this.ReadOnly = true;
            this.ShortcutsEnabled = false;
            this.SetShortcut(shortcut);
        }

        internal Keys Shortcut { get; private set; }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData is Keys.Delete or Keys.Back)
            {
                this.SetShortcut(Keys.None);
                return true;
            }
            if (PlayerShortcuts.IsShortcut(keyData))
            {
                this.SetShortcut(keyData);
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void SetShortcut(Keys value)
        {
            this.Shortcut = value;
            this.Text = value == Keys.None ? "–" : PlayerShortcuts.Describe(value);
        }
    }
}

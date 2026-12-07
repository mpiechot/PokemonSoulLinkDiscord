using SoulLink;
using SoulLink.Client;

namespace SoulLink.Player;

internal sealed class RareCandyForm : ToolWindow
{
    private readonly NumericUpDown count = new()
    {
        AccessibleName = "Anzahl der Sonderbonbons",
        BackColor = DashboardTheme.Background,
        ForeColor = DashboardTheme.Text,
        TextAlign = HorizontalAlignment.Center,
        Width = 92,
        Minimum = 1,
    };

    public RareCandyForm(int stock) : base("Sonderbonbons verwenden", new Size(480, 244))
    {
        this.count.Maximum = Math.Min(99, stock);
        this.count.Value = 1;
        var card = new ToolCard { Dock = DockStyle.Fill };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 39));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        var amount = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
        amount.Controls.AddRange([new Label { Text = $"Anzahl · {stock} im Beutel", AutoSize = true, Margin = new Padding(0, 7, 9, 0) }, this.count]);
        var help = new Label
        {
            Dock = DockStyle.Fill,
            ForeColor = DashboardTheme.Muted,
            Text = "Wähle danach im Spiel das Pokémon. Entscheide dort wie gewohnt über Attacken und Entwicklungen. Beim Levelaufstieg bricht B die Serie ab.",
        };
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
        var accept = Action("Menge übernehmen", DashboardTheme.Accent);
        accept.DialogResult = DialogResult.OK;
        var cancel = Action("Abbrechen");
        cancel.DialogResult = DialogResult.Cancel;
        actions.Controls.AddRange([accept, cancel]);
        layout.Controls.Add(amount, 0, 0);
        layout.Controls.Add(help, 0, 1);
        layout.Controls.Add(actions, 0, 2);
        card.Controls.Add(layout);
        this.Body.Controls.Add(card);
        this.AcceptButton = accept;
        this.CancelButton = cancel;
        this.Shown += (_, _) => { this.count.Focus(); this.count.Select(0, this.count.Text.Length); };
    }

    public int Count => (int)this.count.Value;
}

internal sealed class ItemMenuForm : ToolWindow
{
    private static readonly (PcItem Item, string Name, string Sprite, Color Color)[] Items =
    [
        (PcItem.RareCandy, "Sonderbonbons", "rare-candy", DashboardTheme.Gold),
        (PcItem.PokeBall, "Pokébälle", "poke-ball", DashboardTheme.Danger),
        (PcItem.GreatBall, "Superbälle", "great-ball", Color.FromArgb(134, 194, 255)),
        (PcItem.UltraBall, "Hyperbälle", "ultra-ball", DashboardTheme.Gold),
        (PcItem.MasterBall, "Meisterbälle", "master-ball", Color.FromArgb(210, 163, 255)),
        (PcItem.SafariBall, "Safaribälle", "safari-ball", DashboardTheme.Accent),
        (PcItem.NetBall, "Netzbälle", "net-ball", DashboardTheme.Accent),
        (PcItem.DiveBall, "Tauchbälle", "dive-ball", Color.FromArgb(134, 194, 255)),
        (PcItem.NestBall, "Nestbälle", "nest-ball", DashboardTheme.Accent),
        (PcItem.RepeatBall, "Wiederbälle", "repeat-ball", DashboardTheme.Danger),
        (PcItem.TimerBall, "Timerbälle", "timer-ball", DashboardTheme.Muted),
        (PcItem.LuxuryBall, "Luxusbälle", "luxury-ball", DashboardTheme.Gold),
        (PcItem.PremierBall, "Premierbälle", "premier-ball", DashboardTheme.Text),
    ];

    private readonly RubySprites sprites;
    private readonly CancellationTokenSource closing = new();
    private readonly Button[] buttons = new Button[Items.Length];
    private readonly PictureBox[] images = new PictureBox[Items.Length];
    private readonly Label feedback = new() { Dock = DockStyle.Bottom, Height = 45, TextAlign = ContentAlignment.MiddleLeft };
    private readonly DashboardComboBox destination = new() { Dock = DockStyle.Fill, AccessibleName = "Item-Ziel" };

    public ItemMenuForm(ClientRuntime runtime, RubySprites sprites) : base("Cheat-Menü", new Size(660, 625))
    {
        this.sprites = sprites;
        var help = new Label
        {
            Text = "Kehre im Spiel zuerst aufs Spielfeld zurück.",
            Dock = DockStyle.Fill,
            ForeColor = DashboardTheme.Muted,
        };
        this.destination.Items.AddRange(["Item-Lager", "Rucksack"]);
        this.destination.SelectedIndex = 0;
        var target = new TableLayoutPanel { Dock = DockStyle.Top, Height = 69, ColumnCount = 3, RowCount = 2 };
        target.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        target.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 185));
        target.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        target.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        target.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        target.Controls.Add(new Label { Text = "Items hinzufügen zu", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        target.Controls.Add(this.destination, 1, 0);
        target.Controls.Add(help, 0, 1);
        target.SetColumnSpan(help, 3);
        const int columns = 4;
        int rows = (Items.Length + columns - 1) / columns;
        var cards = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = columns, RowCount = rows };
        for (int col = 0; col < columns; col++) cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / columns));
        for (int row = 0; row < rows; row++) cards.RowStyles.Add(new RowStyle(SizeType.Percent, 100f / rows));
        for (int index = 0; index < Items.Length; index++)
        {
            var choice = Items[index];
            var card = new TableLayoutPanel
            {
                ColumnCount = 1,
                RowCount = 3,
                Dock = DockStyle.Fill,
                BackColor = DashboardTheme.Background,
                Margin = new Padding(4),
                Padding = new Padding(6),
            };
            card.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            card.RowStyles.Add(new RowStyle(SizeType.Absolute, 23));
            card.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            this.images[index] = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom };
            var label = new Label { Text = choice.Name, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter };
            var button = DashboardTheme.Button("+99");
            button.AutoSize = false;
            button.Dock = DockStyle.Fill;
            button.ForeColor = choice.Color;
            button.AccessibleName = $"99 {choice.Name} hinzufügen";
            button.Click += async (_, _) => await this.GrantAsync(runtime, choice.Item, choice.Name);
            this.buttons[index] = button;
            card.Controls.Add(this.images[index], 0, 0);
            card.Controls.Add(label, 0, 1);
            card.Controls.Add(button, 0, 2);
            cards.Controls.Add(card, index % columns, index / columns);
        }
        this.Body.Controls.Add(cards);
        this.Body.Controls.Add(this.feedback);
        this.Body.Controls.Add(target);
        this.Shown += (_, _) => this.UpdateImages();
        this.sprites.Changed += this.UpdateImages;
    }

    private void UpdateImages()
    {
        for (int index = 0; index < Items.Length; index++)
            this.images[index].Image = this.sprites.FindItem(Items[index].Sprite);
    }

    private async Task GrantAsync(ClientRuntime runtime, PcItem item, string name)
    {
        var target = this.destination.SelectedIndex == 1 ? ItemDestination.Bag : ItemDestination.PcStorage;
        this.destination.Enabled = false;
        foreach (var button in this.buttons) button.Enabled = false;
        this.feedback.ForeColor = DashboardTheme.Muted;
        this.feedback.Text = "Warte auf mGBA …";
        try
        {
            int total = await runtime.AddItemsAsync(item, target, this.closing.Token);
            if (this.IsDisposed) return;
            this.feedback.ForeColor = DashboardTheme.Accent;
            string storage = target == ItemDestination.Bag ? "Rucksack" : "Item-Lager";
            this.feedback.Text = $"+99 {name}. Jetzt insgesamt {total} im {storage}.";
        }
        catch (Exception error) when (RunDialogs.IsActionError(error) || error is System.Net.Sockets.SocketException)
        {
            if (this.IsDisposed) return;
            this.feedback.ForeColor = DashboardTheme.Danger;
            this.feedback.Text = error.Message;
        }
        finally
        {
            if (!this.IsDisposed)
            {
                this.destination.Enabled = true;
                foreach (var button in this.buttons) button.Enabled = true;
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            this.sprites.Changed -= this.UpdateImages;
            this.closing.Cancel();
            this.closing.Dispose();
        }
        base.Dispose(disposing);
    }
}

using SoulLink;

namespace SoulLink.Player;

internal sealed class PokeWikiForm : ToolWindow
{
    private static readonly Font ArticleFont = new("Segoe UI Semibold", 16);
    private readonly RubySprites sprites;
    private readonly Image? placeholder;
    private readonly TextBox search = RunDialogs.TextInput("Name oder Pokédex-Nr.", 64);
    private readonly ListBox species = new()
    {
        Dock = DockStyle.Fill,
        AccessibleName = "Pokémon-Liste",
        BorderStyle = BorderStyle.None,
        DisplayMember = nameof(RubyWikiPokemon.Name),
        BackColor = DashboardTheme.Background,
        ForeColor = DashboardTheme.Text,
        DrawMode = DrawMode.OwnerDrawFixed,
        IntegralHeight = false,
    };
    private readonly Label searchStatus = TextLabel("Pokémon", DashboardTheme.Muted);
    private readonly Label empty = TextLabel("Keine Pokémon gefunden.", DashboardTheme.Muted);
    private readonly Label name = Heading(string.Empty);
    private readonly FlowLayoutPanel types = new()
    {
        Dock = DockStyle.Fill,
        Margin = Padding.Empty,
        WrapContents = false,
        AccessibleName = "Pokémon-Typen",
    };
    private readonly PictureBox[] typeIcons = [TypeIconBox(), TypeIconBox()];
    private readonly Label[] typeLabels = [TypeLabel(), TypeLabel()];
    private readonly ToolTip typeHints = new();
    private readonly Label source = TextLabel("Rubin · Standarddaten", DashboardTheme.Muted);
    private readonly PictureBox portrait = SpriteBox();
    private readonly WikiStatsChart stats = new() { Dock = DockStyle.Fill };
    private readonly TableLayoutPanel article = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
    private readonly RowStyle evolutionHeight = new(SizeType.Absolute, 96);
    private readonly Panel evolutions = new() { BackColor = DashboardTheme.Surface, AccessibleName = "Entwicklungen" };
    private readonly DashboardComboBox learnMethod = new() { Dock = DockStyle.Fill, AccessibleName = "Lernmethode" };
    private readonly DataGridView learnset = MoveGrid();
    private readonly Label moveSummary = TextLabel(string.Empty, DashboardTheme.Accent);
    private readonly Label moveEffect = TextLabel(string.Empty, DashboardTheme.Text);
    private readonly DashboardScrollHost speciesScroll;
    private readonly DashboardScrollHost evolutionScroll;
    private readonly DashboardScrollHost moveScroll;
    private readonly List<(int Species, PictureBox Image)> pictures = [];
    private readonly Dictionary<int, Bitmap?> cartridgePictures = [];
    private RubyWikiCatalog catalog = RubyWikiCatalog.Standard;
    private string? artworkRom;
    private string? requestedRom;
    private RubyWikiPokemon? selected;
    private bool updatingSpecies;
    private int evolutionContentHeight;

    public PokeWikiForm(RubySprites sprites, Image? placeholder) : base("PokéWiki · Pokémon Rubin", new Size(936, 720), resizable: true)
    {
        this.sprites = sprites;
        this.placeholder = placeholder;
        this.MinimumSize = new Size(790, 640);
        this.name.Font = ArticleFont;
        this.search.Dock = DockStyle.Fill;
        this.search.Margin = new Padding(0, 5, 0, 6);
        this.species.ItemHeight = 28;
        this.empty.TextAlign = ContentAlignment.MiddleCenter;
        this.speciesScroll = new DashboardScrollHost(this.species, _ => this.species.Items.Count * this.species.ItemHeight, scrollWithDocumentKeys: false)
        {
            Dock = DockStyle.Fill,
            TabStop = false,
        };
        this.evolutionScroll = new DashboardScrollHost(this.evolutions, _ => this.evolutionContentHeight) { Dock = DockStyle.Fill };
        this.moveScroll = new DashboardScrollHost(this.learnset,
            _ => this.learnset.ColumnHeadersHeight + this.learnset.Rows.GetRowsHeight(DataGridViewElementStates.Visible), scrollWithDocumentKeys: false)
        {
            Dock = DockStyle.Fill,
            TabStop = false,
        };

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 218));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.Controls.Add(this.BuildNavigation(), 0, 0);
        var page = new Panel { Dock = DockStyle.Fill, Margin = new Padding(10, 0, 0, 0) };
        this.article.RowStyles.Add(new RowStyle(SizeType.Absolute, 178));
        this.article.RowStyles.Add(this.evolutionHeight);
        this.article.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        this.article.Controls.Add(this.BuildOverview(), 0, 0);
        this.article.Controls.Add(this.BuildEvolutions(), 0, 1);
        this.article.Controls.Add(this.BuildLearnset(), 0, 2);
        page.Controls.Add(this.article);
        page.Controls.Add(this.empty);
        root.Controls.Add(page, 1, 0);
        this.Body.Controls.Add(root);

        this.sprites.Changed += this.RefreshPictures;
        this.species.DrawItem += this.DrawSpecies;
        this.species.SelectedIndexChanged += (_, _) =>
        {
            if (this.updatingSpecies) return;
            this.RevealSpecies();
            this.Display(this.species.SelectedItem as RubyWikiPokemon);
        };
        this.search.TextChanged += (_, _) =>
        {
            if (!this.updatingSpecies) this.Filter();
        };
        this.search.KeyDown += (_, args) =>
        {
            if (args.KeyCode is not (Keys.Down or Keys.Enter) || this.species.Items.Count == 0) return;
            this.species.Focus();
            args.SuppressKeyPress = true;
        };
        this.learnMethod.SelectedIndexChanged += (_, _) => this.ShowMoves();
        this.learnset.CurrentCellChanged += (_, _) => this.ShowSelectedMove();
        this.Shown += (_, _) =>
        {
            this.FitWorkingArea();
            this.search.Select();
        };
        this.KeyPreview = true;
        this.KeyDown += (_, args) =>
        {
            if (args.KeyCode == Keys.Escape)
            {
                args.SuppressKeyPress = true;
                this.Close();
            }
            else if (args.Control && args.KeyCode == Keys.F)
            {
                this.search.Select();
                this.search.SelectAll();
                args.SuppressKeyPress = true;
            }
        };
        this.Filter();
    }

    public void SelectPokemon(int species)
    {
        if (this.catalog.Find(species) is null) return;
        this.updatingSpecies = true;
        this.search.Clear();
        this.updatingSpecies = false;
        this.Filter(species);
    }

    public async Task SetCartridgeAsync(string? path)
    {
        if (string.Equals(path, this.requestedRom, StringComparison.OrdinalIgnoreCase)) return;
        this.requestedRom = path;
        this.artworkRom = null;
        this.ClearCartridgePictures();
        this.catalog = RubyWikiCatalog.Standard;
        this.source.Text = path is null ? "Rubin · Standarddaten" : "Rubin · ROM-Daten werden geladen …";
        this.Filter(this.selected?.Species);
        if (path is null) return;

        RubyWikiCatalog? cartridge = await Task.Run(() => ReadCartridge(path));
        if (this.IsDisposed || !string.Equals(path, this.requestedRom, StringComparison.OrdinalIgnoreCase)) return;
        this.catalog = cartridge ?? RubyWikiCatalog.Standard;
        this.artworkRom = cartridge is null ? null : path;
        this.source.Text = cartridge is null ? "Rubin · Standarddaten (ROM-Daten nicht lesbar)" : "Rubin · Daten aus deiner ROM";
        this.Filter(this.selected?.Species);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            this.sprites.Changed -= this.RefreshPictures;
            this.ClearCartridgePictures();
            this.typeHints.Dispose();
        }
        base.Dispose(disposing);
    }

    private void ClearCartridgePictures()
    {
        foreach (var (_, box) in this.pictures)
        {
            if (!box.IsDisposed) box.Image = null;
        }
        foreach (var bitmap in this.cartridgePictures.Values) bitmap?.Dispose();
        this.cartridgePictures.Clear();
    }

    private static RubyWikiCatalog? ReadCartridge(string path)
    {
        try
        {
            using var rom = File.OpenRead(path);
            return RubyWikiCatalog.ReadCartridge(rom);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            PlayerDiagnostics.Report("wiki.cartridge.unavailable", error);
            return null;
        }
    }

    private static Label TextLabel(string text, Color color) => new()
    {
        Text = text,
        Dock = DockStyle.Fill,
        ForeColor = color,
        TextAlign = ContentAlignment.MiddleLeft,
        Margin = Padding.Empty,
    };

    private static PictureBox SpriteBox() => new()
    {
        Dock = DockStyle.Fill,
        SizeMode = PictureBoxSizeMode.Zoom,
        Margin = new Padding(1),
    };

    private static PictureBox TypeIconBox() => new()
    {
        Size = new Size(27, 24),
        SizeMode = PictureBoxSizeMode.Zoom,
        Margin = new Padding(0, 0, 6, 0),
        AccessibleRole = AccessibleRole.Graphic,
    };

    private static Label TypeLabel() => new()
    {
        BackColor = DashboardTheme.Panel,
        ForeColor = DashboardTheme.Text,
        Height = 24,
        Margin = new Padding(0, 0, 6, 0),
        TextAlign = ContentAlignment.MiddleCenter,
        UseMnemonic = false,
        Visible = false,
    };

    private ToolCard BuildNavigation()
    {
        var card = new ToolCard { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(12) };
        var navigation = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
        navigation.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        navigation.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        navigation.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        navigation.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        var title = Heading("Pokédex");
        title.Dock = DockStyle.Fill;
        navigation.Controls.Add(title, 0, 0);
        navigation.Controls.Add(this.search, 0, 1);
        navigation.Controls.Add(this.speciesScroll, 0, 2);
        navigation.Controls.Add(this.searchStatus, 0, 3);
        card.Controls.Add(navigation);
        return card;
    }

    private ToolCard BuildOverview()
    {
        var card = new ToolCard { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 8), Padding = new Padding(12, 8, 12, 8) };
        var overview = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = Padding.Empty };
        overview.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 88));
        overview.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        overview.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 270));
        var identity = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Margin = Padding.Empty };
        identity.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        identity.RowStyles.Add(new RowStyle(SizeType.Absolute, 33));
        identity.RowStyles.Add(new RowStyle(SizeType.Absolute, 27));
        identity.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        this.name.AutoEllipsis = true;
        this.name.Dock = DockStyle.Fill;
        this.name.Margin = Padding.Empty;
        this.name.TextAlign = ContentAlignment.MiddleLeft;
        this.source.AutoEllipsis = true;
        this.source.TextAlign = ContentAlignment.TopLeft;
        overview.Controls.Add(this.portrait, 0, 0);
        this.types.Controls.AddRange([this.typeIcons[0], this.typeLabels[0], this.typeIcons[1], this.typeLabels[1]]);
        identity.Controls.Add(this.name, 0, 1);
        identity.Controls.Add(this.types, 0, 2);
        identity.Controls.Add(this.source, 0, 3);
        overview.Controls.Add(identity, 1, 0);
        overview.Controls.Add(this.stats, 2, 0);
        card.Controls.Add(overview);
        return card;
    }

    private ToolCard BuildEvolutions()
    {
        var card = new ToolCard { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 8), Padding = new Padding(12, 7, 12, 8) };
        var heading = Heading("Entwicklungen");
        heading.Dock = DockStyle.Top;
        heading.Height = 26;
        card.Controls.Add(this.evolutionScroll);
        card.Controls.Add(heading);
        return card;
    }

    private ToolCard BuildLearnset()
    {
        var card = new ToolCard { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(12, 8, 12, 10) };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 25));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 64));

        var header = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 2, RowCount = 1 };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 156));
        var title = Heading("Attacken");
        title.Dock = DockStyle.Fill;
        title.TextAlign = ContentAlignment.MiddleLeft;
        this.learnMethod.Items.AddRange(["Levelaufstieg", "TM und VM", "Zucht"]);
        this.learnMethod.SelectedIndex = 0;
        header.Controls.Add(title, 0, 0);
        header.Controls.Add(this.learnMethod, 1, 0);
        this.moveSummary.Padding = new Padding(0, 5, 0, 0);
        this.moveEffect.TextAlign = ContentAlignment.TopLeft;
        layout.Controls.Add(header, 0, 0);
        layout.Controls.Add(this.moveScroll, 0, 1);
        layout.Controls.Add(this.moveSummary, 0, 2);
        layout.Controls.Add(this.moveEffect, 0, 3);
        card.Controls.Add(layout);
        return card;
    }

    private static DataGridView MoveGrid()
    {
        var grid = new DataGridView
        {
            Dock = DockStyle.Fill,
            AccessibleName = "Lernliste",
            BackgroundColor = DashboardTheme.Background,
            BorderStyle = BorderStyle.None,
            ScrollBars = ScrollBars.None,
            GridColor = DashboardTheme.Border,
            CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
            ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None,
            RowHeadersVisible = false,
            ReadOnly = true,
            ShowCellToolTips = true,
            MultiSelect = false,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            AllowUserToResizeColumns = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            EnableHeadersVisualStyles = false,
            ColumnHeadersHeight = 29,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
        };
        grid.RowTemplate.Height = 27;
        grid.DefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = DashboardTheme.Background,
            ForeColor = DashboardTheme.Text,
            SelectionBackColor = DashboardTheme.Panel,
            SelectionForeColor = DashboardTheme.Text,
            Padding = new Padding(6, 0, 0, 0),
        };
        grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle(grid.DefaultCellStyle)
        {
            BackColor = DashboardTheme.Panel,
            ForeColor = DashboardTheme.Muted,
        };
        grid.AlternatingRowsDefaultCellStyle.BackColor = DashboardTheme.Surface;
        grid.Columns.AddRange(
            Column("Lernweg", 77), Column("Attacke", 110, fill: true), Column("Typ", 82),
            Column("Stärke", 63, numeric: true), Column("Genauigkeit", 103, numeric: true), Column("AP", 43, numeric: true));
        return grid;

        static DataGridViewTextBoxColumn Column(string title, int width, bool fill = false, bool numeric = false) => new()
        {
            HeaderText = title,
            Width = width,
            MinimumWidth = width,
            SortMode = DataGridViewColumnSortMode.NotSortable,
            AutoSizeMode = fill ? DataGridViewAutoSizeColumnMode.Fill : DataGridViewAutoSizeColumnMode.None,
            DefaultCellStyle = new DataGridViewCellStyle
            {
                Alignment = numeric ? DataGridViewContentAlignment.MiddleCenter : DataGridViewContentAlignment.MiddleLeft,
            },
        };
    }

    private void Filter(int? keep = null)
    {
        RubyWikiPokemon[] matches = this.catalog.Search(this.search.Text).ToArray();
        this.updatingSpecies = true;
        this.species.BeginUpdate();
        try
        {
            this.species.Items.Clear();
            this.species.Items.AddRange(matches);
            int index = Array.FindIndex(matches, entry => entry.Species == keep);
            if (matches.Length > 0) this.species.SelectedIndex = Math.Max(0, index);
        }
        finally
        {
            this.species.EndUpdate();
            this.updatingSpecies = false;
        }

        this.searchStatus.Text = matches.Length == 1 ? "1 Pokémon" : $"{matches.Length} Pokémon";
        this.speciesScroll.ResizeDocument();
        this.speciesScroll.ScrollToTop();
        this.RevealSpecies();
        this.Display(this.species.SelectedItem as RubyWikiPokemon);
    }

    private void RevealSpecies()
    {
        if (this.species.SelectedIndex >= 0)
            this.speciesScroll.RevealVertical(this.species.SelectedIndex * this.species.ItemHeight, this.species.ItemHeight);
    }

    private void DrawSpecies(object? sender, DrawItemEventArgs args)
    {
        if (args.Index < 0 || this.species.Items[args.Index] is not RubyWikiPokemon entry) return;
        bool active = args.State.HasFlag(DrawItemState.Selected);
        using var background = new SolidBrush(active ? DashboardTheme.Panel : DashboardTheme.Background);
        args.Graphics.FillRectangle(background, args.Bounds);
        var bounds = args.Bounds;
        bounds.X += 8;
        bounds.Width = Math.Max(1, bounds.Width - 8);
        TextRenderer.DrawText(args.Graphics, $"#{entry.NationalDex:000}   {entry.Name}", this.Font, bounds,
            active ? DashboardTheme.Accent : DashboardTheme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        args.DrawFocusRectangle();
    }

    private void Display(RubyWikiPokemon? entry)
    {
        this.selected = entry;
        this.article.Visible = entry is not null;
        this.empty.Visible = entry is null;
        if (entry is null) return;
        this.name.Text = $"#{entry.NationalDex:000}  {entry.Name}";
        this.stats.ShowStats(entry.Details.BaseStats);
        this.pictures.Clear();
        this.pictures.Add((entry.Species, this.portrait));
        this.ShowEvolutions(entry);
        this.RefreshPictures();
        this.ShowMoves();
    }

    private void ShowEvolutions(RubyWikiPokemon entry)
    {
        foreach (Control old in this.evolutions.Controls.Cast<Control>().ToArray()) old.Dispose();
        var links = this.catalog.EvolutionFamily(entry.Species);
        this.evolutionHeight.Height = links.Count == 0 ? 79 : 51 + Math.Min(links.Count, 3) * 47;
        this.evolutionContentHeight = Math.Max(32, links.Count * 47);
        this.evolutionScroll.ScrollToTop();
        this.evolutionScroll.ResizeDocument();
        if (links.Count == 0)
        {
            this.evolutions.Controls.Add(TextLabel("Keine Entwicklung.", DashboardTheme.Muted));
            return;
        }

        var rows = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            RowCount = links.Count,
            ColumnCount = 3,
            Margin = Padding.Empty,
        };
        rows.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 133));
        rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        rows.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 133));
        for (int i = 0; i < links.Count; i++)
        {
            var edge = links[i];
            rows.RowStyles.Add(new RowStyle(SizeType.Absolute, 47));
            rows.Controls.Add(this.EvolutionStage(edge.From), 0, i);
            rows.Controls.Add(new EvolutionCondition(edge.Requirement), 1, i);
            rows.Controls.Add(this.EvolutionStage(edge.To), 2, i);
        }
        this.evolutions.Controls.Add(rows);
    }

    private Control EvolutionStage(int species)
    {
        var stage = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        stage.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 42));
        stage.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var image = SpriteBox();
        var button = Action(RubyNames.Pokemon(species), species == this.selected?.Species ? DashboardTheme.Accent : null);
        button.Tag = species;
        button.AutoSize = false;
        button.Dock = DockStyle.Fill;
        button.Padding = Padding.Empty;
        button.AutoEllipsis = true;
        button.Click += (_, _) => this.SelectPokemon(species);
        image.Click += (_, _) => this.SelectPokemon(species);
        image.Cursor = Cursors.Hand;
        stage.Controls.Add(image, 0, 0);
        stage.Controls.Add(button, 1, 0);
        this.pictures.Add((species, image));
        return stage;
    }

    private void RefreshPictures()
    {
        if (this.selected is { } entry)
        {
            this.ShowTypeIcon(0, entry.Type1);
            this.ShowTypeIcon(1, entry.Type1 == entry.Type2 ? null : entry.Type2);
        }

        foreach (var (species, box) in this.pictures)
        {
            box.AccessibleName = RubyNames.Pokemon(species);
            if (!this.cartridgePictures.TryGetValue(species, out var sprite) && this.artworkRom is { } path)
            {
                sprite = RubyWikiArtwork.Read(path, species);
                this.cartridgePictures.Add(species, sprite);
            }
            box.Image = sprite ?? (RubyDashboardCatalog.Appearance(species) is { } appearance ? this.sprites.Find(appearance, false) : null) ?? this.placeholder;
        }
    }

    private void ShowTypeIcon(int slot, string? type)
    {
        var box = this.typeIcons[slot];
        var label = this.typeLabels[slot];
        if (type is null)
        {
            box.Visible = label.Visible = false;
            return;
        }

        var (image, name) = this.sprites.TypeIcon(type);
        if (box.AccessibleName != name)
        {
            box.AccessibleName = name;
            this.typeHints.SetToolTip(box, name);
        }
        box.Image = image;
        box.Visible = image is not null;
        label.Visible = image is null;
        if (image is null && label.Text != name)
        {
            label.Text = name;
            label.Width = TextRenderer.MeasureText(name, label.Font).Width + 12;
        }
    }

    private void ShowMoves()
    {
        this.learnset.Rows.Clear();
        if (this.selected is not { } entry) return;
        IEnumerable<(string Source, int Move)> moves = this.learnMethod.SelectedIndex switch
        {
            1 => entry.Machines.Select(machine => ($"{(machine.Hidden ? "VM" : "TM")}{machine.Number:00}", machine.Move)),
            2 => entry.EggMoves.Select(move => ("Zucht", move)),
            _ => entry.Details.Moves.OrderBy(move => move.Level).Select(move =>
                (move.Level <= 1 ? "Start" : $"Level {move.Level}", move.Move)),
        };
        foreach (var (source, id) in moves)
        {
            if (this.catalog.Move(id) is not { } move) continue;
            string accuracy = move.Accuracy == 0 ? "–" : $"{move.Accuracy} %";
            int index = this.learnset.Rows.Add(source, move.Name, move.TypeName, move.PowerText, accuracy, move.Pp);
            var row = this.learnset.Rows[index];
            row.Tag = move;
            string priority = move.Priority == 0 ? string.Empty : $" · Priorität {move.Priority:+0;-0}";
            string tooltip = $"{move.Category}{priority}\n{move.Description}";
            foreach (DataGridViewCell cell in row.Cells) cell.ToolTipText = tooltip;
        }
        this.moveScroll.ResizeDocument();
        this.moveScroll.ScrollToTop();
        if (this.learnset.Rows.Count > 0) this.learnset.CurrentCell = this.learnset.Rows[0].Cells[1];
        this.ShowSelectedMove();
    }

    private void ShowSelectedMove()
    {
        if (this.learnset.CurrentRow is { Tag: RubyWikiMove move } row)
        {
            this.moveSummary.Text = move.Name;
            this.moveEffect.Text = move.Description;
            this.moveScroll.RevealVertical(this.learnset.ColumnHeadersHeight + row.Index * row.Height, row.Height);
            return;
        }
        this.moveSummary.Text = "Keine Attacken für diese Lernmethode.";
        this.moveEffect.Text = string.Empty;
    }

    private sealed class EvolutionCondition : Label
    {
        public EvolutionCondition(string text)
        {
            this.Text = text;
            this.Dock = DockStyle.Fill;
            this.TextAlign = ContentAlignment.MiddleCenter;
            this.ForeColor = DashboardTheme.Muted;
            this.Padding = new Padding(29, 0, 29, 0);
            this.Margin = Padding.Empty;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var pen = new Pen(DashboardTheme.Accent, 1.6f) { LineJoin = System.Drawing.Drawing2D.LineJoin.Round };
            float middle = this.Height / 2f;
            float center = this.Width / 2f;
            int textWidth = TextRenderer.MeasureText(this.Text, this.Font, new Size(Math.Max(1, this.Width - this.Padding.Horizontal), 0),
                TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak).Width;
            float gap = Math.Min(center - 23, textWidth / 2f + 10);
            DrawArrow(center - gap - 17, center - gap);
            DrawArrow(center + gap, center + gap + 17);

            void DrawArrow(float start, float end)
            {
                e.Graphics.DrawLine(pen, start, middle, end, middle);
                e.Graphics.DrawLines(pen, [new PointF(end - 5, middle - 4), new PointF(end, middle), new PointF(end - 5, middle + 4)]);
            }
        }
    }
}

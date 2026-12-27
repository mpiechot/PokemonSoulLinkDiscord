using SoulLink;

namespace SoulLink.Player;

internal sealed class LinkEditorForm : ToolWindow
{
    private readonly HostLinkEditor editor;
    private readonly Dictionary<int, HostLinkRow> links;
    private readonly Dictionary<int, int> originalAreas;
    private readonly DataGridView grid = new();
    private readonly Label feedback = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Button save = DashboardTheme.Button("Links speichern");
    private readonly Button delete = DashboardTheme.Button("Link löschen");
    private readonly Button create = DashboardTheme.Button("Neuer Link");
    private readonly Button rename = DashboardTheme.Button("Umbenennen");
    private readonly Button revive = DashboardTheme.Button("Wiederbeleben");
    private readonly HashSet<Guid> revivedLinks = [];
    private Card? dragged;
    private Card? activeDrag;
    private int? draggedLink;
    private int? activeLinkDrag;
    private Point dragOrigin;
    private long lastScroll;
    private bool saving;

    public LinkEditorForm(string runName, HostLinkEditor editor, Func<EditLinksRequest, Task> store, Guid? localPlayerId = null)
        : base($"Links bearbeiten in {runName}", new Size(930, 625), resizable: true)
    {
        this.editor = localPlayerId is Guid local
            ? editor with { Players = editor.Players.OrderByDescending(player => player.Id == local).ToArray() }
            : editor;
        this.links = editor.Links.ToDictionary(row => row.Area, row => row with { Members = new(row.Members) });
        this.originalAreas = editor.Links.ToDictionary(row => row.Area, row => row.Area);
        foreach (int area in editor.Players.SelectMany(player => player.Pokemon).Select(mon => mon.MetArea)
            .Where(area => area != 255).Append(Encounter.StarterArea).Distinct())
            this.links.TryAdd(area, new HostLinkRow(area, false, []));

        this.MinimumSize = new Size(720, 474);
        this.grid.Dock = DockStyle.Fill;
        this.grid.AllowUserToAddRows = this.grid.AllowUserToDeleteRows = this.grid.AllowUserToResizeRows = false;
        this.grid.AllowDrop = true;
        this.grid.ReadOnly = true;
        this.grid.RowHeadersVisible = false;
        this.grid.MultiSelect = false;
        this.grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        this.grid.BackgroundColor = DashboardTheme.Background;
        this.grid.GridColor = DashboardTheme.Border;
        this.grid.EnableHeadersVisualStyles = false;
        this.grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle { BackColor = DashboardTheme.Surface, ForeColor = DashboardTheme.Text };
        this.grid.DefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = DashboardTheme.Panel,
            ForeColor = DashboardTheme.Text,
            SelectionBackColor = DashboardTheme.Border,
            SelectionForeColor = DashboardTheme.Text,
        };
        this.grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Link", MinimumWidth = 160, SortMode = DataGridViewColumnSortMode.NotSortable });
        foreach (var player in this.editor.Players)
            this.grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = player.Name, MinimumWidth = 130, SortMode = DataGridViewColumnSortMode.NotSortable });
        this.grid.MouseDown += (_, e) =>
        {
            var slot = this.grid.HitTest(e.X, e.Y);
            this.dragged = e.Button == MouseButtons.Left && slot.ColumnIndex > 0 && slot.RowIndex >= 0
                ? this.grid[slot.ColumnIndex, slot.RowIndex].Tag as Card : null;
            this.draggedLink = e.Button == MouseButtons.Left && slot.ColumnIndex == 0 && slot.RowIndex >= 0 &&
                this.grid.Rows[slot.RowIndex].Tag is RowTarget { Area: int area } && this.CanCorrectLink(area) ? area : null;
            this.dragOrigin = e.Location;
        };
        this.grid.MouseMove += (_, e) =>
        {
            if ((this.dragged is null && this.draggedLink is null) || e.Button != MouseButtons.Left) return;
            var motion = SystemInformation.DragSize;
            if (Math.Abs(this.dragOrigin.X - e.X) < motion.Width && Math.Abs(this.dragOrigin.Y - e.Y) < motion.Height) return;
            this.activeDrag = this.dragged;
            this.activeLinkDrag = this.draggedLink;
            this.dragged = null;
            this.draggedLink = null;
            try { this.grid.DoDragDrop("SoulLink-Link-Editor", DragDropEffects.Move); }
            finally { this.activeDrag = null; this.activeLinkDrag = null; }
        };
        this.grid.DragOver += (_, e) =>
        {
            if (this.activeDrag is not null || this.activeLinkDrag is not null) this.ScrollDuringDrag(e.Y);
            e.Effect = this.DropTarget(e) is null ? DragDropEffects.None : DragDropEffects.Move;
        };
        this.grid.DragDrop += (_, e) =>
        {
            if (this.DropTarget(e) is not { } target) return;
            if (this.activeLinkDrag is int source && target.Area is int destination) this.MoveLink(source, destination);
            else if (this.activeDrag is { } card) this.MovePokemon(card.Player, card.Pokemon, card.Area, target.Area);
        };
        this.grid.CurrentCellChanged += (_, _) => this.UpdateActions();
        this.delete.Click += (_, _) =>
        {
            if (this.grid.CurrentRow?.Tag is RowTarget { Area: int area }) this.DeleteLink(area);
        };
        this.create.Click += (_, _) =>
        {
            if (Prompt(this, "Neuer Link", "Linkname", HostLinkDraft.NameLimit) is { } name) this.CreateLink(name);
        };
        this.rename.Click += (_, _) =>
        {
            if (this.grid.CurrentRow?.Tag is RowTarget { Area: int area } &&
                Prompt(this, "Link umbenennen", "Linkname", HostLinkDraft.NameLimit, LinkName(this.links[area])) is { } name)
                this.RenameLink(area, name);
        };
        this.revive.Click += (_, _) =>
        {
            if (this.grid.CurrentRow?.Tag is RowTarget { Area: int area }) this.ReviveLink(area);
        };

        this.save.Enabled = false;
        this.save.Click += async (_, _) =>
        {
            this.saving = true;
            this.save.Enabled = this.grid.Enabled = false;
            this.UpdateActions();
            try
            {
                await store(this.Changes());
                this.saving = false;
                this.DialogResult = DialogResult.OK;
            }
            catch (Exception error) when (RunDialogs.IsActionError(error) || error is HttpRequestException or System.Text.Json.JsonException)
            {
                this.feedback.ForeColor = DashboardTheme.Danger;
                this.feedback.Text = error.Message;
            }
            finally
            {
                this.saving = false;
                if (!this.IsDisposed)
                {
                    this.save.Enabled = this.grid.Enabled = true;
                    this.UpdateActions();
                }
            }
        };
        this.FormClosing += (_, e) => e.Cancel = this.saving;
        var cancel = DashboardTheme.Button("Schließen");
        cancel.DialogResult = DialogResult.Cancel;
        this.CancelButton = cancel;
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, AutoScroll = true };
        actions.Controls.AddRange([this.save, cancel]);
        if (this.editor.SupportsLinkCorrections) actions.Controls.Add(this.delete);
        if (this.editor.SupportsFullEditing) actions.Controls.AddRange([this.create, this.rename, this.revive]);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 4, ColumnCount = 1 };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 47));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        layout.Controls.Add(new Label
        {
            Dock = DockStyle.Fill,
            Text = this.editor.SupportsFullEditing
                ? "Ziehe Pokémon auf den gewünschten Link. Ziehe die Link-Zeile am Namen, um den ganzen Link zu verschieben. Änderungen gelten nach dem Speichern."
                : this.editor.SupportsLinkCorrections
                ? "Ziehe den Fangort, um den ganzen Link zu verschieben oder zu tauschen. Ziehe einzelne Pokémon in ihrer Spalte oder nach „Unverlinkt“."
                : "Ziehe Pokémon in ihrer Spielerspalte in die gewünschte Zeile. Belegte Plätze tauschen. Zum Lösen nach „Unverlinkt“ ziehen.",
        }, 0, 0);
        layout.Controls.Add(this.grid, 0, 1);
        layout.Controls.Add(this.feedback, 0, 2);
        layout.Controls.Add(actions, 0, 3);
        if (this.editor.SupportsLinkCorrections)
        {
            layout.RowCount++;
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            layout.Controls.Add(this.CreateAreaPicker(), 0, 4);
        }
        this.Body.Controls.Add(layout);
        this.RefreshRows();
    }

    internal EditLinksRequest Changes()
    {
        if (this.editor.SupportsFullEditing)
        {
            return new EditLinksRequest(this.editor.Revision, null)
            {
                Drafts = this.links.Values.Where(row => row.Id != Guid.Empty || row.Name is not null || row.Members.Count > 0)
                    .OrderBy(row => row.Area == Encounter.StarterArea ? -1 : row.Area)
                    .Select(row => new HostLinkDraft(row.Id != Guid.Empty ? row.Id : null,
                        row.Area <= Encounter.StarterArea ? row.Area : null,
                        row.Area > Encounter.StarterArea ? LinkName(row) : row.Name,
                        new(row.Members), this.revivedLinks.Contains(row.Id))).ToArray(),
            };
        }

        var currentAreas = this.originalAreas.ToDictionary(pair => pair.Value, pair => pair.Key);
        return new EditLinksRequest(this.editor.Revision, this.links.Values
            .Where(row => !row.Locked && row.Members.Count > 0).Select(row => new HostLinkEdit(row.Area, new(row.Members))).ToArray())
        {
            Corrections = this.editor.Links.Select(row => new HostLinkCorrection(row.Area,
                currentAreas.TryGetValue(row.Area, out int destination) ? destination : null))
                .Where(row => row.Area != row.Destination).ToArray(),
        };
    }

    internal bool MoveLink(int source, int destination)
    {
        if (source == destination || !this.CanCorrectLink(source) || !this.links.TryGetValue(destination, out var target)) return false;
        this.links[destination] = this.links[source] with { Area = destination };
        this.links[source] = target with { Area = source };
        bool hasSource = this.originalAreas.Remove(source, out int sourceOrigin);
        if (this.originalAreas.Remove(destination, out int targetOrigin)) this.originalAreas[source] = targetOrigin;
        if (hasSource) this.originalAreas[destination] = sourceOrigin;
        this.ShowUnsavedChanges();
        return true;
    }

    internal bool DeleteLink(int area)
    {
        if (!this.CanCorrectLink(area)) return false;
        this.originalAreas.Remove(area);
        this.revivedLinks.Remove(this.links[area].Id);
        if (area > Encounter.StarterArea) this.links.Remove(area);
        else this.links[area] = new HostLinkRow(area, false, []);
        this.ShowUnsavedChanges();
        return true;
    }

    internal int CreateLink(string name)
    {
        int area = Math.Max(Encounter.StarterArea, this.links.Keys.Max()) + 1;
        this.links.Add(area, new HostLinkRow(area, false, []) { Name = name });
        this.ShowUnsavedChanges(area);
        return area;
    }

    internal bool RenameLink(int area, string name)
    {
        if (!this.editor.SupportsFullEditing || !this.links.TryGetValue(area, out var link)) return false;
        this.links[area] = link with { Name = name };
        this.ShowUnsavedChanges(area);
        return true;
    }

    internal bool ReviveLink(int area)
    {
        if (!this.editor.SupportsFullEditing || !this.links.TryGetValue(area, out var link) ||
            !(link.Dead || link.Failed) || !this.revivedLinks.Add(link.Id)) return false;
        this.ShowUnsavedChanges(area);
        return true;
    }

    internal bool MovePokemon(Guid player, Guid pokemon, int? sourceArea, int? targetArea)
    {
        if (sourceArea == targetArea) return false;
        var source = sourceArea is int area ? this.links[area] : null;
        var target = targetArea is int drop ? this.links[drop] : null;
        if (!this.editor.SupportsFullEditing && (source is { Locked: true } || target is { Locked: true })) return false;
        if (source is not null) source.Members.Remove(player);
        if (target is not null)
        {
            if (source is not null && target.Members.TryGetValue(player, out Guid swapped)) source.Members[player] = swapped;
            target.Members[player] = pokemon;
        }
        this.ShowUnsavedChanges(targetArea);
        return true;
    }

    private bool CanCorrectLink(int area) => this.editor.SupportsLinkCorrections &&
        this.links.TryGetValue(area, out var link) &&
        (this.originalAreas.ContainsKey(area) || link.Members.Count > 0 || link.Name is not null);

    private void UpdateActions()
    {
        HostLinkRow? link = this.grid.CurrentRow?.Tag is RowTarget { Area: int area } ? this.links.GetValueOrDefault(area) : null;
        this.create.Enabled = !this.saving;
        this.rename.Enabled = !this.saving && link is not null;
        this.revive.Enabled = !this.saving && link is not null && (link.Dead || link.Failed) && !this.revivedLinks.Contains(link.Id);
        this.delete.Enabled = !this.saving && link is not null && this.CanCorrectLink(link.Area);
    }

    private void ShowUnsavedChanges(int? selectArea = null)
    {
        this.save.Enabled = true;
        this.feedback.ForeColor = DashboardTheme.Muted;
        this.feedback.Text = "Änderungen warten auf Speichern.";
        this.RefreshRows();
        if (selectArea is int area) this.SelectArea(area);
    }

    private Control CreateAreaPicker()
    {
        var picker = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 210, DisplayMember = nameof(AreaChoice.Name) };
        picker.Items.AddRange(AreaCatalog.KnownAreas.OrderBy(area => RubyNames.Area(area), StringComparer.CurrentCultureIgnoreCase)
            .Select(area => new AreaChoice(area, RubyNames.Area(area))).ToArray());
        var add = DashboardTheme.Button("Fangort anzeigen");
        add.Enabled = false;
        picker.SelectedIndexChanged += (_, _) => add.Enabled = true;
        add.Click += (_, _) =>
        {
            if (picker.SelectedItem is not AreaChoice choice) return;
            if (this.links.TryAdd(choice.Area, new HostLinkRow(choice.Area, false, []))) this.RefreshRows();
            this.SelectArea(choice.Area);
        };
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
        panel.Controls.AddRange([picker, add]);
        return panel;
    }

    private void SelectArea(int area)
    {
        var row = this.grid.Rows.Cast<DataGridViewRow>().First(row => row.Tag is RowTarget target && target.Area == area);
        this.grid.CurrentCell = row.Cells[0];
    }

    private RowTarget? DropTarget(DragEventArgs e)
    {
        var point = this.grid.PointToClient(new Point(e.X, e.Y));
        var slot = this.grid.HitTest(point.X, point.Y);
        if (slot.RowIndex < 0 || slot.ColumnIndex < 0 || this.grid.Rows[slot.RowIndex].Tag is not RowTarget target) return null;
        if (this.activeLinkDrag is int source) return target.Area is int area && area != source ? target : null;
        return this.activeDrag is { } card && target.Area != card.Area && (this.editor.SupportsFullEditing ||
            !target.Locked && (slot.ColumnIndex == 0 || this.editor.Players[slot.ColumnIndex - 1].Id == card.Player)) ? target : null;
    }

    private void ScrollDuringDrag(int screenY)
    {
        long now = Environment.TickCount64;
        int first = this.grid.FirstDisplayedScrollingRowIndex;
        if (first < 0 || now - this.lastScroll < 110) return;
        int y = this.grid.PointToClient(new Point(0, screenY)).Y;
        int visibleRows = this.grid.DisplayedRowCount(includePartialRow: false);
        int target = y < this.grid.ColumnHeadersHeight + 23 ? Math.Max(0, first - 1)
            : y > this.grid.ClientSize.Height - 25 && first + visibleRows < this.grid.Rows.Count ? first + 1 : first;
        if (target == first) return;
        this.grid.FirstDisplayedScrollingRowIndex = target;
        this.lastScroll = now;
    }

    private void RefreshRows()
    {
        int scroll = this.grid.FirstDisplayedScrollingRowIndex;
        this.grid.Rows.Clear();
        var players = this.editor.Players;
        var restored = this.editor.Links.Where(row => this.revivedLinks.Contains(row.Id)).SelectMany(row => row.Members.Values).ToHashSet();
        foreach (var link in this.links.Values.OrderBy(row => row.Area == Encounter.StarterArea ? -1 : row.Area))
        {
            string title = LinkName(link) + (this.revivedLinks.Contains(link.Id) ? " (wird wiederbelebt)" : link.Failed ? " (gesperrt)" :
                link.Dead ? " (tot)" : !this.editor.SupportsFullEditing && link.Locked ? " (geschützt)" : "");
            int index = this.grid.Rows.Add(title);
            this.grid.Rows[index].Tag = new RowTarget(link.Area, link.Locked);
            if (link.Name is not null && link.Area <= Encounter.StarterArea)
                this.grid[0, index].ToolTipText = RubyNames.Area(link.Area);
            for (int i = 0; i < players.Length; i++)
            {
                var player = players[i];
                if (link.Members.TryGetValue(player.Id, out Guid id) && player.Pokemon.FirstOrDefault(mon => mon.Id == id) is { } pokemon)
                    this.SetCell(index, i + 1, player.Id, pokemon, link.Area, link.Locked, restored.Contains(id));
            }
        }

        var assigned = this.links.Values.SelectMany(row => row.Members.Values).ToHashSet();
        var unlinked = players.Select(player => player.Pokemon.Where(mon => (this.editor.SupportsFullEditing ? !mon.IsEgg : mon.Assignable) && !assigned.Contains(mon.Id))
            .OrderBy(mon => RubyNames.Pokemon(mon.Species), StringComparer.CurrentCultureIgnoreCase).ToArray()).ToArray();
        int rows = Math.Max(1, unlinked.Select(list => list.Length).DefaultIfEmpty().Max());
        for (int position = 0; position < rows; position++)
        {
            int index = this.grid.Rows.Add(position == 0 ? "Unverlinkt" : "");
            this.grid.Rows[index].Tag = new RowTarget(null, false);
            this.grid.Rows[index].DefaultCellStyle.BackColor = DashboardTheme.Surface;
            for (int player = 0; player < players.Length; player++)
                if (position < unlinked[player].Length)
                    this.SetCell(index, player + 1, players[player].Id, unlinked[player][position], null, false, restored.Contains(unlinked[player][position].Id));
        }
        if (scroll >= 0 && scroll < this.grid.Rows.Count) this.grid.FirstDisplayedScrollingRowIndex = scroll;
        this.UpdateActions();
    }

    private static string LinkName(HostLinkRow link) => link.Name ?? (link.Area > Encounter.StarterArea ? "Freier Link" : RubyNames.Area(link.Area));

    private void SetCell(int row, int column, Guid player, HostLinkPokemon pokemon, int? area, bool locked, bool restored)
    {
        var cell = this.grid[column, row];
        string name = RubyNames.Pokemon(pokemon.Species);
        cell.Value = name + (pokemon.Level is int level ? $" (Lv. {level})" : "") + (pokemon.Dead && !restored ? " · Tot" : "");
        cell.ToolTipText = $"{pokemon.Nickname}, {RubyNames.Area(pokemon.MetArea)}, {(pokemon.Container == Placement.Party ? "Team" : "Box")}";
        if (this.editor.SupportsFullEditing ? !pokemon.IsEgg : !locked) cell.Tag = new Card(player, pokemon.Id, area);
    }

    private sealed record Card(Guid Player, Guid Pokemon, int? Area);
    private sealed record RowTarget(int? Area, bool Locked);
    private sealed record AreaChoice(int Area, string Name);
}

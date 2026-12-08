using System.Globalization;
using SoulLink;
using SoulLink.Client;

namespace SoulLink.Player;

/// <summary>Displays the Rubin PokéNav region map and arena data.</summary>
internal sealed class RubyRunDashboard : TableLayoutPanel
{
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");
    private readonly HoennMap map = new() { Dock = DockStyle.Fill };
    private readonly RichTextBox locations = new();
    private readonly RichTextBox passport = new();
    private readonly RowStyle passportRow = new(SizeType.Absolute, 0);
    private readonly Control passportPanel;
    private ClientRunView? run;
    private int? selectedArea;
    private Color[] legendColors = [];

    public RubyRunDashboard()
    {
        this.Dock = DockStyle.Fill;
        this.BackColor = DashboardTheme.Surface;
        this.Padding = new Padding(7);
        this.ColumnCount = 1;
        this.RowCount = 3;
        this.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        this.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
        this.RowStyles.Add(this.passportRow);

        this.locations.Dock = DockStyle.Fill;
        this.locations.Multiline = true;
        this.locations.ReadOnly = true;
        this.locations.WordWrap = false;
        this.locations.DetectUrls = false;
        this.locations.BorderStyle = BorderStyle.None;
        this.locations.BackColor = DashboardTheme.Surface;
        this.locations.ForeColor = DashboardTheme.Muted;
        this.locations.TabStop = false;
        this.locations.AccessibleName = "Spielerpositionen und Geld";
        this.Controls.Add(this.map, 0, 0);
        var legend = DashboardScrollHost.ForText(this.locations);
        legend.Dock = DockStyle.Fill;
        legend.TabStop = false;
        this.Controls.Add(legend, 0, 1);
        this.passport.Dock = DockStyle.Fill;
        this.passport.ReadOnly = true;
        this.passport.DetectUrls = false;
        this.passport.BorderStyle = BorderStyle.None;
        this.passport.BackColor = DashboardTheme.Panel;
        this.passport.ForeColor = DashboardTheme.Text;
        this.passport.TabStop = false;
        this.passport.AccessibleName = "Routenpass";
        this.passportPanel = DashboardScrollHost.ForText(this.passport);
        this.passportPanel.Dock = DockStyle.Fill;
        this.passportPanel.TabStop = false;
        this.passportPanel.Visible = false;
        this.Controls.Add(this.passportPanel, 0, 2);
        this.map.AreaSelected += area =>
        {
            this.selectedArea = area;
            this.RenderPassport();
        };
    }

    public void Render(ClientView view)
    {
        if (this.Disposing || this.IsDisposed || this.locations.IsDisposed) return;
        this.run = view.Run;
        this.RenderPassport();
        var peers = view.Run?.Players ?? [];
        var positions = peers.Select(p =>
        {
            bool local = p.Id == view.LocalPlayerId;
            bool localData = local && view.IsLocalRun;
            return new MapPlayer(p.Name, localData ? view.Marker : p.Marker,
                localData ? view.Snapshot?.Area ?? p.Area : p.Area,
                localData ? view.Snapshot is not null : p.Connection == "Ready", local,
                localData ? view.Snapshot?.Position ?? p.Position : p.Position, localData ? null : p.Connection switch
                {
                    "OutOfSync" => "Anderer Spielstand",
                    "Synchronizing" => "Wartet auf Spieldaten",
                    "Stale" => "Spieldaten pausiert",
                    "Offline" => "Offline",
                    _ => null,
                }, localData ? view.Snapshot?.Money ?? p.Money : p.Money, localData ? view.Color : p.Color);
        }).ToList();
        if (!positions.Any(p => p.Local) && view.Snapshot is { } snapshot)
            positions.Insert(0, new MapPlayer(view.Player.Length > 0 ? view.Player : "Du", view.Marker,
                snapshot.Area, true, true, snapshot.Position, Money: snapshot.Money, Color: view.Color));

        this.map.UpdatePlayers(positions.ToArray(), view.Snapshot?.PokeNavFlags);
        string[] lines = positions.Count == 0 ? ["Warte auf Spielerpositionen."]
            : positions.Select(p => $"{MarkerPalette.Glyph(p.Marker)}  {p.Name}: " +
                (p.Area is int area && area != 255 ? RubyNames.Area(area) : "Warte auf Position") +
                (p.Money is int wallet ? $"  |  {wallet.ToString("N0", German)} ₽" : "") +
                (p.SyncStatus is { } status ? $" ({status})" : p.Live ? "" : " (zuletzt)")).ToArray();
        string legend = string.Join('\n', lines);
        Color[] colors = positions.Select((player, index) => HoennMap.PlayerColor(index, player)).ToArray();
        if (!this.legendColors.SequenceEqual(colors) || this.locations.Text.Replace("\r", "") != legend)
        {
            this.legendColors = colors;
            this.locations.Text = legend;
            int start = 0;
            for (int index = 0; index < positions.Count; index++)
            {
                this.locations.Select(start, lines[index].Length);
                this.locations.SelectionColor = colors[index];
                start += lines[index].Length + 1;
            }
            this.locations.Select(0, 0);
        }
    }

    private void RenderPassport()
    {
        this.passportPanel.Visible = this.selectedArea.HasValue;
        this.passportRow.Height = this.selectedArea.HasValue ? this.LogicalToDeviceUnits(100) : 0;
        if (this.selectedArea is not int area) return;

        string title = RubyNames.Area(area);
        string text = string.Join('\n', new[] { title }.Concat(RoutePassportLines(this.run, area)));
        if (this.passport.Text.Replace("\r", "") == text) return;
        this.passport.Text = text;
        this.passport.Select(0, title.Length);
        this.passport.SelectionColor = DashboardTheme.Accent;
        this.passport.Select(0, 0);
    }

    internal static string[] RoutePassportLines(ClientRunView? run, int area)
    {
        if (run is null) return ["Warte auf einen Run."];
        var link = run.Links?.FirstOrDefault(candidate => candidate.AreaId == area);
        string? blocked = link?.State switch
        {
            "FAILED" => link.FailureMessage ?? "Erstfang im Run verpasst.",
            "DEAD" => "Der Link dieses Fangorts ist tot.",
            _ => null,
        };
        var lines = new List<string>();
        if (blocked is not null) lines.Add($"Gesperrt · {blocked}");
        else if (run.Phase == RunPhase.Lobby) lines.Add("Der Run hat noch nicht begonnen.");
        foreach (var player in run.Players)
        {
            var caught = link?.Members.FirstOrDefault(member => member.PlayerId == player.Id)?.Pokemon.State;
            string status = caught is not null ? $"Gefangen · {RubyNames.PokemonWithNickname(caught)}"
                : blocked is not null ? "Gesperrt"
                : player.FirstWildAreas.Contains(area) ? "Erstencounter vorbei"
                : run.Phase is RunPhase.Active or RunPhase.Paused ? "Erstfang offen"
                : "Kein Fang erfasst";
            lines.Add($"{player.Name}  ·  {status}");
        }
        return lines.ToArray();
    }

    public void SetCartridge(string? path)
    {
        if (path is null) this.map.SetArtwork(null, null);
        else this.map.SetArtwork(RubyMapArtwork.Read(path), RubyMapArtwork.ReadLabels(path), attempted: true);
    }
}

internal sealed class RubyMapForm : ToolWindow
{
    internal RubyMapForm() : base("Hoenn-Karte", new Size(552, 402), resizable: true)
    {
        this.Body.Controls.Add(this.Map);
        this.TopMost = true;
        this.MinimumSize = new Size(350, 290);
    }

    internal RubyRunDashboard Map { get; } = new();

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE
            return parameters;
        }
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x0021)
        {
            message.Result = 3; // MA_NOACTIVATE
            return;
        }
        base.WndProc(ref message);
    }
}

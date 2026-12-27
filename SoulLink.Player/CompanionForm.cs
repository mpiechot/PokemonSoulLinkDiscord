using System.Diagnostics;
using SoulLink;
using SoulLink.Client;

namespace SoulLink.Player;

internal sealed class CompanionForm : PlayerWindow
{
    private static readonly Icon PlayerIcon = new(typeof(CompanionForm), "SoulLink.ico");
    private readonly ClientRuntime runtime;
    private readonly PortableMgba emulator;
    private readonly RomSelection rom;
    private readonly string bridgeDirectory;
    private readonly string? requestedRom;
    private readonly PlayerProfile? profile;
    private readonly PlayerProfileLibrary? profiles;
    private readonly Label status = new();
    private readonly Label gameStatus = new();
    private readonly TableLayoutPanel launcher = new() { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 3 };
    private readonly Button resumeRun;
    private readonly Button loadRun;
    private readonly Button joinFromLauncher;
    private readonly Control news;
    private readonly GameSidebar sidebar;
    private readonly EmulatorSurface surface = new();
    private readonly EmulatorDock dock;
    private readonly ArenaPanel arena;
    private RubyMapForm? map;
    private readonly RunFeed feed;
    private readonly BattlePanel battles;
    private readonly CatchVerdictPanel encounterCheck = new() { AccessibleName = "Automatischer Catch-Check" };
    private readonly RosterGrid team;
    private readonly RubySprites spriteCache;
    private readonly DiscordIcons discordIcons = new();
    private readonly ToolTip hints = new();
    private readonly Label runConnection = ConnectionLabel("Run-Server");
    private readonly Label gameConnection = ConnectionLabel("Spieldaten");
    private readonly Button checkCatch;
    private readonly Button cheats;
    private readonly Button pendingDeathButton;
    private readonly Button pendingEndButton;
    private readonly ToolStripMenuItem saveGame;
    private readonly ToolStripMenuItem rareCandy;
    private readonly ToolStripMenuItem editPlayerProfile;
    private readonly ToolStripMenuItem loadGame;
    private readonly ToolStripMenuItem loadAutosave;
    private readonly ToolStripMenuItem startGame;
    private readonly ToolStripMenuItem toggleDock;
    private readonly ToolStripMenuItem joinRun;
    private readonly ToolStripMenuItem updateMenu;
    private readonly PlayerUpdater? updater;
    private readonly string? instanceLabel;
    private readonly CancellationTokenSource updateLifetime = new();
    private readonly ContextMenuStrip programMenu = new();
    private readonly ContextMenuStrip gameMenu = new();
    private readonly Dictionary<QuickAction, ToolStripMenuItem> quickActions;
    private readonly PlayerShortcuts shortcuts;
    private readonly PlayerHotkeys hotkeys;
    private readonly System.Windows.Forms.Timer refresh = new() { Interval = 200 };
    private bool started;
    private bool launching;
    private Task? gameLaunch;
    private bool closing;
    private bool closeApproved;
    private bool dockingEnabled = true;
    private Rectangle? moveStart;
    private bool startupScriptingClosed;
    private DateTimeOffset dockUntil;
    private Process? game;
    private string? gameError;
    private string? joinError;
    private string? shutdownError;
    private string? updateStatus;
    private PlayerUpdateManifest? availableUpdate;
    private bool checkingUpdate;
    private readonly HashSet<Guid> shownDeaths = [];
    private bool deathDialogOpen;
    private DeathReasonForm? activeDeath;
    private RosterGrid? openRoster;
    private RosterView openRosterFilter;
    private HostingForm? hosting;
    private readonly HostingSession? hostingSession;
    private RulesForm? rules;
    private GroupStatisticsForm? statistics;
    private TypeChartForm? typeChart;
    private PokeWikiForm? pokeWiki;
    private PokemonDetailsForm? pokemonDetails;
    private KeyboardSettingsForm? keyboardSettings;
    private StatusEffectsForm? statusEffects;
    private RunEndForm? runEnd;
    private Task? runtimeStartup;
    private string? activeRom;
    private Guid? initialCheckpointRun;
    private DateTimeOffset nextCheckpointAttempt;
    private bool savingInitialCheckpoint;
    private bool emulatorExitReported;
    private string? emulatorStall;
    private DateTimeOffset lastFrameProgress;
    private DateTimeOffset lastEmulatorFrameProgress;
    private (string Epoch, long Frame)? lastFrame;
    private (string Epoch, long Frame)? lastEmulatorFrame;
    private PokemonTradeForm? pokemonTrade;
    private PokemonTradeOfferForm? tradeOffer;
    private Guid lastTradeOffer;
    private Guid? shownRunEnd;
    private string? stateFeedback;
    private DateTimeOffset stateFeedbackUntil;
    private bool actionRunning;
    private Guid? displayedRunId;

    public CompanionForm(ClientRuntime runtime, PortableMgba emulator, RomSelection rom, string bridgeDirectory,
        string? requestedRom, PlayerProfile? profile, string sprites, string? artworkCache = null, PlayerProfileLibrary? profiles = null,
        int? testSlot = null, HostingSession? hostingSession = null, bool restoreHosting = false,
        bool launchOnOpen = false, bool resumeOnOpen = false, string? shortcutPath = null)
    {
        this.runtime = runtime;
        this.emulator = emulator;
        this.rom = rom;
        this.bridgeDirectory = bridgeDirectory;
        this.requestedRom = requestedRom;
        this.profile = profile;
        this.profiles = profiles;
        this.hostingSession = hostingSession;
        this.updater = testSlot.HasValue ? null : PlayerUpdater.Create();
        this.instanceLabel = testSlot is int slot ? $"Testspieler {slot}" : null;
        this.dock = new EmulatorDock(this.surface);
        this.Text = this.instanceLabel is { } label ? $"SoulLink – {label}" : "SoulLink";
        this.Icon = PlayerIcon;
        this.FormBorderStyle = FormBorderStyle.None;
        var workArea = Screen.FromPoint(Cursor.Position).WorkingArea;
        this.ClientSize = new Size(Math.Min(1720, workArea.Width), Math.Min(930, workArea.Height));
        this.MinimumSize = new Size(1060, 630);
        this.StartPosition = FormStartPosition.CenterScreen;
        this.BackColor = DashboardTheme.Background;
        this.ForeColor = DashboardTheme.Text;
        this.Font = new Font("Segoe UI", 10);
        this.AutoScaleMode = AutoScaleMode.Dpi;
        this.spriteCache = new RubySprites(sprites, artworkCache);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3, ColumnCount = 3, Padding = new Padding(8) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 19));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 49));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 32));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 47));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 33));

        var bar = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 5, RowCount = 1, Margin = new Padding(0, 0, 0, 5) };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 108));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var brand = DashboardTheme.Button("SoulLink");
        brand.Name = "ProgramMenu";
        brand.AutoSize = false;
        brand.ForeColor = DashboardTheme.Accent;
        brand.Font = new Font("Segoe UI Semibold", 12);
        brand.Dock = DockStyle.Fill;
        brand.Click += (_, _) => this.programMenu.Show(brand, new Point(0, brand.Height));
        var gameButton = Button("Game", (sender, _) =>
        {
            if (sender is Control anchor) this.gameMenu.Show(anchor, new Point(0, anchor.Height));
        });
        gameButton.Name = "GameMenu";
        this.programMenu.BackColor = DashboardTheme.Panel;
        this.programMenu.ForeColor = DashboardTheme.Text;
        this.programMenu.Renderer = new ProgramMenuRenderer();
        this.gameMenu.BackColor = this.programMenu.BackColor;
        this.gameMenu.ForeColor = this.programMenu.ForeColor;
        this.gameMenu.Renderer = this.programMenu.Renderer;
        this.startGame = new ToolStripMenuItem(profile is null ? "Lokalen Spieltest starten" : "Spiel starten", null, async (_, _) => await this.StartGameAsync());
        this.toggleDock = new ToolStripMenuItem("mGBA lösen", null, (_, _) => this.ChangeDock());
        this.joinRun = new ToolStripMenuItem(profiles is null ? "Run beitreten" : "Run beitreten / wechseln", null, async (_, _) => await this.JoinOrSwitchAsync());
        this.saveGame = new ToolStripMenuItem("Schnellspeichern (Slot 1)", null, async (_, _) => await this.ChangeGameStateAsync());
        this.loadGame = new ToolStripMenuItem("Schnellladen (Slot 1)", null, async (_, _) => await this.ChangeGameStateAsync(loadSlot: 1));
        this.loadAutosave = new ToolStripMenuItem("Auto-Save laden", null, async (_, _) => await this.ChangeGameStateAsync(loadSlot: 2));
        this.rareCandy = new ToolStripMenuItem("Sonderbonbons verwenden …", null, async (_, _) => await this.UseRareCandyAsync());
        var mapAction = new ToolStripMenuItem("Karte", null, (_, _) => this.ShowMap());
        var wikiAction = new ToolStripMenuItem("PokéWiki", null, async (_, _) => await this.OpenWikiAsync());
        var openActions = new ToolStripMenuItem("Schnellaktionen …", null, (_, _) => this.ShowQuickActions())
        {
            ShortcutKeyDisplayString = PlayerShortcuts.Describe(PlayerShortcuts.SearchKey),
        };
        this.quickActions = new Dictionary<QuickAction, ToolStripMenuItem>
        {
            [QuickAction.Map] = mapAction,
            [QuickAction.Wiki] = wikiAction,
            [QuickAction.Save] = this.saveGame,
            [QuickAction.Load] = this.loadGame,
            [QuickAction.Autosave] = this.loadAutosave,
        };
        this.shortcuts = new PlayerShortcuts(shortcutPath);
        this.hotkeys = new PlayerHotkeys(this, this.IsDetachedGameWindow);
        this.ApplyShortcuts();
        this.gameMenu.Items.AddRange([
            this.saveGame, this.loadGame, this.loadAutosave, new ToolStripSeparator(),
            mapAction, wikiAction,
            new ToolStripMenuItem("Tastenbelegung …", null, (_, _) => this.OpenKeyboardSettings()),
            this.rareCandy,
            new ToolStripSeparator(), openActions,
        ]);
        this.editPlayerProfile = new ToolStripMenuItem("Spielerprofil bearbeiten …", null, async (_, _) => await this.EditPlayerProfileAsync());
        var hideLabels = new ToolStripMenuItem("Namensschilder ausblenden") { Checked = this.runtime.HideOverworldLabels };
        hideLabels.Click += async (_, _) =>
        {
            await this.RunActionAsync(() =>
            {
                this.runtime.SetHideOverworldLabels(!this.runtime.HideOverworldLabels);
                hideLabels.Checked = this.runtime.HideOverworldLabels;
                return Task.CompletedTask;
            });
        };
        bool inputSettingsOpening = false;
        var inputSettings = new ToolStripMenuItem("Gamepads in mGBA …", null, async (_, _) =>
        {
            if (this.closing || this.game is not { HasExited: false } game) return;
            inputSettingsOpening = true;
            try
            {
                if (await this.dock.OpenInputSettingsAsync(game).WaitAsync(TimeSpan.FromSeconds(4))) return;
            }
            catch (TimeoutException) { }
            finally { inputSettingsOpening = false; }
            if (!this.closing)
                ToolWindow.Notice(this, "Tastatur und Controller", "Öffne in mGBA „Werkzeuge → Einstellungen“ und wähle „Tastatur“ oder „Gamepads“.");
        });
        var hostMenu = this.MenuGroup("Gastgeber", new ToolStripMenuItem("ROM-Generator", null, (_, _) =>
        {
            if (!this.closing) RomGeneratorForm.Open(this);
        }));
        this.programMenu.Items.AddRange([this.joinRun, this.startGame, hostMenu]);
        if (profiles is not null)
        {
            hostMenu.DropDownItems.Insert(0, new ToolStripMenuItem("Run-Verwaltung", null, async (_, _) => await this.OpenHostingAsync()));
            this.programMenu.Items.Add(new ToolStripMenuItem("Run-Server neu verbinden", null, async (_, _) =>
            {
                if (!this.closing) await this.RunActionAsync(() => this.runtime.ReconnectAsync());
            }));
        }

        var emulatorMenu = this.MenuGroup("mGBA", this.toggleDock, inputSettings);
        emulatorMenu.DropDownOpening += (_, _) => inputSettings.Enabled = this.game is { HasExited: false } && !inputSettingsOpening;
        var settingsMenu = this.MenuGroup("Einstellungen", new ToolStripMenuItem("Einrichtung", null, this.OpenSetup), this.editPlayerProfile, hideLabels);
        this.updateMenu = new ToolStripMenuItem("Nach Updates suchen", null, async (_, _) => await this.CheckUpdatesAsync(interactive: true));
        var diagnostics = new ToolStripMenuItem("Diagnoseprotokoll öffnen", null, (_, _) =>
        {
            try { PlayerDiagnostics.OpenDirectory(); }
            catch (Exception error) when (RunDialogs.IsActionError(error) || error is System.ComponentModel.Win32Exception)
            {
                ToolWindow.Notice(this, "Diagnoseprotokoll", "Der Protokollordner konnte nicht geöffnet werden.");
            }
        });
        var helpMenu = this.MenuGroup("Hilfe und Updates", this.updateMenu, diagnostics,
            new ToolStripMenuItem("Testspieler öffnen", null, (_, _) => this.RunPlayerTestInstance()));
        this.programMenu.Items.AddRange([emulatorMenu, settingsMenu, helpMenu]);
        this.status.Dock = DockStyle.Fill;
        this.status.ForeColor = DashboardTheme.Muted;
        this.status.TextAlign = ContentAlignment.MiddleLeft;
        this.status.AutoEllipsis = true;
        this.status.Padding = new Padding(9, 0, 0, 0);
        this.status.MouseDown += (_, args) => { if (args.Button == MouseButtons.Left) ToolWindow.DragWindow(this.Handle); };
        this.status.DoubleClick += (_, _) => this.ToggleMaximize();
        var navigation = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false };
        this.checkCatch = Button("Catch-Check", (_, _) =>
        {
            if (this.closing || this.displayedRunId is not Guid runId) return;
            using var dialog = new CatchCheckForm(this.runtime, runId);
            dialog.ShowDialog(this);
        });
        this.pendingDeathButton = Button("Todesfall prüfen", (_, _) => this.ReviewDeath());
        this.pendingEndButton = Button("Run abschließen", (_, _) => this.ReviewRunEnd());
        this.cheats = Button("Cheats", (_, _) =>
        {
            if (this.closing || this.game is not { HasExited: false } || !this.runtime.CanAddPcItems) return;
            using var dialog = new ItemMenuForm(this.runtime, this.spriteCache);
            dialog.ShowDialog(this);
        });
        this.hints.SetToolTip(this.cheats, "Je 99 Items ins Item-Lager oder in den Rucksack legen");
        navigation.Controls.AddRange([
            Button("Statistik", (_, _) =>
            {
                if (this.closing) return;
                if (this.statistics is null || this.statistics.IsDisposed)
                    this.statistics = new GroupStatisticsForm(this.runtime.GroupStatisticsAsync, this.runtime.GroupTimelineAsync);
                this.ShowTool(this.statistics);
            }),
            Button("Regeln", (_, _) =>
            {
                if (this.rules is null || this.rules.IsDisposed) this.rules = new RulesForm(this.runtime);
                ShowTool(this.rules);
            }),
            Button("Typen", (_, _) =>
            {
                if (this.typeChart is null || this.typeChart.IsDisposed) this.typeChart = new TypeChartForm(this.spriteCache);
                ShowTool(this.typeChart);
            }),
            Button("Effekte", (_, _) =>
            {
                if (this.statusEffects is null || this.statusEffects.IsDisposed) this.statusEffects = new StatusEffectsForm();
                ShowTool(this.statusEffects);
            }),
            Button("Poké-Tausch", (_, _) =>
            {
                if (this.closing) return;
                if (this.pokemonTrade is null || this.pokemonTrade.IsDisposed)
                {
                    this.pokemonTrade = new PokemonTradeForm(this.runtime, this.spriteCache);
                    this.dock.RestoreFocusAfterClosing(this.pokemonTrade);
                }
                this.ShowTool(this.pokemonTrade);
                this.RenderTrade(this.runtime.Status(), reopenOffer: true);
            }),
            this.cheats, this.checkCatch, this.pendingDeathButton, this.pendingEndButton,
        ]);
        var chrome = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(3, 0, 0, 0) };
        var minimize = DashboardTheme.IconButton(DashboardIcon.Minimize, "Minimieren", DashboardTheme.Panel, DashboardTheme.Border, DashboardTheme.Text);
        var maximize = DashboardTheme.IconButton(DashboardIcon.Maximize, "Maximieren oder wiederherstellen", DashboardTheme.Panel, DashboardTheme.Border, DashboardTheme.Text);
        var close = DashboardTheme.IconButton(DashboardIcon.Close, "Schließen", Color.FromArgb(96, 38, 51), Color.FromArgb(155, 47, 65), DashboardTheme.Text);
        minimize.Click += (_, _) => this.WindowState = FormWindowState.Minimized;
        maximize.Click += (_, _) => this.ToggleMaximize();
        close.Click += (_, _) => this.Close();
        foreach (var button in new[] { minimize, maximize, close }) this.hints.SetToolTip(button, button.AccessibleName);
        chrome.Controls.AddRange([minimize, maximize, close]);
        bar.Controls.Add(brand, 0, 0);
        bar.Controls.Add(gameButton, 1, 0);
        bar.Controls.Add(this.status, 2, 0);
        bar.Controls.Add(navigation, 3, 0);
        bar.Controls.Add(chrome, 4, 0);

        this.surface.Dock = DockStyle.Fill;
        this.surface.BackColor = Color.FromArgb(8, 14, 21);
        this.gameStatus.Dock = DockStyle.Fill;
        this.gameStatus.TextAlign = ContentAlignment.MiddleCenter;
        this.gameStatus.ForeColor = DashboardTheme.Muted;
        this.gameStatus.Padding = new Padding(24);
        this.surface.Controls.Add(this.gameStatus);
        this.resumeRun = Button("Run fortsetzen", async (_, _) =>
        {
            if (this.LastRunWithSave() is not Guid last) { this.Render(); return; }
            if (this.profiles is null) await this.StartGameAsync(resume: true);
            else await this.SwitchProfileAsync(last, resume: true);
        });
        this.resumeRun.ForeColor = DashboardTheme.Accent;
        this.loadRun = Button("Run laden", async (_, _) => await this.JoinOrSwitchAsync(ProfilePickerMode.Load));
        this.joinFromLauncher = Button("Run beitreten", async (_, _) => await this.JoinOrSwitchAsync(ProfilePickerMode.Join));
        var launchActions = new FlowLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown, WrapContents = false,
            Anchor = AnchorStyles.None, Margin = new Padding(0),
        };
        foreach (var button in new[] { this.resumeRun, this.loadRun, this.joinFromLauncher })
        {
            button.AutoSize = false;
            button.Size = new Size(190, 42);
            button.Margin = new Padding(0, 4, 0, 4);
            launchActions.Controls.Add(button);
        }
        this.launcher.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        this.launcher.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        this.launcher.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        this.launcher.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        this.launcher.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        this.launcher.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        this.launcher.Controls.Add(launchActions, 1, 1);
        this.surface.Controls.Add(this.launcher);
        this.launcher.BringToFront();
        this.surface.SizeChanged += (_, _) => this.dock.Resize();
        this.surface.GameClicked += () => this.dock.FocusGame();
        this.arena = new ArenaPanel(this.discordIcons) { Dock = DockStyle.Fill };
        this.feed = new RunFeed(this.discordIcons, this.spriteCache) { Dock = DockStyle.Fill, BackColor = DashboardTheme.Surface };
        this.battles = new BattlePanel(this.spriteCache, this.discordIcons.Get("unknown-pokemon")) { Dock = DockStyle.Fill };
        this.battles.PokemonOpened += async (player, pokemon) => await this.ShowPokemonAsync(this, player, pokemon);
        this.team = new RosterGrid(this.spriteCache, this.discordIcons.Get("unknown-pokemon")) { Dock = DockStyle.Fill };
        this.team.PokemonOpened += async (player, pokemon) => await this.ShowPokemonAsync(this, player, pokemon);
        var places = Button("Fangorte", (_, _) => this.ShowPlaces());
        places.Font = new Font("Segoe UI", 8.5f);
        places.Margin = new Padding(0);
        this.news = Section("Newsfeed", this.feed, places);
        var teamPanel = Section("Aktuelles Team", this.team,
            this.RosterButton(DashboardIcon.Box, "Box", RosterView.Box, DashboardTheme.Accent),
            this.RosterButton(DashboardIcon.Skull, "Tot", RosterView.Dead, DashboardTheme.Text),
            this.RosterButton(DashboardIcon.Sparkle, "Shinies", RosterView.Shiny, DashboardTheme.Gold));
        this.sidebar = new GameSidebar(this.arena, this.encounterCheck, Section("Live-Kämpfe", this.battles), teamPanel);

        var footer = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0), Padding = new Padding(7, 4, 0, 0) };
        footer.Controls.AddRange([this.runConnection, this.gameConnection]);
        layout.Controls.Add(bar, 0, 0);
        layout.SetColumnSpan(bar, 3);
        layout.Controls.Add(this.news, 0, 1);
        layout.Controls.Add(this.surface, 1, 1);
        layout.Controls.Add(this.sidebar, 2, 1);
        layout.Controls.Add(footer, 0, 2);
        layout.SetColumnSpan(footer, 3);
        this.Controls.Add(layout);


        this.refresh.Tick += (_, _) => this.RefreshGame();
        this.Activated += (_, _) =>
        {
            if (!this.closing && !this.launching && this.game is not { HasExited: false }) this.Render();
        };
        this.Shown += async (_, _) =>
        {
            if (launchOnOpen || this.requestedRom is not null) await this.StartGameAsync(path: this.requestedRom, resume: resumeOnOpen);
            else if (this.runtime.Status().Registered)
            {
                try { await this.StartRuntimeAsync(); }
                catch (Exception error) when (RunDialogs.IsActionError(error))
                {
                    this.joinError = "Die Verbindung zum gespeicherten Run konnte nicht gestartet werden.";
                    this.Render();
                }
            }
            if (restoreHosting) await this.OpenHostingAsync();
            await this.CheckUpdatesAsync(interactive: false);
        };
        this.Render();
    }

    internal bool IsGameDocked => this.dock.Attached;
    internal string ConnectionStatus => this.status.Text;

    internal Guid? RequestedProfile { get; private set; }
    internal ToolStripItemCollection ProgramMenuItems => this.programMenu.Items;
    internal ToolStripItemCollection GameMenuItems => this.gameMenu.Items;
    internal bool RequestedResume { get; private set; }

    internal HostingSession? NextHostingSession { get; private set; }

    internal bool RestoreHosting { get; private set; }
    internal StagedPlayerUpdate? PendingUpdate { get; private set; }

    private async Task CheckUpdatesAsync(bool interactive)
    {
        if (this.closing || this.checkingUpdate) return;
        if (this.updater is not { } service)
        {
            if (interactive)
            {
                string message = this.instanceLabel is not null
                    ? "Suche im Hauptfenster von SoulLink nach Updates."
                    : "Diese EXE ist ein lokaler Build. Für die Update-Suche brauchst du eine SoulLink-EXE mit eingerichtetem Update-Server.";
                ToolWindow.Notice(this, "SoulLink-Update", message);
            }
            return;
        }
        this.checkingUpdate = true;
        this.updateMenu.Enabled = false;
        try
        {
            using var check = CancellationTokenSource.CreateLinkedTokenSource(this.updateLifetime.Token);
            check.CancelAfter(TimeSpan.FromSeconds(8));
            this.availableUpdate ??= await service.CheckAsync(check.Token);
            if (this.closing || this.IsDisposed) return;
            if (this.availableUpdate is not { } offer)
            {
                if (interactive) ToolWindow.Notice(this, "SoulLink-Update", "Deine SoulLink-Version ist aktuell.");
                return;
            }
            this.updateMenu.Text = $"Update {offer.Version} installieren";
            if (!interactive) return;
            if (PlayerInstance.HasTestPlayers())
            {
                ToolWindow.Notice(this, "SoulLink-Update", "Schließe die SoulLink-Testfenster vor dem Update.");
                return;
            }
            if (!ToolWindow.Confirm(this, "SoulLink aktualisieren",
                $"Version {offer.Version} ist verfügbar. Speichere zuerst im Spiel. SoulLink beendet mGBA und startet nach der Installation neu.",
                "Update installieren")) return;

            this.updateStatus = $"Update {offer.Version} wird heruntergeladen … 0 %";
            this.status.Text = this.updateStatus;
            using var download = CancellationTokenSource.CreateLinkedTokenSource(this.updateLifetime.Token);
            download.CancelAfter(TimeSpan.FromMinutes(12));
            var progress = new Progress<int>(percent =>
            {
                if (!this.checkingUpdate || this.closing || this.IsDisposed) return;
                this.updateStatus = percent == 100
                    ? $"Update {offer.Version} wird geprüft …"
                    : $"Update {offer.Version} wird heruntergeladen … {percent} %";
                this.status.Text = this.updateStatus;
            });
            var staged = await service.StageAsync(offer, progress, download.Token);
            if (this.closing || this.IsDisposed || PlayerInstance.HasTestPlayers())
            {
                PlayerUpdater.CleanStage(staged.Directory);
                if (!this.closing && !this.IsDisposed)
                    ToolWindow.Notice(this, "SoulLink-Update", "Schließe die SoulLink-Testfenster vor dem Update.");
                return;
            }
            this.PendingUpdate = staged;
            this.Close();
        }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException or
            System.Text.Json.JsonException or OperationCanceledException or UnauthorizedAccessException)
        {
            this.availableUpdate = null;
            if (interactive && !this.closing && !this.IsDisposed)
                ToolWindow.Notice(this, "SoulLink-Update", error is OperationCanceledException ? "Zeitüberschreitung beim Update." : error.Message);
        }
        finally
        {
            this.checkingUpdate = false;
            this.updateStatus = null;
            if (!this.IsDisposed && !this.closing)
            {
                this.updateMenu.Enabled = true;
                if (this.availableUpdate is null) this.updateMenu.Text = "Nach Updates suchen";
                this.Render();
            }
        }
    }

    private async Task JoinOrSwitchAsync(ProfilePickerMode mode = ProfilePickerMode.Both)
    {
        if (this.closing) return;
        if (this.profiles is null)
        {
            await this.OpenIdentityAsync();
            return;
        }
        Guid current = this.profile?.Id ?? Guid.Empty;
        var view = this.runtime.Status();
        using var dialog = new ProfilePicker(this.profiles, current, this.profile is { } profile ? view with { Server = profile.Server } : view, mode);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        if (dialog.OpenGroupRuns)
        {
            await this.OpenHostingAsync();
            return;
        }

        bool resume = false;
        if (dialog.LoadSavedProfile)
        {
            try { resume = this.emulator.HasResumeState(this.rom.ForProfile(dialog.SelectedProfile).Read()); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        await this.SwitchProfileAsync(dialog.SelectedProfile, resume: resume);
    }

    private async Task OpenHostingAsync()
    {
        if (this.closing || this.profiles is null) return;
        bool firstOpen = this.hosting is null;
        this.hosting ??= new HostingForm(this.profiles, this.profile?.Server ?? this.runtime.Status().Server, this.hostingSession,
            id => this.SwitchProfileAsync(id), this.runtime.PlayerIdForRun);
        this.ShowTool(this.hosting);
        if (firstOpen && this.hostingSession is not null) await this.hosting.ConnectAsync();
    }

    private async Task SwitchProfileAsync(Guid selection, bool resume = false)
    {
        if (this.closing) return;
        Guid current = this.profile?.Id ?? Guid.Empty;
        if (selection == current)
        {
            if (this.game is not { HasExited: false }) await this.StartGameAsync(resume: resume);
            else await this.OpenIdentityAsync();
            return;
        }
        if (this.game is { HasExited: false } &&
            !ToolWindow.Confirm(this, "Run wechseln", "Hast du im Spiel gespeichert? Beim Run-Wechsel wird mGBA geschlossen.", "Run wechseln")) return;
        this.RequestedProfile = selection;
        this.RequestedResume = resume;
        this.NextHostingSession = this.hosting?.Session ?? this.hostingSession;
        this.RestoreHosting = this.hosting?.Visible == true;
        this.Close();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (e.Cancel || this.closeApproved) return;
        if (e.CloseReason == CloseReason.WindowsShutDown)
        {
            if (this.game is { } shuttingDown) this.dock.RequestGameClose(shuttingDown);
            return;
        }
        e.Cancel = true;
        if (this.closing) return;
        this.closing = true;
        PlayerDiagnostics.Report("player.close.requested");
        this.refresh.Stop();
        this.status.Text = "mGBA wird beendet …";
        this.BeginInvoke((Action)(async () => await this.ClosePlayerAsync()));
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        this.updateLifetime.Cancel();
        this.updateLifetime.Dispose();
        this.updater?.Dispose();
        this.hotkeys.Dispose();
        this.refresh.Dispose();
        this.dock.Dispose();
        this.game?.Dispose();
        this.programMenu.Dispose();
        this.gameMenu.Dispose();
        this.hints.Dispose();
        this.spriteCache.Dispose();
        this.discordIcons.Dispose();
        base.OnFormClosed(e);
    }

    private async Task ClosePlayerAsync()
    {
        try
        {
            if (this.gameLaunch is not null) await this.gameLaunch;
            if (this.game is { HasExited: false } game)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                await this.dock.CloseGameAsync(game, timeout.Token);
            }
            this.status.Text = "Serververbindung und Lesebrücke werden beendet …";
            await this.runtime.StopAsync(CancellationToken.None);
            this.closeApproved = true;
            this.Close();
        }
        catch (Exception error) when (error is OperationCanceledException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            PlayerDiagnostics.Report("player.close.failed", error);
            this.RequestedProfile = null;
            this.closing = false;
            this.updateMenu.Enabled = true;
            if (this.PendingUpdate is { } update)
            {
                PlayerUpdater.CleanStage(update.Directory);
                this.PendingUpdate = null;
            }
            this.shutdownError = "Beenden noch nicht abgeschlossen. Prüfe mGBA und versuche es erneut.";
            this.Render();
            if (this.started) this.refresh.Start();
        }
    }

    private ToolStripMenuItem MenuGroup(string text, params ToolStripItem[] items)
    {
        var group = new ToolStripMenuItem(text);
        group.DropDownItems.AddRange(items);
        group.DropDown.Renderer = this.programMenu.Renderer;
        group.DropDown.BackColor = this.programMenu.BackColor;
        group.DropDown.ForeColor = this.programMenu.ForeColor;
        return group;
    }

    private static Button Button(string text, EventHandler clicked)
    {
        var button = DashboardTheme.Button(text);
        button.Height = 32;
        button.Margin = new Padding(2, 4, 2, 0);
        button.Click += clicked;
        return button;
    }

    private Button RosterButton(DashboardIcon icon, string title, RosterView filter, Color foreground)
    {
        var button = DashboardTheme.IconButton(icon, title, DashboardTheme.Panel, DashboardTheme.Border, foreground);
        button.Size = new Size(30, 24);
        button.Margin = new Padding(2, 0, 0, 0);
        button.Click += (_, _) => this.ShowRoster(title, filter);
        this.hints.SetToolTip(button, title);
        return button;
    }

    private static Control Section(string name, Control contents, params Button[] actions)
    {
        var panel = new RoundedSection { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1, BackColor = DashboardTheme.Surface, Padding = new Padding(6) };
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 31));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var heading = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = new Padding(0) };
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        heading.Controls.Add(new Label { Text = name, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = DashboardTheme.Text }, 0, 0);
        var buttons = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.Right, WrapContents = false, Margin = new Padding(0) };
        buttons.Controls.AddRange(actions);
        heading.Controls.Add(buttons, 1, 0);
        panel.Controls.Add(heading, 0, 0);
        panel.Controls.Add(contents, 0, 1);
        return panel;
    }

    private void ShowTool(Form tool)
    {
        if (this.closing) return;
        if (!tool.Visible) tool.Show(this);
        tool.Activate();
    }

    private void OpenKeyboardSettings()
    {
        if (this.closing) return;
        try
        {
            if (this.keyboardSettings is null || this.keyboardSettings.IsDisposed)
            {
                var keyboard = this.emulator.Keyboard;
                this.keyboardSettings = new KeyboardSettingsForm(keyboard, keyboard.Read(this.emulator.ExecutablePath));
                this.dock.RestoreFocusAfterClosing(this.keyboardSettings);
            }
            this.ShowTool(this.keyboardSettings);
        }
        catch (Exception error) when (RunDialogs.IsActionError(error))
        {
            PlayerDiagnostics.Report("keyboard.open.failed", error);
            ToolWindow.Notice(this, "Tastenbelegung", "Die gespeicherte Tastenbelegung konnte nicht geöffnet werden.");
        }
    }

    private bool IsDetachedGameWindow(nint window) =>
        !this.dock.Attached && this.game is { HasExited: false } process && EmulatorDock.IsMainWindow(window, process);

    private void ApplyShortcuts()
    {
        this.hotkeys.SetBindings(this.shortcuts.Bindings);
        foreach (var action in this.quickActions)
            action.Value.ShortcutKeyDisplayString = PlayerShortcuts.Describe(this.shortcuts.Bindings.GetValueOrDefault(action.Key));
    }

    private void ShowQuickActions()
    {
        if (this.closing || !this.Enabled) return;
        var options = this.quickActions.Select(action => new QuickActionOption(action.Key, action.Value.Text ?? "", action.Value.Enabled,
            this.shortcuts.Bindings.GetValueOrDefault(action.Key))).ToArray();
        nint foreground = PlayerHotkeys.GetForegroundWindow();
        bool refocusDetachedGame = this.IsDetachedGameWindow(foreground);
        using var search = new QuickActionsForm(options);
        var result = search.ShowDialog(this);
        if (this.closing || this.IsDisposed) return;
        if (result == DialogResult.Retry)
        {
            using var settings = new ShortcutSettingsForm(this.shortcuts, options);
            if (settings.ShowDialog(this) == DialogResult.OK) this.ApplyShortcuts();
        }
        if (search.SelectedAction != QuickAction.Wiki)
        {
            if (refocusDetachedGame && this.IsDetachedGameWindow(foreground)) PlayerHotkeys.SetForegroundWindow(foreground);
            else this.dock.FocusGame();
        }
        if (result == DialogResult.OK && search.SelectedAction is QuickAction chosen &&
            this.quickActions.TryGetValue(chosen, out var item) && item.Enabled)
            item.PerformClick();
    }

    private void ShowMap()
    {
        if (this.closing) return;
        if (this.map is null || this.map.IsDisposed)
        {
            this.map = new RubyMapForm
            {
                StartPosition = FormStartPosition.Manual,
                Location = this.PointToScreen(new Point(16, 54)),
            };
            this.map.Map.SetCartridge(this.activeRom);
        }
        this.map.Map.Render(this.runtime.Status());
        if (!this.map.Visible) this.map.Show(this);
        this.dock.FocusGame();
    }

    private async Task OpenWikiAsync(int? species = null, Form? modalOwner = null)
    {
        if (this.closing) return;
        string? cartridge = this.activeRom;
        try
        {
            cartridge ??= this.rom.Read();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            PlayerDiagnostics.Report("wiki.rom-selection.unavailable", error);
        }

        var placeholder = this.discordIcons.Get("unknown-pokemon");
        if (modalOwner is not null)
        {
            using var dialog = new PokeWikiForm(this.spriteCache, placeholder);
            if (species is int chosen) dialog.SelectPokemon(chosen);
            dialog.Shown += async (_, _) => await dialog.SetCartridgeAsync(cartridge);
            dialog.ShowDialog(modalOwner);
            return;
        }

        if (this.pokeWiki is null || this.pokeWiki.IsDisposed)
        {
            this.pokeWiki = new PokeWikiForm(this.spriteCache, placeholder);
            this.dock.RestoreFocusAfterClosing(this.pokeWiki);
            species ??= CurrentWikiSpecies(this.runtime.Status().Snapshot);
        }

        if (species is int selectedSpecies) this.pokeWiki.SelectPokemon(selectedSpecies);
        this.ShowTool(this.pokeWiki);
        await this.pokeWiki.SetCartridgeAsync(cartridge);
    }

    private static int? CurrentWikiSpecies(GameSnapshot? snapshot)
    {
        if (snapshot is { InBattle: true, Battle: { HideOpponent: false } battle } &&
            battle.Combatants.FirstOrDefault(mon => (mon.Position & 1) != 0 && SpeciesCatalog.IsValid(mon.Species)) is { } opponent)
            return opponent.Species;
        return snapshot?.Pokemon.FirstOrDefault(mon => mon.Container == Placement.Party && !mon.IsEgg)?.Species;
    }

    private async Task ChangeGameStateAsync(int? loadSlot = null)
    {
        if (this.closing) return;
        try
        {
            this.dock.FocusGame();
            if (loadSlot is int slot)
            {
                await this.runtime.LoadSlotAsync(slot, this.updateLifetime.Token);
                PlayerDiagnostics.Report($"save.slot{slot}.loaded");
                this.stateFeedback = slot == 2 ? "Auto-Save aus Slot 2 geladen." : "Spielstand aus Slot 1 geladen.";
            }
            else
            {
                await this.runtime.SaveSlotOneAsync(this.updateLifetime.Token);
                PlayerDiagnostics.Report("save.slot1.written");
                this.stateFeedback = "Spielstand in mGBA auf Slot 1 gespeichert.";
            }
        }
        catch (Exception error) when (RunDialogs.IsActionError(error))
        {
            PlayerDiagnostics.Report(loadSlot is int slot ? $"save.slot{slot}.load-failed" : "save.slot1.write-failed", error);
            this.stateFeedback = error.Message;
        }
        if (this.closing) return;
        this.stateFeedbackUntil = DateTimeOffset.UtcNow.AddSeconds(5);
        this.dock.FocusGame();
        this.Render();
    }

    private async Task UseRareCandyAsync()
    {
        if (this.closing || !this.rareCandy.Enabled) return;
        try
        {
            int stock = await this.runtime.RareCandyAsync(0, this.updateLifetime.Token);
            if (this.closing || this.IsDisposed) return;
            if (stock == 0)
            {
                ToolWindow.Notice(this, "Sonderbonbons verwenden", "Im Beutel sind keine Sonderbonbons mehr.");
                return;
            }

            using var dialog = new RareCandyForm(stock);
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            int count = await this.runtime.RareCandyAsync(dialog.Count, this.updateLifetime.Token);
            this.stateFeedback = $"Bis zu {count} Sonderbonbons. Wähle im Spiel das Pokémon.";
            this.stateFeedbackUntil = DateTimeOffset.UtcNow.AddSeconds(12);
            if (!this.closing && !this.IsDisposed) this.Render();
        }
        catch (Exception error) when (RunDialogs.IsActionError(error) || error is System.Net.Sockets.SocketException)
        {
            if (!this.closing && !this.IsDisposed) ToolWindow.Notice(this, "Sonderbonbons verwenden", error.Message);
        }
        finally
        {
            if (!this.closing && !this.IsDisposed) this.dock.FocusGame();
        }
    }

    private static Label ConnectionLabel(string name) => new()
    {
        Text = name,
        AutoSize = true,
        Tag = name,
        Margin = new Padding(0, 0, 16, 0),
    };

    private void SetConnection(Label label, bool online, string help)
    {
        string name = (string)label.Tag!;
        label.Text = name + ": ●";
        label.ForeColor = online ? DashboardTheme.Accent : DashboardTheme.Danger;
        string tooltip = online ? name + " verbunden." : help;
        label.AccessibleDescription = tooltip;
        if (this.hints.GetToolTip(label) != tooltip) this.hints.SetToolTip(label, tooltip);
    }

    private void ShowRoster(string title, RosterView filter)
    {
        if (this.closing) return;
        using var dialog = new ToolWindow(title, new Size(Math.Clamp(this.ClientSize.Width - 150, 680, 1320), 610));
        var roster = new RosterGrid(this.spriteCache, this.discordIcons.Get("unknown-pokemon")) { Dock = DockStyle.Fill };
        roster.PokemonOpened += async (player, pokemon) => await this.ShowPokemonAsync(dialog, player, pokemon);
        dialog.Body.Controls.Add(roster);
        this.openRoster = roster;
        this.openRosterFilter = filter;
        roster.Render(this.runtime.Status(), filter);
        try { dialog.ShowDialog(this); }
        finally { this.openRoster = null; }
    }

    internal async Task ShowPokemonAsync(Form owner, Guid player, PokemonState pokemon)
    {
        if (this.closing) return;
        var view = this.runtime.Status();
        bool partner = player != Guid.Empty && player != view.LocalPlayerId;
        string? romPath = this.rom.Read();
        Func<CancellationToken, Task<PokemonRomDetails?>>? lookup = partner && view.Run is { } run
            ? token => this.runtime.PartnerPokemonDetailsAsync(run.Id, player, pokemon.Species, token) : null;
        if (owner == this)
        {
            if (this.pokemonDetails is null || this.pokemonDetails.IsDisposed)
            {
                this.pokemonDetails = new PokemonDetailsForm
                {
                    StartPosition = FormStartPosition.Manual,
                    Location = this.PointToScreen(new Point(this.LogicalToDeviceUnits(16), this.LogicalToDeviceUnits(54))),
                };
                this.pokemonDetails.WikiRequested += species => this.OpenWikiAsync(species);
                this.dock.RestoreFocusAfterClosing(this.pokemonDetails);
            }
            var update = this.pokemonDetails.DisplayAsync(pokemon, romPath, lookup);
            if (!this.pokemonDetails.Visible) this.ShowTool(this.pokemonDetails);
            await update;
            return;
        }

        using var dialog = new PokemonDetailsForm();
        dialog.WikiRequested += species => this.OpenWikiAsync(species, dialog);
        dialog.Shown += async (_, _) => await dialog.DisplayAsync(pokemon, romPath, lookup);
        dialog.ShowDialog(owner);
    }

    private void ShowPlaces()
    {
        if (this.closing) return;
        using var dialog = new ToolWindow("Fangorte", new Size(540, 380));
        var tags = new FlowLayoutPanel { Padding = new Padding(4), BackColor = DashboardTheme.Surface };
        var scroll = new DashboardScrollHost(tags, width => tags.GetPreferredSize(new Size(width, 0)).Height)
        {
            Dock = DockStyle.Fill,
            AccessibleName = "Fangorte",
        };
        dialog.Body.Controls.Add(scroll);
        (int Area, bool Failed)[]? displayed = null;
        void RenderPlaces()
        {
            var run = this.runtime.Status().Run;
            var failed = (run?.Links ?? []).Where(link => link.State == "FAILED").Select(link => link.AreaId).ToHashSet();
            var places = (run?.CaughtAreas ?? []).Select(area => (Area: area, Failed: failed.Contains(area))).ToArray();
            if (displayed is not null && displayed.SequenceEqual(places)) return;
            displayed = places;
            tags.SuspendLayout();
            foreach (var old in tags.Controls.Cast<Control>().ToArray()) old.Dispose();
            if (places.Length == 0)
                tags.Controls.Add(new Label { Text = "Noch keine Fangorte erfasst.", AutoSize = true, ForeColor = DashboardTheme.Muted });
            foreach (var place in places)
            {
                string name = RubyNames.Area(place.Area);
                var tag = DashboardTheme.Button(place.Failed ? $"{name} · Verpasst" : name);
                tag.TabStop = false;
                tag.AccessibleRole = AccessibleRole.StaticText;
                tag.ForeColor = place.Failed ? DashboardTheme.Danger : DashboardTheme.Accent;
                tags.Controls.Add(tag);
            }
            tags.ResumeLayout(performLayout: true);
            scroll.ResizeDocument();
        }

        using var refreshPlaces = new System.Windows.Forms.Timer { Interval = 350 };
        refreshPlaces.Tick += (_, _) => RenderPlaces();
        RenderPlaces();
        refreshPlaces.Start();
        dialog.ShowDialog(this);
    }

    private void ToggleMaximize()
    {
        this.MaximizedBounds = Screen.FromControl(this).WorkingArea;
        this.WindowState = this.WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
    }

    internal void MaximizeAtTopEdge(Point release, Screen screen)
    {
        if (this.WindowState != FormWindowState.Normal ||
            release.Y - screen.Bounds.Top is < 0 || release.Y - screen.Bounds.Top > this.LogicalToDeviceUnits(4)) return;
        this.MaximizedBounds = screen.WorkingArea;
        this.WindowState = FormWindowState.Maximized;
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == PlayerHotkeys.Message && !this.closing && this.hotkeys is { } shortcuts &&
            shortcuts.CanDispatch((QuickAction)message.WParam.ToInt32(), message.LParam))
        {
            var action = (QuickAction)message.WParam.ToInt32();
            nint key = message.LParam;
            this.BeginInvoke(() =>
            {
                if (this.closing || !shortcuts.CanDispatch(action, key)) return;
                if (action == QuickAction.Search) this.ShowQuickActions();
                else if (this.quickActions.TryGetValue(action, out var item) && item.Enabled) item.PerformClick();
            });
            return;
        }
        base.WndProc(ref message);
        const int moving = 0x0216, enterMove = 0x0231, exitMove = 0x0232;
        if (message.Msg == enterMove)
            this.moveStart = null;
        else if (message.Msg == moving)
            this.moveStart ??= this.Bounds;
        else if (message.Msg == exitMove)
        {
            if (this.moveStart is Rectangle original && original.Location != this.Location)
            {
                var release = Cursor.Position;
                this.MaximizeAtTopEdge(release, Screen.FromPoint(release));
            }
            this.moveStart = null;
        }

        if (message.Msg != 0x0084 || message.Result != 1 || this.WindowState != FormWindowState.Normal) return;
        long coordinates = message.LParam.ToInt64();
        var point = this.PointToClient(new Point((short)(coordinates & 0xFFFF), (short)((coordinates >> 16) & 0xFFFF)));
        int side = point.X < 7 ? -1 : point.X >= this.ClientSize.Width - 7 ? 1 : 0;
        if (point.Y < 7) message.Result = side switch { -1 => 13, 1 => 14, _ => 12 };
        else if (point.Y >= this.ClientSize.Height - 7) message.Result = side switch { -1 => 16, 1 => 17, _ => 15 };
        else if (side != 0) message.Result = side < 0 ? 10 : 11;
    }

    private sealed class ProgramMenuRenderer() : ToolStripProfessionalRenderer(new ProgramMenuColors())
    {
        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Enabled || !(e.Item.Selected || e.Item.Pressed))
            {
                base.OnRenderMenuItemBackground(e);
                return;
            }

            var bounds = new Rectangle(Point.Empty, e.Item.Size);
            bounds.Inflate(-2, -1);
            using var brush = new SolidBrush(DashboardTheme.Border);
            e.Graphics.FillRectangle(brush, bounds);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            if (e.Item?.Enabled == true) e.ArrowColor = DashboardTheme.Text;
            base.OnRenderArrow(e);
        }
    }

    private sealed class ProgramMenuColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => DashboardTheme.Panel;
        public override Color ImageMarginGradientBegin => DashboardTheme.Panel;
        public override Color ImageMarginGradientMiddle => DashboardTheme.Panel;
        public override Color ImageMarginGradientEnd => DashboardTheme.Panel;
        public override Color MenuBorder => DashboardTheme.Border;
        public override Color MenuItemBorder => DashboardTheme.Border;
        public override Color MenuItemSelected => DashboardTheme.Border;
    }

    private sealed class RoundedSection : TableLayoutPanel
    {
        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(this.Parent?.BackColor ?? DashboardTheme.Background);
            DashboardTheme.Fill(e.Graphics, this.ClientRectangle, this.BackColor, 12);
        }
    }

    private Guid? LastRunWithSave()
    {
        Guid current = this.profile?.Id ?? Guid.Empty;
        Guid previous = this.profiles is null ? current : this.profiles.Current()?.Id ?? Guid.Empty;
        var previousRom = previous == current ? this.rom : this.rom.ForProfile(previous);
        return this.emulator.HasResumeState(previousRom.Read()) ? previous : null;
    }

    private Task StartGameAsync(bool chooseRom = false, string? path = null, bool resume = false)
    {
        if (this.closing || this.game is { HasExited: false }) return Task.CompletedTask;
        if (this.launching) return this.gameLaunch ?? Task.CompletedTask;
        return this.gameLaunch = this.LaunchGameAsync(chooseRom, path, resume);
    }

    private async Task LaunchGameAsync(bool chooseRom, string? path, bool resume)
    {
        this.dock.Dispose();
        this.game?.Dispose();
        this.game = null;
        this.activeRom = null;
        this.initialCheckpointRun = null;
        this.nextCheckpointAttempt = DateTimeOffset.MinValue;
        this.emulatorExitReported = false;
        this.emulatorStall = null;
        this.lastFrame = null;
        this.lastEmulatorFrame = null;
        this.gameError = null;
        this.shutdownError = null;
        if (this.map is { IsDisposed: false } map) map.Map.SetCartridge(null);
        this.launching = true;
        this.Render();
        try
        {
            if (!this.emulator.Available)
            {
                using var picker = new OpenFileDialog
                {
                    Title = "Portable mGBA.exe mit Lua-Unterstützung auswählen",
                    Filter = "mGBA (mGBA.exe)|mGBA.exe",
                    CheckFileExists = true,
                };
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                this.emulator.SelectExternal(picker.FileName);
            }
            if (this.emulator.IsAlreadyRunning())
                throw new InvalidOperationException("Die von SoulLink verwendete mGBA-Instanz läuft noch. Beende sie bei Bedarf im Task-Manager und klicke erneut auf „Spiel starten“.");

            path ??= chooseRom ? null : this.rom.Read();
            if (resume && !this.emulator.HasResumeState(path))
                throw new InvalidDataException("Für diesen Run gibt es keinen Spielstand in Slot 1 oder 2.");
            if (path is null || !File.Exists(path))
            {
                using var picker = new OpenFileDialog
                {
                    Title = "ROM für diesen Run auswählen",
                    Filter = $"Pokémon-ROM ({GameProfiles.RomFilePattern})|{GameProfiles.RomFilePattern}",
                    InitialDirectory = path is null ? AppContext.BaseDirectory : Path.GetDirectoryName(path),
                    CheckFileExists = true,
                };
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                path = picker.FileName;
            }

            this.rom.Save(path);
            await this.runtime.SelectLocalGameAsync(path);
            if (this.closing) return;
            var view = this.runtime.Status();
            if (this.profile is not null && !view.Registered && view.Player.Length == 0)
            {
                await this.OpenIdentityAsync();
                if (this.runtime.Status().Player.Length == 0 || this.closing) return;
            }
            if (!this.started)
            {
                await this.StartRuntimeAsync();
                if (this.closing) return;
            }
            (this.game, this.activeRom) = await Task.Run(() =>
            {
                string gameRom = this.emulator.PrepareRom(path);
                string bridge = BridgeInstaller.Install(this.bridgeDirectory, this.runtime.Status().BridgePort,
                    this.runtime.BeginLocalItemSession(), this.emulator.TradeCheckpointPrefix(gameRom));
                return (this.emulator.Start(gameRom, bridge, resume: resume), gameRom);
            });
            if (this.closing) return;
            this.lastFrameProgress = DateTimeOffset.UtcNow;
            this.lastEmulatorFrameProgress = this.lastFrameProgress;
            PlayerDiagnostics.Report("emulator.started", fields: new { resume });
            if (this.map is { IsDisposed: false } openMap) openMap.Map.SetCartridge(path);
            this.dockingEnabled = true;
            this.startupScriptingClosed = false;
            this.dockUntil = DateTimeOffset.UtcNow.AddSeconds(12);
            this.refresh.Start();
            this.RefreshGame();
            this.profiles?.Choose(this.profile?.Id ?? Guid.Empty);
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            PlayerDiagnostics.Report("emulator.launch-failed", exception);
            this.gameError = exception.Message;
        }
        finally
        {
            this.launching = false;
            if (!this.closing && !this.IsDisposed) this.Render();
        }
    }

    private void RefreshGame()
    {
        if (this.closing) return;
        if (this.dockingEnabled && this.game is { HasExited: false } && !this.dock.Attached && DateTimeOffset.UtcNow < this.dockUntil)
        {
            if (this.dock.TryAttach(this.game)) this.dock.FocusGame();
        }
        if (!this.startupScriptingClosed && this.game is { HasExited: false } game && DateTimeOffset.UtcNow < this.dockUntil &&
            this.runtime.OwnedBridgeReady)
        {
            this.startupScriptingClosed = EmulatorDock.CloseStartupScriptingWindow(game);
        }
        var view = this.runtime.Status();
        this.Render();
        bool playing = this.game is { HasExited: false };
        this.ObserveEmulator(view, playing);
        if (!playing && !view.Registered) this.refresh.Stop();
        if (playing) _ = this.TrySaveInitialCheckpointAsync(view);
        var pending = OwnDeaths(view);
        if (this.activeDeath is { } popup && pending.FirstOrDefault(d => d.IncidentId == popup.IncidentId) is { } update)
            popup.UpdateTrace(update);
        if (!this.Visible || !this.Enabled || this.actionRunning || this.OwnedForms.Any(form => form.Visible && form.Modal)) return;
        if (PendingEndForParticipant(view) is { } end && this.shownRunEnd != end.Id)
            this.ReviewRunEnd(activate: false);
        else if (playing && !this.deathDialogOpen && pending.FirstOrDefault(d => !this.shownDeaths.Contains(d.IncidentId)) is { } incident)
            this.ReviewDeath(incident, view.Run?.Id);
    }

    private void ObserveEmulator(ClientView view, bool playing)
    {
        if (!playing)
        {
            if (!this.emulatorExitReported && this.game is { HasExited: true } exited)
            {
                this.emulatorExitReported = true;
                PlayerDiagnostics.Report("emulator.exited", fields: new { exited.ExitCode, run = view.Run?.Id, phase = view.Run?.Phase });
            }
            return;
        }

        var now = DateTimeOffset.UtcNow;
        if (view.Snapshot is { } snapshot && this.lastFrame != (snapshot.Epoch, snapshot.Frame))
        {
            this.lastFrame = (snapshot.Epoch, snapshot.Frame);
            this.lastFrameProgress = now;
        }
        if (this.runtime.EmulatorFrame is { } emulatorFrame && this.lastEmulatorFrame != emulatorFrame)
        {
            this.lastEmulatorFrame = emulatorFrame;
            this.lastEmulatorFrameProgress = now;
        }

        var timeout = TimeSpan.FromSeconds(12);
        string? stall = now - this.lastEmulatorFrameProgress >= timeout ? "emulator.frames.stalled"
            : now - this.lastFrameProgress >= timeout ? "emulator.snapshots.stalled" : null;
        if (stall == this.emulatorStall) return;
        this.emulatorStall = stall;
        if (stall is null) PlayerDiagnostics.Report("emulator.frames.recovered");
        else
        {
            PlayerDiagnostics.Report(stall, fields: new
            {
                run = view.Run?.Id,
                phase = view.Run?.Phase,
                receivedFrame = this.lastEmulatorFrame?.Frame,
                acceptedFrame = this.lastFrame?.Frame,
                inBattle = view.Snapshot?.InBattle,
                hasOwnedBridge = this.runtime.OwnedBridgeReady,
            });
        }
    }

    internal async Task TrySaveInitialCheckpointAsync(ClientView view)
    {
        var now = DateTimeOffset.UtcNow;
        if (this.closing || this.savingInitialCheckpoint || now < this.nextCheckpointAttempt ||
            this.activeRom is not { } cartridge || !this.runtime.CanSaveState || this.runtime.TradeUsesGame ||
            !view.Registered || view.IsLocalRun || view.Run is not { Phase: RunPhase.Lobby or RunPhase.Active } run ||
            this.initialCheckpointRun == run.Id || view.Snapshot is not { InBattle: false, Position.Valid: true } ||
            !run.Players.Any(player => player.Id == view.LocalPlayerId && player.Connection == "Ready")) return;

        this.savingInitialCheckpoint = true;
        try
        {
            var state = new FileInfo(this.emulator.SlotOnePath(cartridge));
            if (!state.Exists || state.Length == 0)
            {
                await this.runtime.SaveSlotOneAsync(this.updateLifetime.Token);
                PlayerDiagnostics.Report("save.initial.written", fields: new { run.Id, run.Phase });
                this.stateFeedback = "Run-Start in Slot 1 gesichert.";
                this.stateFeedbackUntil = DateTimeOffset.UtcNow.AddSeconds(5);
            }
            this.initialCheckpointRun = run.Id;
        }
        catch (Exception error) when (RunDialogs.IsActionError(error))
        {
            PlayerDiagnostics.Report("save.initial.failed", error, fields: new { run.Id, run.Phase });
            this.nextCheckpointAttempt = DateTimeOffset.UtcNow.AddSeconds(5);
        }
        finally { this.savingInitialCheckpoint = false; }
    }

    private async Task StartRuntimeAsync()
    {
        Task startup = this.runtimeStartup ??= this.runtime.StartAsync(this.updateLifetime.Token);
        try { await startup; }
        catch
        {
            if (this.runtimeStartup == startup) this.runtimeStartup = null;
            throw;
        }
        this.started = true;
        if (!this.closing) this.refresh.Start();
    }

    internal void ChangeDock()
    {
        if (this.closing) return;
        if (this.dock.Attached)
        {
            this.dockingEnabled = false;
            this.dock.Dispose();
        }
        else
        {
            this.dockingEnabled = true;
            this.dockUntil = DateTimeOffset.UtcNow.AddSeconds(5);
        }
        this.RefreshGame();
    }

    private void Render()
    {
        var view = this.runtime.Status();
        this.RenderTrade(view);
        bool running = this.game is { HasExited: false };
        this.displayedRunId = running ? view.Run?.Id : null;
        this.news.Visible = this.sidebar.Visible = running;
        bool idle = !running && !this.launching;
        this.launcher.Visible = idle;
        if (idle)
        {
            this.resumeRun.Visible = this.LastRunWithSave() is not null;
            this.loadRun.Visible = this.profiles?.List().Length > 0;
            this.joinFromLauncher.Visible = this.profiles is not null || this.profile is not null;
        }
        this.cheats.Enabled = running && this.runtime.CanAddPcItems && !this.runtime.TradeUsesGame;
        string registration = view.IsLocalRun ? "Lokaler Spieltest"
            : view.Run is { } run ? run.Name + ": " + view.Player + " (" + (run.Phase switch
            {
                RunPhase.Lobby => "Lobby",
                RunPhase.Active => "Aktiv",
                RunPhase.Paused => "Pausiert",
                _ => "Abgeschlossen",
            }) + ")"
            : view.Registered ? view.Player : this.profile is null ? "Lokaler Spieltest" : "Run-Anmeldung";
        if (!running) registration = this.profile is { } profile ? profile.Label ?? "SoulLink" : "SoulLink";
        this.status.Text = this.shutdownError ?? this.updateStatus ?? this.joinError ?? (!running ? this.gameError : null) ??
            (DateTimeOffset.UtcNow < this.stateFeedbackUntil ? this.stateFeedback : null) ?? this.runtime.TradeHint ??
            (this.instanceLabel is { } label ? $"{label} | {registration}" : registration);
        this.SetConnection(this.runConnection, running && view.Run is not null && !view.IsLocalRun,
            !running ? "Kein Run geöffnet." : view.IsLocalRun && !view.Registered ? "Lokal. Für einen Run beitreten." : "Offline. Run-Server prüfen.");
        var sharedPlayer = view.IsLocalRun ? null : view.Run?.Players.FirstOrDefault(player => player.Id == view.LocalPlayerId);
        bool synchronized = view.Snapshot is not null && (sharedPlayer is null || sharedPlayer.Connection == "Ready");
        string gameHint = sharedPlayer?.Connection switch
        {
            "OutOfSync" => "Anderer Spielstand. Lade den Spielstand dieses Runs.",
            "Synchronizing" => "Warte auf gültige Spieldaten für den Run.",
            "Stale" => "Keine aktuellen Daten aus mGBA.",
            _ => this.runtime.OwnedBridgeReady ? "mGBA verbunden. Neues Spiel beginnen oder Spielstand laden." : "Spiel in mGBA öffnen.",
        };
        this.SetConnection(this.gameConnection, running && synchronized, gameHint);
        this.gameStatus.Visible = !idle && !this.dock.Attached;
        this.gameStatus.Text = this.gameError ?? (this.launching ? "mGBA startet …"
            : running ? "mGBA läuft separat. Im SoulLink-Menü einbetten."
            : this.profiles is not null && this.profile is null ? "Füge deine Einladung unter „SoulLink → Run beitreten / wechseln“ ein."
            : "Wähle beim ersten Start die ROM für diesen Run.");
        this.startGame.Enabled = !running && !this.launching;
        this.toggleDock.Enabled = running;
        this.saveGame.Enabled = running && this.runtime.CanSaveState && !this.runtime.TradeUsesGame;
        this.editPlayerProfile.Enabled = view.Registered && !view.IsLocalRun && view.Run is not null;
        this.loadGame.Enabled = running && this.runtime.CanLoadState && !this.runtime.TradeUsesGame;
        this.loadAutosave.Enabled = this.loadGame.Enabled;
        this.rareCandy.Enabled = running && this.runtime.CanAddPcItems && !this.runtime.TradeUsesGame;
        this.toggleDock.Text = this.dock.Attached ? "mGBA lösen" : "mGBA einbetten";
        this.joinRun.Available = this.profiles is not null || (this.profile is not null && !view.Registered);
        this.checkCatch.Enabled = this.displayedRunId is not null;
        this.pendingDeathButton.Visible = running && OwnDeaths(view).Length > 0;
        var pendingEnd = PendingEndForParticipant(view);
        this.pendingEndButton.Visible = pendingEnd is not null;
        this.pendingEndButton.Visible = pendingEnd is not null;
        if (this.runEnd is { IsDisposed: false } end && end.IncidentId != pendingEnd?.Id) end.Close();
        if (this.map is { Visible: true, IsDisposed: false, Disposing: false } map) map.Map.Render(view);
        if (!running) return;
        this.arena.Render(view.Snapshot, sharedPlayer);
        this.sidebar.SetContent(this.RenderEncounterCheck(view), this.battles.Render(view));
        this.team.Render(view, RosterView.Team);
        this.openRoster?.Render(view, this.openRosterFilter);
        this.feed.Render(view.Run?.History ?? [], view.Run is { Phase: RunPhase.Lobby }
            ? "Lobby. Fänge werden erfasst, sobald der Gastgeber auf „Starten“ klickt." : "Noch keine Ereignisse.");
    }

    private void RenderTrade(ClientView view, bool reopenOffer = false)
    {
        if (this.closing) return;
        if (this.pokemonTrade is { IsDisposed: false } window) window.Render(view);
        var offer = view.Run?.Trade is { Phase: PokemonTradePhase.Offered } pending && pending.To.Id == view.LocalPlayerId ? pending : null;
        if (this.tradeOffer is { IsDisposed: false } previous)
        {
            if (previous.TradeId == offer?.Id)
            {
                if (reopenOffer) this.ShowTool(previous);
                return;
            }
            previous.Close();
        }
        if (offer is null || view.Run is not { } run || (!reopenOffer && this.lastTradeOffer == offer.Id)) return;
        this.lastTradeOffer = offer.Id;
        this.tradeOffer = new PokemonTradeOfferForm(offer, this.spriteCache, accept => this.runtime.RespondToTradeAsync(run.Id, offer.Id, accept));
        this.dock.RestoreFocusAfterClosing(this.tradeOffer);
        this.ShowTool(this.tradeOffer);
    }

    private void RunPlayerTestInstance()
    {
        if (this.closing || Environment.ProcessPath is not { } executable) return;
        try
        {
            var options = new ProcessStartInfo(executable) { UseShellExecute = false };
            options.ArgumentList.Add("--new-test-player");
            using var process = Process.Start(options);
        }
        catch (System.ComponentModel.Win32Exception error)
        {
            ToolWindow.Notice(this, "Testspieler konnte nicht geöffnet werden", error.Message);
        }
    }

    private int RenderEncounterCheck(ClientView view)
    {
        var player = view.Run?.Players.FirstOrDefault(player => player.Id == view.LocalPlayerId);
        EncounterCatchVerdict[] checks = view.Snapshot?.Battle is { CatchEncounter: true } live && live.Key == player?.Battle?.Key
            ? player.CatchChecks ?? [] : [];
        string text = string.Join(Environment.NewLine, checks.Select(check => check.Allowed
            ? $"{RubyNames.Pokemon(check.Species)}: Fang erlaubt"
            : $"{RubyNames.Pokemon(check.Species)}: {check.Reason}"));
        this.encounterCheck.SetResult(checks.Length == 0 ? null : checks.All(check => check.Allowed), text);
        return checks.Length == 0 ? 0 : 82 + (checks.Length - 1) * 32;
    }

    internal static PendingRunEnd? PendingEndForParticipant(ClientView view) =>
        (view.Registered || view.IsLocalRun) && view.LocalPlayerId is Guid local && view.Run is { Phase: RunPhase.Active, PendingEnd: { } end } run &&
            run.Players.Any(player => player.Id == local) ? end : null;

    private void ReviewRunEnd(bool activate = true)
    {
        if (this.closing) return;
        var view = this.runtime.Status();
        if (PendingEndForParticipant(view) is not { } end || view.Run is not { } run) return;
        if (this.runEnd is { IsDisposed: false } open)
        {
            if (activate) open.Activate();
            return;
        }

        this.shownRunEnd = end.Id;
        PlayerDiagnostics.Report("run.end.prompted", fields: new { run = run.Id, incident = end.Id });
        var dialog = new RunEndForm(end.Id, reason => this.runtime.CompleteWipedRunAsync(run.Id, end.Id, reason));
        this.runEnd = dialog;
        dialog.StartPosition = FormStartPosition.Manual;
        dialog.Location = this.PointToScreen(new Point(Math.Max(0, this.ClientSize.Width - dialog.Width - 16), 63));
        dialog.Show(this);
        if (activate) dialog.Activate();
    }

    private static PendingDeath[] OwnDeaths(ClientView view) =>
        view.Run?.Players.SingleOrDefault(player => player.Id == view.LocalPlayerId)?.PendingDeaths ?? [];

    private void ReviewDeath(PendingDeath? pending = null, Guid? expectedRunId = null)
    {
        if (this.closing || this.deathDialogOpen || this.actionRunning || this.IsDisposed) return;
        var view = this.runtime.Status();
        if (view.Run is not { } run || (expectedRunId is Guid expected && expected != run.Id)) return;
        var deaths = OwnDeaths(view);
        pending ??= deaths.FirstOrDefault();
        if (pending is null || !deaths.Any(d => d.IncidentId == pending.IncidentId)) return;
        this.deathDialogOpen = true;
        this.shownDeaths.Add(pending.IncidentId);
        var dialog = new DeathReasonForm(pending);
        this.activeDeath = dialog;
        dialog.StartPosition = FormStartPosition.Manual;
        dialog.Location = this.PointToScreen(new Point(Math.Max(0, (this.ClientSize.Width - dialog.Width) / 2), 63));
        dialog.FormClosed += async (_, _) =>
        {
            this.activeDeath = null;
            try
            {
                if (dialog.Decision is DialogResult.Yes or DialogResult.No)
                    await this.RunActionAsync(() => this.runtime.ResolveFaintAsync(run.Id, pending.PokemonId, pending.IncidentId,
                        dialog.Decision == DialogResult.Yes, dialog.Reason));
            }
            finally { this.deathDialogOpen = false; }
        };
        dialog.Show(this);
    }

    private async Task RunActionAsync(Func<Task> action)
    {
        if (this.closing || this.actionRunning) return;
        this.actionRunning = true;
        try { await action(); }
        catch (Exception error) when (RunDialogs.IsActionError(error))
        {
            if (!this.closing) ToolWindow.Notice(this, "SoulLink", "Die Änderung konnte gerade nicht gespeichert werden.");
        }
        finally
        {
            this.actionRunning = false;
            if (!this.closing && !this.IsDisposed) this.Render();
        }
    }

    private async Task OpenIdentityAsync()
    {
        if (this.closing || this.profile is null || this.runtime.Status().Registered) return;
        var view = this.runtime.Status();
        using var identity = new PlayerIdentityForm(view.Player.Length == 0 ? this.profile.Name : view.Player,
            view.Player.Length == 0 ? this.profile.Marker ?? view.Marker : view.Marker, view.Color ?? this.profile.Color);
        if (identity.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            await this.runtime.QueueJoinAsync(new JoinForm(this.profile.Server, this.profile.Invitation, identity.PlayerName, identity.Marker, identity.SelectedColor));
            this.joinError = null;
        }
        catch (InvalidDataException exception)
        {
            this.joinError = exception.Message;
        }
        this.Render();
    }

    private async Task EditPlayerProfileAsync()
    {
        if (this.closing) return;
        var view = this.runtime.Status();
        if (!view.Registered || view.IsLocalRun || view.Run is not { } run) return;
        var player = run.Players.FirstOrDefault(p => p.Id == view.LocalPlayerId);
        if (player is null) return;
        using var identity = new PlayerIdentityForm(player.Name, player.Marker, player.Color, editing: true);
        await this.RunActionAsync(async () =>
        {
            while (!this.closing && identity.ShowDialog(this) == DialogResult.OK)
            {
                try
                {
                    await this.runtime.UpdatePlayerProfileAsync(run.Id, identity.PlayerName, identity.Marker, identity.SelectedColor);
                    return;
                }
                catch (InvalidDataException error)
                {
                    if (!this.closing) ToolWindow.Notice(this, "Spielerprofil", error.Message);
                }
            }
        });
    }

    private async void OpenSetup(object? sender, EventArgs e)
    {
        if (this.closing) return;
        using var dialog = new SetupForm(this.runtime.Status(), this.rom.Read(), !this.launching && this.game is not { HasExited: false });
        var result = dialog.ShowDialog(this);
        if (result == DialogResult.Retry) await this.StartGameAsync(chooseRom: true);
        this.Render();
    }
}

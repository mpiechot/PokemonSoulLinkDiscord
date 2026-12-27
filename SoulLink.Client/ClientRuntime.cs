using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using SoulLink;

namespace SoulLink.Client;

public sealed record JoinForm(string Server, string Invitation, string Name, PlayerMarker Marker = PlayerMarker.Circle, int? Color = null);

public sealed record ClientSettings
{
    public string Server { get; init; } = "http://127.0.0.1:5080";
    public string Name { get; init; } = "";
    public Guid ClientId { get; init; } = Guid.NewGuid();
    public string Token { get; init; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    public Registration? Registration { get; init; }
    public PlayerMarker Marker { get; init; }
    public int? Color { get; init; }
    public bool HideOverworldLabels { get; init; }
    public JoinForm? PendingJoin { get; init; }
}

/// <summary>One local bridge, one authenticated server session, and no offline event queue.</summary>
public sealed partial class ClientRuntime : BackgroundService
{
    private static readonly TimeSpan RunRequestTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan ConnectionCloseTimeout = TimeSpan.FromSeconds(3);
    private static readonly HttpClient GroupReadHttp = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(10),
    };

    private readonly string settingsPath;
    private readonly int bridgePort;
    private readonly SemaphoreSlim connectionGate = new(1);
    private ClientSettings settings;
    private readonly bool allowSyntheticFrames;
    private readonly bool enableLocalRun;
    private readonly string? localRunDirectory;
    private readonly TimeProvider clock;
    private readonly JoinForm? autoJoin;
    private DateTimeOffset nextJoinAttempt;
    private readonly object stateGate = new();
    private readonly ItemBridge items = new();
    private readonly OverworldBridge overworld;
    private string? startedBridgeSession;
    private readonly Queue<string> log = new();
    private HubConnection? connection;
    private CancellationTokenSource? overworldCancellation;
    private Task? overworldTask;
    private SessionInfo? session;
    private GameSnapshot? latest;
    private (string Epoch, long Frame)? emulatorFrame;
    private GameSnapshot? evaluated;
    private string? lastFingerprint;
    private bool baseline = true;
    private bool pushUpdates;
    private bool? reportedBridge;
    private int runDirty;
    private int reconnectFailures;
    private DateTimeOffset nextReconnect;
    private long? lastObservationCompleted;
    private DateTimeOffset nextHeartbeat;
    private DateTimeOffset nextRepair;
    private long sequence;
    private string state = "Not registered";
    private DateTimeOffset? bridgeSeen;
    private ClientRunView? run;
    private ClientRunView? localView;
    private LocalRunTracker? localTracker;
    private string? localRomHash;
    private string? romPath;
    private string? selectedGameCode;
    private string? localGameCode;
    private uint? localTrainerId;
    private bool bridgeReconnected;
    private readonly TaskCompletionSource<int> bridgeReady = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public ClientRuntime(IConfiguration configuration, TimeProvider? clock = null, JoinForm? autoJoin = null)
    {
        this.clock = clock ?? TimeProvider.System;
        this.overworld = new OverworldBridge(this.items, this.clock);
        this.autoJoin = autoJoin;
        this.allowSyntheticFrames = configuration.GetValue("AllowSyntheticFrames", false);
        this.enableLocalRun = configuration.GetValue("EnableLocalRun", false);
        this.localRunDirectory = configuration["LocalRunDirectory"];
        this.bridgePort = configuration.GetValue("BridgePort", 5091);
        this.settingsPath = Path.GetFullPath(configuration["SettingsPath"] ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SoulLink", "client.json"));
        this.settings = File.Exists(this.settingsPath) ? Protocol.Deserialize<ClientSettings>(File.ReadAllText(this.settingsPath)) : new ClientSettings();
        this.SaveSettings(this.settings);
    }

    public event Action<string, Exception?>? Diagnostic;

    public (string Epoch, long Frame)? EmulatorFrame
    {
        get { lock (this.stateGate) return this.emulatorFrame; }
    }

    public ClientView Status()
    {
        lock (this.stateGate)
        {
            bool live = this.bridgeSeen is not null && this.clock.GetUtcNow() - this.bridgeSeen < TimeSpan.FromSeconds(10);
            var pending = this.settings.PendingJoin ?? this.autoJoin;
            bool local = this.run is null && this.localView is not null;
            return new ClientView(
                this.settings.Registration is null ? pending?.Name ?? this.settings.Name : this.settings.Name,
                this.settings.Registration is null ? pending?.Server ?? this.settings.Server : this.settings.Server,
                this.settings.Registration is not null,
                this.state, this.bridgeReady.Task.IsCompletedSuccessfully ? this.bridgeReady.Task.Result : this.bridgePort,
                live ? "Online" : "Waiting for mGBA", this.bridgeSeen,
                live ? this.latest : null,
                local ? this.localView : this.run, this.log.ToArray(), this.allowSyntheticFrames,
                LocalPlayerId: local ? this.localTracker?.PlayerId : this.settings.Registration?.PlayerId,
                Marker: pending?.Marker ?? this.settings.Marker, IsLocalRun: local, Color: pending?.Color ?? this.settings.Color);
        }
    }

    public Guid? PlayerIdForRun(Guid runId)
    {
        lock (this.stateGate)
            return this.settings.Registration is { } registration && registration.RunId == runId ? registration.PlayerId : null;
    }

    internal void AcceptFrame(BridgeFrame frame)
    {
        if (!this.allowSyntheticFrames && frame.LayoutId.StartsWith("synthetic", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Entwicklungsdaten werden im Spieler-Client nicht angenommen.");
        if (frame.Version == Protocol.Version && frame.Type == "snapshot") this.RecordEmulatorFrame(frame.Epoch, frame.Frame);
        var snapshot = frame.Parse();
        lock (this.stateGate)
        {
            this.latest = snapshot;
            this.bridgeSeen = this.clock.GetUtcNow();
            if (this.enableLocalRun)
            {
                if (this.localTrainerId != frame.TrainerId || this.localGameCode != frame.GameCode)
                {
                    this.ClearLocalRun();
                    this.localTrainerId = frame.TrainerId;
                    this.localGameCode = frame.GameCode;
                }
                this.localTracker ??= new LocalRunTracker(this.clock, GameProfiles.ForGameCode(snapshot.GameCode)!,
                    this.localRunDirectory is { } directory && this.localRomHash is { } rom && this.localTrainerId is uint trainer
                        ? Path.Combine(directory, $"{rom}-{trainer:X8}.sqlite") : null);
                if (this.localTracker.Observe(snapshot)) this.localView = this.localTracker.View();
            }
        }
    }

    private void RecordEmulatorFrame(string? epoch, long frame)
    {
        if (epoch is not { Length: >= 1 and <= 80 } || frame < 0) return;
        lock (this.stateGate) this.emulatorFrame = (epoch, frame);
    }

    public async Task SelectLocalGameAsync(string romPath)
    {
        string? romHash = null;
        using var rom = File.OpenRead(romPath);
        string? gameCode = GameProfiles.Identify(rom)?.GameCode;
        if (this.enableLocalRun && this.localRunDirectory is not null)
        {
            romHash = Convert.ToHexString(await SHA256.HashDataAsync(rom).ConfigureAwait(false));
        }
        lock (this.stateGate)
        {
            this.ClearLocalRun();
            this.romPath = romPath;
            this.selectedGameCode = gameCode;
            this.localGameCode = null;
            this.localRomHash = romHash;
            this.localTrainerId = null;
        }
    }

    public void ResetLocalRun()
    {
        lock (this.stateGate)
        {
            this.ClearLocalRun();
            this.romPath = null;
            this.selectedGameCode = null;
            this.localGameCode = null;
            this.localRomHash = null;
            this.localTrainerId = null;
        }
    }

    private void ClearLocalRun()
    {
        this.localTracker?.Dispose();
        this.localTracker = null;
        this.localView = null;
    }

    public override void Dispose()
    {
        base.Dispose();
        this.ResetLocalRun();
    }

    public async Task<CatchCheck> CheckCatchAsync(Guid runId, string name)
    {
        lock (this.stateGate)
        {
            if (this.localView?.Id == runId && this.localTracker is { } tracker)
                return tracker.CheckCatch(name);
        }
        await this.connectionGate.WaitAsync();
        try { return await this.RequireConnection(runId).InvokeAsync<CatchCheck>("CheckCatch", name); }
        finally { this.connectionGate.Release(); }
    }

    public Task<GroupStatistics> GroupStatisticsAsync(CancellationToken cancellationToken = default) =>
        this.ReadGroupAsync<GroupStatistics>("statistics", cancellationToken);

    public Task<GroupTimeline> GroupTimelineAsync(CancellationToken cancellationToken = default) =>
        this.ReadGroupAsync<GroupTimeline>("timeline", cancellationToken);

    private async Task<T> ReadGroupAsync<T>(string resource, CancellationToken cancellationToken) where T : class
    {
        ClientSettings current;
        lock (this.stateGate) current = this.settings;
        if (current.Registration is null) throw new InvalidOperationException("Tritt einem Gruppen-Run bei, um die Übersicht zu öffnen.");

        using var request = new HttpRequestMessage(HttpMethod.Get, current.Server.TrimEnd('/') + "/api/soullink/" + resource);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", current.Token);
        using var response = await GroupReadHttp.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound) throw new InvalidOperationException("Der Run-Server unterstützt diese Übersicht noch nicht.");
        if (response.StatusCode == HttpStatusCode.Unauthorized) throw new UnauthorizedAccessException("Der Run-Server hat die Spieleranmeldung nicht erkannt.");
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(Protocol.Json, cancellationToken)
            ?? throw new InvalidDataException("Der Run-Server hat keine Daten für diese Übersicht zurückgegeben.");
    }

    public async Task<PokemonRomDetails?> PartnerPokemonDetailsAsync(Guid runId, Guid player, int species, CancellationToken cancellationToken)
    {
        try
        {
            return await this.RequireConnection(runId).InvokeAsync<PokemonRomDetails?>("PokemonDetails", player, species, cancellationToken);
        }
        catch (Exception error) when (error is InvalidOperationException or HubException or IOException)
        {
            return null;
        }
    }

    private PokemonRomDetails? ReadPokemonDetails(int species)
    {
        string? path;
        lock (this.stateGate) path = this.romPath;
        if (path is null) return null;
        try
        {
            using var rom = File.OpenRead(path);
            return GameProfiles.ReadPokemonDetails(rom, species);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public Task ChangeArenaAsync(Guid runId, int number, bool complete) =>
        this.RunActionAsync(runId, t => t.ChangeArena(number, complete), c => c.InvokeAsync("ChangeArena", number, complete));

    public Task AddRuleAsync(Guid runId, string text) =>
        this.RunActionAsync(runId, t => t.AddRule(text), c => c.InvokeAsync("AddRule", text));

    public Task ChangeRuleAsync(Guid runId, string current, string? replacement) =>
        this.RunActionAsync(runId, t => t.ChangeRule(current, replacement), c => c.InvokeAsync("ChangeRule", current, replacement));

    public string BeginLocalItemSession()
    {
        this.overworld.Reset();
        return this.items.Begin();
    }

    public bool OwnedBridgeReady => this.items.MatchesSession(Volatile.Read(ref this.startedBridgeSession));

    public bool CanAddPcItems => this.items.Ready;

    public bool CanSaveState => this.items.CanSave;

    public bool HideOverworldLabels
    {
        get { lock (this.stateGate) return this.settings.HideOverworldLabels; }
    }

    public void SetHideOverworldLabels(bool hide)
    {
        lock (this.stateGate)
        {
            if (hide != this.settings.HideOverworldLabels) this.SaveSettings(this.settings with { HideOverworldLabels = hide });
        }
    }
    public bool CanLoadState => this.items.CanLoad;

    public Task SaveSlotOneAsync(CancellationToken cancellationToken = default) =>
        this.items.SaveSlotOneAsync(cancellationToken);

    public Task LoadSlotOneAsync(CancellationToken cancellationToken = default) =>
        this.LoadSlotAsync(1, cancellationToken);

    public Task LoadSlotAsync(int slot, CancellationToken cancellationToken = default) =>
        this.items.LoadSlotAsync(slot, cancellationToken);

    public Task<int> AddPcItemsAsync(PcItem item, CancellationToken cancellationToken = default) =>
        this.AddItemsAsync(item, ItemDestination.PcStorage, cancellationToken);

    public Task<int> AddItemsAsync(PcItem item, ItemDestination destination, CancellationToken cancellationToken = default) =>
        this.items.AddAsync(item, destination, cancellationToken);

    public Task<int> RareCandyAsync(int count, CancellationToken cancellationToken = default) =>
        this.items.RareCandyAsync(count, cancellationToken);

    public Task ResolveFaintAsync(Guid runId, Guid pokemonId, Guid incidentId, bool confirm, string? reason) =>
        this.RunActionAsync(runId, t => t.ResolveFaint(pokemonId, incidentId, confirm, reason),
            c => c.InvokeAsync("ResolveFaint", pokemonId, incidentId, confirm, reason));

    public Task CompleteWipedRunAsync(Guid runId, Guid incidentId, string? reason) =>
        this.RunActionAsync(runId, t => t.CompleteWipedRun(incidentId, reason),
            c => c.InvokeAsync("CompleteWipedRun", incidentId, reason));

    private async Task RunActionAsync(Guid runId, Action<LocalRunTracker> localAction, Func<HubConnection, Task> remoteAction)
    {
        lock (this.stateGate)
        {
            if (this.localView?.Id == runId && this.localTracker is { } tracker)
            {
                localAction(tracker);
                this.localView = tracker.View();
                return;
            }
        }
        await this.connectionGate.WaitAsync();
        try
        {
            var connected = this.RequireConnection(runId);
            await remoteAction(connected);
            var dashboard = DashboardProjection.FromRun(await connected.InvokeAsync<AutomationRun>("Status"));
            lock (this.stateGate) this.run = dashboard;
        }
        finally { this.connectionGate.Release(); }
    }

    private HubConnection RequireConnection(Guid runId)
    {
        lock (this.stateGate)
        {
            return this.run?.Id == runId && this.connection is { State: HubConnectionState.Connected } connected
                ? connected : throw new InvalidOperationException("Der gewählte Run ist gerade nicht verbunden.");
        }
    }

    public async Task UpdatePlayerProfileAsync(Guid runId, string name, PlayerMarker marker, int? color)
    {
        if (!Enum.IsDefined(marker) || !PlayerColors.IsValid(color)) throw new InvalidDataException("Ungültiges Karten-Icon oder ungültige Spielerfarbe.");
        name = name.Trim();
        await this.connectionGate.WaitAsync();
        try
        {
            var hub = this.RequireConnection(runId);
            if (await hub.InvokeAsync<string?>("UpdatePlayerProfile", name, marker, color) is { } rejection)
                throw new InvalidDataException(rejection);
            lock (this.stateGate) this.SaveSettings(this.settings with { Name = name, Marker = marker, Color = color });
            this.UpdateRun(await hub.InvokeAsync<AutomationRun>("Status"));
        }
        finally { this.connectionGate.Release(); }
    }

    public async Task JoinAsync(JoinForm form, CancellationToken cancellationToken = default)
    {
        ValidateJoin(form);
        await this.connectionGate.WaitAsync(cancellationToken);
        try
        {
            if (this.settings.Registration is not null) throw new InvalidOperationException("Already registered. Use a separate SettingsPath for another player or run.");
            string gameCode;
            lock (this.stateGate) gameCode = this.selectedGameCode ?? this.latest?.GameCode ?? GameProfiles.DefaultGameCode;
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            using var response = await http.PostAsJsonAsync(form.Server.TrimEnd('/') + "/api/soullink/join",
                new JoinRequest(form.Invitation.Trim(), form.Name.Trim(), this.settings.ClientId, this.settings.Token,
                    gameCode, Marker: form.Marker, Color: form.Color),
                Protocol.Json, cancellationToken);
            if (!response.IsSuccessStatusCode) throw new InvalidOperationException("Join rejected. Check invitation, player name, edition and lobby state.");
            var registration = await response.Content.ReadFromJsonAsync<Registration>(Protocol.Json, cancellationToken)
                ?? throw new InvalidDataException("Server returned an empty registration.");
            lock (this.stateGate)
            {
                this.SaveSettings(this.settings with
                {
                    Registration = registration,
                    Server = form.Server.TrimEnd('/'),
                    Name = form.Name.Trim(),
                    Marker = form.Marker,
                    Color = form.Color,
                    PendingJoin = null,
                });
            }
            this.Note("Registration saved. Connecting to the server.");
            this.Diagnostic?.Invoke("run.registration.saved", null);
        }
        finally { this.connectionGate.Release(); }
        await this.ReconnectAsync(cancellationToken);
    }

    public async Task QueueJoinAsync(JoinForm form)
    {
        ValidateJoin(form);
        await this.connectionGate.WaitAsync();
        try
        {
            if (this.settings.Registration is not null) return;
            lock (this.stateGate)
            {
                this.SaveSettings(this.settings with { PendingJoin = form with { Name = form.Name.Trim() } });
                this.nextJoinAttempt = DateTimeOffset.MinValue;
            }
        }
        finally { this.connectionGate.Release(); }
    }

    private static void ValidateJoin(JoinForm form)
    {
        if (string.IsNullOrWhiteSpace(form.Name)) throw new InvalidDataException("Bitte gib deinen Spielernamen ein.");
        PlayerBundle.Validate(new PlayerProfile(Guid.NewGuid(), form.Server, form.Invitation, form.Name.Trim()));
        if (!Enum.IsDefined(form.Marker) || !PlayerColors.IsValid(form.Color)) throw new InvalidDataException("Ungültiges Karten-Icon oder ungültige Spielerfarbe.");
    }

    private JoinForm? GetPendingJoin()
    {
        lock (this.stateGate)
        {
            var pending = this.settings.PendingJoin ?? this.autoJoin;
            var now = this.clock.GetUtcNow();
            if (this.settings.Registration is not null || pending is null || now < this.nextJoinAttempt) return null;
            this.nextJoinAttempt = now.AddSeconds(10);
            return pending;
        }
    }

    public async Task ReconnectAsync(CancellationToken cancellationToken = default)
    {
        await this.connectionGate.WaitAsync(cancellationToken);
        try
        {
            this.nextReconnect = DateTimeOffset.MinValue;
            this.reconnectFailures = 0;
            await this.CloseConnectionAsync();
            if (this.settings.Registration is not null) this.SetState("Run-Verbindung wird neu aufgebaut …");
        }
        finally { this.connectionGate.Release(); }
    }

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        await base.StartAsync(cancellationToken);
        await this.bridgeReady.Task.WaitAsync(cancellationToken);
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.Run(() => this.RunAsync(stoppingToken));

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        var bridge = this.KeepBridgeListeningAsync(stoppingToken);
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                if (this.GetPendingJoin() is { } pending)
                {
                    try { await this.JoinAsync(pending, stoppingToken); }
                    catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException or TaskCanceledException or InvalidDataException or IOException or UnauthorizedAccessException)
                    {
                        this.SetState("Anmeldung noch nicht möglich — wird automatisch erneut versucht.");
                        this.Note("Prepared registration unavailable (" + exception.GetType().Name + ").");
                        this.Diagnostic?.Invoke("run.registration.failed", exception);
                    }
                }
                await this.connectionGate.WaitAsync(stoppingToken);
                try
                {
                    using var request = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                    request.CancelAfter(RunRequestTimeout);
                    await this.TickAsync(stoppingToken, request.Token);
                }
                catch (Exception exception) when (exception is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    this.SetState("Offline — Verbindung wird automatisch erneut versucht.");
                    this.Note("Run-Verbindung unterbrochen (" + exception.GetType().Name + "). Neuer Versuch folgt automatisch.");
                    this.Diagnostic?.Invoke("run.connection.failed", exception);
                    await this.CloseConnectionAsync();
                    this.reconnectFailures = Math.Min(this.reconnectFailures + 1, 5);
                    this.nextReconnect = this.clock.GetUtcNow().AddMilliseconds(300 * (1 << this.reconnectFailures) + Random.Shared.Next(250));
                }
                finally { this.connectionGate.Release(); }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally
        {
            try { await this.CloseConnectionAsync(); }
            finally { await bridge; }
        }
    }

    private async Task TickAsync(CancellationToken lifetime, CancellationToken cancellationToken)
    {
        if (this.settings.Registration is null) return;
        bool bridgeRestarted;
        lock (this.stateGate)
        {
            bridgeRestarted = this.bridgeReconnected;
            this.bridgeReconnected = false;
        }
        if (bridgeRestarted)
        {
            this.baseline = true;
            this.evaluated = null;
        }
        if (this.connection is { State: not HubConnectionState.Connected })
            throw new IOException("The run server connection is closed.");
        if (this.connection is null)
        {
            if (this.clock.GetUtcNow() < this.nextReconnect) return;
            this.connection = new HubConnectionBuilder().WithUrl(this.settings.Server + "/soullink", options =>
            {
                options.AccessTokenProvider = () => Task.FromResult<string?>(this.settings.Token);
                // Headers carry credentials, never query strings.
                options.Transports = Microsoft.AspNetCore.Http.Connections.HttpTransportType.WebSockets;
                options.SkipNegotiation = true;
                options.ApplicationMaxBufferSize = 4 * 1024 * 1024;
                options.TransportMaxBufferSize = Protocol.MaxMessageBytes * 2;
            }).AddJsonProtocol(options =>
            {
                options.PayloadSerializerOptions = Protocol.Json;
            }).Build();
            this.connection.On("RunChanged", () => Interlocked.Exchange(ref this.runDirty, 1));
            this.connection.On<int, PokemonRomDetails?>("ReadPokemonDetails", this.ReadPokemonDetails);
            await this.connection.StartAsync(cancellationToken);
            this.session = await this.connection.InvokeAsync<SessionInfo>("Hello", new Hello(this.settings.ClientId), cancellationToken);
            this.Diagnostic?.Invoke("run.connection.ready", null);
            this.overworldCancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            this.overworldTask = this.overworld.RunAsync(this.connection, this.IsRunFinished, this.OverworldPlayers, this.overworldCancellation.Token);
            this.sequence = this.session.NextSequence;
            this.SetState("Synchronizing — waiting for mGBA");
            try
            {
                this.UpdateRun(await this.connection.InvokeAsync<AutomationRun>("Subscribe", cancellationToken));
                this.pushUpdates = true;
                this.nextRepair = this.clock.GetUtcNow().AddSeconds(8);
            }
            catch (HubException)
            {
                // Servers predating subscriptions still provide the same authoritative status.
                this.pushUpdates = false;
            }

            this.reconnectFailures = 0;
        }
        GameSnapshot? snapshot;
        bool fresh;
        bool finished;
        lock (this.stateGate)
        {
            finished = this.run?.Phase == RunPhase.Finished;
            snapshot = this.latest;
            fresh = this.bridgeSeen is not null && this.clock.GetUtcNow() - this.bridgeSeen < TimeSpan.FromSeconds(8);
        }
        var now = this.clock.GetUtcNow();
        if (this.reportedBridge != fresh || now >= this.nextHeartbeat)
        {
            await this.connection.InvokeAsync<string>("HeartbeatWithBridge", this.session!.SessionId, fresh, cancellationToken);
            this.reportedBridge = fresh;
            this.nextHeartbeat = now.AddSeconds(3);
        }
        if (!finished && snapshot is not null && fresh && !ReferenceEquals(this.evaluated, snapshot) &&
            (this.lastObservationCompleted is not long sent || this.clock.GetElapsedTime(sent) >= TimeSpan.FromMilliseconds(150)))
        {
            this.evaluated = snapshot;
            // Time/frame continue changing; only meaningful observations cross the network.
            string fingerprint = Protocol.Serialize(new
            {
                snapshot.Pokemon,
                snapshot.MapGroup,
                snapshot.MapNumber,
                snapshot.Area,
                snapshot.Position,
                snapshot.InBattle,
                snapshot.Battle,
                snapshot.Faints,
                snapshot.WildBattles,
                snapshot.Epoch,
                snapshot.TrainerId,
                snapshot.Money,
                snapshot.BadgeMask,
                snapshot.RubyStarterWindow
            });
            bool pendingDeath = snapshot.Pokemon.Any(p => p.Hp == 0 && p.Container == Placement.Party);
            if (this.baseline || fingerprint != this.lastFingerprint || pendingDeath)
            {
                var observation = new Observation(Guid.NewGuid(), this.session!.SessionId, this.sequence, this.baseline, snapshot);
                ObservationResult? result = null;
                try
                {
                    result = await this.connection.InvokeAsync<ObservationResult>("Observe", observation, cancellationToken);
                }
                catch (HubException error) when (error.Message.EndsWith("Observation rate exceeded.", StringComparison.Ordinal))
                {
                    // Older hosts signal rate limiting as an invocation error.
                }

                this.lastObservationCompleted = this.clock.GetTimestamp();
                if (result is null || result.State == ObservationResult.Throttled)
                {
                    this.evaluated = null;
                }
                else if (result.Accepted)
                {
                    this.SetState(result.State + " — " + result.Message);
                    this.sequence = result.NextSequence;
                    this.baseline = false;
                    this.lastFingerprint = fingerprint;
                }
                else
                {
                    this.SetState(result.State + " — " + result.Message);
                    if (result.State == "Reconnecting")
                    {
                        await this.CloseConnectionAsync();
                        return;
                    }
                    if (result.State == "OutOfSync") this.lastFingerprint = null;
                }
            }
        }
        if (Interlocked.Exchange(ref this.runDirty, 0) == 1 || now >= this.nextRepair)
        {
            this.UpdateRun(await this.connection.InvokeAsync<AutomationRun>("Status", cancellationToken));
            this.nextRepair = now.AddSeconds(this.pushUpdates ? 8 : 1);
        }
        await this.TickTradeAsync(this.connection, now, cancellationToken);
    }

    private void UpdateRun(AutomationRun status)
    {
        var dashboard = DashboardProjection.FromRun(status);
        lock (this.stateGate) this.run = dashboard;
    }

    private bool IsRunFinished()
    {
        lock (this.stateGate) return this.run?.Phase == RunPhase.Finished;
    }

    private ClientPlayerView[] OverworldPlayers()
    {
        lock (this.stateGate) return this.run?.Players ?? [];
    }

    private (int? Color, bool ShowLabels) OverworldStyle()
    {
        lock (this.stateGate)
        {
            var players = this.run?.Players;
            Guid? playerId = this.settings.Registration?.PlayerId;
            int index = players is not null && playerId is not null ? Array.FindIndex(players, player => player.Id == playerId) : -1;
            int? color = index >= 0 ? PlayerColors.Resolve(index, players![index].Color)
                : this.settings.PendingJoin?.Color ?? this.settings.Color ?? this.autoJoin?.Color;
            return (color, !this.settings.HideOverworldLabels);
        }
    }

    private async Task ReadBridgeAsync(CancellationToken cancellationToken)
    {
        int port = this.bridgeReady.Task.IsCompletedSuccessfully ? this.bridgeReady.Task.Result : this.bridgePort;
        var listener = new TcpListener(IPAddress.Loopback, port);
        try
        {
            listener.Start(1);
            this.bridgeReady.TrySetResult(((IPEndPoint)listener.LocalEndpoint).Port);
        }
        catch (SocketException exception)
        {
            this.bridgeReady.TrySetException(exception);
            throw;
        }
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                using var peer = await listener.AcceptTcpClientAsync(cancellationToken);
                peer.NoDelay = true;
                var stream = peer.GetStream();
                lock (this.stateGate)
                {
                    this.bridgeReconnected = true;
                    this.bridgeSeen = null;
                    this.emulatorFrame = null;
                }
                this.Note("mGBA bridge connected on loopback.");
                this.Diagnostic?.Invoke("bridge.connected", null);
                try
                {
                    string? frameError = null;
                    (string Epoch, int? Color, bool ShowLabels)? sentStyle = null;
                    var refreshStyleAt = DateTimeOffset.MinValue;
                    await foreach (string line in JsonLines.ReadAsync(stream, cancellationToken))
                    {
                        try
                        {
                            var frame = Protocol.Deserialize<BridgeFrame>(line);
                            if (frame is { Version: Protocol.Version, Type: "bridge-ready" })
                            {
                                this.items.ObserveReady(stream, frame);
                                if (this.items.MatchesSession(frame.ItemSession)) Volatile.Write(ref this.startedBridgeSession, frame.ItemSession);
                                continue;
                            }
                            if (frame is { Version: Protocol.Version, Type: "pc-item-result" })
                            {
                                this.items.AcceptResult(stream, frame);
                                continue;
                            }
                            if (frame is { Version: Protocol.Version, Type: "overworld" })
                            {
                                this.overworld.Observe(stream, frame);
                                if (frame.EmulatorFrame is long emulatorFrame && this.items.MatchesBridge(stream, frame.ItemSession, frame.Epoch))
                                    this.RecordEmulatorFrame(frame.Epoch, emulatorFrame);
                                var (color, showLabels) = this.OverworldStyle();
                                var style = (frame.Epoch, color, showLabels);
                                var now = this.clock.GetUtcNow();
                                if ((sentStyle != style || now >= refreshStyleAt) && await this.items.SendOverworldStyleAsync(
                                    stream, frame.ItemSession, frame.Epoch, color, showLabels, cancellationToken))
                                {
                                    sentStyle = style;
                                    refreshStyleAt = now.AddSeconds(2);
                                }
                                continue;
                            }
                            this.AcceptFrame(frame);
                            this.items.Observe(stream, frame);
                            if (frameError is not null) this.Note("mGBA sendet wieder gültige Spieldaten.");
                            frameError = null;
                        }
                        catch (Exception exception) when (exception is InvalidDataException or JsonException or FormatException)
                        {
                            string detail = exception.Message[..Math.Min(exception.Message.Length, 180)];
                            if (frameError != detail)
                            {
                                this.Note("Spieldaten-Snapshot verworfen: " + detail);
                                this.Diagnostic?.Invoke("bridge.snapshot.rejected", exception);
                            }
                            frameError = detail;
                        }
                    }
                    lock (this.stateGate) this.bridgeSeen = null;
                }
                catch (Exception exception) when (exception is InvalidDataException or IOException or SocketException or ObjectDisposedException)
                {
                    this.Note("mGBA-Verbindung getrennt: " + exception.Message[..Math.Min(exception.Message.Length, 180)]);
                    this.Diagnostic?.Invoke("bridge.connection.failed", exception);
                    lock (this.stateGate) this.bridgeSeen = null;
                }
                finally
                {
                    Volatile.Write(ref this.startedBridgeSession, null);
                    this.overworld.Reset();
                    this.items.Disconnect(stream);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        finally { listener.Stop(); }
    }

    private async Task KeepBridgeListeningAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await this.ReadBridgeAsync(cancellationToken);
                return;
            }
            catch (Exception error) when (error is IOException or SocketException)
            {
                if (!this.bridgeReady.Task.IsCompletedSuccessfully) return;
                lock (this.stateGate) this.bridgeSeen = null;
                this.Diagnostic?.Invoke("bridge.listener.failed", error);
                try { await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken); }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return; }
            }
        }
    }

    private async Task CloseConnectionAsync()
    {
        var connection = this.connection;
        var task = this.overworldTask;
        using var cancellation = this.overworldCancellation;
        this.connection = null;
        this.overworldCancellation = null;
        this.overworldTask = null;
        this.session = null;
        this.baseline = true;
        this.evaluated = null;
        this.lastFingerprint = null;
        this.reportedBridge = null;
        this.lastObservationCompleted = null;
        this.nextRepair = DateTimeOffset.MinValue;
        lock (this.stateGate) this.run = null;

        try
        {
            if (cancellation is not null) await cancellation.CancelAsync().WaitAsync(ConnectionCloseTimeout);
            if (task is not null) await task.WaitAsync(ConnectionCloseTimeout);
        }
        catch (Exception error) when (IsConnectionCloseError(error))
        {
            this.Diagnostic?.Invoke("run.overworld.close.failed", error);
        }
        finally
        {
            try { if (connection is not null) await connection.DisposeAsync().AsTask().WaitAsync(ConnectionCloseTimeout); }
            catch (Exception error) when (IsConnectionCloseError(error))
            {
                this.Diagnostic?.Invoke("run.connection.close.failed", error);
            }
        }
    }

    private static bool IsConnectionCloseError(Exception error) =>
        error is WebSocketException or SocketException or IOException or HttpRequestException or OperationCanceledException or TimeoutException;

    private void SaveSettings(ClientSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(this.settingsPath)!);
        string temporary = this.settingsPath + ".tmp";
        File.WriteAllText(temporary, Protocol.Serialize(settings));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Move(temporary, this.settingsPath, true);
        this.settings = settings;
    }

    private void SetState(string value) { lock (this.stateGate) this.state = value; }

    private void Note(string message)
    {
        lock (this.stateGate)
        {
            this.log.Enqueue(DateTimeOffset.Now.ToString("HH:mm:ss") + " " + message);
            while (this.log.Count > 20) this.log.Dequeue();
        }
    }
}

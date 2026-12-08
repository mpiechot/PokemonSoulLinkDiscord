using SoulLink;

namespace SoulLink.Client;

public sealed record ClientView(
    string Player, string Server, bool Registered, string State, int BridgePort, string Bridge,
    DateTimeOffset? LastBridge, GameSnapshot? Snapshot, ClientRunView? Run, string[] Log, bool IsDemo,
    bool ReadOnly = true, Guid? LocalPlayerId = null, PlayerMarker Marker = PlayerMarker.Circle, bool IsLocalRun = false, int? Color = null);

public sealed record ClientRunView(string Name, RunPhase Phase, Guid Id, ClientPlayerView[] Players,
    string[] Lines, AutomationEvent[] History, DashboardLink[]? Links = null, int[]? CaughtAreas = null, string[]? AdditionalRules = null,
    PendingRunEnd? PendingEnd = null, TradeView? Trade = null, bool TradeAvailable = false);

public sealed record ClientPlayerView(string Name, Guid Id, string Diagnostic, string Connection,
    PlayerMarker Marker = PlayerMarker.Circle, int? Area = null, DashboardPokemon[]? Pokemon = null,
    MapPosition? Position = null, byte ArenaProgress = 0, PendingDeath[]? PendingDeaths = null, BattleStatus? Battle = null, int? Money = null,
    EncounterCatchVerdict[]? CatchChecks = null, int? Color = null)
{
    public int[] FirstWildAreas { get; init; } = [];
}

public sealed record DashboardPokemon(PokemonState State, bool Dead, bool Present, Guid Id = default);
public sealed record DashboardLinkMember(string Player, DashboardPokemon Pokemon, Guid PlayerId = default);
public sealed record DashboardLink(string Area, string State, DashboardLinkMember[] Members, int? AreaId = null, Guid Id = default)
{
    public string? FailureMessage { get; init; }
}

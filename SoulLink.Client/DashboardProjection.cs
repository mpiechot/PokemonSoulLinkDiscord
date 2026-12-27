using SoulLink;

namespace SoulLink.Client;

internal static class DashboardProjection
{
    public static ClientRunView FromRun(AutomationRun run)
    {
        var playerById = run.Players.ToDictionary(p => p.Id);
        var failures = run.History.Where(item => item.Kind == "encounter-failed" && item.Area.HasValue)
            .GroupBy(item => item.Area!.Value).ToDictionary(group => group.Key, group => group.Last().Message);
        byte arenaProgress = run.ArenaProgress;
        var players = run.Players.Select(p => new ClientPlayerView(p.Name, p.Id, p.Diagnostic, p.Connection,
            p.Marker, p.DisplayArea ?? p.LastSnapshot?.Area, p.Pokemon.Select(ProjectPokemon).ToArray(),
            p.DisplayPosition ?? p.LastSnapshot?.Position, arenaProgress,
            p.Pokemon.Select(m => m.PendingDeath).OfType<PendingDeath>().ToArray(), p.DisplayBattle ?? p.LastSnapshot?.Battle,
            p.DisplayMoney ?? p.LastSnapshot?.Money, p.DisplayCatchChecks ?? EncounterCatchChecks.ForPlayer(run, p), p.Color)
        {
            FirstWildAreas = p.FirstWildAreas.Order().ToArray(),
        }).ToArray();
        var links = run.Encounters.Select(encounter =>
        {
            var members = encounter.Members.Select(pair =>
            {
                var player = playerById[pair.Key];
                return (player.Id, player.Name, Pokemon: player.Pokemon.Single(p => p.Id == pair.Value));
            }).ToArray();
            int? area = encounter.Area <= Encounter.StarterArea ? encounter.Area : null;
            return new DashboardLink(encounter.DisplayName(run.Edition), StatusPresenter.LinkState(encounter, members.Select(m => m.Pokemon)),
                members.Select(m => new DashboardLinkMember(m.Name, ProjectPokemon(m.Pokemon), m.Id)).ToArray(), area, encounter.Id)
            {
                FailureMessage = encounter.Failed ? failures.GetValueOrDefault(encounter.Area) : null,
            };
        }).ToArray();
        var caught = run.Players.SelectMany(p => p.Pokemon)
            .Where(p => !p.Imported && !p.State.IsEgg && p.State.MetArea != 255)
            .Select(p => p.State.MetArea).Concat(run.Encounters.Where(encounter => encounter.Failed && encounter.Area < 255).Select(encounter => encounter.Area))
            .Distinct().Order().ToArray();
        return new ClientRunView(run.Name, run.Phase, run.Id, players, StatusPresenter.Lines(run, p => p.Connection).ToArray(),
            run.History.TakeLast(50).ToArray(), links, caught, run.AdditionalRules.ToArray(), run.PendingEnd, run.DisplayTrade, run.TradeAvailable);
    }

    private static DashboardPokemon ProjectPokemon(TrackedPokemon pokemon) => new(pokemon.State, pokemon.Dead, pokemon.Present, pokemon.Id);
}

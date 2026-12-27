namespace SoulLink;

public sealed partial class AutomationEngine
{
    private bool ApplyLinkDrafts(AutomationStore.StoreTransaction tx, AutomationRun run, HostLinkDraft[] drafts)
    {
        var existing = run.Encounters.ToDictionary(link => link.Id);
        var roster = run.Players.ToDictionary(player => player.Id, player => player.Pokemon.ToDictionary(pokemon => pokemon.Id));
        var originalMembers = existing.Values.SelectMany(link => link.Members.Values).ToHashSet();
        var ids = new HashSet<Guid>();
        var locations = new HashSet<int>();
        var assigned = new HashSet<Guid>();
        if (drafts.Length > Encounter.StarterArea + 1 + roster.Values.Sum(player => player.Count) + existing.Count)
            throw new InvalidDataException("Zu viele Links in einer Änderung.");

        var edits = new List<LinkDraftChange>(drafts.Length);
        foreach (var draft in drafts)
        {
            if (draft is null || draft.Members is null || draft.Area is < 0 or > Encounter.StarterArea ||
                draft.Area is int area && !locations.Add(area))
                throw new InvalidDataException("Ungültiger oder doppelter Fangort.");
            Encounter? link = null;
            if (draft.Id is Guid id && (!ids.Add(id) || !existing.TryGetValue(id, out link)))
                throw new InvalidDataException("Unbekannter oder doppelter Link.");
            if (draft.Revive && link is not ({ Dead: true } or { Failed: true }))
                throw new InvalidDataException("Nur ein toter oder gesperrter Link kann wiederbelebt werden.");
            string? name = string.IsNullOrWhiteSpace(draft.Name) ? null : draft.Name.Trim();
            if (name is not null) ValidateName(name);
            if (draft.Area is null && name is null) throw new InvalidDataException("Gib dem freien Link einen Namen.");
            foreach (var (player, pokemonId) in draft.Members)
            {
                if (!roster.TryGetValue(player, out var owned) || !owned.TryGetValue(pokemonId, out var pokemon) ||
                    !assigned.Add(pokemonId) || !pokemon.Present && !originalMembers.Contains(pokemonId) ||
                    pokemon.State.IsEgg && link?.Members.GetValueOrDefault(player) != pokemonId)
                    throw new InvalidDataException("Jedes Pokémon kann nur einem Link und seinem eigenen Spieler zugeordnet werden.");
            }

            edits.Add(new LinkDraftChange(draft, link, name));
        }

        if (edits.Count == existing.Count && edits.All(edit => edit.Link is { } link && !edit.Draft.Revive &&
            edit.Draft.Area == (link.Area > Encounter.StarterArea ? null : (int?)link.Area) && edit.Name == link.CustomName &&
            edit.Draft.Members.Count == link.Members.Count && edit.Draft.Members.All(pair => link.Members.GetValueOrDefault(pair.Key) == pair.Value)))
            return false;

        var cleared = existing.Values.Where(link => link.Area < 255 && !ids.Contains(link.Id)).Select(link => link.Area).ToHashSet();
        foreach (var edit in edits)
        {
            if (edit.Link is not { } link) continue;
            if (link.Area < 255 && (edit.Draft.Revive && link.Failed || edit.Draft.Area != link.Area)) cleared.Add(link.Area);
            else if (link.Area < 255 && (!link.Failed && !link.Dead || edit.Draft.Revive))
            {
                foreach (var player in run.Players.Where(player => link.Members.ContainsKey(player.Id) && !edit.Draft.Members.ContainsKey(player.Id)))
                    player.FirstWildAreas.Remove(link.Area);
            }

            if (!edit.Draft.Revive) continue;
            foreach (var (player, pokemon) in link.Members) SetLinkMemberDeath(roster[player][pokemon], dead: false);
        }

        foreach (var player in run.Players) player.FirstWildAreas.ExceptWith(cleared);
        run.Encounters = new List<Encounter>(edits.Count);
        foreach (var edit in edits)
        {
            var link = edit.Link ?? new Encounter();
            int slot = edit.Draft.Area ?? (link.Area > Encounter.StarterArea ? link.Area : checked(++run.LastManualLinkSlot));
            if (link.Area != slot) link.MapGroup = link.MapNumber = 0;
            link.Area = slot;
            link.CustomName = edit.Name;
            if (edit.Draft.Revive)
            {
                link.Failed = link.Dead = false;
                this.Event(tx, run, "death-undone", $"{link.DisplayName(run.Edition)}: Der Gastgeber hat den Link wiederbelebt.", notify: false,
                    area: link.Area);
            }

            link.Members = new(edit.Draft.Members);
            link.Dead |= link.Members.Any(member => roster[member.Key][member.Value].Dead);
            if (link.Members.Count != run.Players.Count) link.GroupId = null;
            run.Encounters.Add(link);
            if (link.Members.Count != 0 && !link.Failed && !link.Dead) this.CompleteLink(tx, run, link);
        }

        if (run.Encounters.Any(IsLiveLink)) run.PendingEnd = null;
        this.Event(tx, run, "links-corrected", "Der Gastgeber hat die Link-Zuordnungen korrigiert.", notify: false);
        tx.Save(run);
        return true;
    }

    private static void SetLinkMemberDeath(TrackedPokemon pokemon, bool dead)
    {
        pokemon.Dead = dead;
        pokemon.ZeroHpSamples = 0;
        pokemon.PendingDeath = null;
        pokemon.FaintBattle = null;
        pokemon.FaintDismissed = true;
    }

    private sealed record LinkDraftChange(HostLinkDraft Draft, Encounter? Link, string? Name);
}

using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace SoulLink;

/// <summary>The server owns encounter rules; clients supply read-only observations.</summary>
public sealed partial class AutomationEngine(AutomationStore store, TimeProvider? timeProvider = null)
{
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    private readonly ConcurrentDictionary<Guid, LiveSession> sessions = new();
    private readonly OverworldPresence overworld = new(timeProvider ?? TimeProvider.System);

    public List<AutomationRun> Runs(string guild) => store.Execute(tx => tx.Runs(guild));

    public AutomationRun Initialize(string guild, ulong channel, string name, DeathRule deathRule = DeathRule.Disabled,
        string edition = GameProfiles.DefaultEdition)
    {
        ValidateName(name);
        if (string.IsNullOrWhiteSpace(guild)) throw new InvalidDataException("A guild is required.");
        var profile = GameProfiles.ForEdition(edition) ?? throw new InvalidDataException("Unsupported SoulLink edition.");
        return store.Execute(tx => CreateRunInScope(tx, guild, channel, name, deathRule, profile.Edition));
    }

    public RunGroup[] Groups() => store.Execute(tx => tx.Groups());

    public RunGroup CreateGroup(string name)
    {
        name = name?.Trim() ?? "";
        ValidateName(name);
        return store.Execute(tx =>
        {
            if (tx.Groups().Any(group => string.Equals(group.Name, name, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Eine Gruppe mit diesem Namen gibt es bereits.");
            var group = new RunGroup(Guid.NewGuid(), name);
            tx.AddGroup(group);
            return group;
        });
    }

    public HostRun[] GroupRuns(Guid groupId) => store.Execute(tx =>
    {
        _ = tx.Group(groupId);
        return tx.Runs(RunGroup.ScopeFor(groupId)).Select(ToHostRun).ToArray();
    });

    public HostRun CreateGroupRun(Guid groupId, GroupRunRequest request)
    {
        string name = request.Name?.Trim() ?? "";
        ValidateName(name);
        if (!Enum.IsDefined(request.DeathRule)) throw new InvalidDataException("Ungültige Todesregel.");
        var profile = GameProfiles.ForEdition(request.Edition) ?? throw new InvalidDataException("Unsupported SoulLink edition.");
        return store.Execute(tx =>
        {
            _ = tx.Group(groupId);
            return ToHostRun(CreateRunInScope(tx, RunGroup.ScopeFor(groupId), 0, name, request.DeathRule, profile.Edition));
        });
    }

    public HostRun ChangeGroupRun(Guid groupId, Guid runId, string action) =>
        ToHostRun(this.ChangeRun(RunGroup.ScopeFor(groupId), runId, action));

    public HostPlayer[] GroupRunPlayers(Guid groupId, Guid runId) => store.Execute(tx =>
    {
        var run = RequireGroupRun(tx, groupId, runId);
        return run.Players.Select(p => new HostPlayer(p.Id, p.Name, this.Connection(p), p.Diagnostic)).ToArray();
    });

    public void RebaselineGroupRun(Guid groupId, Guid runId, Guid playerId) => this.Rebaseline(RunGroup.ScopeFor(groupId), runId, playerId);

    public HostLinkEditor GroupLinkEditor(Guid groupId, Guid runId) => store.Execute(tx =>
        BuildLinkEditor(RequireGroupRun(tx, groupId, runId)));

    public void EditGroupLinks(Guid groupId, Guid runId, EditLinksRequest request) => store.Execute(tx =>
    {
        var run = RequireGroupRun(tx, groupId, runId);
        RequireNoCommittingTrade(run);
        var editor = BuildLinkEditor(run);
        if (editor.Revision != request.Revision)
            throw new InvalidOperationException("Die Links haben sich geändert. Öffne das Menü erneut, bevor du speicherst.");

        if (request.Drafts is { } drafts) return this.ApplyLinkDrafts(tx, run, drafts);

        var edits = request.Links ?? throw new InvalidDataException("Keine Link-Daten erhalten.");
        var corrections = request.Corrections ?? [];
        var existing = run.Encounters.ToDictionary(link => link.Area);
        if (corrections.Length > existing.Count || corrections.Any(row => row is null || !existing.ContainsKey(row.Area) ||
            row.Destination is < 0 or > Encounter.StarterArea || row.Destination == row.Area) ||
            corrections.Select(row => row.Area).Distinct().Count() != corrections.Length)
            throw new InvalidDataException("Link-Korrekturen enthalten einen ungültigen oder doppelten Fangort.");

        var destinations = corrections.ToDictionary(row => row.Area, row => row.Destination);
        var projected = editor.Links.Select(row => destinations.TryGetValue(row.Area, out int? destination)
            ? destination is int area ? row with { Area = area } : null
            : row).OfType<HostLinkRow>().ToArray();
        if (projected.Select(row => row.Area).Distinct().Count() != projected.Length)
            throw new InvalidDataException("Am Ziel befindet sich bereits ein Link.");

        var locked = projected.Where(row => row.Locked).ToArray();
        var lockedAreas = locked.Select(row => row.Area).ToHashSet();
        if (edits.Length > Encounter.StarterArea + 1 || edits.Any(row => row is null || row.Members is null ||
            row.Area is < 0 or > Encounter.StarterArea || lockedAreas.Contains(row.Area)) ||
            edits.Select(row => row.Area).Distinct().Count() != edits.Length)
            throw new InvalidDataException("Link-Daten enthalten einen ungültigen, geschützten oder doppelten Fangort.");

        var protectedPokemon = locked.SelectMany(row => row.Members.Values).ToHashSet();
        var eligible = run.Players.ToDictionary(player => player.Id, player => player.Pokemon
            .Where(mon => CanEditLinkMember(mon) && !protectedPokemon.Contains(mon.Id)).Select(mon => mon.Id).ToHashSet());
        var assigned = new HashSet<Guid>();
        foreach (var pair in edits.SelectMany(row => row.Members))
        {
            if (!eligible.TryGetValue(pair.Key, out var available) || !available.Contains(pair.Value) || !assigned.Add(pair.Value))
                throw new InvalidDataException("Jedes Pokémon kann nur einem Link und seinem eigenen Spieler zugeordnet werden.");
        }

        var desired = edits.Where(row => row.Members.Count > 0).ToDictionary(row => row.Area);
        var cleared = destinations.Keys.ToHashSet();
        foreach (var correction in corrections)
        {
            var link = existing[correction.Area];
            if (correction.Destination is not int destination)
            {
                run.Encounters.Remove(link);
                continue;
            }

            link.Area = destination;
            link.MapGroup = link.MapNumber = 0;
        }

        foreach (var link in run.Encounters.Where(link => !lockedAreas.Contains(link.Area) && !desired.ContainsKey(link.Area)).ToArray())
        {
            run.Encounters.Remove(link);
            cleared.Add(link.Area);
        }

        foreach (var player in run.Players) player.FirstWildAreas.ExceptWith(cleared);
        bool changed = cleared.Count > 0;
        foreach (var row in desired.Values)
        {
            var encounter = run.Encounters.SingleOrDefault(link => link.Area == row.Area);
            if (encounter is not null && encounter.Members.Count == row.Members.Count && encounter.Members.All(pair =>
                row.Members.TryGetValue(pair.Key, out Guid id) && id == pair.Value)) continue;
            if (encounter is null)
            {
                encounter = row.Area == Encounter.StarterArea ? InsertStarterLink(run) : new Encounter { Area = row.Area };
                if (row.Area != Encounter.StarterArea) run.Encounters.Add(encounter);
            }

            encounter.Members = new(row.Members);
            if (encounter.Members.Count != run.Players.Count) encounter.GroupId = null;
            this.CompleteLink(tx, run, encounter);
            changed = true;
        }

        if (!changed) return false;
        this.Event(tx, run, "links-corrected", "Der Gastgeber hat die Link-Zuordnungen korrigiert.", notify: false);
        tx.Save(run);
        return true;
    });

    private static HostLinkEditor BuildLinkEditor(AutomationRun run)
    {
        if (run.Phase is not (RunPhase.Active or RunPhase.Paused))
            throw new InvalidOperationException("Link-Zuordnungen sind in aktiven und pausierten Runs bearbeitbar.");

        var editable = run.Players.SelectMany(player => player.Pokemon).Where(CanEditLinkMember).Select(pokemon => pokemon.Id).ToHashSet();
        var assigned = run.Encounters.SelectMany(link => link.Members.Values).ToHashSet();
        var players = run.Players.Select(player => new HostLinkPlayer(player.Id, player.Name, player.Pokemon
            .Where(mon => mon.Present && !mon.State.IsEgg || assigned.Contains(mon.Id))
            .Select(mon => new HostLinkPokemon(mon.Id, mon.State.Species, mon.State.Nickname, mon.State.Level, mon.State.MetArea, mon.State.Container)
            {
                Assignable = editable.Contains(mon.Id),
                Dead = mon.Dead,
                IsEgg = mon.State.IsEgg,
            })
            .ToArray())).ToArray();
        var links = run.Encounters.OrderBy(link => link.Area == Encounter.StarterArea ? -1 : link.Area)
            .Select(link => new HostLinkRow(link.Area,
                link.Area > Encounter.StarterArea || link.Dead || link.Failed || link.Members.Values.Any(id => !editable.Contains(id)),
                link.Members.OrderBy(pair => pair.Key).ToDictionary())
            {
                Id = link.Id,
                Name = link.CustomName,
                Dead = link.Dead,
                Failed = link.Failed,
            }).ToArray();
        var roster = players.Select(player => new
        {
            player.Id,
            Pokemon = player.Pokemon.OrderBy(mon => mon.Id).Select(mon => new { mon.Id, mon.Dead, mon.IsEgg, mon.Assignable }),
        });
        string revision = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Protocol.Serialize(new { run.Phase, Links = links, Roster = roster }))));
        return new HostLinkEditor(revision, players, links) { SupportsLinkCorrections = true, SupportsFullEditing = true };
    }

    private static bool CanEditLinkMember(TrackedPokemon pokemon) => pokemon.Present && !pokemon.Dead && !pokemon.State.IsEgg;

    public HostStarterPlayer[] GroupStarterCandidates(Guid groupId, Guid runId) => store.Execute(tx =>
        StarterCandidates(RequireGroupRun(tx, groupId, runId)));

    public void LinkGroupStarters(Guid groupId, Guid runId, StarterLinkRequest request) => store.Execute(tx =>
    {
        var run = RequireGroupRun(tx, groupId, runId);
        var members = request.Members ?? throw new InvalidDataException("Wähle einen Starter pro Spieler aus.");
        var existing = run.Encounters.SingleOrDefault(link => link.Area == Encounter.StarterArea);
        if (existing is { GroupId: not null })
        {
            if (members.Count == existing.Members.Count && members.All(pair =>
                existing.Members.TryGetValue(pair.Key, out Guid pokemon) && pokemon == pair.Value)) return true;
            throw new InvalidOperationException("Für diesen Run gibt es bereits einen Starter-Link.");
        }

        var candidates = StarterCandidates(run);
        if (members.Count != candidates.Length || candidates.Any(p =>
            !members.TryGetValue(p.Id, out Guid selected) || !p.Pokemon.Any(m => m.Id == selected)))
            throw new InvalidDataException("Wähle für jeden Spieler ein unverlinktes Pokémon aus dem Startbestand.");

        var starter = existing ?? InsertStarterLink(run);
        starter.Members = new(members);
        this.CompleteLink(tx, run, starter);
        tx.Save(run);
        return true;
    });

    private static AutomationRun RequireGroupRun(AutomationStore.StoreTransaction tx, Guid groupId, Guid runId)
    {
        var run = tx.Run(runId);
        if (run.GuildId != RunGroup.ScopeFor(groupId)) throw new UnauthorizedAccessException("Der Run gehört zu einer anderen Gruppe.");
        return run;
    }

    private static HostStarterPlayer[] StarterCandidates(AutomationRun run)
    {
        if (run.Phase is not (RunPhase.Active or RunPhase.Paused) || run.Players.Count < 2)
            throw new InvalidOperationException("Der Starter-Link ist nach dem Run-Start mit mindestens zwei Spielern verfügbar.");
        var starter = run.Encounters.SingleOrDefault(link => link.Area == Encounter.StarterArea);
        if (starter is { GroupId: not null })
            throw new InvalidOperationException("Für diesen Run gibt es bereits einen Starter-Link.");
        if (starter is { Dead: true })
            throw new InvalidOperationException("Für den Starter-Link wurde bereits ein Todesfall erfasst.");

        var linked = run.Encounters.Where(link => link.Area != Encounter.StarterArea).SelectMany(link => link.Members.Values).ToHashSet();
        return run.Players.Select(p => new HostStarterPlayer(p.Id, p.Name, p.Pokemon
            .Where(m => m.Imported && m.Present && !m.Dead && !m.State.IsEgg && !linked.Contains(m.Id) &&
                (starter is null || !starter.Members.TryGetValue(p.Id, out Guid identified) || m.Id == identified))
            .Select(m => new HostStarterPokemon(m.Id, m.State.Species, m.State.Nickname, m.State.Level)).ToArray())).ToArray();
    }

    private static HostRun ToHostRun(AutomationRun run) => new(run.Id, run.Name, run.Phase, run.Selected, run.Invitation,
        run.Players.Count, run.Players.Count(p => p.LastSnapshot is not null && p.Connection != "OutOfSync"));

    private static AutomationRun CreateRunInScope(AutomationStore.StoreTransaction tx, string guild, ulong channel, string name,
        DeathRule deathRule, string edition = GameProfiles.DefaultEdition)
    {
        foreach (var previous in tx.Runs(guild).Where(r => r.Selected))
            Deselect(tx, previous);
        var run = new AutomationRun
        {
            GuildId = guild,
            ChannelId = channel,
            Name = name,
            Edition = edition,
            DeathRule = deathRule,
            Invitation = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)),
        };
        tx.Save(run);
        return run;
    }

    private static void Deselect(AutomationStore.StoreTransaction tx, AutomationRun previous)
    {
        RequireNoCommittingTrade(previous);
        if (previous.Phase == RunPhase.Lobby && !previous.GuildId.StartsWith("group:", StringComparison.Ordinal))
        {
            tx.Delete(previous.Id);
            return;
        }
        previous.Selected = false;
        if (previous.Phase == RunPhase.Active) previous.Phase = RunPhase.Paused;
        tx.Save(previous);
    }

    public AutomationRun ChangeRun(string guild, Guid runId, string action, string? reason = null)
    {
        return store.Execute(tx =>
        {
            var run = tx.Run(runId);
            if (run.GuildId != guild) throw new UnauthorizedAccessException("Run belongs to another guild.");
            RequireNoCommittingTrade(run);
            switch (action)
            {
                case "start":
                    if (!run.Selected || run.Phase != RunPhase.Lobby || run.Players.Count == 0)
                        throw new InvalidOperationException("Select a lobby with registered players before starting.");
                    if (run.Players.Any(p => p.LastSnapshot is null || p.Connection == "OutOfSync"))
                        throw new InvalidOperationException("Every player must send a valid baseline before starting.");
                    run.Phase = RunPhase.Active;
                    run.Invitation = "";
                    tx.RecordTimelineEvent(run.Id, new AutomationEvent(Guid.NewGuid(), this.clock.GetUtcNow(), "run-started", "Run gestartet."));
                    foreach (var participant in run.Players)
                    {
                        participant.RunStartEpoch = participant.LastSnapshot?.Epoch;
                        participant.RunStartFrame = participant.LastSnapshot?.Frame ?? 0;
                    }
                    if (run.Encounters.SingleOrDefault(link => link.Area == Encounter.StarterArea) is { } starter)
                        this.CompleteLink(tx, run, starter);
                    break;
                case "load":
                    if (run.Phase == RunPhase.Finished) throw new InvalidOperationException("Finished runs cannot be resumed.");
                    foreach (var previous in tx.Runs(guild).Where(r => r.Selected && r.Id != run.Id))
                        Deselect(tx, previous);
                    run.Selected = true;
                    if (run.Phase == RunPhase.Paused)
                    {
                        run.Phase = RunPhase.Active;
                        foreach (var participant in run.Players) participant.NeedsActiveBaseline = true;
                    }
                    foreach (var player in run.Players) this.sessions.TryRemove(player.Id, out _);
                    break;
                case "pause":
                    if (run.Phase != RunPhase.Active) throw new InvalidOperationException("Only an active run can be paused.");
                    run.Phase = RunPhase.Paused;
                    break;
                case "end":
                    if (run.Phase == RunPhase.Finished) return run;
                    Finish(run, reason ?? "Ended by administrator.");
                    tx.RecordTimelineEvent(run.Id, new AutomationEvent(Guid.NewGuid(), this.clock.GetUtcNow(), "run-ended", $"Run abgeschlossen. {run.EndReason}"));
                    break;
                default: throw new InvalidDataException("Unknown run action.");
            }

            tx.Save(run);
            return run;
        });
    }

    public void CompleteWipedRun(Registration registration, Guid incidentId, string? reason)
    {
        reason = reason?.Trim();
        if (reason is { Length: > 250 } || reason?.Any(char.IsControl) == true)
            throw new InvalidDataException("Der Grund darf bis zu 250 Zeichen enthalten.");

        store.Execute(tx =>
        {
            var run = tx.Run(registration.RunId);
            var player = run.Players.Single(p => p.Id == registration.PlayerId && p.ClientId == registration.ClientId);
            if (run.Phase != RunPhase.Active || run.PendingEnd?.Id != incidentId ||
                run.Encounters.Any(IsLiveLink))
                throw new InvalidOperationException("Für diesen Run ist kein Run-Ende mehr offen.");

            string endReason = string.IsNullOrEmpty(reason) ? "Alle Links sind tot." : reason;
            Finish(run, endReason);
            this.Event(tx, run, "run-ended", $"Run abgeschlossen: {endReason}", player: player,
                details: new EventDetails(Reason: endReason));
            tx.Save(run);
            return true;
        });
    }

    private static void Finish(AutomationRun run, string reason)
    {
        run.Phase = RunPhase.Finished;
        run.Selected = false;
        run.Invitation = "";
        run.EndReason = reason;
        run.PendingEnd = null;
    }

    public Registration Join(JoinRequest request)
    {
        if (request.Version != Protocol.Version) throw new InvalidDataException("Protocol version unsupported; update the client.");
        ValidateName(request.Name);
        ValidateAppearance(request.Marker, request.Color);
        if (request.ClientId == Guid.Empty || request.Token.Length != 64 || !HexToken().IsMatch(request.Token))
            throw new InvalidDataException("Invalid client registration.");
        var profile = GameProfiles.ForGameCode(request.GameCode) ?? throw new InvalidDataException("Unsupported SoulLink game code.");
        return store.Execute(tx =>
        {
            string hash = HashToken(request.Token);
            var existing = tx.Registration(hash);
            if (existing is not null)
            {
                if (existing.ClientId != request.ClientId) throw new UnauthorizedAccessException("Client mismatch.");
                RequireRunEdition(tx.Run(existing.RunId), profile);
                return existing;
            }

            var run = tx.Runs().SingleOrDefault(r => r.Invitation == request.Invitation && r.Selected && r.Phase == RunPhase.Lobby)
                ?? throw new UnauthorizedAccessException("Invitation invalid, expired, or lobby already started.");
            RequireRunEdition(run, profile);
            if (run.Players.Count >= 12 || run.Players.Any(p => string.Equals(p.Name, request.Name, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Player name already used or lobby full.");
            var player = new AutomationPlayer { ClientId = request.ClientId, Name = request.Name, Marker = request.Marker, Color = request.Color };
            run.Players.Add(player);
            var registration = new Registration(run.Id, player.Id, request.ClientId);
            tx.Save(run);
            tx.Register(hash, registration);
            return registration;
        });
    }

    public Registration Authenticate(string token) => store.Execute(tx =>
        tx.Registration(HashToken(token)) ?? throw new UnauthorizedAccessException("Invalid client token."));

    public void UpdateAppearance(Registration registration, PlayerMarker marker, int? color, string? name = null)
    {
        ValidateAppearance(marker, color);
        name = name?.Trim();
        if (name is not null) ValidateName(name);
        store.Execute(tx =>
        {
            var run = tx.Run(registration.RunId);
            var player = run.Players.SingleOrDefault(p => p.Id == registration.PlayerId && p.ClientId == registration.ClientId)
                ?? throw new UnauthorizedAccessException("Invalid player registration.");
            string displayName = name ?? player.Name;
            if (player.Name == displayName && player.Marker == marker && player.Color == color) return false;
            if (player.Name != displayName && run.Players.Any(other => other.Id != player.Id &&
                string.Equals(other.Name, displayName, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Dieser Spielername ist in diesem Run bereits vergeben.");
            player.Name = displayName;
            player.Marker = marker;
            player.Color = color;
            tx.Save(run);
            return true;
        });
    }

    private static void ValidateAppearance(PlayerMarker marker, int? color)
    {
        if (!Enum.IsDefined(marker) || !PlayerColors.IsValid(color)) throw new InvalidDataException("Ungültiges Karten-Icon oder ungültige Spielerfarbe.");
    }

    public SessionInfo Connect(Registration registration, Hello hello)
    {
        if (hello.Version != Protocol.Version || hello.ClientId != registration.ClientId)
            throw new UnauthorizedAccessException("Incompatible client or protocol version.");
        return store.Execute(tx =>
        {
            var run = tx.Run(registration.RunId);
            var player = run.Players.Single(p => p.Id == registration.PlayerId);
            var session = new LiveSession(Guid.NewGuid(), run.Id, this.clock.GetUtcNow());
            this.sessions[player.Id] = session;
            this.overworld.Remove(run.Id, player.Id);
            if (player.Connection != "OutOfSync" || player.Diagnostic != DifferentTrainer) player.Connection = "Synchronizing";
            player.LastSeen = this.clock.GetUtcNow();
            tx.Save(run);
            return new SessionInfo(session.Id, run.Id, player.Id, player.Sequence + 1);
        });
    }

    public AutomationRun View(Registration registration) => store.Execute(tx =>
    {
        var run = tx.Run(registration.RunId);
        this.ExpireTrade(tx, run);
        if (this.QueueRunEnd(tx, run)) tx.Save(run);
        return run;
    });

    public void AddRule(Registration registration, string text)
    {
        string rule = ValidateRule(text);
        this.UpdateRules(registration, rules =>
        {
            if (rules.Contains(rule, StringComparer.OrdinalIgnoreCase)) return false;
            if (rules.Count >= 24) throw new InvalidOperationException("Dieser Run hat bereits 24 Zusatzregeln.");
            rules.Add(rule);
            return true;
        });
    }

    public void ChangeRule(Registration registration, string current, string? replacement)
    {
        string? rule = replacement is null ? null : ValidateRule(replacement);
        this.UpdateRules(registration, rules =>
        {
            int index = rules.IndexOf(current);
            if (index < 0) throw new InvalidOperationException("Die Zusatzregel wurde inzwischen geändert oder gelöscht.");
            if (rule is null) rules.RemoveAt(index);
            else
            {
                if (rule == current) return false;
                if (rules.Where((_, i) => i != index).Contains(rule, StringComparer.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Diese Zusatzregel gibt es bereits.");
                rules[index] = rule;
            }
            return true;
        });
    }

    private static string ValidateRule(string? text)
    {
        string rule = text?.Trim() ?? "";
        if (rule.Length is < 1 or > 240 || rule.Any(char.IsControl))
            throw new InvalidDataException("Eine Regel braucht 1 bis 240 Zeichen in einer Zeile.");
        return rule;
    }

    private void UpdateRules(Registration registration, Func<List<string>, bool> update)
    {
        store.Execute(tx =>
        {
            var run = tx.Run(registration.RunId);
            if (!run.Players.Any(p => p.Id == registration.PlayerId && p.ClientId == registration.ClientId))
                throw new UnauthorizedAccessException("Der Spieler gehört nicht zu diesem Run.");
            if (run.Phase == RunPhase.Finished)
                throw new InvalidOperationException("Der Run ist abgeschlossen.");
            if (update(run.AdditionalRules)) tx.Save(run);
            return true;
        });
    }

    public void Disconnect(Registration registration, Guid sessionId)
    {
        if (this.sessions.TryGetValue(registration.PlayerId, out var session) && session.Id == sessionId)
            this.sessions.TryRemove(new KeyValuePair<Guid, LiveSession>(registration.PlayerId, session));
        this.overworld.Remove(registration.RunId, registration.PlayerId, sessionId);
    }

    public OverworldPlayer[] ExchangeOverworld(Registration registration, Guid sessionId, OverworldPose? pose)
    {
        if (pose is not null && !pose.IsValid()) throw new InvalidDataException("Invalid overworld pose.");
        return this.overworld.Exchange(registration, sessionId, pose, this.IsCurrentSession);
    }

    private bool IsCurrentSession(Guid runId, Guid playerId, Guid sessionId) =>
        this.sessions.TryGetValue(playerId, out var session) && session.Id == sessionId && session.RunId == runId &&
        this.clock.GetUtcNow() - session.LastSeen <= TimeSpan.FromSeconds(45);

    public ObservationResult Observe(Registration registration, Observation observation)
    {
        var profile = GameProfiles.ForGameCode(observation.Snapshot.GameCode)
            ?? throw new InvalidDataException("Unsupported SoulLink game code.");
        profile.ValidateObservation(observation.Snapshot);
        if (observation.EventId == Guid.Empty) throw new InvalidDataException("Event ID required.");
        return store.Execute(tx =>
        {
            var run = tx.Run(registration.RunId);
            RequireRunEdition(run, profile);
            var player = run.Players.Single(p => p.Id == registration.PlayerId);
            if (!this.sessions.TryGetValue(player.Id, out var session) || session.Id != observation.SessionId)
                throw new UnauthorizedAccessException("Session expired; reconnect before continuing.");
            if (this.clock.GetUtcNow() - session.LastSeen > TimeSpan.FromSeconds(45))
                throw new UnauthorizedAccessException("Stale session; reconnect with a baseline.");
            if (tx.HasReceipt(player.Id, observation.EventId, observation.Sequence))
                return new ObservationResult(true, player.Connection, "Already acknowledged.", player.Sequence + 1);
            if (observation.Sequence != player.Sequence + 1)
                return new ObservationResult(false, "Reconnecting", "Synchronisiere die Verbindung automatisch.", player.Sequence + 1);
            if (!session.Ready && !observation.Baseline)
                return new ObservationResult(false, "Synchronizing", "A reconnect baseline is required.", player.Sequence + 1);
            if (!run.Selected || run.Phase is RunPhase.Paused or RunPhase.Finished)
                return new ObservationResult(false, "Paused", "Run is paused, inactive or finished.", player.Sequence + 1);

            var snapshot = observation.Snapshot;
            if (run.Trade is { Phase: PokemonTradePhase.Committing } trade && trade.Includes(player.Id))
                return new ObservationResult(false, "Trading", "Der Poké-Tausch wird in beiden Spielständen gespeichert.", player.Sequence + 1);
            if (snapshot.Pokemon.Any(mon => player.TradedAway.Contains(mon.Identity)))
                return this.OutOfSync(tx, run, player, "Dieser Spielstand liegt vor einem abgeschlossenen Poké-Tausch. Lade den neueren Spielstand über „Run fortsetzen“.");
            var previous = player.LastSnapshot;
            bool baseline = !session.Ready || observation.Baseline;
            if (!player.RebaselineAllowed && snapshot.TrainerId is uint trainer && player.TrainerId is uint registeredTrainer && trainer != registeredTrainer)
                return player.Connection == "OutOfSync" && player.Diagnostic == DifferentTrainer
                    ? new ObservationResult(false, "OutOfSync", DifferentTrainer, player.Sequence + 1)
                    : this.OutOfSync(tx, run, player, DifferentTrainer);
            if (!baseline && previous is not null && snapshot.Epoch == previous.Epoch && snapshot.Frame == previous.Frame)
                return new ObservationResult(false, "Ready", "Waiting for a fresh emulator frame.", player.Sequence + 1);
            bool sameTimeline = previous is not null && !player.RebaselineAllowed && !player.NeedsActiveBaseline && previous.Epoch == snapshot.Epoch &&
                snapshot.Frame >= previous.Frame && snapshot.PlaySeconds + 1 >= previous.PlaySeconds &&
                !snapshot.Pokemon.Any(mon => previous.Pokemon.Any(old => old.Identity == mon.Identity && old.Experience > mon.Experience));
            bool import = !sameTimeline || run.Phase == RunPhase.Lobby;
            if (!import) this.RecordWildResults(tx, run, player, snapshot, previous!.Frame);
            if (snapshot.Battle is { } battle)
            {
                bool hidden = previous?.Battle is { HideOpponent: true } oldBattle && oldBattle.Key == battle.Key ||
                    battle is { CatchEncounter: true, Trainer: null } && snapshot.Area < 255 &&
                    !player.FirstWildAreas.Contains(snapshot.Area) && !run.Encounters.Any(link => link.Area == snapshot.Area &&
                        (link.Dead || link.Failed || link.Members.ContainsKey(player.Id)));
                snapshot = snapshot with { Battle = battle with { HideOpponent = hidden } };
            }
            foreach (var tracked in player.Pokemon) tracked.Present = false;
            foreach (var state in snapshot.Pokemon)
            {
                var tracked = player.Pokemon.SingleOrDefault(p => p.State.Identity == state.Identity);
                if (tracked is null)
                {
                    bool starter = player.Pokemon.Count == 0 && profile.IsStarter(snapshot, state);
                    tracked = new TrackedPokemon { State = state, Imported = import || starter };
                    player.Pokemon.Add(tracked);
                    if (starter) this.RecordStarter(tx, run, player, tracked);
                    else if (!import && !state.IsEgg) this.Catch(tx, run, player, tracked, snapshot, previous!);
                }
                else if (!import && tracked.State.Species != state.Species)
                {
                    this.Event(tx, run, "evolved", $"{player.Name}: {RubyNames.Pokemon(tracked.State.Species)} → {RubyNames.Pokemon(state.Species)}.");
                }

                tracked.State = state;
                tracked.Present = true;
                this.ObserveFaint(tx, run, player, tracked, snapshot, previous, import || baseline);
            }

            player.LastSnapshot = snapshot;
            if (run.Phase == RunPhase.Active && snapshot.Position is { Valid: true } position &&
                (previous is null || previous.Position != position || previous.MapGroup != snapshot.MapGroup || previous.MapNumber != snapshot.MapNumber))
                tx.RecordPosition(run.Id, player.Id, observation.Sequence, this.clock.GetUtcNow(), snapshot, position);
            if (!import && previous?.BadgeMask is byte oldBadges && snapshot.BadgeMask is byte newBadges)
            {
                int acquired = System.Numerics.BitOperations.PopCount((uint)(newBadges & ~oldBadges));
                if (acquired > 0) this.Event(tx, run, "badge", $"{player.Name}: +{acquired} Orden.", notify: false);
            }
            player.Sequence = observation.Sequence;
            player.TrainerId = snapshot.TrainerId ?? player.TrainerId;
            if (player.NeedsActiveBaseline)
            {
                player.RunStartEpoch = snapshot.Epoch;
                player.RunStartFrame = snapshot.Frame;
                player.NeedsActiveBaseline = false;
            }
            player.Connection = "Ready";
            player.Diagnostic = import ? "Spielstand abgeglichen. Bisherige Fänge, Links und Tode bleiben erhalten." : "Observation accepted.";
            player.RebaselineAllowed = false;
            player.LastSeen = this.clock.GetUtcNow();
            tx.Receipt(player.Id, observation.EventId, observation.Sequence);
            tx.Save(run);
            session.Ready = true;
            session.LastSeen = this.clock.GetUtcNow();
            return new ObservationResult(true, player.Connection, player.Diagnostic, player.Sequence + 1);
        });
    }

    public string Heartbeat(Registration registration, Guid sessionId, bool? bridgeAvailable = null)
    {
        if (!this.sessions.TryGetValue(registration.PlayerId, out var session) || session.Id != sessionId)
            throw new UnauthorizedAccessException("Session expired.");
        if (this.clock.GetUtcNow() - session.LastSeen > TimeSpan.FromSeconds(45))
        {
            this.Disconnect(registration, sessionId);
            throw new UnauthorizedAccessException("Session went offline; reconnect with a baseline.");
        }
        session.LastSeen = this.clock.GetUtcNow();
        if (bridgeAvailable.HasValue) session.BridgeAvailable = bridgeAvailable.Value;
        return session.Ready ? "Online" : "Synchronizing";
    }

    public CatchCheck CheckCatch(Registration registration, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 80) throw new InvalidDataException("Ungültiger Pokémon-Name.");
        return CatchCheckRules.Check(this.View(registration), name);
    }

    public void ChangeArena(Registration registration, int number, bool complete)
    {
        if (number is < 1 or > 8) throw new InvalidDataException("Ungültige Arena.");
        store.Execute(tx =>
        {
            var run = tx.Run(registration.RunId);
            var player = run.Players.Single(p => p.Id == registration.PlayerId);
            if (run.Phase != RunPhase.Active) throw new InvalidOperationException("Der Run muss aktiv sein.");
            var gym = RubyDashboardCatalog.Gyms.Single(g => g.Number == number);
            int flag = 1 << (number - 1);
            byte progress = run.ArenaProgress;
            if (((progress & flag) != 0) == complete) return false;
            int? expected = complete ? RubyDashboardCatalog.NextGym(progress)?.Number
                : RubyDashboardCatalog.Gyms.LastOrDefault(g => (progress & (1 << (g.Number - 1))) != 0)?.Number;
            if (expected != number) throw new InvalidOperationException("Der Arena-Fortschritt hat sich geändert.");
            foreach (var participant in run.Players)
            {
                participant.ArenaConfirmed = (byte)(complete ? participant.ArenaConfirmed | flag : participant.ArenaConfirmed & ~flag);
                participant.ArenaReverted = (byte)(complete ? participant.ArenaReverted & ~flag : participant.ArenaReverted | flag);
            }
            this.Event(tx, run, complete ? "arena-completed" : "arena-reverted",
                $"{player.Name}: Arena {gym.Number} · {gym.Name} {(complete ? "abgeschlossen" : "zurückgenommen")}.",
                player: player, notify: false);
            tx.Save(run);
            return true;
        });
    }

    public void ResolveFaint(Registration registration, Guid pokemonId, Guid incidentId, bool confirm, string? reason)
    {
        reason = reason?.Trim();
        if (reason is { Length: > 250 } || reason?.Any(char.IsControl) == true)
            throw new InvalidDataException("Der Grund darf bis zu 250 Zeichen enthalten.");
        store.Execute(tx =>
        {
            var run = tx.Run(registration.RunId);
            var player = run.Players.Single(p => p.Id == registration.PlayerId);
            var pokemon = player.Pokemon.SingleOrDefault(p => p.Id == pokemonId);
            if (run.Phase != RunPhase.Active || pokemon is null)
                throw new InvalidOperationException("Der Todesfall ist in diesem Run nicht verfügbar.");
            if (pokemon.PendingDeath is not { } pending || pending.IncidentId != incidentId) return false;
            pokemon.PendingDeath = null;
            if (confirm)
            {
                this.MarkDeath(tx, run, player, pokemon, reason, pending.Battle, pending.At);
                this.QueueRunEnd(tx, run);
            }
            else pokemon.FaintDismissed = true;
            tx.Save(run);
            return true;
        });
    }

    public string Connection(AutomationPlayer player)
    {
        if (!this.sessions.TryGetValue(player.Id, out var session)) return "Offline";
        var age = this.clock.GetUtcNow() - session.LastSeen;
        if (age > TimeSpan.FromSeconds(45)) return "Offline";
        if (age > TimeSpan.FromSeconds(15)) return "Stale";
        if (session.BridgeAvailable == false && player.Connection == "Ready") return "Stale";
        return player.Connection;
    }

    public void Rebaseline(string guild, Guid runId, Guid playerId)
    {
        store.Execute(tx =>
        {
            var run = tx.Run(runId);
            if (run.GuildId != guild) throw new UnauthorizedAccessException("Wrong guild.");
            RequireNoCommittingTrade(run);
            var player = run.Players.Single(p => p.Id == playerId);
            player.RebaselineAllowed = true;
            player.Connection = "Synchronizing";
            this.sessions.TryRemove(player.Id, out _);
            tx.Save(run);
            return true;
        });
    }

    public void SetEncounterFailed(string guild, Guid runId, int area)
    {
        if (area is < 0 or > 255) throw new InvalidDataException("Invalid region section ID.");
        store.Execute(tx =>
        {
            var run = tx.Run(runId);
            if (run.GuildId != guild) throw new UnauthorizedAccessException("Wrong guild.");
            var encounter = run.Encounters.SingleOrDefault(e => e.Area == area);
            if (encounter?.GroupId is not null) throw new InvalidOperationException("A completed link cannot be marked as a missed encounter.");
            encounter ??= new Encounter { Area = area };
            if (encounter.Failed) return false;
            this.FailEncounter(tx, run, encounter, $"{GameProfiles.AreaName(run.Edition, area)}: Erstfang als verpasst bestätigt.");
            tx.Save(run);
            return true;
        });
    }

    public void SetDeath(string guild, Guid runId, int area, bool dead)
    {
        store.Execute(tx =>
        {
            var run = tx.Run(runId);
            if (run.GuildId != guild) throw new UnauthorizedAccessException("Wrong guild.");
            var encounter = run.Encounters.SingleOrDefault(e => e.Area == area)
                ?? throw new InvalidOperationException("No encounter found for this area.");
            if (encounter.Dead == dead) return true;
            encounter.Dead = dead;
            if (IsLiveLink(encounter)) run.PendingEnd = null;
            foreach (var member in encounter.Members)
            {
                var pokemon = run.Players.Single(p => p.Id == member.Key).Pokemon.Single(p => p.Id == member.Value);
                SetLinkMemberDeath(pokemon, dead);
            }
            this.Event(tx, run, dead ? "death-confirmed" : "death-undone",
                $"{run.Name}: {encounter.Name} — link death {(dead ? "confirmed" : "undone")} by administrator. Game memory is unchanged.");
            tx.Save(run);
            return true;
        });
    }

    private const string DifferentTrainer = "Ein anderer Trainer ist geladen. Wähle den Spielstand dieses Runs.";

    private static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 64 || name.Any(c => char.IsControl(c) || c is '@' or '`' or '<' or '>'))
            throw new InvalidDataException("Der Name muss 1 bis 64 Zeichen lang sein und darf keine Erwähnungen, Markup- oder Steuerzeichen enthalten.");
    }

    private static string HashToken(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static void RequireRunEdition(AutomationRun run, GameProfile profile)
    {
        if (GameProfiles.ForEdition(run.Edition) != profile)
            throw new InvalidDataException("This game does not match the run edition.");
    }

    private ObservationResult OutOfSync(AutomationStore.StoreTransaction tx, AutomationRun run, AutomationPlayer player, string reason)
    {
        player.Connection = "OutOfSync";
        player.Diagnostic = reason;
        tx.Save(run);
        return new ObservationResult(false, "OutOfSync", reason, player.Sequence + 1);
    }

    private void RecordWildResults(AutomationStore.StoreTransaction tx, AutomationRun run, AutomationPlayer player, GameSnapshot snapshot, long previousFrame)
    {
        long floor = player.RunStartEpoch == snapshot.Epoch ? player.RunStartFrame : -1;
        foreach (var battle in (snapshot.WildBattles ?? []).OrderBy(result => result.Ended))
        {
            if (battle.Ended <= previousFrame || battle.Started <= floor) continue;
            // Older bridges expose transient combatants. Only a verified enemy-party result can forfeit a location.
            if (battle.Outcome != 7 && !battle.OpponentVerified) continue;
            var live = player.LastSnapshot?.Battle;
            int? species = battle.Species ?? (live?.Key == $"{snapshot.Epoch}:{battle.Started}"
                ? live.EncounterSpecies ?? live.Combatants.FirstOrDefault(mon => (mon.Position & 1) != 0)?.Species : null);
            if (species is int foe && EncounterCatchChecks.FamilyProblem(CatchCheckRules.Check(run, foe, Guid.Empty)) is not null) continue;
            if (!player.FirstWildAreas.Add(battle.Area) || battle.Outcome == 7) continue;

            var encounter = run.Encounters.SingleOrDefault(link => link.Area == battle.Area);
            if (encounter is { Failed: true } or { Dead: true } or { GroupId: not null } ||
                encounter?.Members.ContainsKey(player.Id) == true) continue;
            encounter ??= new Encounter { Area = battle.Area };
            this.FailEncounter(tx, run, encounter, $"{player.Name}: Erstfang in {GameProfiles.AreaName(run.Edition, battle.Area)} verpasst (Gegner: {RubyNames.Pokemon(species!.Value)}).",
                player, battle);
        }
    }

    private void FailEncounter(AutomationStore.StoreTransaction tx, AutomationRun run, Encounter encounter, string description,
        AutomationPlayer? player = null, WildBattleResult? battle = null)
    {
        if (!run.Encounters.Contains(encounter)) run.Encounters.Add(encounter);
        encounter.Failed = encounter.Dead = true;
        foreach (var member in encounter.Members)
        {
            var pokemon = run.Players.Single(p => p.Id == member.Key).Pokemon.Single(p => p.Id == member.Value);
            pokemon.Dead = true;
            pokemon.PendingDeath = null;
            pokemon.FaintBattle = null;
        }
        this.Event(tx, run, "encounter-failed", description, player: player, area: encounter.Area,
            details: new EventDetails(Members: DescribeLink(run, encounter).ToArray(), WildEncounter: battle));
    }

    private void Catch(AutomationStore.StoreTransaction tx, AutomationRun run, AutomationPlayer player, TrackedPokemon pokemon,
        GameSnapshot snapshot, GameSnapshot previous)
    {
        int area = pokemon.State.MetArea;
        var encounter = run.Encounters.SingleOrDefault(e => e.Area == area);
        string place = GameProfiles.AreaName(run.Edition, area);
        int speciesId = pokemon.State.Species;
        string species = RubyNames.Pokemon(speciesId);
        bool areaAvailable = encounter is null || !encounter.Failed && !encounter.Dead && !encounter.Members.ContainsKey(player.Id);
        var check = CatchCheckRules.Check(run, speciesId, pokemon.Id);
        var details = new EventDetails(new EventPokemon(player.Name, speciesId, pokemon.State.IsShiny),
            CatchCheck: check, AreaAvailable: areaAvailable);
        bool observedWildCatch = (snapshot.WildBattles ?? []).Any(battle => battle.Area == area && battle.Outcome == 7 &&
            battle.Ended > previous.Frame && battle.Species == speciesId) ||
            (snapshot.Area == area && IsWildOpponent(snapshot.Battle, speciesId)) ||
            (previous.Area == area && IsWildOpponent(previous.Battle, speciesId));
        string? rejection = !areaAvailable ? "Das Gebiet war bereits vergeben."
            : observedWildCatch ? EncounterCatchChecks.FamilyProblem(check) : null;
        if (rejection is not null)
        {
            this.Event(tx, run, "extra-catch", $"{player.Name}: {species} in {place} gefangen. {rejection}",
                player: player, area: area, snapshot: snapshot, details: details);
            return;
        }

        encounter ??= new Encounter { Area = area, MapGroup = snapshot.MapGroup, MapNumber = snapshot.MapNumber };
        if (!run.Encounters.Contains(encounter)) run.Encounters.Add(encounter);
        encounter.Members[player.Id] = pokemon.Id;
        this.Event(tx, run, "caught", $"{player.Name}: {species} in {place} gefangen ({encounter.Members.Count}/{run.Players.Count}).",
            player: player, area: area, snapshot: snapshot, details: details);
        this.CompleteLink(tx, run, encounter);
    }

    private static bool IsWildOpponent(BattleStatus? battle, int species) =>
        battle is { CatchEncounter: true } && (battle.EncounterSpecies is int original ? original == species :
            battle.Combatants.Any(mon => (mon.Position & 1) != 0 && mon.Species == species));

    private static bool IsLiveLink(Encounter link) => link.GroupId.HasValue && !link.Dead && !link.Failed;

    private static Encounter InsertStarterLink(AutomationRun run)
    {
        var starter = new Encounter { Area = Encounter.StarterArea };
        run.Encounters.Insert(0, starter);
        return starter;
    }

    private void RecordStarter(AutomationStore.StoreTransaction tx, AutomationRun run, AutomationPlayer player, TrackedPokemon pokemon)
    {
        var starter = run.Encounters.SingleOrDefault(link => link.Area == Encounter.StarterArea) ?? InsertStarterLink(run);
        starter.Members.Add(player.Id, pokemon.Id);
        pokemon.Dead = starter.Dead;
        if (run.Phase == RunPhase.Active) this.CompleteLink(tx, run, starter);
    }

    private void CompleteLink(AutomationStore.StoreTransaction tx, AutomationRun run, Encounter encounter)
    {
        if (encounter.GroupId is not null || encounter.Members.Count != run.Players.Count) return;
        encounter.GroupId = Guid.NewGuid();
        if (IsLiveLink(encounter)) run.PendingEnd = null;
        var members = DescribeLink(run, encounter).ToArray();
        string memberList = string.Join(" · ", members.Select(m => $"{m.Player}: {RubyNames.Pokemon(m.Species)}"));
        this.Event(tx, run, "linked", $"{encounter.DisplayName(run.Edition)} · {memberList}.", area: encounter.Area,
            details: new EventDetails(Members: members));
    }

    private void ObserveFaint(AutomationStore.StoreTransaction tx, AutomationRun run, AutomationPlayer player,
        TrackedPokemon tracked, GameSnapshot snapshot, GameSnapshot? previous, bool import)
    {
        var state = tracked.State;
        var trace = run.DeathRule == DeathRule.ConfirmFaint && state.Container == Placement.Party
            ? snapshot.Faints?.FirstOrDefault(f => f.PartySlot == state.Slot) : null;
        if (trace is not null && (snapshot.Battle?.HideOpponent == true ||
            snapshot.Battle is null && previous?.Battle?.HideOpponent == true ||
            tracked.PendingDeath?.Battle?.OpponentHidden == true || tracked.FaintBattle?.OpponentHidden == true && state.Hp == 0))
            trace = trace with { OpponentHidden = true };
        if (state.Hp > 0 && trace is null) tracked.FaintDismissed = false;
        if (tracked.Dead) return;
        if (tracked.PendingDeath is { } pending)
        {
            if (trace is not null && (pending.Battle is null || (pending.Battle.Move is null && trace.Move is not null) ||
                (trace.FinishingBlow && !pending.Battle.FinishingBlow)))
                tracked.PendingDeath = pending with { Battle = trace };
            return;
        }
        if (import || run.DeathRule == DeathRule.Disabled ||
            (state.Hp != 0 && !(snapshot.InBattle && trace is not null)) || state.IsEgg || tracked.FaintDismissed)
        {
            tracked.ZeroHpSamples = 0;
            tracked.FaintBattle = null;
            return;
        }
        if (trace is not null) tracked.FaintBattle = trace;
        if (run.DeathRule == DeathRule.ConfirmFaint)
        {
            bool previouslyHealthy = previous?.Pokemon.Any(p => p.Identity == state.Identity && p.Hp > 0) == true;
            if (snapshot.InBattle && (trace is not null || previouslyHealthy))
            {
                tracked.PendingDeath = new PendingDeath(tracked.Id, state.Species, tracked.FaintBattle, Guid.NewGuid(), this.clock.GetUtcNow());
                return;
            }
            if (snapshot.InBattle) return;
            if (previouslyHealthy || previous?.InBattle == true || tracked.FaintBattle is not null || tracked.ZeroHpSamples > 0)
            {
                if (++tracked.ZeroHpSamples >= 2)
                    tracked.PendingDeath = new PendingDeath(tracked.Id, state.Species, tracked.FaintBattle, Guid.NewGuid(), this.clock.GetUtcNow());
            }
            return;
        }
        if (!snapshot.InBattle && ++tracked.ZeroHpSamples >= 2) this.MarkDeath(tx, run, player, tracked);
        else if (snapshot.InBattle) tracked.ZeroHpSamples = 0;
    }

    private void MarkDeath(AutomationStore.StoreTransaction tx, AutomationRun run, AutomationPlayer player,
        TrackedPokemon pokemon, string? reason = null, BattleTrace? battle = null, DateTimeOffset? at = null)
    {
        pokemon.Dead = true;
        var links = run.Encounters.Where(e => e.Members.GetValueOrDefault(player.Id) == pokemon.Id).ToArray();
        foreach (var encounter in links)
        {
            encounter.Dead = true;
            foreach (var member in encounter.Members)
            {
                var linked = run.Players.Single(p => p.Id == member.Key).Pokemon.Single(p => p.Id == member.Value);
                linked.Dead = true;
                linked.PendingDeath = null;
            }
        }
        if (battle is { OpponentHidden: true })
            battle = battle with { OpponentSpecies = null, Move = null, FinishingBlow = false };
        string detail = string.Join(" · ", new[] { reason, battle?.Trainer,
            battle?.OpponentSpecies is int species ? RubyNames.Pokemon(species) : null, RubyNames.Move(battle?.Move) }
            .Where(v => !string.IsNullOrEmpty(v)));
        var affected = links.SelectMany(link => DescribeLink(run, link, player.Id)).Distinct().ToArray();
        this.Event(tx, run, "death", $"{player.Name}: {RubyNames.Pokemon(pokemon.State.Species)} ist gestorben." +
            (detail.Length > 0 ? " " + detail : ""), player: player, area: links.FirstOrDefault()?.Area ?? pokemon.State.MetArea,
            details: new EventDetails(new EventPokemon(player.Name, pokemon.State.Species, pokemon.State.IsShiny),
                Members: affected, Battle: battle, Reason: reason, HasLink: links.Length > 0), at: at);
    }

    private bool QueueRunEnd(AutomationStore.StoreTransaction tx, AutomationRun run)
    {
        if (run.Phase != RunPhase.Active || run.PendingEnd is not null || run.Encounters.Any(IsLiveLink)) return false;

        var deaths = run.History.AsEnumerable().Reverse()
            .TakeWhile(item => item.Kind is not ("run-end-pending" or "linked" or "death-undone" or "links-corrected"))
            .Where(item => item.Kind == "death" && item.PlayerId.HasValue).ToArray();
        var lastLinkDeath = deaths.FirstOrDefault(item => item.Details?.HasLink == true &&
            run.Encounters.Any(link => link.Area == item.Area && !link.Failed && link.Dead && link.GroupId.HasValue));
        var lastPokemonDeath = lastLinkDeath ?? deaths.FirstOrDefault(item => run.Players.Any(player => player.Id == item.PlayerId &&
            player.Pokemon.Any(pokemon => pokemon.Dead) &&
            !player.Pokemon.Any(pokemon => pokemon.Present && !pokemon.Dead && !pokemon.State.IsEgg)));
        if (lastPokemonDeath?.PlayerId is not Guid playerId) return false;

        run.PendingEnd = new PendingRunEnd(Guid.NewGuid(), playerId);
        this.Event(tx, run, "run-end-pending", "Run-Ende erkannt. Ein Mitspieler kann den Grund eintragen.",
            notify: false, player: run.Players.Single(player => player.Id == playerId));
        return true;
    }

    private static IEnumerable<EventPokemon> DescribeLink(AutomationRun run, Encounter link, Guid? except = null)
    {
        foreach (var player in run.Players.Where(p => p.Id != except && link.Members.ContainsKey(p.Id)))
        {
            var state = player.Pokemon.Single(m => m.Id == link.Members[player.Id]).State;
            yield return new EventPokemon(player.Name, state.Species, state.IsShiny);
        }
    }

    private void Event(AutomationStore.StoreTransaction tx, AutomationRun run, string kind, string message, bool notify = true,
        AutomationPlayer? player = null, int? area = null, GameSnapshot? snapshot = null, EventDetails? details = null,
        DateTimeOffset? at = null)
    {
        var where = snapshot?.Area == area ? snapshot : null;
        var item = new AutomationEvent(Guid.NewGuid(), at ?? this.clock.GetUtcNow(), kind, message, player?.Id, area,
            where?.MapGroup, where?.MapNumber, where?.Position, details);
        run.History.Add(item);
        if (kind is "caught" or "extra-catch" or "death") tx.RecordReplayEvent(run.Id, item);
        else if (RunTimelineEvent.Classify(kind).HasValue) tx.RecordTimelineEvent(run.Id, item);
        if (run.History.Count > 200) run.History.RemoveAt(0);
        if (notify && run.ChannelId != 0) tx.Notify(run, item);
    }

    [GeneratedRegex("^[0-9A-Fa-f]{64}$")]
    private static partial Regex HexToken();


    private sealed class LiveSession(Guid id, Guid runId, DateTimeOffset lastSeen)
    {
        public Guid Id { get; } = id;
        public Guid RunId { get; } = runId;
        public bool Ready { get; set; }
        public bool? BridgeAvailable { get; set; }
        public DateTimeOffset LastSeen { get; set; } = lastSeen;
    }
}

#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.SpecialDungeons;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Rebuilds a persisted Mist Lopes static room after a server-process restart.
/// The frozen MAP actor record is treated as the authority; current PVF content
/// must reproduce it exactly before a transient quest room is created.
/// </summary>
internal static class Cn110MistStaticRestartRecoveryR60
{
    internal sealed record Route(QuestAdventureProfile Profile, int Room);

    internal static Route Select(
        PvfModernRaidCatalog.Entry rule,
        ModernRaidRun.MistStaticBattle saved,
        Func<PvfModernRaidCatalog.Entry, int, QuestAdventureProfile> scene)
    {
        if (rule.Id != 11 || saved.Type != "lopes" || saved.Dungeon <= 0 ||
            saved.Actors is not { Length: 1 } || saved.Actors[0].Room != 0)
            throw new InvalidDataException("Mist restart checkpoint is not a Lopes static room");

        QuestAdventureProfile source = scene(rule, saved.Dungeon);
        var matches = new List<QuestAdventureProfile>();
        foreach (byte difficulty in source.EntryDifficulties.Distinct())
        {
            QuestAdventureProfile candidate;
            ModernRaidRun.MistStaticActor[] actors;
            try
            {
                candidate = PvfMistRaidAdventure.LopesWireProfile(rule, source.SelectDifficulty(difficulty));
                actors = PvfMistRaidAdventure.LopesStatics(rule, candidate);
            }
            catch (InvalidDataException)
            {
                continue;
            }

            if (SameActors(saved.Actors, actors))
                matches.Add(candidate);
        }

        if (matches.Count != 1)
            throw new InvalidDataException($"Mist Lopes checkpoint matched {matches.Count} current PVF variants");
        return new Route(matches[0], saved.Actors[0].Room);
    }

    private static bool SameActors(
        IReadOnlyList<ModernRaidRun.MistStaticActor> left,
        IReadOnlyList<ModernRaidRun.MistStaticActor> right) =>
        left.Count == right.Count && left.Zip(right).All(pair =>
            pair.First.Room == pair.Second.Room &&
            pair.First.Map == pair.Second.Map &&
            pair.First.Record.AsSpan().SequenceEqual(pair.Second.Record));
}

public sealed partial class Cn115RaidPreparation
{
    private async Task RecoverMistStaticRoomsAfterRestart(
        ModernRaidRun run,
        Cn115RaidDirectory.Snapshot snapshot,
        CancellationToken ct)
    {
        if (adventure == null || mistScene == null || run.RaidId != 11 ||
            run.State != ModernRaidRun.RunState.Fighting)
            return;

        string id = run.Id.ToString("N");
        foreach (ModernRaidRun.MistStaticBattle saved in run.MistStaticBattles.OrderBy(b => b.Dungeon))
        {
            ModernRaidRun.Member[] owned = run.ActiveMembers
                .Where(member => run.OwnsMistDungeon(member.Character, saved.Dungeon))
                .OrderBy(member => member.Seat)
                .ToArray();
            byte[] parties = owned.Select(member => member.Party).Distinct().ToArray();
            if (owned.Length == 0 || parties.Length != 1 || parties[0] == 0)
                continue;

            byte party = parties[0];
            if (rooms.Keys.Any(key => key.Run == id && key.Party == party))
                continue;

            Cn115RaidDirectory.Member[] group = snapshot.Members
                .Where(directory => owned.Any(member =>
                    member.Account == directory.Account && member.Character == directory.Character))
                .Where(Current)
                .Where(directory => run.Owns(
                    directory.Account,
                    directory.Character,
                    directory.Connection!.ConnectionId))
                .OrderBy(directory => directory.Seat)
                .ToArray();

            if (group.Length != owned.Length || group.Any(member => member.Party != party) ||
                group.Any(member => member.Connection!.QuestAdventure != null) ||
                !group.Select(member => (member.Account, member.Character)).ToHashSet()
                    .SetEquals(owned.Select(member => (member.Account, member.Character))))
                continue;

            Cn110MistStaticRestartRecoveryR60.Route route;
            try
            {
                route = Cn110MistStaticRestartRecoveryR60.Select(catalog[11], saved, mistScene);
            }
            catch (InvalidDataException ex)
            {
                log.Write(ProtocolLogLevel.Warn, "MIST", $"Party {party} Lopes restart recovery retained: {ex.Message}");
                continue;
            }

            RaidBattle battle = adventure.PrepareRaid(
                group,
                route.Profile,
                id,
                party,
                Math.Max(run.MistLastActor + 1, checked((int)run.Members.Max(member => member.Character) + 1)),
                preserveSeats: true);
            battle.ReturnSerial = run.Parties.Single(state => state.Party == party).ReturnSerial;
            rooms[(id, party, saved.Dungeon)] = battle;
            Cn115QuestAdventure.BindRaid(battle, route.Room, Array.Empty<byte>());
            log.Write(ProtocolLogLevel.Info, "MIST", $"Recovered Lopes room dungeon={saved.Dungeon} party={party} generation={saved.Generation}");

            foreach (RaidBattle.Participant participant in battle.Members)
            {
                try
                {
                    await adventure.EnterMistRaidAsync(participant, ct);
                }
                catch (IOException ex)
                {
                    log.Write(ProtocolLogLevel.Warn, "MIST", "Recovered Lopes room retained: " + ex.Message, participant.Connection.ConnectionId);
                }
                catch (OperationCanceledException ex) when (!ct.IsCancellationRequested && participant.Connection.Disconnected.IsCancellationRequested)
                {
                    log.Write(ProtocolLogLevel.Warn, "MIST", "Recovered Lopes room retained after disconnect: " + ex.Message, participant.Connection.ConnectionId);
                }
            }
        }
    }
}

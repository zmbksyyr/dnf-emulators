#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.SpecialDungeons;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Reconstructs the transient Inae battle room from the durable visit checkpoint
/// after a server-process restart.  The saved location and map must still match
/// exactly one authored room in the current PVF; no fallback room is invented.
/// </summary>
public sealed partial class Cn115RaidPreparation
{
    private async Task RecoverInaeBattleRoomAfterRestart(
        GameConnectionState connection,
        ModernRaidRun run,
        Cn115RaidDirectory.Snapshot snapshot,
        CancellationToken ct)
    {
        if (adventure == null || inaeScene == null || !run.IsInae ||
            run.State != ModernRaidRun.RunState.Fighting || connection.QuestAdventure != null ||
            connection.Session.AccountId is not long account ||
            connection.Session.SelectedCharacterId is not long character ||
            !run.Owns(account, character, connection.ConnectionId) ||
            !run.InaeVisits.TryGetValue(character, out ModernRaidRun.InaeVisit? visit))
            return;

        PvfModernRaidCatalog.Location? saved = run.InaeLocation(visit.Location);
        if (saved == null || !run.RuntimePhase.DungeonStates.TryGetValue(saved.DungeonIndex, out string? dungeonState) ||
            dungeonState != "open")
            return;

        string id = run.Id.ToString("N");
        int dungeon = saved.DungeonIndex;
        (string Run, byte Party, int Dungeon) key = (id, 1, dungeon);

        RaidBattle battle;
        if (!rooms.TryGetValue(key, out battle!))
        {
            Cn115RaidDirectory.Member? directory = snapshot.Members.SingleOrDefault(member =>
                member.Account == account && member.Character == character && member.Connection == connection);
            if (directory == null)
                return;

            QuestAdventureProfile profile = inaeScene(dungeon);
            Cn110InaeSceneRoutingR57.Route route;
            try
            {
                route = Cn110InaeSceneRoutingR57.Select(run, profile, character);
            }
            catch (InvalidDataException ex)
            {
                log.Write(ProtocolLogLevel.Warn, "INAE", "Restart checkpoint retained: " + ex.Message, connection.ConnectionId);
                return;
            }

            battle = adventure.PrepareRaid(
                new[] { directory with { Party = 1 } },
                profile,
                id,
                1,
                checked((int)run.Members.Max(member => member.Character) + 1),
                preserveSeats: true);
            battle.IndependentRooms = true;
            rooms.Add(key, battle);
            BindRecoveredParticipant(battle.Members.Single(), route);
            PrepareInaeActors(run, battle);
            log.Write(ProtocolLogLevel.Info, "INAE",
                $"Recovered battlefield dungeon={dungeon} location={visit.Location} map={visit.Map}",
                connection.ConnectionId);
        }
        else
        {
            RaidBattle.Participant? existing = battle.Members.SingleOrDefault(participant =>
                participant.Account == account && participant.Character == character);
            if (existing != null)
                return;

            ModernRaidRun.Member member = run.ActiveMembers.Single(candidate =>
                candidate.Account == account && candidate.Character == character &&
                candidate.Connection == connection.ConnectionId);
            Cn110InaeSceneRoutingR57.Route route;
            try
            {
                route = Cn110InaeSceneRoutingR57.Select(run, battle.Profile, character);
            }
            catch (InvalidDataException ex)
            {
                log.Write(ProtocolLogLevel.Warn, "INAE", "Restart checkpoint retained: " + ex.Message,
                    connection.ConnectionId);
                return;
            }
            var state = new QuestAdventureState(battle.Profile)
            {
                RunId = battle.Members[0].State.RunId,
                Raid = battle,
                PartySeat = member.Seat
            };
            var participant = new RaidBattle.Participant(account, character, member.Seat, connection, state);
            battle.Roster.Add(participant);
            BindRecoveredParticipant(participant, route);
            PrepareInaeActors(run, battle);
        }

        RaidBattle.Participant recovered = battle.Members.Single(participant =>
            participant.Account == account && participant.Character == character);
        try
        {
            await adventure.EnterInaeRaidAsync(recovered, true, ct);
        }
        catch (IOException ex)
        {
            log.Write(ProtocolLogLevel.Warn, "INAE", "Recovered battlefield retained: " + ex.Message,
                connection.ConnectionId);
        }
    }

    private static void BindRecoveredParticipant(
        RaidBattle.Participant participant,
        Cn110InaeSceneRoutingR57.Route route)
    {
        if (!route.Restored)
            throw new InvalidDataException("Inae restart recovery requires a saved battlefield visit");

        SetInaeRoom(participant, route.Room, Array.Empty<byte>());
        GameConnectionState connection = participant.Connection;
        connection.QuestAdventure = participant.State;
        connection.QuestDungeonMenu = false;
        connection.PendingQuestContinuation = null;
        connection.PreviousQuestSettlement = null;
    }
}

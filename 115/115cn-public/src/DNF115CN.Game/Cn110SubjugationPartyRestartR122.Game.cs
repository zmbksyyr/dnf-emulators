#nullable enable
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn110Subjugation
{
    public SubjugationPartyRestartR122? RestartR122(
        CharacterRecord player, Cn115DungeonEntry selection) =>
        selection.Quest == 0 && selection.Mode == 0 && !selection.Practice
            ? partyIntents.RestartR122(player.AccountId, player.Id, selection.Dungeon)
            : null;

    public bool SaveRestartR122(CharacterRecord player, QuestAdventureState run)
    {
        if (run.Subjugation?.EntryRoster is not { Length: > 1 } ||
            run.SubjugationParty == null || run.Profile.Id == 0)
            return true;
        byte[]? cards = run.Cards == null
            ? null : JsonSerializer.SerializeToUtf8Bytes(run.Cards);
        SubjugationPartyWorldDeathR122[] deaths = run.SubjugationParty.Deaths
            .OrderBy(p => p.Key.Item1).ThenBy(p => p.Key.Item2)
            .Select(p => new SubjugationPartyWorldDeathR122(
                p.Key.Item1, p.Key.Item2, p.Value.Order().ToArray())).ToArray();
        return partyIntents.SaveWorldR122(player.AccountId, player.Id,
            new(1, run.RunId, run.Profile.Id, run.Room, run.Layer, run.Loaded,
                run.Clear, run.Settled, run.EntryDirection, deaths,
                run.MonsterExperience, run.BossExperience, run.ClearGold,
                run.ClearGoldClaimed, cards));
    }
}

public sealed partial class Cn115QuestAdventure
{
    private sealed class SubjugationRestartGroupR122(
        SubjugationPartyRestartR122 saved,
        Cn110SubjugationPartyCombatR120 battle)
    {
        internal readonly object Gate = new();
        internal SubjugationPartyRestartR122 Saved { get; } = saved;
        internal Cn110SubjugationPartyCombatR120 Battle { get; } = battle;
    }

    private readonly ConcurrentDictionary<string, SubjugationRestartGroupR122>
        SubjugationRestartGroupsR122 = new();

    private void CheckpointSubjugationRestartR122(
        GameConnectionState connection, QuestAdventureState run)
    {
        if (Subjugation == null || run.SubjugationParty == null) return;
        Cn110SubjugationPartyCombatR120.Participant? participant =
            run.SubjugationParty.Roster.SingleOrDefault(p =>
                ReferenceEquals(p.Connection, connection));
        if (participant == null) return;
        CharacterRecord? character = _characters.Find(
            participant.Account, participant.Character);
        if (character != null && !Subjugation.SaveRestartR122(character, run))
            throw new InvalidDataException("Subjugation restart checkpoint changed");
    }

    private async Task<bool> ResumeSubjugationRestartR122Async(
        GameConnectionState connection,
        CharacterRecord character,
        Cn115DungeonEntry selection,
        CancellationToken ct)
    {
        SubjugationPartyRestartR122? saved = Subjugation?.RestartR122(character, selection);
        if (saved == null) return false;

        QuestAdventureProfile? profile = OrdinaryProfiles.SingleOrDefault(p =>
            p.Id == selection.Dungeon && p.Quest == 0 &&
            p.EntryDifficulties.Contains(selection.Difficulty));
        if (profile == null) return false;
        profile = profile.SelectDifficulty(selection.Difficulty);
        SubjugationPartyWorldR122 world = saved.World;
        if (world.Room >= profile.Rooms.Length ||
            world.Layer >= profile.Rooms[world.Room].Layers.Length ||
            world.Deaths.Any(d => d.Room >= profile.Rooms.Length ||
                d.Layer >= profile.Rooms[d.Room].Layers.Length))
            throw new InvalidDataException("Subjugation restart world is outside the current PVF");

        SubjugationPartyRestartMemberR122 owner = saved.Members.Single(m =>
            m.Account == character.AccountId && m.Character == character.Id);
        if (!owner.Active || owner.Departed) return false;

        SubjugationRestartGroupR122 group = SubjugationRestartGroupsR122.GetOrAdd(
            saved.Intent.RunId, _ => CreateSubjugationRestartGroupR122(saved));
        QuestAdventureState run;
        lock (group.Gate)
        {
            if (group.Saved.Intent.AdmissionHash != saved.Intent.AdmissionHash ||
                group.Saved.Revision > saved.Revision ||
                group.Battle.Roster.Any(p => p.Account == character.AccountId ||
                    p.Character == character.Id))
                return false;
            run = new QuestAdventureState(profile)
            {
                RunId = saved.Intent.RunId,
                Subjugation = new(saved.Intent.Content, saved.Intent.Day,
                    saved.Intent.Stage, saved.Intent.StageCount)
                    { EntryRoster = saved.Intent.Roster },
                PartySeat = owner.Seat,
                Room = world.Room,
                Loaded = world.Loaded,
                Clear = world.Clear,
                Settled = saved.Settled,
                EntryDirection = world.EntryDirection,
                MonsterExperience = world.MonsterExperience,
                BossExperience = world.BossExperience,
                ClearGold = world.ClearGold,
                ClearGoldClaimed = world.ClearGoldClaimed,
                Cards = world.Cards == null ? null :
                    JsonSerializer.Deserialize<Cn115OrdinaryCards.Plan>(world.Cards)
            };
            run.Layer = world.Layer;
            group.Battle.Bind(character.AccountId, character.Id, owner.Seat,
                connection, run);
        }

        connection.PendingQuestContinuation = null;
        connection.PreviousQuestSettlement = null;
        connection.QuestContinuationRetryRequested = false;
        connection.ReturnedQuestCinematic = null;
        connection.PendingNpcRangeCallbacks.Clear();
        connection.QuestDungeonMenu = false;
        connection.QuestAdventure = run;
        await Send(connection, 0, 28, Convert.FromHexString(profile.InfoHex), ct);
        await InstallRoom(connection, run, ct,
            layered: run.Layer >= 0 ? (byte)1 : (byte)0, forceFull: true);
        await SendDungeonUserStateAsync(connection, character.Id, ct);
        _log.Write(ProtocolLogLevel.Info, "SUBJUGATION",
            $"Restart-restored run={run.RunId} member={character.Id} room={run.Room} " +
            $"layer={run.Layer} clear={run.Clear} settled={run.Settled}",
            connection.ConnectionId);
        return true;
    }

    private static SubjugationRestartGroupR122 CreateSubjugationRestartGroupR122(
        SubjugationPartyRestartR122 saved)
    {
        var battle = new Cn110SubjugationPartyCombatR120(saved.Intent.RunId);
        foreach (SubjugationPartyWorldDeathR122 death in saved.World.Deaths)
            battle.Deaths[(death.Room, death.Layer)] = death.Actors.ToHashSet();
        battle.Start();
        return new(saved, battle);
    }
}

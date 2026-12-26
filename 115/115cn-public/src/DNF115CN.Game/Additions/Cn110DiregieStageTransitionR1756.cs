#nullable enable
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    /// <summary>
    /// Starts a fresh authored stage while retaining ownership of the same
    /// durable solo-raid lobby.  Unlike EnterMichaelaLobby, this deliberately
    /// replaces an already-cleared state even when the next PVF stage reuses
    /// the same dungeon id.
    /// </summary>
    internal async Task<bool> EnterMichaelaLobbyStageR1756(
        GameConnectionState c, long account, long actor, string id,
        QuestAdventureProfile source, CancellationToken ct)
    {
        var owner = c.Session.ReadIdentity();
        var player = _characters.Find(account,actor);
        if (player == null || player.Level < source.MinimumLevel ||
            owner.Account != account || owner.Character != actor || !c.Session.Owns(owner))
            return false;

        QuestAdventureState? previous = c.QuestAdventure;
        if (previous != null && previous.MichaelaLobbyId != id) return false;
        if (previous == null && !Cn110CharacterBulk.InTown(c) && !c.QuestDungeonMenu) return false;

        QuestAdventureProfile? profile = RemapActors(c,source.SelectDifficulty(0),actor);
        if (profile == null) throw new InvalidDataException("Diregie stage actor IDs exhausted");
        var next = new QuestAdventureState(profile) { MichaelaLobbyId = id };
        c.QuestAdventure = next;
        c.QuestDungeonMenu = false;
        c.PendingQuestContinuation = null;
        c.PreviousQuestSettlement = null;
        c.QuestContinuationRetryRequested = false;
        c.ReturnedQuestCinematic = null;
        c.PendingNpcRangeCallbacks.Clear();

        await EnterDungeonGateAsync(c,player,ct);
        if (!c.Session.Owns(owner) || !ReferenceEquals(c.QuestAdventure,next)) return false;
        await Send(c,0,27,Convert.FromHexString(next.Profile.SelectionHex),ct);
        await SendDungeonUserStateAsync(c,actor,ct);
        await Send(c,0,28,Convert.FromHexString(next.Profile.InfoHex),ct);
        await InstallRoom(c,next,ct);
        await SendDungeonUserStateAsync(c,actor,ct);
        return c.Session.Owns(owner) && ReferenceEquals(c.QuestAdventure,next);
    }
}

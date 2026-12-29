#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

internal sealed class Cn110OrdinaryPartyR175
{
    internal sealed record Participant(
        long Account,
        long Character,
        byte Seat,
        GameConnectionState Connection,
        CharacterRecord Player,
        QuestAdventureState State,
        LogicalSession.IdentityStamp Identity)
    {
        internal bool Current => !Connection.StreamBroken && !Connection.Disconnected.IsCancellationRequested &&
            Connection.Session.Owns(Identity) && ReferenceEquals(Connection.QuestAdventure, State);
    }

    // Only normal, human, shared-room adventures. Story layers and special modes
    // have their own recovery and are not aligned with this rule.
    internal static bool SharesRoom(byte mode, QuestAdventureProfile profile) =>
        mode == 0 && profile.Ordinary && !profile.IsOdyssey && profile.CinematicScene == 0 &&
        !profile.IndividualMapMovement && !profile.IsTrainingRoom && !profile.IsPractice &&
        !profile.IsBoostUpTraining && !profile.IsWeiyang && profile.Tournament == null;

    internal static void FollowRoom(QuestAdventureState target, QuestAdventureState live)
    {
        if (ReferenceEquals(target, live) || target.RunId != live.RunId || target.Settled || target.Clear ||
            (target.Room == live.Room && target.Layer == live.Layer)) return;
        target.Room = live.Room;
        target.Layer = live.Layer;
        target.EntryDirection = live.EntryDirection;
        target.Loaded = false;
    }

    internal static long ReturningLeader(Cn115PartyDirectory.Snapshot? prior, long returning) =>
        prior?.Members.Where(m => m.Current && m.Connection?.QuestAdventure?.RunId == prior.RunId)
            .OrderByDescending(m => m.Character == prior.Leader).ThenBy(m => m.Seat)
            .FirstOrDefault()?.Character ?? returning;

    internal void AlignReturningSeat(QuestAdventureState state, long leader)
    {
        var live = Members.Where(m => m.State != state && m.Current && m.State.RunId == state.RunId)
            .OrderByDescending(m => m.Character == leader).ThenBy(m => m.Seat).FirstOrDefault();
        if (live != null) FollowRoom(state, live.State);
        state.Loaded = false;
    }

    // Null for dedicated paid parties (R184); they use a separate card projection.
    internal byte? OrdinaryMode { get; init; }
    internal object Gate { get; } = new();
    internal List<Participant> Members { get; } = new();
    internal ConcurrentDictionary<(int Room, int Layer, ushort Actor), byte[]> Deaths { get; } = new();
}

public sealed partial class QuestAdventureState
{
    internal Cn110OrdinaryPartyR175? OrdinaryPartyR175 { get; set; }
}

public sealed partial class Cn115PartyDirectory
{
    // C42 is an explicit abandon. A transport disconnect never takes this path.
    internal Snapshot? DetachOrdinaryMember(GameConnectionState c, QuestAdventureState run)
    {
        using (gate.EnterScope())
        {
            Party? p = parties.Values.SingleOrDefault(p => p.RunId == run.RunId);
            if (p == null || p.Options.Mode != 0 || p.Closing || p.Members.Count < 2 ||
                !ReferenceEquals(c.QuestAdventure, run)) return null;
            Member? leaving = p.Members.SingleOrDefault(m => Owns(m, c));
            if (leaving == null) return null;
            p.Members.Remove(leaving);
            Member first = p.Members.OrderByDescending(m => m.Current && m.Connection?.QuestAdventure?.RunId == run.RunId)
                .ThenBy(m => m.Seat).First();
            if (p.Leader == leaving.Character || !p.Members.Any(m => m.Character == p.Leader && m.Current))
                p.Leader = first.Character;
            if (p.RunOwner?.Character == leaving.Character)
                p.RunOwner = new SavedMember(first.Account, first.Character, first.Seat);
            return p.Capture();
        }
    }

    internal bool TryStartOrdinaryR175(
        GameConnectionState leader,
        Snapshot expected,
        string runId,
        Func<bool> start)
    {
        using (gate.EnterScope())
        {
            if (!parties.TryGetValue(expected.Id, out Party? party) || party.Closing || party.RunId != null ||
                party.Leader != leader.Session.SelectedCharacterId || party.Leader != expected.Leader ||
                party.Server != leader.Cn115ServerNo || party.Channel != leader.Cn115ChannelNo ||
                (party.Options.Mode != expected.Options.Mode || (party.Options.Mode != 0 && party.Options.Mode != 32)) || !party.Capture().Members.SequenceEqual(expected.Members) ||
                !start()) return false;
            party.RunId = runId;
            party.RunOwner = expected.Members.OrderBy(member => member.Seat)
                .Select(member => new SavedMember(member.Account, member.Character, member.Seat)).First();
            party.Invitations.Clear();
            return true;
        }
    }
}

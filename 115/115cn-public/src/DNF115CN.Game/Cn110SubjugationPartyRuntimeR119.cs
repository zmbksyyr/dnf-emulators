using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Sessions;

namespace DNF115CN.Game.Protocol;

internal static class Cn110SubjugationPartyRuntimeR119
{
    internal sealed record Member(long Account, long Character, GameConnectionState Connection,
        QuestAdventureState State);

    // Reuses the already-evidenced ordinary N28/N29/N3 entry chain.  It does
    // not claim an Anton/Luke-specific battle opcode or world state machine.
    internal static Member[] Bind(GameConnectionState leader, QuestAdventureState leaderState,
        Cn110Subjugation.Prepared? prepared)
    {
        if (prepared == null) return [];
        Cn115PartyDirectory.Snapshot? party = prepared.Party;
        if (party is not { Members.Length: > 1 }) return [];
        if (prepared.Progress.EntryRoster is not { Length: > 1 } frozen ||
            !frozen.Select(s => (s.Account, s.Character)).ToHashSet()
                .SetEquals(party.Members.Select(m => (m.Account, m.Character))))
            throw new InvalidDataException("Subjugation runtime roster changed");

        var members = new List<Member>(party.Members.Length - 1);
        var battle = new Cn110SubjugationPartyCombatR120(leaderState.RunId);
        int nextActor = party.Members.Max(m => m.Connection?.NextOrdinaryMonster ?? 0);
        foreach (Cn115PartyDirectory.Member member in party.Members.OrderBy(m => m.Seat))
        {
            GameConnectionState? connection = member.Connection;
            if (connection == null || connection.StreamBroken ||
                connection.Disconnected.IsCancellationRequested)
                continue; // payment is durable; do not roll back another member's entry
            connection.NextOrdinaryMonster = nextActor;
            if (ReferenceEquals(connection, leader))
            {
                leaderState.PartySeat = member.Seat;
                battle.Bind(member.Account, member.Character, member.Seat, connection, leaderState);
                continue;
            }
            if (connection.QuestAdventure != null || connection.Session.State != SessionState.CharacterSelected ||
                connection.Session.AccountId != member.Account ||
                connection.Session.SelectedCharacterId != member.Character)
                continue;
            var state = new QuestAdventureState(leaderState.Profile)
            {
                RunId = leaderState.RunId,
                Subjugation = prepared.Progress,
                PartySeat = member.Seat
            };
            connection.QuestAdventure = state;
            connection.QuestDungeonMenu = false;
            connection.PendingQuestContinuation = null;
            connection.PreviousQuestSettlement = null;
            connection.QuestContinuationRetryRequested = false;
            connection.ReturnedQuestCinematic = null;
            battle.Bind(member.Account, member.Character, member.Seat, connection, state);
            members.Add(new(member.Account, member.Character, connection, state));
        }
        return members.ToArray();
    }
}

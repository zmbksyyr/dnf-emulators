#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Sessions;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed record Cn110RaidLobbyMemberR171(
    long Account, long Character, byte Seat, byte Party, byte PreySlot,
    long RecoveryUntilUnixMilliseconds);

public sealed record Cn110RaidLobbyR171(
    Guid Lobby, uint Key, byte Server, byte Channel, long Leader,
    int MemberLimit, int PartyLimit, int PartyMemberLimit, bool Prey,
    RaidCommandCn115.CreateRequest Options, Cn110RaidLobbyMemberR171[] Members,
    long Revision, byte NativeState, sbyte NativePhase, string? RunId);

public sealed partial class Cn115RaidDirectory
{
    internal Action<uint, Snapshot?>? DurableMutationR171 { get; set; }

    internal Cn110RaidLobbyR171 DurableLobbyR171(Snapshot snapshot) => new(
        snapshot.LobbyR171, snapshot.Key, snapshot.Server, snapshot.Channel, snapshot.Leader,
        snapshot.Limits.Members, snapshot.Limits.Parties, snapshot.Limits.PartyMembers,
        snapshot.Limits.Prey, snapshot.Options,
        snapshot.Members.Select(member => new Cn110RaidLobbyMemberR171(
            member.Account, member.Character, member.Seat, member.Party, member.PreySlot,
            member.RecoveryUntil?.ToUnixTimeMilliseconds() ?? 0)).ToArray(),
        snapshot.Revision, snapshot.NativeState, snapshot.NativePhase, snapshot.RunId);

    internal Snapshot? RestoreLobbyR171(Cn110RaidLobbyR171 saved, GameConnectionState connection,
        DateTimeOffset now, TimeSpan reconnectWindow)
    {
        Identity(connection, out long account, out long character);
        if (saved.Lobby == Guid.Empty || saved.Key == 0 || saved.RunId is not null ||
            !SameEntry(saved.Server, saved.Channel, connection.Cn115ServerNo, connection.Cn115ChannelNo) ||
            saved.MemberLimit is < 1 or > 64 || saved.PartyLimit is < 1 or > 64 ||
            saved.PartyMemberLimit is < 1 or > 64 || saved.Options.NativeOptions.Length != 6 ||
            saved.NativeState > 1 || saved.NativePhase != -1 ||
            saved.Members.Length is < 1 or > 64 ||
            !saved.Members.Any(member => member.Account == account && member.Character == character) ||
            !saved.Members.Any(member => member.Character == saved.Leader) ||
            saved.Members.Select(member => member.Account).Distinct().Count() != saved.Members.Length ||
            saved.Members.Select(member => member.Character).Distinct().Count() != saved.Members.Length)
            return null;

        using (gate.EnterScope())
        {
            if (!groups.TryGetValue(saved.Key, out Group? group))
            {
                if (groups.Values.Any(existing => existing.LobbyR171 == saved.Lobby ||
                    existing.Members.Any(member => saved.Members.Any(candidate =>
                        candidate.Account == member.Account || candidate.Character == member.Character))))
                    return null;
                var limits = new Limits(saved.MemberLimit, saved.PartyLimit, saved.PartyMemberLimit)
                    { Prey = saved.Prey };
                group = new Group(saved.Key, saved.Server, saved.Channel, saved.Leader, limits, saved.Options)
                {
                    LobbyR171 = saved.Lobby,
                    Revision = saved.Revision,
                    NativeState = saved.NativeState,
                    NativePhase = saved.NativePhase
                };
                foreach (Cn110RaidLobbyMemberR171 member in saved.Members.OrderBy(member => member.Seat))
                {
                    if (member.Seat >= saved.MemberLimit || member.Party > saved.PartyLimit)
                        return null;
                    group.Members.Add(new Member(member.Account, member.Character, member.Seat, member.Party, null)
                    {
                        PreySlot = member.PreySlot,
                        RecoveryUntil = now + reconnectWindow
                    });
                }
                groups.Add(group.Key, group);
            }
            else if (group.LobbyR171 != saved.Lobby || group.RunId is not null)
            {
                return null;
            }

            int index = group.Members.FindIndex(member =>
                member.Account == account && member.Character == character);
            if (index < 0) return null;
            Member current = group.Members[index];
            if (current.Current && current.Connection != connection) return null;
            group.Members[index] = current with
            {
                Connection = connection,
                Stamp = connection.Session.ReadIdentity(),
                RecoveryUntil = null
            };
            group.Revision++;
            Snapshot snapshot = group.Capture();
            DurableMutationR171?.Invoke(group.Key, snapshot);
            return snapshot;
        }
    }

    private bool PruneRecruitmentR171(Group group, DateTimeOffset now)
    {
        bool changed = false;
        for (int i = group.Members.Count - 1; i >= 0; i--)
        {
            Member member = group.Members[i];
            bool unavailable = !Owns(member, member.Connection) || member.Connection is null ||
                !SameEntry(group.Server, group.Channel, member.Connection.Cn115ServerNo, member.Connection.Cn115ChannelNo);
            if (!unavailable) continue;
            if (member.RecoveryUntil.HasValue && now < member.RecoveryUntil.Value) continue;
            group.Members.RemoveAt(i);
            changed = true;
        }
        return changed;
    }
}

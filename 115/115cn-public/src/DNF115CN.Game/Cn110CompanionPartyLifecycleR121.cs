using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Sessions;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115PartyDirectory
{
    private sealed record CompanionOwnerR121(ushort Party, long Account, long Owner);
    private readonly Dictionary<long, CompanionOwnerR121> companionOwnersR121 = new();

    internal void ReserveCompanionIds(ISet<long> occupied)
    {
        using (gate.EnterScope()) occupied.UnionWith(companionOwnersR121.Keys);
    }

    internal Snapshot AttachCompanionR121(GameConnectionState leader, long guestAccount, long guestCharacter,
        PartyCn115.CreateRequest ordinaryOptions, TownBotLoadout? townBot = null)
    {
        using (gate.EnterScope())
        {
            RequireIdentity(leader, out long account, out long owner);
            if (townBot != null && (townBot.Character.Id != guestCharacter || townBot.Character.AccountId != account))
                throw new InvalidDataException("Mismatched town companion");
            if (account != guestAccount || owner == guestCharacter || guestCharacter <= 0 || ordinaryOptions.Mode != 0)
                throw new InvalidDataException("Companion must be another character on the leader account");

            Party? party = parties.Values.SingleOrDefault(p => p.Members.Any(m => Owns(m, leader)));
            if (companionOwnersR121.TryGetValue(guestCharacter, out var existing))
            {
                if (party != null && existing.Party == party.Id && existing.Account == account && existing.Owner == owner)
                    return party.Capture();
                if (party == null && existing.Account == account && existing.Owner == owner)
                {
                    if (!parties.TryGetValue(existing.Party, out var staleParty))
                    {
                        companionOwnersR121.Remove(guestCharacter);
                    }
                    else if (staleParty.RunId == null && staleParty.Leader == owner &&
                             staleParty.Members.All(m => m.Character == owner || m.Connection == null))
                    {
                        // Channel-switch / reconnect race: same owner's previous-channel companion-only party
                        // is still in the directory. Retire it cleanly before attaching on the new channel.
                        RemoveCompanionsR121(staleParty);
                        parties.Remove(staleParty.Id);
                    }
                    else
                    {
                        throw new InvalidDataException("Companion belongs to another roster");
                    }
                }
                else
                {
                    throw new InvalidDataException("Companion belongs to another roster");
                }
            }
            if (parties.Values.Any(p => p.Members.Any(m => m.Character == guestCharacter)))
                throw new InvalidDataException("Companion character is already occupied");

            if (party == null)
            {
                party = new Party(Allocate(), leader.Cn115ServerNo, leader.Cn115ChannelNo, owner, ordinaryOptions);
                party.Members.Add(new Member(account, owner, 0, leader));
                parties.Add(party.Id, party);
            }
            else
            {
                RequireLeader(party, leader);
                if (party.Closing || party.RunId != null || party.Options.Mode != 0 ||
                    party.Server != leader.Cn115ServerNo || party.Channel != leader.Cn115ChannelNo)
                    throw new InvalidDataException("Companion requires an ordinary town recruitment");
                if (party.Members.Any(m => m.Account != account))
                    throw new InvalidDataException("Companion cannot be attached to an incompatible party");
            }
            if (party.Members.Count >= party.Options.Capacity)
                throw new InvalidDataException("Party has no companion seat");
            byte seat = checked((byte)Enumerable.Range(0, party.Options.Capacity)
                .First(i => party.Members.All(m => m.Seat != i)));
            party.Members.Add(new Member(account, guestCharacter, seat, null) { TownBot = townBot });
            companionOwnersR121.Add(guestCharacter, new(party.Id, account, owner));
            return party.Capture();
        }
    }

    private bool IsCompanionR121(Party party, Member member)
        => member.Connection == null && companionOwnersR121.TryGetValue(member.Character, out var owner) &&
           owner.Party == party.Id && owner.Account == member.Account &&
           party.Members.Any(m => m.Character == owner.Owner && Owns(m, m.Connection));

    private void RemoveCompanionsR121(Party party)
    {
        foreach (var member in party.Members.Where(m => companionOwnersR121.TryGetValue(m.Character, out var o) &&
                     o.Party == party.Id).ToArray())
        {
            party.Members.Remove(member);
            companionOwnersR121.Remove(member.Character);
        }
    }

    public static bool IsCompanionOnlyParty(Snapshot? party)
    {
        if (party == null || party.RunId != null || party.Options.Mode != 0)
            return false;
        Member? soleHuman = null;
        bool hasOffline = false;
        foreach (Member m in party.Members)
        {
            if (m.Connection != null)
            {
                if (soleHuman != null) return false;
                soleHuman = m;
            }
            else
            {
                hasOffline = true;
            }
        }
        if (soleHuman == null || !hasOffline)
            return false;
        return party.Members.All(m => m.Connection != null || m.Account == soleHuman.Account);
    }

    public static int HumanMemberCount(Snapshot? party)
        => party == null ? 1 : Math.Max(1, party.Members.Count(m => m.Connection != null));

    public static long[] GetCompanionCharacterIds(Snapshot? party)
        => party == null
            ? Array.Empty<long>()
            : party.Members
                .Where(m => m.Connection == null)
                .OrderBy(m => m.Seat)
                .Select(m => m.Character)
                .ToArray();

    internal bool KickCompanionBySeatR121(
        GameConnectionState leader,
        byte seat,
        out long removedCharacter,
        out Snapshot? before,
        out Snapshot? remaining)
    {
        removedCharacter = 0;
        before = null;
        remaining = null;
        using (gate.EnterScope())
        {
            if (!Identity(leader, out long account, out long owner))
            {
                return false;
            }
            Party? party = parties.Values.SingleOrDefault(p => !p.Closing && p.RunId == null && p.Options.Mode == 0
                && p.Leader == owner && p.Members.Any(m => Owns(m, leader)));
            if (party == null)
            {
                return false;
            }
            Member? target = party.Members.FirstOrDefault(m => m.Seat == seat);
            if (target == null || target.Character == owner || !IsCompanionR121(party, target))
            {
                return false;
            }
            before = party.Capture();
            removedCharacter = target.Character;
            party.Members.Remove(target);
            companionOwnersR121.Remove(target.Character);
            party.Invitations.Clear();
            party.SettingsRevision++;
            // If only the human leader remains after kicking the last AI companion, dissolve the
            // town companion party cleanly instead of leaving an empty 1-person party HUD on screen.
            if (party.Members.Count <= 1 && party.Members.All(m => m.Character == owner))
            {
                parties.Remove(party.Id);
                remaining = null;
            }
            else
            {
                remaining = party.Capture();
            }
            return true;
        }
    }

    internal bool RemoveCompanionByCharacterR121(
        GameConnectionState leader,
        long companionCharacter,
        out Snapshot? before,
        out Snapshot? remaining)
    {
        before = null;
        remaining = null;
        using (gate.EnterScope())
        {
            if (!Identity(leader, out _, out long owner))
            {
                return false;
            }
            Party? party = parties.Values.SingleOrDefault(p => !p.Closing && p.RunId == null && p.Options.Mode == 0
                && p.Leader == owner && p.Members.Any(m => Owns(m, leader)));
            if (party == null)
            {
                return false;
            }
            Member? target = party.Members.FirstOrDefault(m => m.Character == companionCharacter && IsCompanionR121(party, m));
            if (target == null)
            {
                return false;
            }
            before = party.Capture();
            party.Members.Remove(target);
            companionOwnersR121.Remove(target.Character);
            party.Invitations.Clear();
            party.SettingsRevision++;
            if (party.Members.Count <= 1 && party.Members.All(m => m.Character == owner))
            {
                parties.Remove(party.Id);
                remaining = null;
            }
            else
            {
                remaining = party.Capture();
            }
            return true;
        }
    }

    private void PruneCompanionsR121(Party party)
    {
        foreach (var member in party.Members.Where(m => companionOwnersR121.TryGetValue(m.Character, out var o) &&
                     o.Party == party.Id && !party.Members.Any(owner => owner.Character == o.Owner && Owns(owner, owner.Connection))).ToArray())
        {
            party.Members.Remove(member);
            companionOwnersR121.Remove(member.Character);
        }
    }
}

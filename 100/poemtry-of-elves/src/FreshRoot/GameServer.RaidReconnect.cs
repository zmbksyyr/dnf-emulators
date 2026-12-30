using System;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private static (RaidLink Link, uint Id) RaidIdentity(object run) => run switch
    {
        OzmaRun r => (r.Link, r.Id),
        PreyRun r => (r.Link, r.Id),
        SiroccoRun r => (r.Link, r.Id),
        CosmoFiendWarRun r => (r.Link, r.Id),
        _ => (null, 0)
    };

    // Both operations run under _partyGate. A surviving squad owns the checkpoint,
    // so no disconnected session, socket or stale character snapshot is retained.
    private void ReserveRaidSeat(GameSession s, object run, DateTimeOffset now)
    {
        if (s.Stream != null || s.Selected == null || s.Selected.AccountId != s.Account ||
            s.PartyId == 0 || s.PartyId != s.SpecialRunPartyId ||
            !LiveRun(run, now)) return;
        var link = RaidIdentity(run).Link;
        if (link.Seats.TryGetValue(s.Selected.Id, out var squad) && squad == s.PartyId)
        {
            Guid debit=CharStore.RaidDebitId(s.Selected);
            var until=now.AddSeconds(AntonRaidCatalog.ReconnectSeconds);
            if(_store.SetRaidSeatWindow(s.Selected,debit,until.ToUnixTimeSeconds())==null)return;
            link.Returns[s.Selected.Id]=(s.Account,until,debit);
        }
    }

    private bool CloseRaidEntries(GameSession member,GameSession[] players,bool wholeRaid)
    {
        var link=RaidIdentity(ModernRun(member)).Link;
        var rows=players.Select(p=>p.Selected).ToList();
        if(link!=null)
        foreach(var (id,seat) in link.Returns.ToArray())
        {
            if(!wholeRaid && (!link.Seats.TryGetValue(id,out var squad) || squad!=member.PartyId))continue;
            if(seat.Debit==Guid.Empty || rows.Any(r=>r.Id==id)) continue;
            var row=_store.FindCharacter(id);
            if(row?.AccountId==seat.Account && CharStore.RaidDebitId(row)==seat.Debit)rows.Add(row);
        }
        var closed=_store.CloseRaidDebits(rows.ToArray(),member.SpecialRunKind);
        if(closed==null)return false;
        for(int i=0;i<closed.Length;i++)
        {
            if(_online.TryGetValue(closed[i].Id,out var p) && p.Selected==rows[i])ApplyTicketRow(p,closed[i]);
            link?.Returns.Remove(closed[i].Id);
        }
        return true;
    }

    private void SyncRaidPhaseDebits(GameSession member, object run)
    {
        var start = run switch
        {
            SiroccoRun { Finished: false, Failed: false, InBreak: true } r => r.BreakEndsAt,
            SiroccoRun { Finished: false, Failed: false, Phase: 2 } r => r.PhaseStartedAt,
            OzmaRun { Finished: false, Failed: false, InBreak: true } r => r.BreakEndsAt,
            OzmaRun { Finished: false, Failed: false, Phase: 2 } r => r.PhaseStartedAt,
            _ => default
        };
        if (start == default) return;
        void Update(CharRow before, GameSession player)
        {
            var row = _store.UpdateRaidPhaseDeadline(before, member.SpecialRunKind, start.ToUnixTimeSeconds());
            if (row == null)
                _log.Write($"DIAG raid-deadline-save-failed char={before.Id} kind={member.SpecialRunKind}");
            else if (row != before && player?.Selected == before && CurrentPlayer(player))
                ApplyTicketRow(player, row);
        }
        foreach (var p in LinkedPlayers(member)) Update(p.Selected, p);
        var link=RaidIdentity(run).Link;
        foreach(var (id,seat) in link.Returns.ToArray())
        {
            if(seat.Debit==Guid.Empty)continue;
            var row=_store.FindCharacter(id);
            if(row?.AccountId==seat.Account && CharStore.RaidDebitId(row)==seat.Debit)
                Update(row,_online.TryGetValue(id,out var p)?p:null);
        }
    }

    private async Task<bool> RestoreRaidSeatAsync(GameSession s, uint raidId, bool lobby = false)
    {
        await _partyGate.WaitAsync();
        try
        {
            if (!CurrentPlayer(s) || s.Stream == null || s.Phase != "Town" ||
                s.PartyId != 0 || s.SpecialRunPartyId != 0 || s.Anton != null || s.RaidWaiting) return false;
            int id = s.Selected.Id;
            var now = DateTimeOffset.UtcNow;
            foreach (var peer in _online.Values)
            {
                if (peer.GamePort != s.GamePort || peer.PartyId == 0 || peer.PartyId != peer.SpecialRunPartyId ||
                    !CurrentPlayer(peer) || peer.Stream == null) continue;
                var run = ModernRun(peer);
                var (link, key) = RaidIdentity(run);
                if (link == null || (lobby ? peer.Anton?.Id != raidId : key != raidId) || !link.Returns.TryGetValue(id, out var seat) ||
                    seat.Account != s.Account || seat.Until <= now || !LiveRun(run, now) ||
                    !link.Seats.TryGetValue(id, out var squad)) continue;

                // A one-person squad has no party object after disconnect. Only a
                // surviving peer of this exact raid can vouch for its frozen seat.
                bool solo = squad != peer.PartyId && peer.Anton != null && seat.Debit != Guid.Empty &&
                    link.Seats.Values.Count(value => value == squad) == 1 &&
                    link.Seats.TryGetValue(peer.Selected.Id, out var other) && other == peer.PartyId;
                if (squad != peer.PartyId && !solo) continue;

                var roster = _parties.Members(squad);
                var members = LinkedPlayers(peer).Where(p => p.PartyId == squad).ToArray();
                // Never insert into a live map or change card indices during settlement.
                if ((members.Length == 0) != solo || members.Length != roster.Count ||
                    members.Any(p => p.Phase != "Town" || p.SettlementStarted ||
                        !roster.Contains((p.Account, (uint)p.Selected.Id)) ||
                        !link.Seats.TryGetValue(p.Selected.Id, out var home) || home != squad)) return false;
                if(CharStore.RaidDebitId(s.Selected)!=seat.Debit ||
                    _store.SetRaidSeatWindow(s.Selected,seat.Debit,0) is not {} restored)return false;
                ApplyTicketRow(s,restored);
                if (!_parties.RestoreSeat(squad, s.Account, (uint)id, link.Order, solo))
                {
                    if(_store.SetRaidSeatWindow(restored,seat.Debit,seat.Until.ToUnixTimeSeconds()) is {} restoredSeat)
                        ApplyTicketRow(s,restoredSeat);
                    return false;
                }
                link.Returns.Remove(id);
                s.PartyId = s.SpecialRunPartyId = squad;
                s.SpecialRunKind = peer.SpecialRunKind;
                s.SpecialPartyMode = peer.SpecialPartyMode;
                s.Anton = peer.Anton;
                s.Ozma = run as OzmaRun;
                s.Prey = run as PreyRun;
                s.Sirocco = run as SiroccoRun;
                s.CosmoFiend = run as CosmoFiendWarRun;
                if(s.Prey?.Flight!=null){
                    await SendRaidClockAsync(s,DateTimeOffset.UtcNow);
                    if(s.Town!=59 || s.Area!=2)await BoardPreyAsync(s);
                }
                if(s.CosmoFiend is {Field:not null}){
                    var anchor=members.FirstOrDefault(m=>m.Town==57 && m.Area is >=2 and <=31);
                    s.Town=57; s.Area=anchor?.Area ?? 2u;
                    var point=CosmoFiendWarRun.Sectors[s.Area];
                    s.X=anchor?.X ?? point.X; s.Y=anchor?.Y ?? point.Y;
                    s.Dir=5; s.ChannelEntryAreaPending=false;
                    await SendTownAreaAsync(s.Stream,s);
                }
                var group = members.Append(s).ToArray();
                foreach (var p in group) p.SpecialRunMembers = group.Length;
                roster = _parties.Members(squad);
                foreach (var p in group)
                {
                    await SendToSessionAsync(p, 0, 9, NativePartyInfo(p), "raid-rejoin9");
                    await SendPartyHostAsync(p, roster);
                }
                if (s.Anton != null)
                {
                    var seats = DisplayRoster(s);
                    var leader = RaidSessions(s).FirstOrDefault(m => m.Selected.Id == s.Anton.CharacterId)?.Selected ?? s.Selected;
                    foreach (var p in LinkedPlayers(s))
                    {
                        if (p == s && lobby) continue; // C660 sends the full projection after its ACK.
                        await SendToSessionAsync(p, 0, 578, AntonPackets.Modify(s.Anton, leader, 0, seats), "raid-rejoin578");
                        await BindRaidRosterAsync(p, seats);
                        if(p==s)await SendRaidSelectionAsync(p);
                    }
                }
                if(s.Ozma!=null)await SyncOzmaMeterAsync(s,"camp");
                return true;
            }
            return false;
        }
        finally { _partyGate.Release(); }
    }
}

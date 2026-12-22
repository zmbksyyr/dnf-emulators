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
    private static void ReserveRaidSeat(GameSession s, object run, DateTimeOffset now)
    {
        if (s.Stream != null || s.Selected == null || s.Selected.AccountId != s.Account ||
            s.SettlementStarted || s.PartyId == 0 || s.PartyId != s.SpecialRunPartyId ||
            !LiveRun(run, now)) return;
        var link = RaidIdentity(run).Link;
        if (link.Seats.TryGetValue(s.Selected.Id, out var squad) && squad == s.PartyId)
            link.Returns[s.Selected.Id] = (s.Account, now.AddSeconds(AntonRaidCatalog.ReconnectSeconds));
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
                    !link.Seats.TryGetValue(id, out var squad) || squad != peer.PartyId) continue;

                var roster = _parties.Members(squad);
                var members = LinkedPlayers(peer).Where(p => p.PartyId == squad).ToArray();
                // Never insert into a live map or change card indices during settlement.
                if (members.Length == 0 || members.Length != roster.Count ||
                    members.Any(p => p.Phase != "Town" || p.SettlementStarted ||
                        !roster.Contains((p.Account, (uint)p.Selected.Id)) ||
                        !link.Seats.TryGetValue(p.Selected.Id, out var home) || home != squad)) return false;
                if (!_parties.RestoreSeat(squad, s.Account, (uint)id, link.Order)) return false;
                link.Returns.Remove(id);
                s.PartyId = s.SpecialRunPartyId = squad;
                s.SpecialRunKind = peer.SpecialRunKind;
                s.SpecialPartyMode = peer.SpecialPartyMode;
                s.Anton = peer.Anton;
                s.Ozma = run as OzmaRun;
                s.Prey = run as PreyRun;
                s.Sirocco = run as SiroccoRun;
                s.CosmoFiend = run as CosmoFiendWarRun;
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

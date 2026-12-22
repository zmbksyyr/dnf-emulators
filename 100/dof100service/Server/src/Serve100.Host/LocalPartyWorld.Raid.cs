using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 攻坚队的四人小队。名册归团本目录（<see cref="LocalRaidModule"/>）管，这里只把同一小队里在线的两人以上
/// 映射成一支队伍，复用普通组队的端点、名册、中继和跟随进图。只剩一人时撤掉队伍，回到原来的单人行为。
/// </summary>
public sealed partial class LocalPartyWorld
{
    // 与客户端开战时自己建的 "Party : 1" 相同：四人、难度 5、选项 7。
    private static readonly LocalPartySettings RaidSettings=new(0,0,4,5,0,7);

    public async ValueTask SyncRaidSquadsAsync(uint team,IReadOnlyDictionary<byte,IReadOnlyList<GameSession>> squads,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            var wanted=new Dictionary<byte,Peer[]>();
            foreach(var (squad,sessions) in squads)
            {
                var peers=sessions.Select(s=>_peers.GetValueOrDefault(s.Id)).OfType<Peer>()
                    .Where(p=>RaidChannel(p.ChannelId)&&p.Current&&SessionCurrent(p)).Take(4).ToArray();
                if(peers.Length>=2)wanted[squad]=peers;
            }
            var changed=new HashSet<Party>();
            foreach(var party in _parties.Values.Where(p=>p.Raid.Team==team).ToArray())
            {
                var stay=wanted.GetValueOrDefault(party.Raid.Squad)??[];
                for(int slot=0;slot<4;slot++)
                {
                    if(party.Slots[slot] is not {} member||stay.Contains(member))continue;
                    if(!member.Closed)
                        await SendFramesAsync(member,0,[(0,LocalPartyWorldPackets.RosterOpcode,DeleteBody(party.Id,member.Group,member.Channel))],token);
                    party.Slots[slot]=null;member.PartyId=null;
                    RelayDirectory?.Leave(member.RoutingKey);LeaveDungeonCore(member);
                    changed.Add(party);
                }
                if(stay.Length>0)continue;
                _relay?.Remove(party.Id);party.PublishedRoutes.Clear();_parties.Remove(party.Id);changed.Remove(party);
            }
            foreach(var (squad,peers) in wanted)
            {
                var party=_parties.Values.FirstOrDefault(p=>p.Raid==(team,squad));
                if(party is null)
                {
                    party=new Party(AllocatePartyId(),peers[0],RaidSettings,false){Raid=(team,squad)};
                    _parties[party.Id]=party;
                }
                foreach(var peer in peers.Where(p=>!party.Slots.Contains(p)))
                {
                    party.Slots[Array.IndexOf(party.Slots,null)]=peer;peer.PartyId=party.Id;changed.Add(party);
                }
                if(party.Leader!=peers[0].Id){party.Leader=peers[0].Id;changed.Add(party);}
            }
            foreach(var party in changed)
            {
                if(_relay is not null&&party.Members.Count()>=2)
                {
                    try{_relay.Sync(party.Id,RelayMembers(party));}
                    catch(Exception e) when(e is IOException or System.Net.Sockets.SocketException)
                    {
                        _log.LogWarning(e,"RaidSquadTransportUnavailable Party={Party}",party.Id);continue;
                    }
                }
                await PublishPartyAsync(party,0,token);
                _log.LogInformation("RaidSquadSynced Team={Team:X8} Squad={Squad} Party={Party} Members={Count}",
                    team,party.Raid.Squad,party.Id,party.Members.Count());
            }
            if(changed.Count>0)await ReconcileAllAsync(token);
        }
        finally{_gate.Release();}
    }
}

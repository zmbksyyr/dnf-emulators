using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
namespace FreshRoot;
// Local GM test helper: reuse normal death handling, serialized with client commands.
public sealed partial class GameServer
{



    private static bool CannonRoom(GameSession s)=>s.SpecialRunKind==10 && s.Sirocco!=null &&
        SiroccoRun.IsGate(s.DungeonId) && s.MapId is 100000711 or 100000770 or 100000771 or 100000772 or 100001339 or 100001342 or 100001343 or 100001344;

    // Summoned monsters are local actors. Let the normal skill and death scripts run.
    public async Task<object> TestCannonWaveAsync(int charId,bool boost,string expected){
        await _testCommandGate.WaitAsync();
        try{
            if(!_online.TryGetValue(charId,out var s) || !CurrentPlayer(s) || s.Selected.Id!=charId ||
               s.Phase!="Dungeon" || !CannonRoom(s) || s.SettlementStarted || s.PlayerDead ||
               s.SpecialPeerReadyMap!=s.MapId || !LiveRun(s.Sirocco,DateTimeOffset.UtcNow))
                throw new InvalidDataException("请先进入破坏之门魔力炮房，等角色存活且加载完成。");
            var endpoint=(s.Stream as System.Net.Sockets.NetworkStream)?.Socket.RemoteEndPoint as System.Net.IPEndPoint;
            string token=$"{s.Sirocco.Link.Instance:N}/{s.MapId}/{endpoint?.Port}";
            if(boost){
                if(token!=expected)throw new InvalidDataException("角色或房间已变化，请重新点击。");
                long until=Environment.TickCount64+4000;
                s.CannonPowerUntil=until;
                s.CannonPowerMap=s.MapId;
                s.CannonPowerCharacter=charId;
                _=EndCannonPowerAsync(s,charId,until);
                await RefreshCombatTestAsync(s);
                _log.Write($"TEST cannon-wave char={charId} map={s.MapId} duration=4000");
            }
            return new {charId,token,port=endpoint?.Port??0,host=endpoint?.Address.ToString(),gamePort=s.GamePort};
        }finally{_testCommandGate.Release();}
    }

    private async Task EndCannonPowerAsync(GameSession s,int id,long until){
        await Task.Delay(4000);
        await _testCommandGate.WaitAsync();
        try{
            if(s.CannonPowerUntil!=until)return;
            s.CannonPowerUntil=0;
            if(CurrentPlayer(s) && s.Selected.Id==id && s.Phase=="Dungeon" && !s.SettlementStarted &&
                s.MapId==s.CannonPowerMap)await RefreshCombatTestAsync(s);
        }catch(Exception ex){_log.Write($"TEST cannon-wave-end char={id} error={ex.Message}");}
        finally{_testCommandGate.Release();}
    }

    public Task<object> TestClearRoomNowAsync(int charId)=>TestRoomActionAsync(charId,false);
    public Task<object> TestSkipSiroccoCannonAsync(int charId)=>TestRoomActionAsync(charId,true);
    // Only an explicit clear or the opt-in raid test may advance past the client-side gate.
    private async Task<bool> AdvanceTestGateAsync(GameSession s)
    {
        if(s.MapId is not (100000712 or 100001340) || s.Sirocco is not { GatesOpen:false } run ||
            !SiroccoRun.IsGate(s.DungeonId) || !LiveRun(run,DateTimeOffset.UtcNow) ||
            s.SpecialRunKind!=10 || s.PartyId==0 || s.SpecialRunPartyId!=s.PartyId)return false;
        var party=SpecialMembers(s);
        uint map=s.MapId;
        if(party.Length==0 || party.Length!=s.SpecialRunMembers ||
            party.Any(p=>p.Sirocco!=run || p.Phase!="Dungeon" || p.DungeonId!=s.DungeonId ||
                p.MapId!=map || p.SpecialPeerReadyMap!=map || p.PlayerDead || p.SettlementStarted ||
                !p.KilledByMap.ContainsKey(map) || !RoomClearedFor(p)))return false;
        var boss=Packets.RoomAt(s.DungeonId,3,0).MapId;
        if(boss==0 || boss!=SiroccoDungeons.Find(s.DungeonId)?.Boss)return false;
        var leader=party[0];
        await DispatchCoreAsync(leader.Stream,leader,"local-test-gate",45,[3,0]);
        bool moved=party.All(p=>p.MapId==boss);
        _log.Write($"TEST gate-step party={s.PartyId} from={map} to={boss} moved={moved}");
        return moved;
    }

    private async Task<object> TestRoomActionAsync(int charId,bool skipCannon)
    {
        if (!_online.TryGetValue(charId, out var s)) throw new InvalidDataException("角色未在线。");
        await _testCommandGate.WaitAsync();
        _testCommandContext.Value=true;
        try
        {
            if(s.Selected?.Id!=charId || s.Stream==null || s.Phase!="Dungeon")
                throw new InvalidDataException("请先进入副本房间，等待加载完成。");
            var party = s.PartyId==0 ? new[]{s} : SpecialMembers(s);
            if(party.Length==0 || (s.SpecialRunMembers>0 && party.Length!=s.SpecialRunMembers))
                throw new InvalidDataException("队员未全部在线，请等队伍就绪后重试。");
            if(IsIndependentThrone(s))party=party.Where(p=>p.DungeonId==s.DungeonId&&p.MapId==s.MapId).ToArray();
            if(party.Any(p=>p.Phase!="Dungeon" || p.DungeonId!=s.DungeonId || p.MapId!=s.MapId))
                throw new InvalidDataException("请等全体队员进入同一房间并加载完成。");
            bool routed = s.SpecialRunPartyId!=0 && s.SpecialRunPartyId==s.PartyId;
            uint map=s.MapId;
            bool cannon=CannonRoom(s);
            uint afterCannon=SiroccoRun.GateBase(s.DungeonId)==SiroccoRun.HardGate?100001340u:100000712u;
            if(skipCannon){
                if(!cannon || s.SettlementStarted || party.Any(p=>p.Sirocco!=s.Sirocco || p.PlayerDead || p.SpecialPeerReadyMap!=map)
                    || Packets.RoomAt(s.DungeonId,3,1).MapId!=afterCannon)
                    throw new InvalidDataException("仅限希洛克破坏之门魔力炮房，请等同队成员存活且加载完成。");
                var leader=party[0];
                await DispatchCoreAsync(leader.Stream,leader,"local-test-cannon",45,[3,1]);
                if(party.Any(p=>p.MapId!=afterCannon))throw new InvalidDataException("未能进入炮房后的房间。");
                _log.Write($"TEST cannon-step party={s.PartyId} from={map} to={s.MapId}");
                return new {charId,mapId=s.MapId,killed=0,members=party.Length};
            }
            // Gate.mob is the wave controller. Static N38 kills stop the
            // generation of energy objects from the summoned warriors.
            if(cannon)throw new InvalidDataException("魔力炮房已保护机关。击杀召唤兵蓄力，或点「跳过魔力炮」继续测试。");
            if(s.Sirocco is { GatesOpen:false } doors && GateRoom(s)){
                var live=LinkedPlayers(s);
                if(!DoorsReady(doors,live))throw new InvalidDataException("请开启补位，并等待入场队伍存活且加载首领房。");
                if(s.DungeonId!=doors.NextGate)throw new InvalidDataException($"现在应打 {doors.NextGate-doors.FirstGate+1} 号门，请按工具提示操作。");
                await SubmitDoorAsync(s);
                return new {charId,mapId=map,killed=doors.GatesOpen?1:0,members=party.Length,door=LinkStatus(doors,live)};
            }
            if(IsWorldBoss(s) && !WorldsReady(s))
                throw new InvalidDataException("请让两支队伍分别进入罗什的两个首领房，单队测试请先开启补位。");
            var actors=RoomMonstersFor(s).Where(m=>m.Item5!=1 && !Packets.IsExtendedFriend(map,m.Item1)).Select(m=>m.Item1).Distinct().ToList();
            if(actors.Count==0) throw new InvalidDataException("当前房间没有已知怪物数据，暂不支持直接清房。");
            int count=0;
            foreach(var actor in actors)
            {
                if(s.MapId!=map || s.Phase!="Dungeon") break;
                if(party.All(p=>p.KilledByMap.TryGetValue(map,out var dead)&&dead.Contains(actor)))continue;
                byte[] body=new byte[6];
                BitConverter.GetBytes((uint)actor).CopyTo(body,0);
                BitConverter.GetBytes((ushort)charId).CopyTo(body,4);
                if(routed) await DispatchCoreAsync(s.Stream,s,"local-test-tool",39,body);
                else foreach(var member in party)
                    if(!member.KilledByMap.TryGetValue(map,out var dead)||!dead.Contains(actor))
                        await DispatchCoreAsync(member.Stream,member,"local-test-tool",39,body);
                if(party.All(p=>p.KilledByMap.TryGetValue(map,out var dead)&&dead.Contains(actor)))count++;
            }
            if(s.MapId==map && await AdvanceTestGateAsync(s))
                return new {charId,mapId=s.MapId,killed=count,members=party.Length,door="已清完门前怪物，正在进入首领房。"};
            if(count==0 && actors.Count>0)
            {
                // Replay N38 death for all room actors so clients that spawned late or missed a kill packet still clear.
                foreach(var actor in actors)
                {
                    byte[] replay = new byte[] { (byte)actor, (byte)(actor >> 8), 0, 0, 0, 0, 255, 0, 0 };
                    foreach(var member in party)
                        if(member.Stream!=null && member.Phase=="Dungeon" && member.MapId==map)
                            await SendAsync(member.Stream, member, 0, 38, replay, "clear-room-replay38");
                }
            }
            _log.Write($"TEST clear-room-now charId={charId} map={map} killed={count}");
            return new {charId,mapId=map,killed=count,members=party.Length};
        }
        finally {_testCommandContext.Value=false;_testCommandGate.Release();}
    }
}

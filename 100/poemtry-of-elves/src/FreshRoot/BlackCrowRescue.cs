using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Threading.Tasks;
namespace FreshRoot;

public sealed partial class BlackCrowRun
{
    // Only the layouts present in this server's V34 map catalog are advertised.
    internal const uint Trigger=109012126;
    // Map index follows the five V34 resident/guest pairs for maze 0.
    // The server only rolls the knight variant in the optional rescue room.
    private readonly byte[] _intrusions=new byte[5];
    internal byte[] IntrusionFlags() {lock(_rescue)return (byte[])_intrusions.Clone();}
    private void NoteIntrusion(uint map)
    {
        int bit=map switch {
            100001857 or 100003917=>0, 100001859 or 100003919=>2,
            100001861 or 100003921=>3, 100001868 or 100003928=>4, _=>-1
        };
        if(bit>=0)lock(_rescue)_intrusions[bit]=1;
    }
    private readonly Dictionary<uint,uint> _rescue=new();
    private readonly Dictionary<int,(uint Ally,int Uses,long Next)> _owners=new();
    private readonly HashSet<int> _resets=new();
    private readonly HashSet<uint> _freed=new();
    internal void InitRescue()
    {
        if(_rescue.Count!=0)return;
        uint first=EntryDungeon switch {Weekly=>100001857,Solo=>100003917,_=>0};
        uint second=EntryDungeon switch {Weekly=>100001863,Solo=>100003923,Guide=>100003035,Squad=>100003067,_=>0};
        if(first>0)_rescue[first]=109070023;
        if(second==0)return;
        int p=Random.Shared.Next(100);
        int ix=first>0 ? p switch {<10=>0,<40=>1,<70=>2,<90=>4,_=>5} :
            p switch {<10=>0,<20=>1,<30=>2,<80=>3,<90=>4,_=>5};
        _rescue[second]=(uint)(109070020+ix);
    }
    internal byte[] RescueRooms()
    {
        lock(_rescue)
        {
            InitRescue();
            var buffer=new List<byte>();
            foreach(bool fork in new[]{true,false})
            {
                var rows=_rescue.Where(p=>IsApcRescueMap(p.Key)==fork&&!_freed.Contains(p.Key)).ToArray();
                Wire.PutU32(buffer,(uint)rows.Length);
                foreach(var (map,npc) in rows){Wire.PutU32(buffer,map);Wire.PutU32(buffer,npc);}
            }
            return buffer.ToArray();
        }
    }
    internal byte[] RescueStatus(uint gained=0,int actor=0)
    {
        lock(_rescue)
        {
            if(_owners.Count==0)return null;
            var b=new List<byte>();
            Wire.PutU32(b,gained);Wire.PutU16(b,(ushort)actor);Wire.PutU32(b,(uint)_owners.Count);
            foreach(var (id,info) in _owners.OrderBy(x=>x.Key))
            {
                Wire.PutU16(b,(ushort)id);Wire.PutU32(b,info.Ally);
                Wire.PutU32(b,(uint)info.Uses);Wire.PutU32(b,info.Ally==109070024?1u:2u);
            }
            return b.ToArray();
        }
    }
    internal byte[] Rescue(uint map,IEnumerable<int> members)
    {
        lock(_rescue)
        {
            InitRescue();
            if(!_rescue.TryGetValue(map,out uint ally) || _freed.Contains(map) ||
               RemainingSeconds(DateTimeOffset.UtcNow)==0)return null;
            int id=members.FirstOrDefault(x=>x>0 && x<65535 && !_owners.ContainsKey(x));
            if(id==0)return null;
            _owners[id]=(ally,0,0);_freed.Add(map);
            return RescueStatus(ally,id);
        }
    }
    internal byte[] UseRescue(int id,uint map,bool reset,bool clear,IEnumerable<uint> enemies)
    {
        lock(_rescue)
        {
            if(RemainingSeconds(DateTimeOffset.UtcNow)==0)return null;
            if(reset)return clear && (EntryDungeon,map) is (Weekly,100001864) or (Solo,100003924) &&
                _resets.Add(id) ? [1,1,0,0,0] : null;
            long now=Environment.TickCount64;
            if(!_owners.TryGetValue(id,out var a) || now<a.Next || a.Uses>=(a.Ally==109070024?1:2))return null;
            if(a.Ally==109070023 && !enemies.Any(e=> e is 109012120 or 109012116 or 109012104 or 109012108 or 109012100 or
                109012093 or 109012085 or 109012760 or 109012761 or 109012766 or 109012769 or 109012771 or 109012772 or 109012770))return null;
            _owners[id]=(a.Ally,a.Uses+1,now+(a.Ally is 109070021 or 109070022?15000:60000));
            return [1,..BitConverter.GetBytes(a.Ally),..BitConverter.GetBytes(a.Uses+1)];
        }
    }
}

public sealed partial class GameServer
{
    private bool IsCrowMember(GameSession s,BlackCrowRun run)=>CurrentPlayer(s) && s.Selected!=null &&
        s.Selected.AccountId==s.Account && s.SpecialRunKind==11 && s.BlackCrow==run && s.Phase=="Dungeon" &&
        BlackCrowRun.IsChargedDungeon(s.DungeonId) && s.DungeonId==run.EntryDungeon && s.PartyId!=0 && s.PartyId==s.SpecialRunPartyId &&
        !s.SettlementStarted && run.RemainingSeconds(DateTimeOffset.UtcNow)>0;

    private async Task CrowRoomAsync(GameSession s,bool loading)
    {
        if(s.BlackCrow is not {} run || !IsCrowMember(s,run))return;
        if(loading)
        {
            await SendToSessionAsync(s,0,2004,run.RescueRooms(),"crow-rooms");
            if(run.RescueStatus() is {} current)await SendToSessionAsync(s,0,2005,current,"crow-allies");
            if(run.EntryDungeon is BlackCrowRun.Weekly or BlackCrowRun.Solo)
                await SendToSessionAsync(s,0,2003,run.IntrusionFlags(),"crow-invasions");
            return;
        }
        if(!s.KilledByMap.TryGetValue(s.MapId,out var dead))return;
        var actors=RoomMonstersFor(s);
        if(!actors.Any(m=>m.Item2==BlackCrowRun.Trigger) ||
            actors.Any(m=>m.Item2!=BlackCrowRun.Trigger && m.Item5!=1 && !dead.Contains(m.Item1)))return;
        var peers=SpecialMembers(s);
        if(peers.Length!=s.SpecialRunMembers || !peers.Contains(s) ||
            peers.Any(m=>!IsCrowMember(m,run)||m.MapId!=s.MapId))return;
        if(run.Rescue(s.MapId,peers.Where(m=>!m.PlayerDead).Select(m=>m.Selected.Id)) is {} update)
            foreach(var p in peers)await SendToSessionAsync(p,0,2005,update,"crow-rescue");
    }
    private async Task UseCrowAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        await _partyGate.WaitAsync();
        try
        {
            byte[] result=null;
            if(body.Length==0 && s.BlackCrow is {} run && IsCrowMember(s,run) && !s.PlayerDead)
            {
                var peers=SpecialMembers(s);
                if(peers.Length==s.SpecialRunMembers && peers.Contains(s) && peers.All(p=>IsCrowMember(p,run)&&p.MapId==s.MapId))
                {
                    s.KilledByMap.TryGetValue(s.MapId,out var killed);
                    result=run.UseRescue(s.Selected.Id,s.MapId,op==1853,RoomClearedFor(s),
                        RoomMonstersFor(s).Where(m=>killed?.Contains(m.Item1)!=true).Select(m=>m.Item2));
                    if(result!=null && op==1852)
                        foreach(var p in peers.Where(p=>p!=s))await SendToSessionAsync(p,0,2005,run.RescueStatus(),"crow-used");
                }
            }
            await SendAsync(stream,s,1,op,result??Packets.Fail(20),"crow-action");
        }
        finally{_partyGate.Release();}
    }
}

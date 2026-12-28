using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
namespace FreshRoot;

public sealed partial class OzmaRun
{
    // The raid owns these meters even when a member loses their connection.
    private sealed class Meter
    {
        internal int Value=SanityStart,Bonus;
        internal DateTimeOffset Camp,Entry,Mercy;
        internal bool Transformed;
    }
    private readonly Dictionary<int,Meter> _meters=new();
    internal readonly SemaphoreSlim SanityWire=new(1,1);
    private int _phase=1,_limit=SanityMax;
    private DateTimeOffset _support;
    private bool _guide;
    internal void ApplyDestructionStage(CharRow row)
    {
        // PVF ozmadedicatedoptionscript.cos, IncreaseSanityValueRate.
        int bonus=CharStore.OzmaStages(row)?[0] switch {1=>30,2=>50,3=>70,_=>0};
        if(bonus>0)_meters[row.Id]=new Meter{Bonus=bonus,Value=SanityStart+bonus};
    }
    private bool RefreshMeters(DateTimeOffset now)
    {
        bool changed=false;
        foreach(int id in Link.Seats.Keys)
            if(!_meters.ContainsKey(id)) _meters[id]=new Meter();
        bool phaseChange=Phase==2 && _phase==1;
        _phase=Phase;
        foreach(var meter in _meters.Values)
        {
            if(phaseChange)
            {
                meter.Value=_limit+meter.Bonus;meter.Mercy=default;meter.Transformed=false;
                if(meter.Camp!=default)meter.Camp=now;
                changed=true;
            }
            if(meter.Camp==default || now<=meter.Camp)continue;
            long elapsed=(now-meter.Camp).Ticks/(TimeSpan.TicksPerSecond*5);
            if(elapsed==0)continue;
            long bonus=Math.Clamp((_support-meter.Camp).Ticks/(TimeSpan.TicksPerSecond*5),0,elapsed);
            int old=meter.Value;
            meter.Value=(int)Math.Min(_limit+meter.Bonus,old+(elapsed+bonus)*(_guide?10:5));
            changed|=meter.Value!=old;
            meter.Camp=meter.Camp.AddSeconds(5*elapsed);
        }
        return changed;
    }
    internal bool CheckThrone(uint dungeon,int id,DateTimeOffset now)
    {
        if(!Phase2Throne.Contains(dungeon))return true;
        lock(_meters)
        {
            RefreshMeters(now);
            return Link.Seats.Count==0 || (_meters.TryGetValue(id,out var m) && m.Value>=ThroneEnterSanity);
        }
    }
    internal bool MeterEvent(int id,string action,DateTimeOffset entry,DateTimeOffset now,int value=0)
    {
        lock(_meters)
        {
            bool changed=RefreshMeters(now);
            if(!_meters.TryGetValue(id,out var m))return false;
            switch(action)
            {
                case "enter":
                    if(entry==default)return false;
                    if(m.Entry!=entry){m.Transformed=false;m.Mercy=default;}
                    m.Entry=entry;m.Camp=default;return true;
                case "ego-clear":
                    if(entry==default || entry!=m.Entry || m.Camp!=default || !m.Transformed)return false;
                    m.Value=Math.Min(_limit+m.Bonus,m.Value+50);m.Transformed=false;m.Mercy=now.AddSeconds(5);return true;
                case "ego-fail":
                    if(entry==default || entry!=m.Entry || m.Camp!=default)return false;
                    m.Value=0;m.Transformed=true;return true;
                case "ego-sync":return true;
                case "report":
                    if(entry==default || m.Entry!=entry || m.Camp!=default || value<0 || value>_limit+m.Bonus ||
                        value>=m.Value || now<m.Mercy)return changed;
                    m.Value=value;return true;
                // A duplicate C669 in a battle must not switch a player to camp regeneration.
                case "rejoin" when value == 0: return true;
                case "rejoin":
                case "camp":
                    if(m.Camp==default){m.Camp=now;m.Entry=default;m.Value=Math.Max(10,m.Value);m.Transformed=false;}
                    return true;
                case "coin":
                    if(entry==default || entry!=m.Entry)return changed;
                    m.Value=Math.Max(m.Value,50);m.Transformed=false;return true;
                case "expand":case "heal":
                    _guide=value!=0;
                    if(action=="expand")_limit=SanityExpandMax;
                    _support=now.AddSeconds(_guide?1800:300);return true;
                default:return changed;
            }
        }
    }
    internal byte[] MeterSnapshot()
    {
        lock(_meters)
        {
            var bytes=new List<byte>();
            Wire.PutU32(bytes,(uint)_meters.Count);
            foreach(var (id,m) in _meters)
            {
                Wire.PutU32(bytes,unchecked((ushort)id));
                Wire.PutU32(bytes,(uint)m.Value);
                Wire.PutU32(bytes,(uint)(_limit+m.Bonus));
                bytes.Add(m.Transformed?(byte)1:(byte)0);
            }
            return bytes.ToArray();
        }
    }
}

public sealed partial class GameServer
{
    private async Task SyncOzmaMeterAsync(GameSession s,string action,int value=0)
    {
        if(s.Ozma is not {Finished:false,Failed:false} run || s.SpecialRunKind!=8 ||
           !CurrentPlayer(s) || s.Selected is not {} row || s.Account!=row.AccountId ||
           s.SpecialRunPartyId!=s.PartyId || s.PartyId==0 ||
           !run.Link.Seats.TryGetValue(row.Id,out var party) || party!=s.PartyId)return;
        if(action=="tick" && run.Remaining(DateTimeOffset.UtcNow)==0)return;
        if(action=="report" && (s.Phase!="Dungeon" || !OzmaRun.IsOzmaDungeon(s.DungeonId) ||
            s.SettlementStarted || run.InBreak || s.PlayerDead || run.Remaining(DateTimeOffset.UtcNow)==0))return;
        if(!run.MeterEvent(row.Id,action,s.DungeonEnteredAt,DateTimeOffset.UtcNow,value))return;
        await run.SanityWire.WaitAsync();
        try
        {
            var packet=run.MeterSnapshot();
            foreach(var peer in LinkedPlayers(s))
            {
                if(peer.Ozma!=run || peer.Selected is not {} target || peer.Account!=target.AccountId ||
                    !run.Link.Seats.TryGetValue(target.Id,out var seat) || seat!=peer.PartyId || !CurrentPlayer(peer))continue;
                try{await SendToSessionAsync(peer,0,2066,packet,"ozma-sanity");}
                catch(Exception e) when(e is System.IO.IOException or ObjectDisposedException or System.Net.Sockets.SocketException)
                { _log.Write($"ozma meter peer disconnected id={target.Id}"); }
            }
        }
        finally{run.SanityWire.Release();}
    }
}

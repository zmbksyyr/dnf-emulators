using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

// Deliberately not a serialized dungeon: no monsters, loot, character data,
// party members, pending commands or client actor numbers cross the disconnect.
public sealed record LocalCrowCheckpoint(int Maze,uint Seed,ushort Position,uint MapId,int NextGroundSlot,byte Leaves,
    int LeftAtUnixSeconds,int CoinsUsed,int SkillResets,long ApcReadyUnixMs,LocalBlackCrowApc FixApc,
    ImmutableDictionary<uint,int> ApcUses,ImmutableArray<ushort> Visited,ImmutableArray<ushort> Cleared)
{
    internal static ushort Pack((byte X,byte Y) cell)=>(ushort)((cell.X<<8)|cell.Y);
    internal static (byte X,byte Y) Unpack(ushort cell)=>((byte)(cell>>8),(byte)(cell&255));
}

public sealed record LocalSemiRaidCheckpoint(int Gate,ushort Mode,Guid Challenge,long Started,long Lost,
    Guid Owner,long Epoch,ushort CharacterId,ImmutableArray<LocalExileNode> Exile,
    ImmutableArray<LocalEvildomWarNode> War,LocalCrowCheckpoint? Crow)
{
    private const string Prefix="semiraid-hold:",Format="disconnect-v1";
    [JsonIgnore] public string Key=>$"{Prefix}{Gate}:{Challenge:N}:{Epoch}";
    [JsonIgnore] internal string ResumedKey=>"resumed:"+Key;
    [JsonIgnore] public long Due=>Lost+LocalSemiRaidRetryCommand.WaitSeconds*1000L;
    [JsonIgnore] public LocalTownPoint Waiting=>Gate switch
    {
        LocalExileRules.Gate=>LocalExileReconnectCommand.Waiting,
        LocalEvildomWarRules.Gate=>new(67,2,468,208,5),
        LocalBlackCrowRules.Gate=>new(85,2,350,220,5),
        _=>throw new InvalidDataException("Unknown semi-raid gate")
    };

    public LocalSemiRaidRetryCommand Retry(string account)=>new(account,CharacterId,Gate,Mode,Challenge,
        DateTimeOffset.FromUnixTimeMilliseconds(Started),DateTimeOffset.FromUnixTimeMilliseconds(Lost));

    public static LocalSemiRaidCheckpoint? Capture(SessionSnapshot snapshot,LocalAccountSnapshot a,int gate,DateTimeOffset now)
    {
        var channel=snapshot.Get<LocalChannelState>();
        var run=snapshot.Get<LocalDungeonState>();
        if(a.Selected is not {} c||channel is not {Kind:LocalChannelKind.Town}
            ||run is {Phase:not LocalDungeonPhase.Idle}&&(run.Gate!=gate||run.PartyMemberCount>1))return null;
        LocalSemiRaidCheckpoint Hold(ushort mode,Guid challenge,long start)=>new(gate,mode,challenge,start,
            now.ToUnixTimeMilliseconds(),a.OwnerGuid,a.Epoch,c.Id,[],[],null);
        bool Confirmed(Guid id)=>id!=Guid.Empty&&run is {DungeonCleared:true}&&run.RunId==id;
        // A last kill may already be confirmed but C117 may never arrive.
        // Do not replay a cleared node or offer another final settlement.
        if(gate==LocalExileRules.Gate&&snapshot.Get<LocalExileState>() is {} x&&x.Current(a,channel)
            &&LocalExileReconnectCommand.CanReturn(x,now,now))
        {
            var nodes=x.Nodes;
            if(Confirmed(x.ActiveRun))
            {
                if(nodes.FirstOrDefault(n=>n.Dungeon==x.ActiveDungeon) is not {Kind:not 2} node)return null;
                nodes=nodes.Replace(node,node with {Cleared=true});
            }
            return nodes.Any(n=>n.Kind==2&&n.Cleared)?null:Hold(x.Mode,x.Challenge,x.StartedAtUnixMilliseconds) with {Exile=nodes};
        }
        if(gate==LocalEvildomWarRules.Gate&&snapshot.Get<LocalEvildomWarState>() is
            {SoloAdmission:true,Mode:0 or 1 or 2 or 6,Phase:LocalEvildomWarPhase.Running or LocalEvildomWarPhase.Countdown,ClearMilliseconds:0} w&&w.Current(a,channel))
        {
            var nodes=w.Nodes;
            if(Confirmed(w.ActiveRun))
            {
                if(nodes.FirstOrDefault(n=>n.Dungeon==w.ActiveDungeon) is not {Kind:not 4} node)return null;
                nodes=nodes.Replace(node,node with {Cleared=true});
            }
            return nodes.Any(n=>n.Kind==4&&n.Cleared)?null:Hold(w.Mode,w.Challenge,w.StartedAtUnixMilliseconds) with {War=nodes};
        }
        if(gate==LocalBlackCrowRules.Gate&&snapshot.Get<LocalBlackCrowState>() is
            {SoloAdmission:true,Mode:0 or 2 or 5 or 6,Phase:LocalBlackCrowPhase.Running,Rewarded:false,ClearMilliseconds:0,FixApc:{} fix} b
            &&b.Current(a,channel)&&(b.Parked??run) is {Room:{} room,DungeonCleared:false,PartyMemberCount:1} current
            &&current.RunId==b.ActiveRun&&b.ActiveRun!=Guid.Empty)
        {
            var maze=new LocalCrowCheckpoint(b.MazeIndex,current.Seed,LocalCrowCheckpoint.Pack((room.X,room.Y)),room.MapId,
                current.NextGroundSlot,b.Leaves,b.LeftAtUnixSeconds,b.CoinsUsed,b.SkillResets,b.ApcReadyUnixMs,fix,b.ApcUses,
                [..current.Visited.Select(LocalCrowCheckpoint.Pack)],[..current.ClearedRooms.Select(LocalCrowCheckpoint.Pack)]);
            return Hold(b.Mode,b.Challenge,b.StartedAtUnixMilliseconds) with {Crow=maze};
        }
        return null;
    }

    // Called only after the owner loop is joined, before the SQLite lease is released.
    public async ValueTask SaveAsync(ILocalAssetsStore store,LocalAccountSnapshot a)
    {
        var retry=Retry(a.Account);
        if(!retry.EligibleTime(retry.Disconnected)||a.OwnerGuid!=Owner||a.Epoch!=Epoch||a.Selected?.Id!=CharacterId)return;
        var before=await store.ReadAssetsAsync(a,default);
        if(!before.Current(a)||before.Receipts.ContainsKey(Key)||!retry.Unsettled(before))return;
        var planned=LocalAssetMutations.PlanChange(a,before,[],[],new(),new(Key,Format,JsonSerializer.Serialize(this)));
        using var write=await store.PrepareGameplayChangeAsync(a,before,a.Selected,planned,default);
        LocalPreparedGameplayProof.Validate(write,a,before,a.Selected,planned);
        write.Commit();
    }

    public static IEnumerable<LocalSemiRaidCheckpoint> Pending(LocalAccountSnapshot a,LocalAssetsSnapshot assets,DateTimeOffset now)
    {
        if(!assets.Current(a))yield break;
        foreach(var (key,row) in assets.Receipts)
        {
            if(!key.StartsWith(Prefix,StringComparison.Ordinal)||row.Key!=key||row.Input!=Format||row.Revision<=0
                ||row.Revision>assets.Revision||assets.Receipts.ContainsKey("resumed:"+key))continue;
            LocalSemiRaidCheckpoint? hold;
            try{hold=JsonSerializer.Deserialize<LocalSemiRaidCheckpoint>(row.Result);}
            catch(JsonException){continue;}
            if(hold is null||hold.Key!=key||hold.CharacterId!=a.Selected?.Id||hold.Owner==a.OwnerGuid||hold.Epoch>=a.Epoch
                ||hold.Started<=0||hold.Started>hold.Lost||hold.Lost>now.ToUnixTimeMilliseconds())continue;
            var retry=hold.Retry(a.Account);
            if(retry.EligibleTime(now)&&retry.Unsettled(assets)&&assets.Receipts[retry.Entry].Revision<row.Revision)yield return hold;
        }
    }
}

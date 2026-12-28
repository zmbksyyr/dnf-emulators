using System.Collections.Immutable;

namespace Serve100.Game;

// The PVF groups ordinary dungeons by world selector, independent of the raid lobby.
public sealed record LocalLegacyRoute(int Gate,ImmutableArray<ImmutableArray<uint>> Routes,
    ImmutableArray<(LocalItemTemplate Box,int Weight,uint Count)> Rewards)
{
    public bool Includes(uint dungeon)=>Routes.Any(route=>route.Contains(dungeon));
    public LocalLegacyStage? Next(LocalAssetsSnapshot assets,DateTimeOffset now)
    {
        var period=LocalOculusEntryRules.Periods(now);
        int day=DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6).DateTime).DayNumber;
        int branch=day%Routes.Length;
        var route=Routes[branch];
        if(Gate==42&&assets.Receipts.Keys.Count(k=>k.StartsWith($"ordinary-final:{Gate}:{period.Week}:",StringComparison.Ordinal))>=2)
            return null;
        for(int index=0;index<route.Length;index++)
        {
            var next=new LocalLegacyStage(this,period,branch,index);
            if(!assets.Receipts.TryGetValue(next.Key,out var stamp))return next;
            if(!Guid.TryParseExact(stamp.Input,"N",out var cleared)||cleared==Guid.Empty||stamp.Result!=next.Dungeon.ToString(System.Globalization.CultureInfo.InvariantCulture))
                throw new InvalidDataException("Invalid ordinary dungeon progress");
        }
        return null;
    }
}

public sealed record LocalLegacyStage(LocalLegacyRoute Route,LocalOculusPeriods Period,int Branch,int Index)
{
    public uint Dungeon=>Route.Routes[Branch][Index];
    public bool Last=>Index+1==Route.Routes[Branch].Length;
    public uint NextDungeon=>Last?0:Route.Routes[Branch][Index+1];
    public string Key=>Last?$"ordinary-final:{Route.Gate}:{Period.Week}:{Period.Day}":$"ordinary-stage:{Route.Gate}:{Period.Day}:{Index}";

    public (LocalCharacter Actor,LocalAssetsSnapshot Assets,long Mail) Complete(LocalCharacter actor,
        LocalAssetsSnapshot assets,LocalDungeonState run,string death,DateTimeOffset now)
    {
        if(run.RunId==Guid.Empty||run.Gate!=Route.Gate||run.Definition?.Id!=Dungeon||!run.DungeonCleared
            ||actor.Id!=assets.CharacterId||run.CharacterId!=actor.Id||!assets.Receipts.ContainsKey(death)
            ||assets.Receipts.ContainsKey(Key)||Index>0&&!assets.Receipts.ContainsKey((this with {Index=Index-1}).Key))
            throw new InvalidDataException("Ordinary dungeon stage is not current");
        long mail=0;
        if(Last&&!Route.Rewards.IsEmpty)
        {
            int roll=(int)(BitConverter.ToUInt32(run.RunId.ToByteArray())%(uint)Route.Rewards.Sum(row=>row.Weight));
            var selected=Route.Rewards.First(row=>(roll-=row.Weight)<0);
            var delivery=LocalMailboxRules.DeliverOrdinaryRaid(actor,Key,Route.Gate,selected.Box,selected.Count,now);
            if(!delivery.Created)throw new InvalidDataException("Duplicate ordinary dungeon reward");
            actor=actor with {Gameplay=actor.Gameplay with {Mailbox=delivery.Next}};
            mail=delivery.MailId;
        }
        return (actor,LocalReceiptAdditions.Append(assets,new(Key,run.RunId.ToString("N"),
            Dungeon.ToString(System.Globalization.CultureInfo.InvariantCulture))),mail);
    }
}

public static partial class LocalMailboxRules
{
    internal static (LocalMailboxState Next,long MailId,bool Created) DeliverOrdinaryRaid(LocalCharacter actor,
        string key,int gate,LocalItemTemplate box,uint count,DateTimeOffset now)
    {
        string title=gate switch {28=>"安徒恩",42=>"卢克",193=>"启示之夜",_=>throw new InvalidDataException("Unknown ordinary dungeon reward")};
        return DeliverCore(actor.Id,actor.Gameplay.Mailbox,key,new(title,title+"通关奖励","已完成普通地下城，请领取通关奖励。",0,
            [LocalGiftBoxRules.Grant(box,count,now,0)]),checked((uint)now.ToUnixTimeSeconds()),false,true);
    }
}

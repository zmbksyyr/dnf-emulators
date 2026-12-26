using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalGraveRewardTable(LocalItemTemplate Coin,int Limit,ImmutableArray<ImmutableArray<int>> Stages,
    ImmutableDictionary<int,int> Ranks,uint BonusMonster,int Chance,int Visits,int BonusCoins,int JarChance,
    ImmutableArray<LocalItemTemplate> Jars,ImmutableArray<uint> Monsters);

public sealed record LocalGraveMember(ushort Id,string Name,int Best,int Visits);
public sealed record LocalGraveBoard(ImmutableArray<LocalGraveMember> Members,int Total,int Previous);
public sealed record LocalGravePrize(Guid Run,int Floor,int Best,int Total,int Normal,int Bonus,int Rank,uint Jar)
{
    public int Amount=>Normal+Bonus+Rank;
}
public sealed record LocalGraveVisit(int Best,int Total,int Visits,ImmutableArray<int> Ranks)
{
    public long Loaded {get;init;}
    public bool Ended {get;init;}
    public LocalGravePrize? Prize {get;init;}
}

public static partial class LocalGraveRules
{
    public const uint Coins=490020926;
    public static string PrizeKey(Guid run)=>$"grave-prize:{run:N}";
    private static long Week(DateTimeOffset now)=>LocalOculusEntryRules.Periods(now).Week;

    // 保留上周最好成绩展示，硬币上限和奖励怪次数仅计本周。
    public static LocalGraveBoard Board(ImmutableArray<LocalAbaddonHistory> all,ushort id,DateTimeOffset now)
    {
        long week=Week(now);
        var roster=Roster(all,week);
        int total=0,previous=0;
        var members=ImmutableArray.CreateBuilder<LocalGraveMember>();
        foreach(var row in all)
        {
            if(row.Character==id&&!roster.Contains(id))previous=Cleared(row,Week(now.AddDays(-7)));
            if(!roster.Contains(row.Character))continue;
            int visits=0,best=0;
            foreach(var value in row.Receipts.Values.Where(r=>r.Key.StartsWith("grave-entry:",StringComparison.Ordinal)))
            {
                var entry=ReadEntry(row,Guid.ParseExact(value.Key["grave-entry:".Length..],"N"));
                if(entry.Period!=week)continue;
                if(row.Receipts.ContainsKey(BonusKey(entry.Run)))visits++;
                if(!row.Receipts.TryGetValue(ClearKey(entry.Run),out var cleared))continue;
                var clear=ReadClear(row,cleared);
                best=Math.Max(best,clear.Floor);
                if(row.Receipts.TryGetValue(PrizeKey(entry.Run),out var reward))
                    total+=ReadPrize(row,reward).Amount;
            }
            members.Add(new(row.Character,row.Name,best,visits));
        }
        return new(members.ToImmutable(),total,previous);
    }

    public static LocalGraveVisit Start(ImmutableArray<LocalAbaddonHistory> all,ushort id,DateTimeOffset now)
    {
        var board=Board(all,id,now);
        var member=board.Members.SingleOrDefault(m=>m.Id==id);
        return new(member?.Best??0,board.Total,member?.Visits??0,[0,0,0,0,0,0]);
    }

    private static string BonusKey(Guid run)=>$"grave-bonus:{run:N}";
    public static LocalAssetsSnapshot RecordBonus(LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        if(run.GraveEntry!.Monster!=run.Definition!.GraveRewards!.BonusMonster)return assets;
        string key=BonusKey(run.RunId);
        return assets with {Receipts=assets.Receipts.Add(key,new(key,EntryKey(run.RunId),"encountered"))};
    }

    public static (LocalDungeonDefinition Definition,LocalGraveVisit Visit) Encounter(LocalDungeonDefinition definition,
        LocalGraveVisit visit)
    {
        var table=definition.GraveRewards!;
        bool bonus=visit.Visits<table.Visits&&Random.Shared.Next(100000)<table.Chance;
        uint code=bonus?table.BonusMonster:table.Monsters[Random.Shared.Next(table.Monsters.Length)];
        var room=definition.Start with {Monsters=[definition.Start.Monsters[0] with {Code=code}]};
        return (definition with {Rooms=definition.Rooms.Replace(definition.Start,room),Start=room},
            visit with {Loaded=0,Prize=null,Visits=visit.Visits+(bonus?1:0)});
    }

    public static LocalGravePrize Allocate(LocalGraveRewardTable table,LocalGraveVisit visit,LocalGraveEntry entry)
    {
        int floor=entry.Floor,remaining=table.Limit-visit.Total;
        int Credit(int count)
        {
            int paid=Math.Min(remaining,count);
            remaining-=paid;
            return paid;
        }
        bool fresh=floor>visit.Best,bonus=entry.Monster==table.BonusMonster;
        var rolls=table.Stages[floor-1];
        int normal=fresh?Credit(rolls[Random.Shared.Next(rolls.Length)]):0;
        int extra=bonus?Credit(table.BonusCoins):0;
        uint jar=bonus&&Random.Shared.Next(100000)<table.JarChance
            ?table.Jars[Random.Shared.Next(table.Jars.Length)].TemplateId:0;
        int rank=fresh?Credit(table.Ranks.GetValueOrDefault(floor)):0;
        return new(entry.Run,floor,Math.Max(visit.Best,floor),table.Limit-remaining,normal,extra,rank,jar);
    }

    public static (LocalAssetsSnapshot Assets,LocalDungeonState Run) Complete(LocalAssetsSnapshot assets,LocalDungeonState run,
        string death,DateTimeOffset now)
    {
        var visit=run.GraveVisit!;
        if(visit.Ended||visit.Loaded==0||Stopwatch.GetElapsedTime(visit.Loaded)>TimeSpan.FromSeconds(Seconds)
            ||run.GraveEntry!.Period!=Week(now))
            throw new InvalidDataException("冥灵之塔本层已结束、超时或跨周");
        assets=AttachClear(assets,run,death);
        var prize=Allocate(run.Definition!.GraveRewards!,visit,run.GraveEntry);
        var ranks=prize.Rank>0?visit.Ranks.SetItem(prize.Floor/10-1,prize.Rank):visit.Ranks;
        string key=PrizeKey(run.RunId);
        var next=visit with {Prize=prize,Best=prize.Best,Total=prize.Total,Ranks=ranks,Ended=prize.Floor==MaxStage};
        return (assets with {Receipts=assets.Receipts.Add(key,new(key,JsonSerializer.Serialize(prize),"earned"))},
            run with {GraveVisit=next});
    }

    private static LocalGravePrize ReadPrize(LocalAbaddonHistory row,LocalRewardReceipt receipt)
    {
        var prize=JsonSerializer.Deserialize<LocalGravePrize>(receipt.Input)??throw new InvalidDataException("冥灵奖励缺失");
        if(receipt.Key!=PrizeKey(prize.Run)||!row.Receipts.TryGetValue(ClearKey(prize.Run),out var clear)
            ||clear.Revision!=receipt.Revision||ReadClear(row,clear).Floor!=prize.Floor)
            throw new InvalidDataException("冥灵奖励与清层记录不一致");
        return prize;
    }

    // 清层先落账，结算、回城和重新选角共用投递事务。已领取/删除的邮件也有永久投递记录。
    public static (LocalCharacter Character,LocalAssetsSnapshot Assets,long Mail) Deliver(LocalCharacter character,
        LocalAssetsSnapshot before,LocalGraveRewardTable table,DateTimeOffset now)
    {
        var row=new LocalAbaddonHistory(character.Id,character.Name,before.Receipts);
        var paid=before.Receipts.Values.Where(r=>r.Key.StartsWith("grave-mail:",StringComparison.Ordinal))
            .SelectMany(r=>JsonSerializer.Deserialize<Guid[]>(r.Input)!).ToHashSet();
        var due=before.Receipts.Values.Where(r=>r.Key.StartsWith("grave-prize:",StringComparison.Ordinal)
            &&!paid.Contains(Guid.ParseExact(r.Key["grave-prize:".Length..],"N")))
            .OrderBy(r=>r.Revision).Select(r=>ReadPrize(row,r)).Where(p=>p.Amount>0||p.Jar!=0).ToArray();
        if(due.Length==0)return (character,before,0);
        var gifts=ImmutableArray.CreateBuilder<LocalAssetGrant>();
        uint count=checked((uint)due.Sum(p=>p.Amount));
        if(count!=0)gifts.Add(new(table.Coin,count,new(0,0)));
        foreach(var prize in due.Where(p=>p.Jar!=0))
            gifts.Add(new(table.Jars.Single(t=>t.TemplateId==prize.Jar),1,new(0,0)));
        string key=$"grave-mail:{due[^1].Run:N}";
        var mail=LocalMailboxRules.Deliver(character.Id,character.Gameplay.Mailbox,key,
            new("希莫娜","冥灵之塔","冥灵之塔通关奖励已送达，请查收。",0,gifts.ToImmutable()),checked((uint)now.ToUnixTimeSeconds()));
        var receipt=new LocalRewardReceipt(key,JsonSerializer.Serialize(due.Select(p=>p.Run)),"mailed");
        return (character with {Gameplay=character.Gameplay with {Mailbox=mail.Next}},
            before with {Receipts=before.Receipts.Add(key,receipt)},mail.MailId);
    }
}

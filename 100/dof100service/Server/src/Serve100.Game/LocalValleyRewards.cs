using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalAltarClear(ushort Character,uint Dungeon,Guid Run,uint ElapsedMs);
/// <summary>选图界面、登录和回城时下发的次数与名册。</summary>
public sealed record LocalValleyView(int EndlessLeft,int UltimateLeft,bool GriefCleared,int GriefFloor,int GriefLeft,
    LocalGraveRoster? Grave,LocalDazzlementView? Dazzlement)
{
    // Old floor clears refer to a separate death. New floor rewards are self-contained.
    // ReadClear still validates the proof, its revision and the matching admission.
    public static IEnumerable<string> DeathKeys(LocalAbaddonHistory own)
        =>LocalDazzlementRules.Read<LocalGriefClear>(own,"grief-clear:")
            .Select(c=>c.Death).Where(key=>key.StartsWith("dungeon-death:",StringComparison.Ordinal));

    public static LocalValleyView Read(ImmutableArray<LocalAbaddonHistory> all,LocalCharacter character,DateTimeOffset now)
    {
        var own=all.Single(h=>h.Character==character.Id);
        long week=LocalOculusEntryRules.Periods(now).Week;
        int cleared=LocalGriefRules.Cleared(own);
        bool today=LocalValleyRewards.GriefClearedToday(own,now);
        return new(LocalValleyRewards.AltarLeft(own.Receipts,LocalValleyTowerRules.EndlessAltar,now),
            LocalValleyRewards.AltarLeft(own.Receipts,LocalValleyTowerRules.UltimateAltar,now),
            today,Math.Clamp(cleared+1,1,LocalGriefRules.TopFloor),
            // 免费次数用完后还能用邀请函继续，界面至少保留一次。
            today?0:Math.Max(1,LocalGriefRules.EnterableCount-LocalGriefRules.Spent(own,LocalGriefRules.Day([own],now))),
            LocalGraveRules.Allowed(character)?LocalGraveRunRules.Roster(all,character.Id,week):null,
            LocalValleyTowerRules.Allowed(character,LocalValleyTowerRules.Dazzlement)?LocalDazzlementRules.View(all,character.Id,now):null);
    }
}

public static class LocalValleyRewards
{
    private static string AltarPrefix(uint dungeon,DateTimeOffset now)
        =>$"valley-altar-entry:{LocalOculusEntryRules.Periods(now).Day}:{dungeon}:";
    private static int AltarEntries(ImmutableDictionary<string,LocalRewardReceipt> receipts,uint dungeon,DateTimeOffset now)
    {
        string prefix=AltarPrefix(dungeon,now);
        return receipts.Keys.Count(k=>k.StartsWith(prefix,StringComparison.Ordinal));
    }
    public static int AltarLeft(ImmutableDictionary<string,LocalRewardReceipt> receipts,uint dungeon,DateTimeOffset now)
        =>LocalPlayPolicy.Current.UnlimitedEntries?LocalValleyTowerRules.AltarDailyEntries
            :Math.Max(0,LocalValleyTowerRules.AltarDailyEntries-AltarEntries(receipts,dungeon,now));
    public static string NextAltarKey(ImmutableDictionary<string,LocalRewardReceipt> receipts,uint dungeon,DateTimeOffset now)
    {
        if(AltarLeft(receipts,dungeon,now)==0)throw new InvalidDataException("今天的 3 次进入次数已用完，早上 6 点重置。");
        return AltarPrefix(dungeon,now)+(AltarEntries(receipts,dungeon,now)+1);
    }
    public static string AltarClearKey(Guid run)=>$"valley-altar-clear:{run:N}";
    /// <summary>本角色在这座祭坛的最快通关时间，包含刚完成的这一局。</summary>
    public static uint AltarBest(LocalAbaddonHistory own,uint dungeon,uint elapsed)
        =>LocalDazzlementRules.Read<LocalAltarClear>(own,"valley-altar-clear:").Where(c=>c.Dungeon==dungeon)
            .Select(c=>c.ElapsedMs).Append(elapsed).Min();

    public static bool GriefClearedToday(LocalAbaddonHistory own,DateTimeOffset now)
    {
        if(LocalPlayPolicy.Current.UnlimitedEntries)return false;
        long day=LocalGriefRules.Day([own],now);
        return own.Receipts.Values.Where(r=>r.Key.StartsWith("grief-clear:",StringComparison.Ordinal))
            .Any(r=>LocalGriefRules.ReadEntry(own,LocalGriefRules.ReadClear(own,r).Run).Day==day);
    }
    /// <summary>同一牌位的各行共用一次万分位抽取，未覆盖的尾段为空牌。</summary>
    public static ImmutableArray<LocalValleyPrize> GriefPrizes(LocalDungeonDefinition floor,Random random)
    {
        var totals=new Dictionary<uint,uint>();
        foreach(var slot in floor.GriefRewardSlots)
        {
            uint draw=(uint)random.Next(10000);
            foreach(var row in slot.Choices)
            {
                if(draw>=row.Weight){draw-=row.Weight;continue;}
                totals[row.Item]=checked(totals.GetValueOrDefault(row.Item)+row.Quantity);
                break;
            }
        }
        return [..totals.Select(row=>new LocalValleyPrize(row.Key,row.Value))];
    }

    private static ImmutableArray<LocalAssetGrant> Grants(IEnumerable<LocalValleyPrize> prizes,Func<uint,LocalItemTemplate?> templates,
        DateTimeOffset now,bool mail)
    {
        var grants=ImmutableArray.CreateBuilder<LocalAssetGrant>();
        foreach(var prize in prizes.GroupBy(p=>p.Item))
        {
            var template=templates(prize.Key);
            if(template is null||template.TemplateId!=prize.Key||!LocalItemRules.ValidTemplate(template))
                throw new InvalidDataException($"奖励物品 {prize.Key} 没有可用的模板。");
            uint left=(uint)prize.Sum(p=>p.Count);
            uint size=template.Kind!=LocalItemKind.Stackable?1:mail?template.StackLimit:left;
            for(;left>0;left-=Math.Min(left,size))
            {
                var grant=LocalGiftBoxRules.Grant(template,Math.Min(left,size),now);
                grants.Add(mail?grant with {Detail=[]}:grant);
            }
        }
        return grants.ToImmutable();
    }
    public static (LocalCharacter Character,LocalAssetsSnapshot Assets,long MailId) Mail(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,ImmutableArray<LocalValleyPrize> prizes,LocalRewardReceipt receipt,string sender,string title,string body,
        Func<uint,LocalItemTemplate?> templates,DateTimeOffset now)
    {
        var mail=LocalMailboxRules.DeliverValley(character.Id,character.Gameplay.Mailbox,receipt.Key,new(sender,title,body,0,Grants(prizes,templates,now,true)),now);
        if(!mail.Created)throw new InvalidDataException("Valley reward mail exists without its receipt");
        var next=character with {Gameplay=character.Gameplay with {Mailbox=mail.Next}};
        return (next,LocalAssetMutations.PlanChange(account,before,[],[],new(),receipt,next),mail.MailId);
    }
    /// <summary>奖励优先进背包，放不下时整份寄到本角色邮箱。</summary>
    public static (LocalCharacter Character,LocalAssetsSnapshot Assets,long MailId) Pay(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,ImmutableArray<LocalValleyPrize> prizes,LocalRewardReceipt receipt,string title,
        Func<uint,LocalItemTemplate?> templates,DateTimeOffset now)
    {
        try{return (character,LocalAssetMutations.PlanChange(account,before,[],Grants(prizes,templates,now,false),new(),receipt,character),0);}
        catch(InvalidDataException error) when(error.Message==LocalAssetMutations.DestinationFullReason
            ||error.Data[nameof(LocalAssetLimitKind)] is LocalAssetLimitKind.Weight)
        {
            return Mail(account,before,character,prizes,receipt,"亡者峡谷",title,"领取时背包空间不足，奖励已随信寄出。",templates,now);
        }
    }
    /// <summary>金币直接入账，超出携带上限的部分舍去；物品放不下时整份寄到本角色邮箱，任务物品仍进背包。</summary>
    public static (LocalCharacter Character,LocalAssetsSnapshot Assets,long MailId) PayAltar(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAltarPrizePlan prize,ImmutableArray<LocalAssetGrant> quest,LocalRewardReceipt receipt,string title,DateTimeOffset now)
    {
        if(quest.IsDefault)quest=[];
        var wallet=new LocalWalletChange(Gold:LocalQuestsRules.GoldReward(character,before,prize.Gold));
        try{return (character,LocalAssetMutations.PlanChange(account,before,[],quest.AddRange(prize.Grants),wallet,receipt,character),0);}
        catch(InvalidDataException error) when(error.Message==LocalAssetMutations.DestinationFullReason
            ||error.Data[nameof(LocalAssetLimitKind)] is LocalAssetLimitKind.Weight)
        {
            var mail=LocalMailboxRules.DeliverValley(character.Id,character.Gameplay.Mailbox,receipt.Key,
                new("亡者峡谷",title,"领取时背包空间不足，奖励已随信寄出。",0,
                    prize.Grants.Select(g=>g with {Detail=[]}).ToImmutableArray()),now);
            if(!mail.Created)throw new InvalidDataException("Valley reward mail exists without its receipt");
            var next=character with {Gameplay=character.Gameplay with {Mailbox=mail.Next}};
            return (next,LocalAssetMutations.PlanChange(account,before,[],quest,wallet,receipt,next),mail.MailId);
        }
    }
}

public static partial class LocalMailboxRules
{
    // 奖励可能带封装或删除时间，附件须和直接入包时一致。
    internal static (LocalMailboxState Next,long MailId,bool Created) DeliverValley(ushort recipient,LocalMailboxState mailbox,
        string key,LocalSystemMailDraft draft,DateTimeOffset now)
        =>DeliverCore(recipient,mailbox,key,draft,checked((uint)now.ToUnixTimeSeconds()),false,true);
}

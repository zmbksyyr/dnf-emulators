using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

/// <summary>一条活动进度。Type 沿用 PVF 畅玩探索任务的 [type] 编号。</summary>
public readonly record struct LocalActivityFact(byte Type,int Amount=1,uint Dungeon=0);

/// <summary>判断进度需要的 PVF 事实。实现可以读资源，所以只在打开写事务之前调用。</summary>
public interface ILocalActivityCatalog
{
    bool Recommended(uint dungeon,byte level);
    bool JoustReady=>false;
    int? Rarity(uint template);
}

/// <summary>
/// 活动进度只从已经通过校验的玩法改动里取：新写入的收据、疲劳差额和分解计划。
/// 不接受客户端自报的数量，也不因为解析不了某条收据而拒绝玩法本身。
/// </summary>
public static class LocalActivityFacts
{
    /// <summary>通关一次副本，带副本号。不是 PVF 的 [type] 编号，每次通关只产生一条。</summary>
    public const byte DungeonClear=200;
    /// <summary>畅玩探索增益对应的史诗已落地，Amount 是本局入场选定的增益编号。</summary>
    public const byte ExplorationBuffUsed=201;
    public const byte MileageStones=202,MileageExp=203,MileageBags=204,MileageBoxes=205;
    public const byte BladeMonster=206,BladeNormal=207,BladeGear=208,BladeDisassembly=209;
    public const byte DanjinGold=210,DanjinEpic=211;
    public static ImmutableArray<LocalActivityFact> Disassembled(int count,int blade)
        =>blade>0?[new(4,count),new(BladeDisassembly,blade)]:[new(4,count)];
    // 智慧的引导、裂缝注视者、终末的引导、暗黑神殿、痛苦地下室、黑鸦之境普通地下城。
    private static readonly ImmutableHashSet<uint> EpicDungeons=[100000151,100002511,100002512,100000178,100000179,100000180,100000181,
        100000522,100000523,100000524,100000525];
    // 黑鸦之境四种模式和流放者山脉三种模式的终图。
    private static readonly ImmutableHashSet<uint> WeeklyFinals=[LocalBlackCrowRules.DungeonId,LocalBlackCrowRules.PartyDungeonId,
        LocalBlackCrowRules.GuideDungeonId,LocalBlackCrowRules.SquadDungeonId,100000381,100000386,100002668];
    private sealed record RaidInput(uint Dungeon);
    private sealed record RaidResult(bool Finished);

    public static ImmutableArray<LocalActivityFact> Collect(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot after,LocalEquipmentDisassemblyPlan? disassembly,ILocalActivityCatalog? catalog)
        =>CollectAdditions(account,character,after,disassembly,catalog,
            LocalReceiptAdditions.Enumerate(before,after).Select(pair=>pair.Key));

    public static ImmutableArray<LocalActivityFact> CollectAdditions(LocalAccountSnapshot account,LocalCharacter character,
        LocalAssetsSnapshot after,LocalEquipmentDisassemblyPlan? disassembly,ILocalActivityCatalog? catalog,IEnumerable<string> additions)
    {
        if(account.Selected is not {} previous)return [];
        var facts=ImmutableArray.CreateBuilder<LocalActivityFact>();
        int fatigue=LocalBattlePassGameplayEvents.FatigueSpent(previous,character);
        if(fatigue>0)facts.Add(new(22,fatigue));
        if(disassembly is not null)facts.AddRange(Disassembled(disassembly.Request.Slots.Length,disassembly.BladeCount));
        bool Recommended(uint dungeon)=>catalog?.Recommended(dungeon,previous.Level)==true;
        foreach(var key in additions)
        {
            var receipt=after.Receipts[key];
            if(key.StartsWith("dungeon-death:",StringComparison.Ordinal))
            {
                if(Read<LocalDungeonDeathReceiptInput>(receipt.Input) is not {Dummy:false} death||death.Code==LocalJoustHunt.Monster)continue;
                bool recommended=Recommended(death.Dungeon);
                if(recommended)facts.Add(new(8));
                if(Read<LocalDungeonDeathReceiptResult>(receipt.Result) is not {} killed)continue;
                // 智慧的柱子可晚于通关。按本局掉落源的新死亡收据核对，不以通关或拾取代替出货。
                if((death.Dungeon==LocalWisdomRules.Dungeon&&death.Code==LocalWisdomRules.PillarMarker
                        ||death.Dungeon==LocalWisdomRules.Watcher&&LocalWisdomRules.IsWatcherBoss(death.Dungeon,death.Code))
                    &&after.Receipts.TryGetValue($"wisdom-entry:{death.RunId:N}",out var entry)
                    &&Read<LocalWisdomEntryInput>(entry.Input) is {Reward:{} plan}&&plan.BuffDropped(killed.Drops))
                    facts.Add(new(ExplorationBuffUsed,plan.Buff.Kind));
                if(LocalBladeStory.IsBlade(previous)&&LocalBladeFestivalRules.Area(death.Dungeon)&&death.CleanupBossActor==0
                    &&death.ScriptTerminal is null&&death.SummonedActor is null)
                {
                    facts.Add(new(BladeMonster,(int)death.Code,death.Dungeon));
                    if(death.Type==0)facts.Add(new(BladeNormal,1,death.Dungeon));
                }
                Experience(killed.ExperienceAward);
                if(!killed.DungeonCleared)continue;
                // 三种引导图的 C46 仅展示结果，首次通关的死亡收据是唯一结算凭据。
                if(LocalWisdomRules.Supported(death.Dungeon))Clear(death.Dungeon,recommended);
                if(WeeklyFinals.Contains(death.Dungeon))facts.Add(new(24));
                // 洞察之眼分场景推进，以结算为准。
                if(!LocalOculusRewardRules.Supported(death.Dungeon))facts.Add(new(DungeonClear,1,death.Dungeon));
            }
            else if(key.StartsWith("dungeon-settlement:v1:",StringComparison.Ordinal)&&key.EndsWith(":result",StringComparison.Ordinal))
            {
                if(Read<LocalDungeonSettlementReceiptInput>(receipt.Input) is not {} settled)continue;
                uint dungeon=LocalStormLaneRules.Supported(settled.Dungeon)?100000003:settled.Dungeon;
                Clear(dungeon,Recommended(settled.Dungeon));
                if(Read<LocalDungeonSettlementReceiptResult>(receipt.Result) is {} awards)
                    Experience((long)awards.ClearExperienceAward+awards.RankExperienceAward);
                if(!LocalOculusRewardRules.Supported(settled.Dungeon))continue;
                facts.Add(new(24));
                facts.Add(new(DungeonClear,1,settled.Dungeon));
            }
            else if(key.StartsWith("evildom-war:",StringComparison.Ordinal)
                ||key.StartsWith("siroco-clear:",StringComparison.Ordinal)&&key.EndsWith(":"+LocalSirocoChallenge.Last,StringComparison.Ordinal))
                facts.Add(new(24));
            // 漩涡和普雷完成时同写主回执和日、周次数。只从终局主回执推进一次。
            else if(key.StartsWith(LocalClassicRewards.ClearPrefix,StringComparison.Ordinal))
            {
                if(Read<RaidResult>(receipt.Result) is {Finished:true}&&Read<RaidInput>(receipt.Input) is {} classic
                    &&LocalClassicRewards.IsFinalMap(classic.Dungeon))facts.Add(new(20));
            }
            else if(key.StartsWith("siroco:clear:v1:",StringComparison.Ordinal))Raid(receipt,15,100000411);
            else if(key.StartsWith("ozma-guide:clear:v1:",StringComparison.Ordinal))Raid(receipt,20,LocalOzmaRun.Throne);
            else if(key.StartsWith("dungeon-special:",StringComparison.Ordinal))
                facts.Add(new(7,1,uint.TryParse(key.Split(':')[1],out uint special)?special:0));
            else if(key.StartsWith(LocalMileageRules.ReceiptPrefix,StringComparison.Ordinal)
                &&Read<LocalMileageAudit>(receipt.Input) is {Kind:"buy",Skus.IsDefaultOrEmpty:false} buy)
            {
                int bags=buy.Skus.Count(id=>id==1000263);
                if(bags>0)facts.Add(new(MileageBags,bags));
            }
            else if(key.StartsWith("quest:",StringComparison.Ordinal)||key.StartsWith("quest-daily:",StringComparison.Ordinal))
            {
                if(Read<LocalQuestCompletionReceipt>(receipt.Result) is {GmReady:false} quest)Experience(quest.ExperienceAward);
            }
            else if(key.StartsWith("dungeon-pickup:",StringComparison.Ordinal))
            {
                var pickup=Read<LocalDungeonPickupReceiptInput>(receipt.Input);
                bool journey=LocalFestivalCalendar.Active(389);
                if(journey&&pickup is {Drop.Reward.Gold:>0})facts.Add(new(DanjinGold));
                if(pickup is not {Drop.Reward:{Template:{} item} reward})continue;
                if(item.TemplateId==490020105)facts.Add(new(MileageStones,(int)Math.Min(300u,reward.ItemCount)));
                if(item.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment))continue;
                if(LocalBladeStory.IsBlade(previous)&&LocalBladeFestivalRules.Area(pickup.Dungeon)&&LocalBladeEquipment.Contains(item.TemplateId))
                    facts.Add(new(BladeGear,1,pickup.Dungeon));
                facts.Add(new(6));
                if(journey)
                {
                    if(reward.Mythology!=null)facts.Add(new(DanjinEpic,10));
                    else if(catalog?.Rarity(item.TemplateId)==4)facts.Add(new(DanjinEpic));
                }
                if(!EpicDungeons.Contains(pickup.Dungeon))continue;
                if(reward.Mythology is not null)facts.Add(new(27,50));
                else if(catalog?.Rarity(item.TemplateId)==4)facts.Add(new(27));
            }
        }
        return facts.ToImmutable();

        void Clear(uint dungeon,bool recommended)
        {
            facts.Add(new(18,1,dungeon));
            if(recommended)facts.Add(new(5));
        }

        void Experience(long amount)
        {
            if(amount>0)facts.Add(new(MileageExp,(int)Math.Min(5_000_000,amount)));
        }

        // 攻坚战每张图都写收据，只有终图算一次通关。引导/单人 +2，普通 +5。
        void Raid(LocalRewardReceipt receipt,int points,uint guideFinal)
        {
            if(Read<RaidResult>(receipt.Result) is not {Finished:true}||Read<RaidInput>(receipt.Input) is not {} input)return;
            facts.Add(new(20));
            facts.Add(new(21,points+(input.Dungeon==guideFinal?2:5)));
        }
    }
    private static T? Read<T>(string value) where T:class
    {
        try{return JsonSerializer.Deserialize<T>(value);}
        catch(JsonException){return null;}
    }
}

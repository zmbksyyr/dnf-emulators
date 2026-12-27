using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

// 普通超时空之战是独立的七房副本，不使用漩涡的攻坚入场、周次数或翻牌表。
public static class LocalNormalFiend
{
    public const uint Dungeon=400000016,Ticket=490007844,Particle=10306750,Song=10308807;
    public const string Policy="NormalFiend/clear-v1";

    public static LocalDungeonCompletionRewardPlan Reward(LocalDungeonDefinition definition,LocalItemTemplate particle,
        LocalItemTemplate song,uint particles)
    {
        var now=DateTimeOffset.UtcNow;
        LocalDungeonCompletionItemReward Row(LocalItemTemplate template,uint count)
        {
            var grant=LocalGiftBoxRules.Grant(template,count,now);
            return new(template,count,grant.Attributes,grant.Raw119,[]);
        }
        return new(Policy,definition.ResourceHash,definition.Id,definition.MazeIndex,0,particles+50,
            [Row(particle,particles),Row(song,50)]){SongWeek=LocalOculusEntryRules.Periods(now).Week};
    }

    // 不渝之咏：本周四 06:00 起，角色 650、账号 4000，持有上限 4000。
    public static LocalDungeonCompletionRewardPlan Limit(LocalDungeonCompletionRewardPlan reward,LocalAssetsSnapshot assets,
        ImmutableArray<LocalAbaddonHistory> history,DateTimeOffset now)
    {
        if(reward.Items is not [_,{Count:50}]||!Valid(reward))
            throw new InvalidDataException("Normal Fiend reward source is invalid");
        long week=LocalOculusEntryRules.Periods(now).Week;
        uint songs=SongAllowance(assets,history,week,50);
        var result=reward with {SongWeek=week,Total=reward.Items[0].Count+songs,Items=songs==0?[reward.Items[0]]:
            [reward.Items[0],reward.Items[1] with {Count=songs}]};
        LocalDungeonCompletionRewardRules.Validate(result);
        return result;
    }

    internal static uint SongAllowance(LocalAssetsSnapshot assets,ImmutableArray<LocalAbaddonHistory> history,long week,uint requested)
    {
        long own=0,total=0;
        foreach(var hero in history)
        foreach(var row in hero.Receipts.Values)
        {
            long count;
            if(row.Key.StartsWith("classic-raid:clear:v1:",StringComparison.Ordinal))
            {
                var credit=JsonSerializer.Deserialize<LocalClassicRewards.SongCredit>(row.Result);
                if(credit?.SongWeek!=week)continue;
                count=credit.Songs;
            }
            else
            {
                if(!row.Key.EndsWith(":result",StringComparison.Ordinal)||!row.Grants.Any(g=>g.TemplateId==Song))continue;
                if(JsonSerializer.Deserialize<LocalDungeonSettlementReceiptResult>(row.Result)?.CompletionReward?.SongWeek!=week)continue;
                count=row.Grants.Where(g=>g.TemplateId==Song).Sum(g=>(long)g.Granted);
            }
            total+=count;
            if(hero.Character==assets.CharacterId)own+=count;
        }
        long held=LocalItemRules.All(assets).Where(i=>i.Template.TemplateId==Song).Sum(i=>(long)i.Count);
        return (uint)Math.Clamp(Math.Min(650-own,4000-Math.Max(total,held)),0,requested);
    }
    public static bool Valid(LocalDungeonCompletionRewardPlan plan)=>plan.Policy==Policy&&plan.DungeonId==Dungeon
        &&plan.SongWeek>0&&plan.Items.Length is 1 or 2
        &&plan.Items[0] is {Template.TemplateId:Particle,Count:>=4 and <=6}
        &&(plan.Items.Length==1||plan.Items[1] is {Template.TemplateId:Song,Count:>0 and <=50});
}

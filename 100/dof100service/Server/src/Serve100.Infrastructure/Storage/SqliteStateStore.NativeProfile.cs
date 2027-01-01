using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    private sealed record QuestSave(QuestCounter[] Active,ushort[] Completed);
    private sealed record QuestCounter(ushort Id,uint Value);
    private sealed record SkillPoints(int Sp,int Tp,int? OtherSp,int? OtherTp);
    private sealed record SkillBonus(int Sp,int Tp);
    private sealed record SkillPage(ImmutableArray<LocalLearnedSkill> Skills);
    private sealed record SkillSave(byte Style,SkillPage First,SkillPage Second,byte[]? Configuration,Dictionary<ushort,byte[]>? Commands);

    private static LocalQuestState RestoreQuests(LocalQuestCatalog catalog,QuestSave saved,ushort id,List<string> warnings)
    {
        var completed=saved.Completed.Distinct().ToImmutableDictionary(key=>key,_=>(byte)1);
        if(completed.Keys.Any(k=>k is 0 or >=30000))throw new InvalidDataException("已完成任务编号越界。");
        var active=ImmutableDictionary.CreateBuilder<ushort,LocalActiveQuest>();
        foreach(var quest in saved.Active)
        {
            if(completed.ContainsKey(quest.Id)||active.ContainsKey(quest.Id))
                throw new InvalidDataException($"角色 {id} 的任务状态冲突。");
            try
            {
                var definition=catalog.Get(quest.Id)??throw new InvalidDataException("未找到对应 PVF 任务。");
                active.Add(quest.Id,LocalQuestsRules.ImportActive(definition,quest.Value));
            }
            catch(InvalidDataException)
            {
                warnings.Add($"角色 {id} 的活动任务 {quest.Id} 缺少本服所需的进度依据，未自动接取。");
            }
        }
        return new(active.ToImmutable(),completed);
    }

    private static LocalGameplayProfile RestoreSkills(LocalGameplayProfile profile,string json,bool unlocked,SkillPoints? exact,
        LocalProgressionCatalog growth,LocalSkillCatalog catalog,byte job,byte level,ushort id,List<string> warnings,string? bonusJson,
        ImmutableDictionary<ushort,bool>? otherSwitches)
    {
        var state=JsonSerializer.Deserialize<SkillSave>(json)??throw new InvalidDataException("技能记录无效。");
        var bonus=bonusJson==null?new SkillBonus(0,0):JsonSerializer.Deserialize<SkillBonus>(bonusJson)!;
        if(state.Style>1)throw new InvalidDataException("未知技能页。");
        var current=state.Style==0?state.First:state.Second;
        var other=state.Style==0?state.Second:state.First;
        unlocked|=exact?.OtherSp!=null;
        if(exact==null)
            warnings.Add($"角色 {id} 的可用 SP/TP 按本服 PVF、技能等级和成品加成折算，未取得原版剩余点数快照。");
        LocalSkillBuild Page(SkillPage page,int? exactSp,int? exactTp)
        {
            LocalSkillsRules.Validate(page.Skills);
            if(exactSp.HasValue&&exactTp.HasValue)
                return new(page.Skills,checked((ushort)exactSp.Value),checked((ushort)exactTp.Value));
            long sp=bonus.Sp,tp=bonus.Tp;
            for(byte lvl=2;lvl<=level;lvl++)
            {
                sp+=growth.SkillPointsAtLevel(lvl);
                tp+=growth.TraitPointsAtLevel(lvl);
            }
            var grow=profile.Progression.GrowType;
            var grants=(grow&15)!=0 && catalog.SupportsBranch(job,(byte)(grow&15))
                ?catalog.AdvancementGrants(job,level,grow).ToDictionary(s=>s.Id,s=>s.Level):[];
            foreach(var skill in page.Skills)
            {
                var def=catalog.Get(job,skill.Id);
                if(def is null||!def.Purchasable)continue;
                int free=Math.Max(def.FreeLevel,grants.GetValueOrDefault(skill.Id));
                for(int rank=free+1;rank<=skill.Level;rank++)
                {
                    if(def.UsesTp)tp-=def.TpCost(rank);
                    else if(!def.Costs.IsDefaultOrEmpty)sp-=def.Cost(rank,profile.Quests);
                }
            }
            return new(page.Skills,(ushort)Math.Clamp(sp,0,65535),(ushort)Math.Clamp(tp,0,65535));
        }
        var build=Page(current,exact?.Sp,exact?.Tp);
        var restored=profile with {
            Skills=build.Skills,Progression=profile.Progression with {Sp=build.Sp,Tp=build.Tp},
            SkillStyles=unlocked?new(state.Style,Page(other,exact?.OtherSp,exact?.OtherTp) with {SkillSwitches=otherSwitches}):null,
            CommandLocks=state.Configuration?.ToImmutableArray(),
            SkillCommands=state.Commands?.ToImmutableDictionary(entry=>entry.Key,entry=>entry.Value.ToImmutableArray())
        };
        LocalSkillBuilds.Validate(restored);
        LocalSkillStyles.Validate(restored);
        return restored;
    }
}

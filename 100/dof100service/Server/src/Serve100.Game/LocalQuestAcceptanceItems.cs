using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalQuestAcceptItem(ushort Slot,uint Template,uint Count);

// The accepted quest and these ordinary quest-bag grants share the gameplay
// transaction. Already-active acceptance never calls Plan. On a fresh acceptance
// fill only the declared missing quantity, retaining existing stacks and identities.
public static class LocalQuestAcceptanceItems
{
    private static bool EarlyStory(LocalQuestDefinition q)=>q is
        {Grade:"epic" or "sub",MinimumLevel:>=1 and <=50,UnsupportedReason:null};

    // 与 LevelStory.Transfers 一样，只结转已完成剧情的专用道具。PVF 固定奖励
    // 减去已交付量，再由 Grant 扣掉持有量。普通材料、掉落物与可选奖励不补。
    internal static LocalAssetsSnapshot StoryMaterials(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter accepted,LocalQuestDefinition quest,ILocalQuestCatalog quests,Func<uint,LocalItemTemplate?> items)
    {
        var state=accepted.Gameplay.Quests;
        if(!EarlyStory(quest))return before;
        if(quest.Kind==LocalQuestKind.QuestClear)
        {
            // 有序子任务可能直接由接父任务或交上一步挂上，没有独立的 C31。
            if(quests.Get(quest.Children.FirstOrDefault(state.Active.ContainsKey)) is not {} child
                ||child.Parent!=quest.Id||!EarlyStory(child))return before;
            quest=child;
        }
        if(quest.Kind is not (LocalQuestKind.Seeking or LocalQuestKind.SeekAndMeetNpc)
            ||state.Active.GetValueOrDefault(quest.Id) is not {GmReady:false}
            ||state.Cleared.GetValueOrDefault(quest.Id)!=0)return before;
        var due=ImmutableArray.CreateBuilder<LocalQuestItemRequirement>();
        foreach(var material in quest.Materials)
        {
            uint id=material.Template;
            if(quest.DropRules.Any(r=>r.Template==id)||items(id) is not
                {Kind:LocalItemKind.Stackable,FirstBagSlot:177,LastBagSlot:232})continue;
            long earned=0;
            foreach(var (completed,flag) in state.Cleared)
            {
                if(flag==0||quests.Get(completed) is not {} source||!EarlyStory(source))continue;
                foreach(var reward in source.Rewards)if(reward.Template==id)earned+=reward.Count;
                foreach(var used in source.Materials)if(used.Template==id)earned-=used.Count;
            }
            if(earned>0)due.Add(new(id,(uint)Math.Min(earned,material.Count)));
        }
        return Grant(account,before,accepted,quest,due.ToImmutable(),items);
    }

    public static LocalAssetsSnapshot Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter accepted,LocalQuestDefinition quest,Func<uint,LocalItemTemplate?> items)
    {
        if(quest.AcceptItems.IsDefaultOrEmpty)return before;
        if(!before.Current(account)||account.Selected is not {} prior||accepted.Id!=prior.Id
            ||prior.Gameplay.Quests.Active.ContainsKey(quest.Id)||!accepted.Gameplay.Quests.Active.ContainsKey(quest.Id))
            throw new InvalidDataException("Acceptance items require a newly accepted quest on the current owner");
        if(quest.UnsupportedReason is not null||quest.Kind!=LocalQuestKind.Seeking||quest.AcceptItems.Length>31
            ||quest.AcceptItems.Select(i=>i.Template).Distinct().Count()!=quest.AcceptItems.Length)
            throw new InvalidDataException("Acceptance items require bounded unique collection materials");
        return Grant(account,before,accepted,quest,quest.AcceptItems,items);
    }
    private static LocalAssetsSnapshot Grant(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter accepted,LocalQuestDefinition quest,ImmutableArray<LocalQuestItemRequirement> required,
        Func<uint,LocalItemTemplate?> items)
    {
        var grants=ImmutableArray.CreateBuilder<LocalAssetGrant>();
        foreach(var item in required)
        {
            if(item.Template==0||item.Count==0||!quest.Materials.Any(m=>m.Template==item.Template&&m.Count>=item.Count))
                throw new InvalidDataException("Acceptance item is not a required collection material");
            ulong held=LocalItemRules.All(before).Where(i=>i.Location==0&&i.Template.TemplateId==item.Template)
                .Aggregate(0UL,(sum,i)=>checked(sum+i.Count));
            if(held>=item.Count)continue;
            var template=items(item.Template)??throw new InvalidDataException("Acceptance item template is unprepared");
            if(template.TemplateId!=item.Template||template.Kind!=LocalItemKind.Stackable
                ||template.FirstBagSlot!=177||template.LastBagSlot!=232||template.AccountCommonInventory
                ||template.ResourceExpiration is not null||!LocalItemRules.ValidTemplate(template))
                throw new InvalidDataException("Acceptance item requires an ordinary unexpired quest-bag template");
            grants.Add(new(template,checked((uint)(item.Count-held)),new(0,0)));
        }
        return grants.Count==0?before:LocalAssetsRules.PlanChange(account,before,[],grants.ToImmutable(),new(),nextCharacter:accepted);
    }

    // CMD31 consumes absolute counts, not the granted delta. Project materialized
    // inventory only, including existing stacks when an acceptance is replayed.
    public static ImmutableArray<LocalQuestAcceptItem> Project(LocalQuestDefinition quest,LocalAssetsSnapshot assets)
    {
        var ids=quest.AcceptItems.Select(i=>i.Template).ToHashSet();
        if(EarlyStory(quest)&&(quest.Kind is LocalQuestKind.Seeking or LocalQuestKind.SeekAndMeetNpc))
            foreach(var item in quest.Materials)
                if(!quest.DropRules.Any(r=>r.Template==item.Template))ids.Add(item.Template);
        if(ids.Count==0)return [];
        var rows=LocalItemRules.All(assets).Where(i=>i.Location==0&&ids.Contains(i.Template.TemplateId)
            &&i.Template.FirstBagSlot==177).OrderBy(i=>i.Slot).ToArray();
        if(rows.Length>56||rows.Any(i=>i.InstanceId==Guid.Empty||i.Slot is <177 or >232||i.Count==0
            ||i.Template.Kind!=LocalItemKind.Stackable||i.Template.ResourceExpiration is not null||i.Attributes.ExpiresAt is not null))
            throw new InvalidDataException("Acceptance projection requires committed ordinary quest items");
        return rows.Select(i=>new LocalQuestAcceptItem(i.Slot,i.Template.TemplateId,i.Count)).ToImmutableArray();
    }
}

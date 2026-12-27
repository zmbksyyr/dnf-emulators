using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalQuestAcceptItem(ushort Slot,uint Template,uint Count);

// The accepted quest and these ordinary quest-bag grants share the gameplay
// transaction. Already-active acceptance never calls Plan. On a fresh acceptance
// fill only the declared missing quantity, retaining existing stacks and identities.
public static class LocalQuestAcceptanceItems
{
    // 20 级的“完成过去的任务”会跳过 19 级 3169，留下完成标记但不发人偶之心。
    // 只恢复已跳过的前置任务所需的绑定交付物，不重发装备或其他奖励。
    internal static LocalAssetsSnapshot RogerMaterials(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter accepted,LocalQuestDefinition quest,ILocalQuestCatalog quests,Func<uint,LocalItemTemplate?> items)
    {
        if(quest is not {Id:3173,Grade:"epic",Kind:LocalQuestKind.SeekAndMeetNpc,Data:[10164787,1,10164789,1,29]}
            ||!accepted.Gameplay.Quests.Active.ContainsKey(3173))return before;
        var state=accepted.Gameplay.Quests;
        if(state.Cleared.GetValueOrDefault((ushort)3173)!=0
            ||!new ushort[]{3169,3170,3171,3172}.All(id=>state.Cleared.GetValueOrDefault(id)!=0))return before;
        var missing=ImmutableArray.CreateBuilder<LocalQuestItemRequirement>();
        foreach(var (id,material) in new (ushort,uint)[]{(3169,10164787),(3171,10164789)})
        {
            var required=new LocalQuestItemRequirement(material,1);
            if(quests.Get(id) is not {Grade:"epic"} source||!quest.Materials.Contains(required)
                ||!source.Rewards.Contains(required)&&!source.RewardRows.Any(row=>row.Item==required)
                ||before.Receipts.ContainsKey(LocalDailyQuestRules.CompletionKey(accepted.Gameplay,source)))continue;
            missing.Add(required);
        }
        return Grant(account,before,accepted,quest,missing.ToImmutable(),items);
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
        var rowsToSend=quest is {Id:3173,Kind:LocalQuestKind.SeekAndMeetNpc,Data:[10164787,1,10164789,1,29]}
            ?quest.Materials:quest.AcceptItems;
        if(rowsToSend.IsDefaultOrEmpty)return [];
        var ids=rowsToSend.Select(i=>i.Template).ToHashSet();
        var rows=LocalItemRules.All(assets).Where(i=>i.Location==0&&ids.Contains(i.Template.TemplateId)).OrderBy(i=>i.Slot).ToArray();
        if(rows.Length>56||rows.Any(i=>i.InstanceId==Guid.Empty||i.Slot is <177 or >232||i.Count==0
            ||i.Template.Kind!=LocalItemKind.Stackable||i.Template.ResourceExpiration is not null||i.Attributes.ExpiresAt is not null))
            throw new InvalidDataException("Acceptance projection requires committed ordinary quest items");
        return rows.Select(i=>new LocalQuestAcceptItem(i.Slot,i.Template.TemplateId,i.Count)).ToImmutableArray();
    }
}

using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Shared intact-item acquisition for monster-local and independent drops.</summary>
internal static class LocalMonsterDropItemTemplates
{
    internal static ImmutableDictionary<uint,LocalItemTemplate> Prepare(PvfResourceProvider resources,
        LocalPvfItemTemplates items,IEnumerable<uint> selected)
    {
        var stackable=resources.ReadCommerceIndex("stackable").Entries;
        var equipment=resources.ReadCommerceIndex("equipment").Entries;
        // Missing identities remain in the caller's lottery. Preparing the
        // available subset must not disable the whole independent table.
        var existing=selected.Distinct().Order().Where(id=>stackable.ContainsKey(id)||equipment.ContainsKey(id)).ToArray();
        items.Prepare(existing);
        foreach(uint id in existing)
        {
            if(items.Get(id) is not null||equipment.ContainsKey(id))continue;
            string path=stackable[id],text=resources.ReadText(path,1024*1024);
            LocalItemTemplate template;
            try{template=LocalPvfGiftItemTemplates.Parse(id,false,text,resources.Probe(path).Sha256,monsterTemplateSource:true);}
            catch(InvalidDataException){continue;}
            if(Supported(template))items.RegisterGiftTemplates([template]);
        }
        return existing.Where(id=>items.Get(id) is {} t&&Supported(t))
            .ToImmutableDictionary(id=>id,id=>items.Get(id)!);
    }

    internal static bool Supported(LocalItemTemplate t)=>LocalItemRules.ValidTemplate(t)
        &&t.Kind is LocalItemKind.Stackable or LocalItemKind.Equipment or LocalItemKind.Weapon
        &&t.ResourceExpiration is null&&t.RelativeLifetimeSeconds==0&&!t.DailyDeletion
        &&t.WeeklyDeletionDay is null&&!t.FatigueTimeMonthlyDeletion&&!t.AccountCommonInventory
        &&!t.CashPackage&&!t.CashPackageReward&&!t.FateCollection&&!t.PetConsumable
        &&!t.AccountAfterFirstTrade&&t.MythologyHash is null;
}

using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Welcome rewards share the ordinary C160 gift catalog and its prepared dependencies.</summary>
public sealed partial class LocalPvfItemTemplates
{
    private sealed class SupportItems(ImmutableArray<LocalItemTemplate> rewards):ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>rewards.FirstOrDefault(r=>r.TemplateId==id);
    }
    public ILocalItemTemplates SupportRewards {get;private set;}=new SupportItems([]);
    public void PrepareSupportGifts(PvfResourceProvider provider,LocalCommerceCatalog commerce)
    {
        LocalSupportGiftCatalog.ValidateEvent(provider);
        var templates=LocalSupportGiftCatalog.FromPrepared(commerce);
        RegisterGiftTemplates(templates);
        SupportRewards=new SupportItems(templates);
    }
}

public static class LocalSupportGiftCatalog
{
    private const string EventPath="event/chn_event/200114_newreturnsystem/chn_returnsystem.evt";
    public static ImmutableArray<uint> TemplateIds { get; }=[490017645,490017641];

    public static void ValidateEvent(PvfResourceProvider resources)
        =>ValidateEvent(resources.ReadText(EventPath,1024*1024));

    internal static void ValidateEvent(string definition)
    {
        var script=new GiftResourceScript(definition);
        var rewards=GiftResourceScript.Integers(script.Section("welcome reward"));
        if(!rewards.AsSpan().SequenceEqual([TemplateIds[0],1u,TemplateIds[1],1u])
            ||script.Section("benefit period")!="2419200"
            ||script.Section("return user welcome reward reset")!="0")
            throw new InvalidDataException("Unsupported adventure support welcome reward, period or reset policy");
    }

    public static ImmutableArray<LocalItemTemplate> Load(PvfResourceProvider resources)
    {
        ValidateEvent(resources);
        var gifts=new LocalPvfGiftBoxCatalog(resources);
        gifts.Prepare(TemplateIds);
        return Require(gifts.Get);
    }

    public static ImmutableArray<LocalItemTemplate> FromPrepared(LocalCommerceCatalog commerce)
        =>Require(commerce.FindGiftBox);

    private static ImmutableArray<LocalItemTemplate> Require(Func<uint,LocalGiftBoxDefinition?> find)
    {
        // Both boosters use one guaranteed entry in each independent pool. Only
        // the direct rewards are required here. Nested boxes remain intact items.
        var result=ImmutableArray.CreateBuilder<LocalItemTemplate>(TemplateIds.Length);
        foreach(uint id in TemplateIds)
        {
            if(find(id) is not {RandomUse:true,Template:{Kind:LocalItemKind.Stackable,PvfGiftItem:true,
                StackLimit:1,RelativeLifetimeSeconds:604800,FirstBagSlot:65}} box
                ||box.Template.TemplateId!=id||!LocalItemRules.ValidTemplate(box.Template)
                ||box.RandomPools.Length!=(id==TemplateIds[0]?11:2)
                ||box.RandomPools.Any(pool=>pool.DrawCount!=1||pool.UnavailableReason is not null
                    ||pool.Entries.Length!=1||pool.Entries[0].Weight==0
                    ||pool.Entries[0].Reward is {UnavailableReason:not null} or {Count:0}
                        or {Template:null,SpecialProduct:null}))
                throw new InvalidDataException($"Adventure support gift {id} or its direct rewards are unavailable");
            result.Add(box.Template);
        }
        return result.MoveToImmutable();
    }
}

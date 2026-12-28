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
    /// <summary>回归签到第 1..14 天的奖励模板；PVF 不符合预期时为空，签到功能关闭但欢迎礼包不受影响。</summary>
    public ImmutableArray<uint> AttendanceRewards {get;private set;}=[];
    public ImmutableArray<uint> ReturnDungeonRewards {get;private set;}=[];
    public void PrepareSupportGifts(PvfResourceProvider provider,LocalCommerceCatalog commerce)
    {
        LocalSupportGiftCatalog.ValidateEvent(provider);
        var templates=LocalSupportGiftCatalog.FromPrepared(commerce);
        RegisterGiftTemplates(templates);
        var attendance=ImmutableArray<LocalItemTemplate>.Empty;
        try{attendance=LocalSupportGiftCatalog.LoadAttendance(provider,this);}
        catch(Exception ex) when(ex is InvalidDataException or FileNotFoundException or KeyNotFoundException){}
        AttendanceRewards=[..attendance.Select(item=>item.TemplateId)];
        var dungeon=ImmutableArray<LocalItemTemplate>.Empty;
        try{dungeon=LocalSupportGiftCatalog.LoadAttendance(provider,this,dungeon:true);}
        catch(Exception ex) when(ex is InvalidDataException or FileNotFoundException or KeyNotFoundException){}
        ReturnDungeonRewards=[..dungeon.Select(item=>item.TemplateId)];
        SupportRewards=new SupportItems([..templates,..attendance,..dungeon]);
        if(!dungeon.IsEmpty)
        {
            PrepareGm(490023252);
            if(GetGm(490023252) is {Kind:LocalItemKind.Stackable} welcome)
                SupportRewards=new SupportItems([..templates,..attendance,..dungeon,welcome]);
        }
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

    private const string AttendancePath="event/chn_event/200114_newreturnsystem/chn_event_returnsystem.evt";

    /// <summary>[attendance reward] 每组 3 项：天数 道具 数量；本版是第 1..14 天各 1 个普通消耗品。</summary>
    public static ImmutableArray<LocalItemTemplate> LoadAttendance(PvfResourceProvider resources,LocalPvfItemTemplates items,bool dungeon=false)
    {
        var script=new GiftResourceScript(resources.ReadText(AttendancePath,1024*1024));
        if(dungeon&&GiftResourceScript.Integers(script.Section("welcome reward")) is not [490023252,1])
            throw new InvalidDataException("Unrecognized return event welcome gift");
        if(dungeon&&GiftResourceScript.Integers(script.Section("dungeon play need count")) is not [LocalReturnAttendance.ClearsPerTier])
            throw new InvalidDataException("Return dungeon reward threshold differs from the active schedule");
        var values=GiftResourceScript.Integers(script.Section(dungeon?"dungeon play reward":"attendance reward"));
        if(values.Length!=LocalReturnAttendance.MaxDays*3)throw new InvalidDataException("Unsupported return attendance reward table");
        var result=ImmutableArray.CreateBuilder<LocalItemTemplate>(LocalReturnAttendance.MaxDays);
        for(int i=0;i<values.Length;i+=3)
        {
            if(values[i]!=i/3+1||values[i+2]!=1)throw new InvalidDataException("Unsupported return attendance reward row");
            items.PrepareGm(values[i+1]);
            if(items.GetGm(values[i+1]) is not {Kind:LocalItemKind.Stackable} item||!LocalItemRules.ValidTemplate(item))
                throw new InvalidDataException($"Return attendance reward {values[i+1]} is unavailable");
            result.Add(item);
        }
        return result.MoveToImmutable();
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

using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalPvfItemTemplates
{
    public LocalLostLandChest LostLandChests {get;private set;}=null!;
    private ImmutableDictionary<uint,LocalDrawingNoticeRule> _drawingNotices=ImmutableDictionary<uint,LocalDrawingNoticeRule>.Empty;
    public LocalDrawingNoticeRule? DrawingNotice(uint source)=>_drawingNotices.GetValueOrDefault(source);

    internal static LocalDrawingNoticeRule? ParseDrawingNotice(GiftResourceScript source,GiftResourceScript parameters)
    {
        if(source.Section("stackable type")!="`[recipe]` 1"
            ||GiftResourceScript.Integers(source.Section("output item"),true) is not [var product,1u])return null;
        byte? threshold=byte.TryParse(parameters.Section("notice legacy with upgrade"),out byte level)?level:null;
        bool broadcast=int.TryParse(source.Section("broadcast type"),out int type)&&type!=0;
        return new(product,threshold,broadcast);
    }

    internal static LocalLostLandChest ParseLostLandChests(string dungeon)
    {
        var values=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(dungeon,"special passive object item"));
        var pools=new ImmutableArray<(uint Id,int Weight)>[9];
        for(int at=0;at<values.Length;)
        {
            // Pool index, difficulty (-1 for all), row count, then item/weight pairs.
            int index=values[at++];
            if(index<0||index>=pools.Length||!pools[index].IsDefault||values.Length-at<2||values[at++]!=-1)
                throw new InvalidDataException("Invalid Lost Land chest pool header");
            int count=values[at++];
            if(count<=0||count>(values.Length-at)/2)throw new InvalidDataException("Incomplete Lost Land chest pool");
            var rows=ImmutableArray.CreateBuilder<(uint Id,int Weight)>(count);
            int remaining=10000;
            for(int i=0;i<count;i++)
            {
                int item=values[at++],weight=values[at++];
                if(item<=0||weight<0||weight>remaining)throw new InvalidDataException("Invalid Lost Land chest item or weight");
                rows.Add(((uint)item,weight));
                remaining-=weight;
            }
            pools[index]=rows.MoveToImmutable();
        }
        if(pools.Any(pool=>pool.IsDefault))throw new InvalidDataException("Missing Lost Land chest pool");
        return new(pools.ToImmutableArray());
    }

    // Preparing the inventory shape of island supplies and chest items is separate from authorizing C44.
    public void PrepareLostLand()
    {
        var chests=ParseLostLandChests(_resources.Text(_resources.Resolve("dungeon",LocalLostLandRun.Dungeon)));
        var ids=LocalLostLandItems.TemplateIds.Union(chests.TemplateIds).ToArray();
        Prepare(ids);
        var additional=new List<LocalItemTemplate>();
        foreach(uint id in ids)
        {
            if(Get(id) is not null)continue;
            string? path=_resources.TryResolve("equipment",id);
            bool equipment=path is not null;
            path??=_resources.Resolve("stackable",id);
            var text=_resources.Text(path);
            var tokens=HasQualificationField(text)?_resources.WeaponRequirementTokens(path):null;
            additional.Add(ParseGm(id,equipment,text,_resources.Hash(path),tokens)
                ??throw new InvalidDataException($"Missing Lost Land template {id}"));
        }
        RegisterGiftTemplates(additional);
        var parameters=new GiftResourceScript(_resources.OptionalText("etc/(r)serverparameter.etc")??"");
        var notices=ImmutableDictionary.CreateBuilder<uint,LocalDrawingNoticeRule>();
        foreach(uint id in ids.Where(LocalLostLandShop.IsDrawing))
            if(ParseDrawingNotice(new(_resources.Text(_resources.Resolve("stackable",id))),parameters) is {} rule)
                notices[id]=rule;
        _drawingNotices=notices.ToImmutable();
        LostLandChests=chests;
    }
}

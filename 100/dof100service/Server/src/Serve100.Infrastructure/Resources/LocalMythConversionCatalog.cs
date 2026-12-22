using System.Collections.Concurrent;
using System.Collections.Immutable;
using Serve100.Game;
using static Serve100.Infrastructure.Resources.LocalGameplayResourceText;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalMythConversionCatalog(PvfResourceProvider resources,LocalPvfItemTemplates items,LocalOculusBossEquipmentCatalog mythology)
    :ILocalMythConversionCatalog
{
    private readonly ConcurrentDictionary<uint,ImmutableArray<LocalMythConversionPool>> _pools=new();

    public ImmutableArray<LocalMythConversionPool> Pools(uint ticket)
    {
        if(_pools.TryGetValue(ticket,out var known))return known;
        const int budget=1048576;
        if(!resources.ReadIndex("stackable",budget).Entries.TryGetValue(ticket,out var path))return [];
        string text=resources.ReadText(path,budget);
        // 普通道具不缓存，免得把任意编号都留在内存里。
        if(!text.Contains("[transformation mythology info]",StringComparison.Ordinal))return [];
        string info=Section(text,"transformation mythology info");
        var inputs=Blocks(info,"transformation input");
        var outputs=Blocks(info,"transformation output");
        if(inputs.Length==0||inputs.Length!=outputs.Length)throw new InvalidDataException("Invalid mythology conversion table");
        return _pools[ticket]=[..inputs.Zip(outputs,(input,output)=>
        {
            var rows=Integers(output).Chunk(2).Select(x=>new LocalWeiyangWeighted((uint)x[0],x[1])).ToImmutableArray();
            if(rows.Length<2||rows.Any(x=>x.Weight<=0))throw new InvalidDataException("Invalid mythology conversion output");
            return new LocalMythConversionPool(Integers(input).Select(x=>(uint)x).ToImmutableHashSet(),rows);
        })];
    }
    public LocalAssetGrant Create(uint template)
    {
        items.Prepare([template]);
        var item=mythology.WithMythology(items.Get(template)??throw new InvalidDataException("Mythology item is unavailable"));
        var state=mythology.CreateMythology(item)??throw new InvalidDataException("Item is not mythology equipment");
        return new(item,1,new((uint)Random.Shared.Next(1,999999999),item.MaximumDurability){Mythology=state},LocalMythologyRules.Raw(state));
    }
}

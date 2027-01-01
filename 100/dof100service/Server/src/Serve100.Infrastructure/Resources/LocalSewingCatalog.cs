using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// 37.9.13 使用 490708342/343。典藏 1.7 的成品编号和压缩奖池不适用于本版。
public sealed class LocalSewingCatalog:ILocalSewingCatalog
{
    private readonly CommerceResourceTexts resources;
    private readonly Lazy<ImmutableArray<LocalSewingGroup>> groups;
    private readonly Lazy<ImmutableDictionary<uint,ImmutableDictionary<byte,ushort>>> cases;
    public LocalSewingCatalog(PvfResourceProvider provider)
    {
        resources=new(provider);
        groups=new(Read);
        cases=new(()=>LocalCashAvatarCatalog.ParseAbilityCases(resources.Text("skill/abilitydatas.dat")));
    }
    public ImmutableArray<LocalSewingGroup> Groups=>groups.Value;
    private ImmutableArray<LocalSewingGroup> Read()
    {
        var script=new GiftResourceScript(resources.Text(resources.Resolve("stackable",LocalSewingRules.Machine)));
        if(!script.Tags("stackable type").SequenceEqual(["grouped random box"])
            ||GiftResourceScript.Integers(script.Section("sealing removal item")) is not [LocalSewingRules.Thread,2])
            throw new InvalidDataException("Sewing material table differs from the native machine");
        var names=script.Tags("group rate");
        var rates=GiftResourceScript.Numbers(script.Section("group rate"));
        if(names.Length!=rates.Length||rates.Sum()!=100000||rates.Any(x=>x<=0))
            throw new InvalidDataException("Sewing group rates are incomplete");
        var result=ImmutableArray.CreateBuilder<LocalSewingGroup>();
        for(int g=0;g<names.Length;g++)
        {
            var data=GiftResourceScript.Integers(script.Section(names[g]));
            if(data.Length<5||data.Length%4!=1||data[0]>1)throw new InvalidDataException("Invalid sewing group");
            bool avatar=data[0]==1;
            var index=resources.Index(avatar?"equipment":"stackable");
            var items=ImmutableArray.CreateBuilder<LocalSewingPrize>();
            for(int j=1;j<data.Length;j+=4)
            {
                if(!index.ContainsKey(data[j])||data[j+1]==0||data[j+2]!=1||data[j+3]>1)
                    throw new InvalidDataException($"Incomplete sewing reward {data[j]}");
                items.Add(new(data[j],checked((int)data[j+1]),data[j+3]==1));
            }
            result.Add(new(avatar,(int)rates[g],items.ToImmutable()));
        }
        return result.ToImmutable();
    }
    public LocalItemTemplate Box(uint id)
    {
        string path=resources.Resolve("stackable",id);
        return LocalPvfGiftItemTemplates.Parse(id,false,resources.Text(path),resources.Hash(path));
    }
    public LocalGiftSpecialProduct Avatar(uint id)
    {
        string path=resources.Resolve("equipment",id);
        return LocalPvfGiftSpecialResources.Parse(id,resources.Text(path),resources.Hash(path),cases:cases.Value);
    }
}

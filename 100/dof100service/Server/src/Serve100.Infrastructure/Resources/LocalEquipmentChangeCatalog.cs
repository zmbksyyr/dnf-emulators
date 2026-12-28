using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalEquipmentChangeCatalog(PvfResourceProvider provider,LocalPvfItemTemplates items):ILocalEquipmentChangeCatalog
{
    private readonly CommerceResourceTexts _resources=new(provider);
    private readonly Dictionary<uint,LocalEquipmentChangeRule> _rules=[];
    public static ImmutableArray<uint> Tickets {get;}=[
        490708136,490709149,490709468,490019164,490022016,
        490708193,490708779,490709332,490709354,
        490709184,490709236,490709414,490023698];

    public LocalEquipmentChangeRule? Rule(uint id)
    {
        if(!Tickets.Contains(id))return null;
        lock(_rules)
        {
            if(_rules.TryGetValue(id,out var existing))return existing;
            if(!_resources.NativeStackables().TryGetValue(id,out var path))return null;
            var script=new GiftResourceScript(_resources.Text(path));
            if(script.Tags("action type") is not ["item change"]||!script.Places().Contains("village")
                ||script.Tags("stackable type") is not (["etc"] or ["waste"]))return null;
            var inputs=script.Fields.Where(x=>x.Name=="transformation input").Select(x=>GiftResourceScript.Integers(x.Value)).ToArray();
            var outputs=script.Fields.Where(x=>x.Name=="transformation output").Select(x=>GiftResourceScript.Integers(x.Value)).ToArray();
            if(inputs.Length==0||inputs.Length!=outputs.Length||inputs.Any(x=>x.Length<2)
                ||outputs.Any(x=>x.Length<3||x.Length%2==0)
                ||inputs.Select(x=>x[0]).Distinct().Count()!=inputs.Length
                ||outputs.Select(x=>x[0]).Distinct().Count()!=outputs.Length)return null;
            var groups=ImmutableArray.CreateBuilder<LocalEquipmentChangeGroup>();
            var seen=new HashSet<uint>();
            foreach(var input in inputs)
            {
                var output=outputs.SingleOrDefault(x=>x[0]==input[0]);
                if(output==null||input.Skip(1).Any(x=>!seen.Add(x)))return null;
                var weights=ImmutableArray.CreateBuilder<LocalEquipmentChangeWeight>();
                for(int i=1;i<output.Length;i+=2)
                {
                    if(output[i+1] is 0 or >int.MaxValue)return null;
                    weights.Add(new(output[i],(int)output[i+1]));
                }
                groups.Add(new([..input.Skip(1)],weights.ToImmutable()));
            }
            // Only the explicitly resetting epic tools and random Siroco converter clear player upgrades.
            return _rules[id]=new(groups.ToImmutable(),script.Has("except input item"),
                id is not (490709236 or 490709414 or 490023698));
        }
    }

    public LocalItemTemplate Output(uint id)
    {
        items.PrepareGm(id);
        return items.GetGm(id) is {Kind:LocalItemKind.Equipment,MinimumLevel:100} row
            ?row:throw new InvalidDataException("缺少转换结果的装备资源。");
    }
}

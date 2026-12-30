using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalEquipmentChangeCatalog(PvfResourceProvider provider,LocalPvfItemTemplates items):ILocalEquipmentChangeCatalog
{
    private readonly CommerceResourceTexts _resources=new(provider);
    private readonly Dictionary<uint,LocalEquipmentChangeRule> _rules=[];

    public LocalEquipmentChangeRule? Rule(uint id)
    {
        lock(_rules)
        {
            if(_rules.TryGetValue(id,out var existing))return existing;
            if(!_resources.NativeStackables().TryGetValue(id,out var path))return null;
            var script=new GiftResourceScript(_resources.Text(path));
            if(script.Tags("action type") is not ["item change"])return null;
            var inputs=script.Fields.Where(x=>x.Name=="transformation input").Select(x=>GiftResourceScript.Integers(x.Value)).ToArray();
            var outputs=script.Fields.Where(x=>x.Name=="transformation output").Select(x=>GiftResourceScript.Integers(x.Value)).ToArray();
            if(outputs.Any(x=>x.Length%2==0))return null;
            var groups=ImmutableArray.CreateBuilder<LocalEquipmentChangeGroup>();
            var seen=new HashSet<uint>();
            foreach(var input in inputs)
            {
                var output=outputs.FirstOrDefault(x=>x[0]==input[0]);
                if(output==null)continue;
                var weights=ImmutableArray.CreateBuilder<LocalEquipmentChangeWeight>();
                for(int i=1;i<output.Length;i+=2)
                {
                    if(output[i+1] is >0 and <=int.MaxValue)weights.Add(new(output[i],(int)output[i+1]));
                }
                if(weights.Count>0)groups.Add(new([..input.Skip(1).Where(seen.Add)],weights.ToImmutable()));
            }
            if(groups.Count==0)return null;
            // 希洛克回归之箱不接受已打造的装备，其他转换器按说明清除打造。
            return _rules[id]=new(groups.ToImmutable(),script.Has("except input item"),
                id is not (490709236 or 490709414 or 490023698));
        }
    }

    public LocalItemTemplate Output(uint id)
    {
        items.PrepareGm(id);
        return items.GetGm(id)??throw new InvalidDataException("缺少转换结果的道具资源。");
    }
}

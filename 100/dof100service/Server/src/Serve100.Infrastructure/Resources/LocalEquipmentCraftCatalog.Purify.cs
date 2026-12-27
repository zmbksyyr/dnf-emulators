using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalEquipmentCraftCatalog : ILocalPurifyCatalog
{
    private ImmutableDictionary<uint,uint>? _purifyCosts;
    private ImmutableDictionary<(uint,uint),LocalPurifyDefinition> _purify=
        ImmutableDictionary<(uint,uint),LocalPurifyDefinition>.Empty;

    public LocalPurifyDefinition? FindPurify(uint equipment,uint material)=>_purify.GetValueOrDefault((equipment,material));

    public void PreparePurify(uint equipment,uint material)
    {
        lock(_preparationGate)
        {
            if(_purify.ContainsKey((equipment,material)))return;
            if(_purifyCosts is null)
            {
                // The PVF repeats this section, including an identical registration for 10315753.
                var costs=ImmutableDictionary.CreateBuilder<uint,uint>();
                foreach(var field in CraftScript(_resources.Text("etc/amplifyitem.etc")).Fields.Where(f=>f.Name=="purify material"))
                {
                    if(GiftResourceScript.Integers(field.Value) is not [var id,var count] || count==0
                        || costs.TryGetValue(id,out var previous) && previous!=count)
                        throw new InvalidDataException("Invalid purification material registration");
                    costs[id]=count;
                }
                _purifyCosts=costs.ToImmutable();
            }
            if(!_purifyCosts.TryGetValue(material,out uint cost))return;
            _purify=_purify.Add((equipment,material),new(cost,_resources.Hash(_resources.Resolve("equipment",equipment)),
                _resources.Hash(_resources.Resolve("stackable",material))));
        }
    }
}

using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalPetChangeCatalog : ILocalPetChangeCatalog
{
    private const uint KnightStone=490708637;
    private readonly Dictionary<uint,LocalPetChangeDefinition> _changes=[];

    public LocalPetChangeCatalog(PvfResourceProvider provider)
    {
        var resources=new CommerceResourceTexts(provider);
        if(resources.TryResolve("stackable",KnightStone) is not {} path)return;
        string text=resources.Text(path);
        var script=new GiftResourceScript(text);
        if(script.Section("action type")!="`[item change]`"
            ||!script.Fields.Any(f=>f.Name=="transformation bead option copy")
            ||LocalPvfItemTemplates.ParseGm(KnightStone,false,text,resources.Hash(path)) is not {} stone)return;

        // Each input group on this stone has one guaranteed output. The group number is not a pet ID.
        var outputs=new Dictionary<uint,uint>();
        foreach(var field in script.Fields.Where(f=>f.Name=="transformation output"))
        {
            if(GiftResourceScript.Integers(field.Value) is not [var group,var id,1000]||!outputs.TryAdd(group,id))
                throw new InvalidDataException("Knight stone requires a single guaranteed output per group");
        }
        foreach(var field in script.Fields.Where(f=>f.Name=="transformation input"))
        {
            if(GiftResourceScript.Integers(field.Value) is not [var group,var id]||!outputs.TryGetValue(group,out uint to))
                throw new InvalidDataException("Knight stone has an unmatched pet group");
            var source=Pet(id);
            var target=Pet(to);
            _changes.Add(id,new(stone,source.Template,target.Template,source.InitialPetName,target.InitialPetName));
        }

        LocalGiftSpecialProduct Pet(uint id)
        {
            string equipment=resources.Resolve("equipment",id);
            string data=resources.Text(equipment);
            var pet=LocalPvfGiftSpecialResources.Parse(id,data,resources.Hash(equipment));
            if(pet.Template.Kind!=LocalSpecialItemKind.Pet||CommerceResourceTexts.Section(data,"sub type").Trim()!="0")
                throw new InvalidDataException("Knight stone requires active pets");
            return pet;
        }
    }

    public LocalPetChangeDefinition? Get(uint stone,uint pet)=>stone==KnightStone?_changes.GetValueOrDefault(pet):null;
}

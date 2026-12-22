using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalPvfItemTemplates
{
    // Use only the fixed island list. Some valid stackables have native
    // actions that the ordinary consumables parser does not yet recognize.
    // Preparing their inventory shape is separate from authorizing C44.
    public void PrepareLostLand()
    {
        var ids=LocalLostLandItems.TemplateIds.ToArray();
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
    }
}

using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalCommerceCatalog
{
    private readonly Dictionary<LocalEquipmentCraftMethod,HashSet<uint>> _craftNpcs=[];
    private void PrepareCraftNpc(uint npc,string script)
    {
        string role=CommerceResourceTexts.Block(script,"role");
        // A guild machine also advertises an ordinary upgrade role. Its
        // separate guild membership/level owner is not implemented here.
        if(Regex.IsMatch(role,@"`\[guild npc [^\]]+\]`",RegexOptions.IgnoreCase))return;
        foreach(var (method,tag) in new[]{(LocalEquipmentCraftMethod.Reinforce,"open upgrade item"),
            (LocalEquipmentCraftMethod.Amplify,"amplify item"),(LocalEquipmentCraftMethod.Forge,"genuine damage upgrade"),
            (LocalEquipmentCraftMethod.TextureChange,"equipment texture change")})
            if(Regex.IsMatch(role,@"`\["+Regex.Escape(tag)+@"\]`\s+0(?=\s|$)",RegexOptions.IgnoreCase))
            {
                if(!_craftNpcs.TryGetValue(method,out var npcs))_craftNpcs.Add(method,npcs=[]);npcs.Add(npc);
            }
    }
    public void RequireCraft(LocalCharacter character,LocalEquipmentCraftMethod method,short npc)
    {
        Ready();
        // Native1734 carries no NPC identity and native100 validates remodeling
        // through the item definition alone, so no town NPC gates this method.
        if(method==LocalEquipmentCraftMethod.Remodel)return;
        if(!_craftNpcs.TryGetValue(method,out var candidates) || _townScenes is null || _visibility is null
            || !candidates.Any(placed=>(npc==-1 || placed==unchecked((ushort)npc))
                && _townScenes.HasNpc(character,placed) && _visibility.Allows(character,placed)))
            throw new InvalidDataException("Craft NPC is absent, hidden or has no matching upgrade role in the current town");
    }
}

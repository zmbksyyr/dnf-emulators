using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalCommerceCatalog
{
    private bool _skyCastleMerchantReady;
    private static readonly ushort[] SkyCastlePhaseQuests=[6352,12151,12301,12312];
    private void RequireSkyCastleMerchant(LocalCharacter character)
    {
        if(!_skyCastleMerchantReady || character.Level<17 || character.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)3161)==0
            || SkyCastlePhaseQuests.Any(id=>character.Gameplay.Quests.Cleared.GetValueOrDefault(id)!=0))
            throw new InvalidDataException("Sky Castle repair merchant requires qualified WestCoast area7 before the later story phases");
    }
    private void PrepareSkyCastleMerchant()
    {
        string? path=_resources.TryResolve("town",40);if(path is null)return;
        string town=_resources.Text(path);
        var areas=LocalGameplayResourceText.Blocks(town,"area").Where(body=>Regex.IsMatch(body,@"\A7\s+`")).ToArray();
        if(areas.Length!=1)return;
        string area=areas[0];var header=Regex.Match(area,@"\A7\s+`([^`]+\.map)`");
        if(!header.Success || LocalGameplayResourceText.Scalar(area,"need level",0)!=17
            || !LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(area,"need quest")).SequenceEqual(new[]{3161})
            || LocalGameplayResourceText.Section(area,"need quest or").Length!=0 || LocalGameplayResourceText.Section(area,"except quest").Length!=0)return;
        var shifts=LocalGameplayResourceText.Blocks(town,"phase shift");
        var phases=Regex.Matches(LocalGameplayResourceText.Section(area,"phase"),@"`([^`]+\.map)`").ToArray();
        if(shifts.Length!=7 || phases.Length!=7)return;
        for(int i=0;i<shifts.Length;i++)
        {
            string expected=i<4?$"`[completed quest]` {SkyCastlePhaseQuests[i]}":$"`[depend townarea event]` {i-3}";
            if(Regex.Replace(LocalGameplayResourceText.Section(shifts[i],"condition"),@"\s+"," ")!=expected
                || LocalGameplayResourceText.Scalar(shifts[i],"phase Index",-1)!=i)return;
        }
        // The captured NPC317/shop95 belongs to the initial mainline map.
        // Storm and later maps can use NPC100000425 with a different shop;
        // their identities are deliberately not admitted by this registration.
        string map=LocalGameplayResourceText.Path(header.Groups[1].Value,"map");
        string placement=CommerceResourceTexts.Block(_resources.Text(map),"NPC");
        if(!Regex.IsMatch(placement,@"\A\s*317\s+`\[right\]`\s+544\s+119\s+0\s*\z"))return;
        string? npcPath=_resources.TryResolve("npc",317),shopPath=_resources.TryResolve("itemshop",95);
        if(npcPath is null || shopPath is null)return;
        string npc=_resources.Text(npcPath),shop=_resources.Text(shopPath);
        if(!Regex.IsMatch(CommerceResourceTexts.Block(npc,"role"),@"\A\s*`\[item shop\]`\s+95\s+`\[disjoint item\]`\s+0\s*\z")
            || CommerceResourceTexts.Section(shop,"NPC").Trim()!="317")return;
        _skyCastleMerchantReady=true;
    }
}

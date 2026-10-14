using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalCommerceCatalog
{
    private bool _emblemShopReady;
    private static readonly ushort[] LaterEmblemAreaQuests=[12151,12301,12312];
    private void RequireEmblemArea(LocalCharacter character)
    {
        if(!_emblemShopReady||character.Level<17||character.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)3159)==0
            ||LaterEmblemAreaQuests.Any(id=>character.Gameplay.Quests.Cleared.GetValueOrDefault(id)!=0))
            throw new InvalidDataException("Daphne requires qualified WestCoast area3 before the alliance phases");
    }
    private void PrepareEmblemShop(HashSet<uint> supported,LocalPvfNpcShopCatalog shops)
    {
        string? path=_resources.TryResolve("town",40);if(path is null)return;
        string town=_resources.Text(path);
        var areas=LocalGameplayResourceText.Blocks(town,"area").Where(body=>Regex.IsMatch(body,@"\A3\s+`")).ToArray();
        if(areas.Length!=1)return;
        string area=areas[0];var header=Regex.Match(area,@"\A3\s+`([^`]+\.map)`");
        if(!header.Success||LocalGameplayResourceText.Scalar(area,"need level",0)!=17
            ||!LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(area,"need quest")).SequenceEqual(new[]{3159})
            ||LocalGameplayResourceText.Section(area,"need quest or").Length!=0||LocalGameplayResourceText.Section(area,"except quest").Length!=0)return;
        var phases=Regex.Matches(LocalGameplayResourceText.Section(area,"phase"),@"`([^`]+\.map)`").Select(m=>m.Groups[1].Value).ToArray();
        var shifts=LocalGameplayResourceText.Blocks(town,"phase shift");
        if(phases.Length!=7||shifts.Length!=7)return;
        int[] questIds=[6352,12151,12301,12312];
        for(int i=0;i<shifts.Length;i++)
        {
            string expected=i<4?$"`[completed quest]` {questIds[i]}":$"`[depend townarea event]` {i-3}";
            if(Regex.Replace(LocalGameplayResourceText.Section(shifts[i],"condition"),@"\s+"," ")!=expected
                ||LocalGameplayResourceText.Scalar(shifts[i],"phase Index",-1)!=i)return;
        }
        bool? Presence(string mapPath)
        {
            string full=mapPath.Replace('\\','/');if(!full.StartsWith("map/",StringComparison.OrdinalIgnoreCase))full="map/"+full;
            string block=CommerceResourceTexts.Block(_resources.Text(full),"NPC");
            var rows=Regex.Matches(block,@"\G\s*(\d+)\s+`\[(?:left|right)\]`\s+-?\d+\s+-?\d+\s+-?\d+\s*");
            if(rows.Count==0?block.Length!=0:rows[^1].Index+rows[^1].Length!=block.Length)return null;
            int matches=rows.Count(row=>row.Groups[1].Value=="30");return matches==0?false:matches==1?true:null;
        }
        // Only default and storm have Daphne. Do not register the later maps as
        // if they contained the merchant, or infer an unowned townarea event.
        if(Presence(header.Groups[1].Value)!=true||Presence(phases[0])!=true||phases.Skip(1).Any(map=>Presence(map)!=false))return;
        for(byte job=0;job<16;job++)
            foreach(long id in LocalPvfNpcShopCatalog.ParseProducts(_resources.Text(_resources.Resolve("itemshop",33)),job))
            {
                if(id<0||id>uint.MaxValue||!LocalEmblemRules.IsTemplateId((uint)id))continue;
                try
                {
                    var offer=shops.ResolveProduct(job,30,33,id);if(offer.Equipment||offer.UnitPrice!=10000)continue;
                    string itemPath=_resources.Resolve("stackable",id);
                    var template=LocalPvfItemTemplates.Parse((uint)id,false,_resources.Text(itemPath),_resources.Hash(itemPath));
                    if(!LocalEmblemRules.IsEmblem(template))continue;
                    _npc[(40,3,30,33,job,(uint)id)]=new((uint)id,checked((uint)offer.UnitPrice),false);supported.Add((uint)id);
                }
                catch(InvalidDataException){/* Unsupported shop goods remain closed without charging. */}
            }
        _emblemShopReady=_npc.Keys.Any(key=>key.Town==40&&key.Area==3&&key.Npc==30&&key.Shop==33);
    }
}

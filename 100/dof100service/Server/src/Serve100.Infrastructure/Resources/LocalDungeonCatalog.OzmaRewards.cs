using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using PvfText=Serve100.Infrastructure.Resources.LocalGameplayResourceText;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    private LocalOzmaRewards PrepareOzmaRewards(LocalDungeonDefinition dungeon)
    {
        bool normal=dungeon.Id is >=100000592 and <=100000612;
        int phase=dungeon.Id switch{400001552 or 100000601=>0,400001555 or >=100000610 and <=100000612=>1,_=>throw new InvalidDataException("No Ozma award here")};
        var phases=PvfText.Blocks(resources.ReadText("contents/2021/ozma_raid/etc/ozma.etc",Budget),normal?"PHASE":"SINGLE RAID PHASE");
        if(phases.Length!=2||!PvfText.Blocks(phases[phase],"DUNGEON INFO")
            .Any(row=>PvfText.Scalar(row,"INDEX",0)==dungeon.Id))
            throw new InvalidDataException("Missing Ozma guide reward phase");
        // Guide rooms have no normal drops. Only squad_item is a verified single-player
        // pool. Party cards, premium benefits and weekly shared loot have separate rules.
        var rules=PvfText.Section(phases[phase],"CLEAR REWARD ITEM");
        const string prefix="`squad_item`";
        var rows=PvfText.Blocks(rules,"STATE REWARD").Where(row=>row.StartsWith(prefix,StringComparison.Ordinal)).ToArray();
        if(rows.Length!=(phase==0?1:11))throw new InvalidDataException("Incomplete Ozma guide reward list");
        var stackable=resources.ReadCommerceIndex("stackable").Entries;
        var equipment=resources.ReadCommerceIndex("equipment").Entries;
        var sources=new List<string>{dungeon.ResourceHash,rules};
        var templates=new Dictionary<uint,LocalItemTemplate>();
        LocalItemTemplate Template(uint id)
        {
            if(templates.TryGetValue(id,out var item))return item;
            bool gear=equipment.ContainsKey(id);
            if(gear==stackable.ContainsKey(id))throw new InvalidDataException("Missing or ambiguous Ozma guide item");
            string path=(gear?equipment:stackable)[id],hash=resources.Probe(path).Sha256;
            sources.Add(hash);
            return templates[id]=LocalPvfGiftItemTemplates.Parse(id,gear,resources.ReadText(path,Budget),hash,
                gear?resources.ReadWeaponRequirementTokens(path):null);
        }
        var boxes=ImmutableArray.CreateBuilder<LocalOzmaRewards.Booster>(rows.Length);
        foreach(string row in rows)
        {
            var fields=PvfText.Integers(row[prefix.Length..]);
            int expected=normal?(phase==0?490021367:490021369+boxes.Count+(boxes.Count>=6?2:0)):(phase==0?490022780:490022782+boxes.Count);
            if(fields is not [-1,>0,>0,0 or 1,0]||fields[2]!=expected)
                throw new InvalidDataException("Unsupported Ozma guide reward row");
            uint box=(uint)fields[2];
            string path=stackable[box],text=resources.ReadText(path,Budget);
            sources.Add(resources.Probe(path).Sha256);
            if(PvfText.Section(text,"stackable type")!="`[booster]` 0")
                throw new InvalidDataException("Ozma guide reward is not a booster");
            var pools=PvfText.Blocks(PvfText.Section(text,"booster info"),"etc");
            int bonus=box switch{490022787 or 490021374=>3,490022788 or 490021377=>10,490022790 or 490021379=>5,
                490022791 or 490021380=>25,490022792 or 490021381=>35,_=>0};
            bool epic=text.Contains("[set epic exchange instance type]",StringComparison.Ordinal);
            if(pools.Length!=(bonus==0?2:3)||epic!=(box is 490022791 or 490021380))
                throw new InvalidDataException("Unexpected Ozma guide booster groups");
            var groups=ImmutableArray.CreateBuilder<ImmutableArray<LocalOzmaRewards.Choice>>(pools.Length);
            foreach(string pool in pools)
            {
                var values=PvfText.Integers(pool);
                int size=groups.Count==2?bonus:phase==0&&groups.Count==0?2:1;
                if(values.Length!=1+3*size||values[0]!=1)throw new InvalidDataException("Invalid Ozma booster draw count");
                var choices=ImmutableArray.CreateBuilder<LocalOzmaRewards.Choice>(size);
                for(int i=1;i<values.Length;i+=3)
                {
                    int id=values[i],weight=values[i+1],count=values[i+2];
                    if(id<=0||weight<=0||count<=0||groups.Count<2&&id!=490021192+groups.Count)
                        throw new InvalidDataException("Invalid Ozma booster item");
                    choices.Add(new(Template((uint)id),weight,(uint)count));
                }
                groups.Add(choices.MoveToImmutable());
            }
            boxes.Add(new(box,fields[1],groups.MoveToImmutable(),epic));
        }
        if(boxes.Sum(box=>box.Weight)!=(phase==0?100:10000))throw new InvalidDataException("Ozma guide weight mismatch");
        string fingerprint=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n",sources))));
        var rewards=new LocalOzmaRewards(dungeon.Id,fingerprint,boxes.MoveToImmutable())
            {TrophyPool=normal&&phase==1?Trophies.Pools[LocalOzmaGuide.Ticket]:null};
        itemTemplates?.RegisterGiftTemplates(templates.Values);
        return rewards;
    }
}

using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// etc/runebook.etc 给出每件符文、护石的职业、分支和技能；品级、等级、组织取自各自的道具脚本。
/// etc/runesystem.etc 给出合成、礼盒抽取和重锻消耗。整本表首次使用时加载，约两三秒。
/// </summary>
public sealed class LocalTalismanCatalog(PvfResourceProvider resources):ILocalTalismanCatalog
{
    private const int Budget=1048576;
    private static readonly string[] Jobs=["swordman","fighter","gunner","mage","priest","at gunner","thief","at fighter","at mage",
        "demonic swordman","creator mage","at swordman","knight","demonic lancer","at priest","gun blader"];
    private static readonly string[] Camps=["terracotta","circlemage","guardians","antiquitylibrary","secondpact"];
    private static readonly Regex BookRow=new(@"^\s*`\[([^\]]+)\]`\s+([\d\s]+)$",RegexOptions.CultureInvariant);
    private static readonly Regex BoxAction=new(@"^`\[rune random box\]`\s+(\d+)\s+(\d+)$",RegexOptions.CultureInvariant);
    private readonly Lazy<LocalTalismanRules> _rules=new(()=>Load(resources));
    private readonly ConcurrentDictionary<uint,LocalRuneBox?> _boxes=new();
    private readonly ConcurrentDictionary<uint,int> _rarities=new();
    public LocalTalismanRules Rules=>_rules.Value;

    public LocalRuneBox? Box(uint template)=>_boxes.GetOrAdd(template,id=>
    {
        if(!resources.ReadCommerceIndex("stackable").Entries.TryGetValue(id,out var path))return null;
        string text=resources.ReadText(path,Budget);
        if(!text.Contains("[rune random box]",StringComparison.Ordinal))return null;
        var action=BoxAction.Match(LocalGameplayResourceText.Section(text,"action type").Trim());
        return action.Success&&byte.TryParse(action.Groups[1].Value,out byte family)&&family<=2
            &&int.TryParse(action.Groups[2].Value,NumberStyles.None,CultureInfo.InvariantCulture,out int mode)?new(id,family,mode):null;
    });

    public int EquipmentRarity(uint template)=>_rarities.GetOrAdd(template,id=>
        resources.ReadCommerceIndex("equipment").Entries.TryGetValue(id,out var path)
            ?LocalGameplayResourceText.Scalar(resources.ReadText(path,Budget),"rarity",0):0);

    private static LocalTalismanRules Load(PvfResourceProvider resources)
    {
        var stackables=resources.ReadCommerceIndex("stackable").Entries;
        var equipment=resources.ReadCommerceIndex("equipment").Entries;
        string book=resources.ReadText("etc/runebook.etc",Budget);
        var entries=new List<LocalRuneEntry>();
        foreach(bool rune in new[]{true,false})
        foreach(string block in LocalGameplayResourceText.Blocks(book,rune?"rune skill info":"talisman skill info"))
        {
            var row=BookRow.Match(block);
            int job=row.Success?Array.IndexOf(Jobs,row.Groups[1].Value):-1;
            var values=row.Success?LocalGameplayResourceText.Integers(row.Groups[2].Value):[];
            if(job<0||values.Length<3||values[0] is <0 or >5)throw new InvalidDataException("Unexpected runebook.etc row: "+block);
            foreach(int id in values.Skip(2))
            {
                string text=resources.ReadText((rune?stackables:equipment)[id],Budget);
                int rarity=LocalGameplayResourceText.Scalar(text,"rarity",-1),level=LocalGameplayResourceText.Scalar(text,"minimum level",1);
                int camp=0;
                byte family=0;
                if(rune)
                {
                    string option=LocalGameplayResourceText.Section(text,"rune option");
                    camp=1+Array.IndexOf(Camps,option.Split('`',StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()??"");
                    if(camp==0)throw new InvalidDataException("Unknown rune organization: "+id);
                }
                else family=LocalGameplayResourceText.Section(text,"talisman group").Contains("exile",StringComparison.Ordinal)?(byte)2:(byte)1;
                if(rarity is <0 or >3)throw new InvalidDataException("Unexpected rune rarity: "+id);
                entries.Add(new((uint)id,family,(byte)rarity,(byte)job,(byte)values[0],values[1],level,(byte)camp));
            }
        }
        string system=resources.ReadText("etc/runesystem.etc",Budget);
        var compound=new List<LocalRuneCompoundRule>();
        foreach(string block in LocalGameplayResourceText.Blocks(system,"compound info"))
        {
            var v=LocalGameplayResourceText.Integers(block);
            if(v.Length<7||(v.Length-2)%5!=0)throw new InvalidDataException("Unexpected rune compound row");
            for(int i=2;i<v.Length;i+=5)compound.Add(new((byte)v[0],(byte)v[1],(byte)v[i],v[i+1],v[i+2],v[i+3],v[i+4]));
        }
        var draws=new List<LocalRuneDrawRule>();
        foreach(string block in LocalGameplayResourceText.Blocks(system,"random choose info"))
        {
            var v=LocalGameplayResourceText.Integers(block);
            if(v.Length<5||(v.Length-3)%2!=0)throw new InvalidDataException("Unexpected rune draw row");
            draws.Add(new((byte)v[0],v[1],v[2],Enumerable.Range(0,(v.Length-3)/2).Select(i=>((byte)v[3+i*2],v[4+i*2])).ToImmutableArray()));
        }
        var material=Regex.Match(system,@"\[talisman refine material index\]\s*(\d+)\s*\[talisman refine material count\]\s*([\d \t]+)",RegexOptions.CultureInvariant);
        var costs=material.Success?LocalGameplayResourceText.Integers(material.Groups[2].Value):[];
        if(!material.Success||material.Groups[1].Value!=LocalTalismanRules.RefineShard.ToString(CultureInfo.InvariantCulture)||costs.Length==0||costs.Length%2!=0)
            throw new InvalidDataException("Unexpected talisman refine material");
        return new(entries,compound,draws,Enumerable.Range(0,costs.Length/2).Select(i=>new KeyValuePair<int,uint>(costs[i*2],(uint)costs[i*2+1])));
    }
}

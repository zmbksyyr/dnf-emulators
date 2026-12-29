using System;
using System.IO;
using System.IO.Compression;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace FreshRoot;

// All item IDs, costs, weights and upgrade rolls below are server-owned.
public static partial class GiftCatalog
{
    private sealed record Jar(int Min,int Max,int[] Jobs,int Cost,long[] Pool,long[] Remodel);
    private sealed record ExtraData(Dictionary<long,Jar> Jars,Dictionary<long,int> Gauge,Dictionary<long,string> Missing);
    private static readonly Lazy<ExtraData> Extras=new(()=>
    {
        using var raw=typeof(GiftCatalog).Assembly.GetManifestResourceStream("FreshRoot.consumable-rewards.json.gz");
        using var stream=new GZipStream(raw, CompressionMode.Decompress);
        return JsonSerializer.Deserialize<ExtraData>(stream) ?? throw new InvalidDataException("Invalid consumable data");
    });
    internal static bool IsJar(long id)=>Extras.Value.Jars.ContainsKey(id);
    internal static int WatcherGain(long id)=>Extras.Value.Gauge.GetValueOrDefault(id);
    internal static bool IsFixedUse(long id)=>id is 490019168 or 490019173 or 490019175 or 490023114;
    internal static bool IsChoiceAlias(long id)=>id is 490026346 or 490026540 or >=490026347 and <=490026349;
    private static readonly string[] JobNames={"swordman","fighter","gunner","mage","priest","at gunner","thief","at fighter","at mage","demonic swordman","creator mage","at swordman","knight","demonic lancer","at priest","gun blader"};
    // These four quest rewards have alternate exchange prices on the item, not a key.
    // Keep priced copies gated until their specific reward quest is complete.
    private static bool IsIssuedReward(CharRow row,long id,long[] need) => id switch {
        2749378 or 2749379 => need is [2749330,10] && CharStore.GetCompletedQuests(row).Contains(20580u),
        2749654 => need is [2749240,50] && CharStore.GetCompletedQuests(row).Contains(20652u),
        10309366 => need is [10309367,24] && CharStore.GetCompletedQuests(row).Contains(6308u),
        490022758 => need is [490013308,35], // Blade training reward, no such material in the V34 item list
        _ => false
    };
    private static int Draw(long[] data,int start,int width,int weight)
    {
        if(start>=data.Length || (data.Length-start)%width!=0)
            throw new InvalidDataException("Invalid lottery data");
        long total=0;
        for(int k=start+weight;k<data.Length;k+=width){
            if(data[k]<0)throw new InvalidDataException("Negative lottery weight");
            total=checked(total+data[k]);
        }
        if(total<=0 || total>int.MaxValue)throw new InvalidDataException("Invalid lottery weight");
        long ticket=RandomNumberGenerator.GetInt32((int)total);
        for(int k=start;k<data.Length;k+=width)if((ticket-=data[k+weight])<0)return k;
        throw new InvalidDataException("Lottery roll outside pool");
    }
    private static int ReadJar(CharRow row,Jar jar,List<Reward> rewards)
    {
        if(row.Level<jar.Min || jar.Max!=0 && row.Level>jar.Max || jar.Jobs.Length>0 && !jar.Jobs.Contains(row.Job))
            throw new InvalidDataException("Jar requires a different level or class");
        if(jar.Cost<0 || CharStore.GetGold(row)<jar.Cost)throw new InvalidDataException("Insufficient gold for jar");
        int k=Draw(jar.Pool,0,3,1);
        long id=jar.Pool[k],qty=jar.Pool[k+2];
        if(id==0){
            if(qty<=0 || qty>int.MaxValue)throw new InvalidDataException("Invalid jar gold");
            rewards.Add(new(0,qty,"gold"));
            return checked((int)qty-jar.Cost);
        }
        int upgrade=jar.Remodel.Length==0?0:checked((int)jar.Remodel[Draw(jar.Remodel,0,2,0)+1]);
        rewards.Add(new(id,qty,Kind(id,"stackable"),Upgrade:upgrade));
        return -jar.Cost;
    }
    private static readonly long[] CareerBoxIds=[490023514,490710903,10308573,10308574,10308575,10308576,10308577,10308578,490025809,490986201,490986202];
    private static Dictionary<long,string>? careerBoxes;
    internal static void WarmCareerBoxes()
    {
        if(!PvfResources.CareerTryGetList("list/stackable.lst",out var list))return;
        var boxes=new Dictionary<long,string>();
        foreach(var id in CareerBoxIds)
            if(list.TryGetValue((uint)id,out var path) && PvfResources.CareerTryRead(path,out var text) &&
               !string.IsNullOrWhiteSpace(text)) boxes[id]=text;
        careerBoxes=boxes;
    }
    private static bool Definition(long source,out string text)
    {
        if(Array.IndexOf(CareerBoxIds,source)>=0)
        {
            if(careerBoxes!=null)
            {
                if(careerBoxes.TryGetValue(source,out text))return true;
            }
            else if(PvfResources.CareerTryGetList("list/stackable.lst",out var list) && list.TryGetValue((uint)source,out var path)
                && PvfResources.CareerTryRead(path,out text) && !string.IsNullOrWhiteSpace(text))return true;
        }
        if(IsJar(source) || source==490023114){ text="";return true; }
        if(source is 490019168 or 490019173 or 490019175)source+=1000; // same named return-day reward; earlier rows use unrelated scripts
        return Definitions.Value.TryGetValue(source,out text)||Extras.Value.Missing.TryGetValue(source,out text);
    }
    private static string ChoiceCatalog(long id,string text)
    {
        if(id is >=490012508 and <=490012510)
            return Definitions.Value[490002754+(id-490012508)]; // same colour, normal DPL set, identical 14 job groups
        if(id is >=490026347 and <=490026349)
            return Extras.Value.Missing[490026346]; // never hand out placeholder equipment 27800
        if(id==490021841)
            return text.Replace("[/booster info]","[/booster select category]");
        return text;
    }
    internal static (int Start,int End) DeferredSlotRange(long id) =>
        Kind(id,"stackable")=="equipment"?(9,64):CharStore.CategoryRange(id);
    private static string CashKind(long id)=>PremiumContracts.Rules.ContainsKey(id)?"premium":Kind(id,"stackable");
    private static void ReadFixed(string text,List<Reward> rewards,CharRow row)
    {
        var values=Numbers(Section(text,"package data"));
        int width=2;
        if(values.Length==0) {
            values=Numbers(Section(text,"package data include usable period"));
            width=3;
        }
        if(values.Length==0 && text.Contains("[booster info]")){ ReadRandom(text,rewards,row);return; }
        if(values.Length==0||values.Length%width!=0)throw new InvalidDataException("Invalid package data");
        for(int i=0;i<values.Length;i+=width){
            if(width==3 && values[i+2]!=0)throw new InvalidDataException("Unsupported package expiry");
            rewards.Add(new(values[i],values[i+1],Kind(values[i],"stackable")));
        }
    }

    private static void ReadRandom(string text,List<Reward> rewards,CharRow row)
    {
        var region=Regex.Match(text,@"(?ms)^\[booster info\]\s*(.*?)^\[/booster info\]");
        if(!region.Success)throw new InvalidDataException("Missing random gift pools");
        string content=region.Groups[1].Value;
        const string fields=@"(?ms)^\[([^/\]\r\n]+)\]\s*(.*?)^\[/\1\]";
        if(Regex.Replace(content,fields,"").Trim().Length!=0)
            throw new InvalidDataException("Unsupported random gift pool modifier");
        bool conditional=false,matched=false;
        foreach(Match pool in Regex.Matches(content,fields))
        {
            string kind=pool.Groups[1].Value,data=pool.Groups[2].Value;
            long[] values;
            if(kind is "charactor" or "grow type"){
                conditional=true;
                var header=Regex.Match(data,@"^\s*\x60\[([^\]]+)\]\x60\s+");
                if(!header.Success)throw new InvalidDataException("Malformed job reward");
                if(row.Job<0||row.Job>=JobNames.Length||JobNames[row.Job]!=header.Groups[1].Value)continue;
                var v=Numbers(data[header.Length..]);
                bool branch=kind=="grow type";
                if(v.Length<(branch?4:3))throw new InvalidDataException("Missing job reward");
                if(row.Level<v[0]||row.Level>v[1]||branch && (CharStore.GetGrowType(row)&15)!=v[2])continue;
                matched=true;
                values=v[(branch?3:2)..];kind="stackable";
            }else values=Numbers(data);
            if(kind is not ("etc" or "equipment" or "stackable" or "emblem" or "booster" or "avatar" or "creature" or "cera" or "broadcast"))
                throw new InvalidDataException("Unsupported conditional random gift pool: "+kind);
            int width=kind=="avatar"?5:kind=="broadcast"?4:3;
            if(values.Length==1&&values[0]==1)continue; // ignore empty optional pools, never commit a box with no rewards
            if(values.Length<1||values[0]<1||values[0]>255)throw new InvalidDataException("Invalid random gift pool shape");
            for(int n=0;n<values[0];n++){
                int k=Draw(values,1,width,1);
                long id=values[k],count=values[k+2];
                if(id==0&&rewards.Count!=0)continue; // optional bonus missed, retain the guaranteed reward
                int model=kind=="avatar"?checked((int)values[k+3]):3;
                int ability=kind=="avatar"?checked((int)values[k+4]):0;
                if(ability is <0 or >=255)throw new InvalidDataException("Invalid avatar option");
                rewards.Add(new(id,count,kind=="cera"?CashKind(id):Kind(id,kind=="broadcast"?"stackable":kind),model,ability));
            }
        }
        if(conditional&&!matched)throw new InvalidDataException("No gift pool for character class, level and advancement");
    }

    private const string GroupPattern=@"(?ms)^\[booster select category\]\s*(.*?)^\[/booster select category\]";
    private const string GroupHeader=@"^\s*(\d+)\s+(\d+)\s+";
    private const string GroupField=@"(?ms)^\[([^/\]\r\n]+)\]\s*(.*?)^\[/\1\]";
    private static void ReadSelection(string text,byte[] body,List<Reward> rewards,long source,CharRow row)
    {
        // Only share the choice groups. The original box still owns its cost,
        // quantity, eligibility, restrictions and expiry. C2S carries IDs, not row offsets.
        var groups = Regex.Matches(source == 10312683 ? Definitions.Value[490025446] : text, GroupPattern);
        // The old 10312683 menu and its additive update use the same class
        // order. The reference swaps four pairs of subclasses (130 old IDs).
        int subclass = body.Length >= 8 ? body[7] : 0;
        if (source == 10312683 && body.Length >= 8)
            subclass = (body[6], subclass) switch
            {
                (1 or 7, 1 or 2) => 3 - subclass,
                (4 or 5, 2 or 3) => 5 - subclass,
                _ => subclass
            };
        bool bare=body.Length==6 || body.Length==8&&body[6]==0&&body[7]==0;
        if(!bare&&(body.Length<14||body.Length>2305||body[^1]!=0))
            throw new InvalidDataException("Incomplete gift selection");
        string requested=Section(text,"booster selection num");
        int count=requested.Length==0?1:int.Parse(requested);
        // A few single-award boxes have no numeric selection field or choice dialog.
        bool one=bare && groups.Count==1 && requested.Length==0;
        int implicitGroup=-1;
        if(bare && source is >=490012508 and <=490012510 && row.Job is >=0 and <16)
            implicitGroup=new[]{2,5,6,9,10,7,11,4,8,2,9,3,12,13,1,0}[row.Job];
        if(bare&&!one&&implicitGroup<0)throw new InvalidDataException("Please select a gift reward");
        List<Reward> chosen=null;
        foreach(Match block in groups)
        {
            var raw=block.Groups[1].Value;
            var header=Regex.Match(raw,GroupHeader);
            if(!header.Success)continue;
            if(!one&&(int.Parse(header.Groups[1].Value)!=(bare?implicitGroup:body[6]) ||
                    int.Parse(header.Groups[2].Value)!=(bare?0:subclass)))continue;
            var candidate=SelectProducts(raw[header.Length..],count,body,bare,one);
            if(candidate==null)continue;
            if(chosen!=null&&!chosen.SequenceEqual(candidate))throw new InvalidDataException("Ambiguous reward group");
            chosen=candidate;
        }
        if(chosen==null)throw new InvalidDataException("Invalid reward or gift group");
        if (source == 10312683 && (chosen.Count != 1 || chosen[0].Count != 1 || !CharStore.IsEmblemItem(chosen[0].Item)))
            throw new InvalidDataException("Invalid platinum emblem selection");
        rewards.AddRange(chosen);
    }

    private static List<Reward> SelectProducts(string text,int selection,byte[] body,bool bare,bool one)
    {
        int modifier(string name)=>int.TryParse(Section(text,name),out var n)?n:0;
        var upgrade=modifier("booster equipment upgrade");var separate=modifier("booster equipment separate");
        var fixedOptions=new Dictionary<long,int>();
        var products=new List<Reward>();long[] weights=null;
        foreach(Match field in Regex.Matches(text,GroupField))
        {
            string kind=field.Groups[1].Value;
            var values=Numbers(field.Groups[2].Value);
            if(kind=="force insert avatar option"){
                if(values.Length%2!=0)throw new InvalidDataException("Invalid forced avatar options");
                for(int j=0;j<values.Length;j+=2)fixedOptions[values[j]]=checked((int)values[j+1]);
                continue;
            }
            if(kind=="random probability"){weights=values;continue;}
            if(kind is not ("avatar" or "equipment" or "stackable" or "etc" or "creature" or "emblem" or "cera"))
                throw new InvalidDataException("Unsupported gift category field: "+kind);
            bool avatar=kind=="avatar";
            int width=avatar && values.Length!=2?4:2;
            if(values.Length%width!=0) throw new InvalidDataException("Malformed gift reward tuple");
            for(int j=0;j<values.Length;j+=width){
                var model=width==4?checked((int)values[j+2]):3;
                var option=width==4?checked((int)values[j+3]):0;
                if(option is <-1 or >254||model< -1)throw new InvalidDataException("Invalid avatar settings");
                long id=values[j];
                products.Add(new(id,values[j+1],kind=="cera"?CashKind(id):Kind(id,kind),
                    model==-1?0:model,Math.Max(0,option),kind=="equipment"?upgrade:0,kind=="equipment"?separate:0));
            }
        }
        // Grade, recommendation and broadcast labels describe the UI. Only server product rows grant items.
        string remainder=Regex.Replace(text,GroupField,"");
        remainder=Regex.Replace(remainder,@"(?m)^\[(?:booster equipment (?:upgrade|separate|grade)|broadcast upgrade|recommend|default select)\][ \t]*\r?\n[ \t]*\d+(?:[ \t]+\d+)*[ \t]*\r?$","");
        if(remainder.Trim().Length!=0)throw new InvalidDataException("Unsupported gift group modifier");
        if(products.Count==0||products.Count>65535||one&&products.Count!=1)return null;
        var entries=products.GroupBy(p=>p.Item).ToDictionary(g=>g.Key,g=>g.ToList());
        var defaults=Numbers(Section(text,"default select"));
        var must=defaults.Skip(1).Where(entries.ContainsKey).Distinct().ToArray();
        int count=selection==0?entries.Count:selection;
        if(count is <1 or >255||entries.Count<count)return null;
        var ids=entries.Keys.ToList();
        var abilities=new Dictionary<long,int>();
        if(!bare){
            // Some clients collapse duplicate IDs in grant-all boxes. Others include each row.
            int sent=count;
            bool Fits(int n){
                int offset=8+4*n;
                return n is >=1 and <=255 && offset<body.Length && body.Length==offset+2+5*body[offset];
            }
            if(!Fits(sent)){
                if(selection==0 && products.Count!=count && Fits(products.Count))sent=products.Count;
                else if(selection>0 && must.Length>0 && Fits(count-must.Length))sent=count-must.Length;
                else return null;
            }
            ids=Enumerable.Range(0,sent).Select(j=>(long)BitConverter.ToUInt32(body,8+4*j)).ToList();
            if(sent<count)ids.AddRange(must);
            if(ids.Any(id=>!entries.ContainsKey(id))||ids.Distinct().Count()!=count)return null;
            if(sent>count&&!ids.Order().SequenceEqual(products.Select(p=>p.Item).Order()))return null;
            if(selection>0 && !must.All(ids.Contains))return null;
            int at=8+4*sent;
            for(int j=0;j<body[at];j++){
                int pos=at+1+5*j;
                long id=BitConverter.ToUInt32(body,pos);int ability=body[pos+4];
                if(!ids.Contains(id)||ability==255||!abilities.TryAdd(id,ability)||entries[id][0].Kind!="avatar")return null;
            }
        }
        var issued=new List<Reward>();
        foreach(long id in ids.Distinct()){
            var options=entries[id];
            if(selection!=0&&options.Any(v=>v!=options[0]))throw new InvalidDataException("Inconsistent reward rows");
            foreach(var item in options.Take(selection==0?options.Count:1)){
                var ability=fixedOptions.GetValueOrDefault(id,abilities.GetValueOrDefault(id,item.Ability));
                if(ability is <0 or >=255)throw new InvalidDataException("Invalid forced avatar option");
                int level=item.Upgrade;
                if(level==255){
                    if(weights==null)throw new InvalidDataException("Missing upgrade distribution");
                    level=checked((int)weights[Draw(weights,0,2,1)]);
                }
                if(level is <0 or >31 || item.Separate is <0 or >8)throw new InvalidDataException("Invalid equipment upgrade");
                issued.Add(item with {Ability=ability,Upgrade=level});
            }
        }
        return issued;
    }
}

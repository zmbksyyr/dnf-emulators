using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Read-only PVF Wisdom pools and mythology variants. The trigger
/// rates are the explicitly adopted replica reference, not claimed PVF rates.</summary>
public sealed class LocalOculusBossEquipmentCatalog(PvfResourceProvider resources,LocalPvfItemTemplates items,
    uint epic=LocalOculusBossEquipmentRules.ReferenceEpic,uint mythic=LocalOculusBossEquipmentRules.ReferenceMythic)
    :ILocalOculusBossEquipmentCatalog
{
    private sealed record Candidate(LocalItemTemplate Template,uint Weight,ImmutableArray<byte[]> Options);
    private ImmutableDictionary<byte,ImmutableArray<Candidate>>? _pools;
    private string? _hash;
    public string Hash=>_hash??throw new InvalidOperationException("Oculus equipment catalog is not prepared");
    public int Prepare()
    {
        if(_pools is not null)return _pools.Values.Sum(pool=>pool.Length);
        if((ulong)epic+mythic>LocalOculusBossEquipmentRules.Denominator)throw new InvalidDataException("Oculus reference rates exceed one");
        var text=new CommerceResourceTexts(resources);
        string Read(string path)=>text.Text(path);
        string support=Read("etc/supportdropsystem.etc"),table=Read("etc/helldropepicitemtable.etc");
        var areas=LocalGameplayResourceText.Blocks(support,"info").Where(block=>Numbers(block,"dungeon index").SequenceEqual(new[]{100000151}))
            .Select(block=>Numbers(block,"area")).ToArray();
        if(areas.Length!=1||areas[0].Length!=2||areas[0][0]<=0)throw new InvalidDataException("Wisdom has no unique PVF drop-area mapping");
        int area=0;var raw=new Dictionary<byte,(uint Id,uint Weight)[]>();
        foreach(Match block in Regex.Matches(table,@"\[drop area\]\s*(\d+)|\[drop epic item list\](.*?)\[/drop epic item list\]",RegexOptions.Singleline))
        {
            if(block.Groups[1].Success){area=int.Parse(block.Groups[1].Value,CultureInfo.InvariantCulture);continue;}
            if(area!=areas[0][0])continue;
            var values=Ints(block.Groups[2].Value);
            if(values.Length<3||values.Length%2!=1)throw new InvalidDataException("Wisdom pool is not an item/weight stream");
            if(values[0] is not (2 or 3))continue;
            var rows=Enumerable.Range(0,(values.Length-1)/2).Select(i=>(Id:checked((uint)values[1+2*i]),Weight:checked((uint)values[2+2*i]))).ToArray();
            if(rows.Length>8192||rows.Any(row=>row.Id==0||row.Weight==0)||rows.Select(row=>row.Id).Distinct().Count()!=rows.Length
                ||!raw.TryAdd((byte)values[0],rows))throw new InvalidDataException("Wisdom equipment pool has duplicate or invalid rows");
        }
        if(raw.Count!=2)throw new InvalidDataException("Wisdom epic and mythology pools are required");
        items.Prepare(raw.Values.SelectMany(row=>row.Select(candidate=>candidate.Id)));
        string type=Read("etc/customability/mythoptions.etc"),index=Read("etc/customability/mythoptions.lst");
        if(CommerceResourceTexts.Section(type,"custom ability type").Trim()!="`mythology enchant`")
            throw new InvalidDataException("Mythology type differs from its PVF catalog");
        var root=Index(index);var optionCache=new Dictionary<int,(byte[] Variants,string Hash)>();
        (byte[] Variants,string Hash) Option(int id)
        {
            if(optionCache.TryGetValue(id,out var cached))return cached;
            if(!root.TryGetValue(id,out var relative))throw new InvalidDataException("Mythology EQU option is missing from its index");
            string path=Path("etc/customability/",relative),sub=Read(path);var variants=Index(sub);
            if(variants.Count is <1 or >256||variants.Keys.Any(key=>key is <0 or >255))throw new InvalidDataException("Mythology variant IDs exceed one byte");
            var identity=new StringBuilder(text.Hash(path));
            foreach(var row in variants)
            {
                string leaf=Path("etc/customability/mythoptions/",row.Value);
                if(string.IsNullOrWhiteSpace(Read(leaf)))throw new InvalidDataException("Mythology variant is empty");
                identity.Append('\n').Append(row.Key.ToString(CultureInfo.InvariantCulture)).Append(':').Append(text.Hash(leaf));
            }
            cached=(variants.Keys.Select(key=>checked((byte)key)).ToArray(),Sha(identity.ToString()));optionCache.Add(id,cached);return cached;
        }
        var pools=ImmutableDictionary.CreateBuilder<byte,ImmutableArray<Candidate>>();
        var source=new StringBuilder(LocalOculusBossEquipmentRules.Policy).Append('\n').Append(epic).Append('\n').Append(mythic)
            .Append('\n').Append(text.Hash("etc/supportdropsystem.etc")).Append('\n').Append(text.Hash("etc/helldropepicitemtable.etc"));
        foreach(var pool in raw.OrderBy(row=>row.Key))
        {
            var candidates=ImmutableArray.CreateBuilder<Candidate>();ulong sum=0;
            foreach(var row in pool.Value)
            {
                string path=text.Resolve("equipment",row.Id),definition=Read(path);
                if(Numbers(definition,"minimum level").Single()!=100||Numbers(definition,"rarity").Single()!=(pool.Key==3?7:4))
                    throw new InvalidDataException("Wisdom pool contains an item outside its level100 rarity");
                var template=items.Get(row.Id);
                if(template is null)
                {
                    // Reuse the existing pinned level100 legacy-skill parser.
                    // A boxglove/staff/chakra weapon keeps its real per-job
                    // skill permission; acquisition does not grant that skill.
                    template=LocalGhentSpecialRewardCatalog.ParseTemplate(row.Id,true,definition,text.Hash(path),text.WeaponRequirementTokens(path));
                    items.RegisterGiftTemplates([template]);
                }
                ImmutableArray<byte[]> options=[];
                if(pool.Key==3)
                {
                    int count=Numbers(definition,"custom ability count").Single();var ids=Numbers(definition,"custom ability info list");
                    if(count is not (3 or 4)||ids.Length!=count||ids.Distinct().Count()!=count
                        ||CommerceResourceTexts.Section(definition,"custom ability type").Trim()!="`mythology enchant`")
                        throw new InvalidDataException("Mythology equipment has an unsupported ordered option profile");
                    var slots=ids.Select(Option).ToArray();options=slots.Select(slot=>slot.Variants).ToImmutableArray();
                    string profile=Sha(text.Hash(path)+"\n"+text.Hash("etc/customability/mythoptions.etc")+"\n"+text.Hash("etc/customability/mythoptions.lst")
                        +"\n"+string.Join('\n',ids.Zip(slots,(id,slot)=>id.ToString(CultureInfo.InvariantCulture)+":"+slot.Hash)));
                    template=template with {MythologyHash=profile,MythologyOptions=checked((byte)count)};
                }
                if(template.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment)||!LocalItemRules.ValidTemplate(template))
                    throw new InvalidDataException("Oculus equipment is not a complete ordinary instance");
                candidates.Add(new(template,row.Weight,options));sum+=row.Weight;
                source.Append('\n').Append(row.Id).Append(':').Append(row.Weight).Append(':').Append(template.ResourceHash).Append(':').Append(template.MythologyHash);
            }
            if(sum is 0 or >uint.MaxValue)throw new InvalidDataException("Oculus equipment pool weight exceeds its bounded draw");
            pools.Add(pool.Key,candidates.ToImmutable());
        }
        _pools=pools.ToImmutable();_hash=Sha(source.ToString());return _pools.Values.Sum(pool=>pool.Length);
    }
    public LocalOculusBossEquipmentPlan Plan(Guid run,ushort actor,Func<uint,uint>? random=null)
    {
        if(_pools is null)throw new InvalidOperationException("Oculus equipment catalog is not prepared");
        uint sequence=0;
        uint Next(uint bound)
        {
            if(bound==0)throw new InvalidDataException("Equipment draw has an empty bound");
            if(random is not null){uint selected=random(bound);return selected<bound?selected:throw new InvalidDataException("Equipment selector exceeds its bound");}
            string seed=Hash+"\n"+run.ToString("N")+"\n"+actor.ToString(CultureInfo.InvariantCulture)+"\n"+(sequence++).ToString(CultureInfo.InvariantCulture);
            ulong limit=(1UL<<32)/bound*bound;
            for(int attempt=0;attempt<64;attempt++)
            {
                uint value=BinaryPrimitives.ReadUInt32LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes(seed+"\n"+attempt.ToString(CultureInfo.InvariantCulture)))) ;
                if(value<limit)return value%bound;
            }
            throw new InvalidDataException("Equipment rejection draw exceeded its bounded budget");
        }
        uint outcome=Next(LocalOculusBossEquipmentRules.Denominator);
        byte pool=outcome<mythic?(byte)3:outcome<(ulong)mythic+epic?(byte)2:(byte)0;
        if(pool==0)return new(LocalOculusBossEquipmentRules.Policy,Hash,epic,mythic,outcome,0,0,0,0,0,null);
        var choices=_pools[pool];uint total=checked((uint)choices.Sum(row=>(long)row.Weight)),draw=Next(total),start=0;
        foreach(var choice in choices)
        {
            if(draw>=start+choice.Weight){start+=choice.Weight;continue;}
            LocalMythologyState? state=null;
            if(pool==3)
            {
                var values=new byte[5];for(int i=0;i<choice.Options.Length;i++)values[i]=choice.Options[i][Next((uint)choice.Options[i].Length)];
                state=new(choice.Template.MythologyHash!,choice.Template.MythologyOptions,values[0],values[1],values[2],values[3],values[4]);
            }
            var reward=new LocalDungeonDropReward(0,choice.Template,Next(999999998)+1,choice.Template.MaximumDurability){Mythology=state};
            var result=new LocalOculusBossEquipmentPlan(LocalOculusBossEquipmentRules.Policy,Hash,epic,mythic,outcome,pool,total,draw,start,choice.Weight,reward);
            LocalOculusBossEquipmentRules.Validate(result);return result;
        }
        throw new InvalidDataException("Equipment weighted selection has no source row");
    }
    private static string Sha(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private static int[] Ints(string text)=>text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).Select(value=>int.Parse(value,CultureInfo.InvariantCulture)).ToArray();
    private static int[] Numbers(string text,string tag)=>Ints(CommerceResourceTexts.Section(text,tag));
    private static Dictionary<int,string> Index(string text)
    {
        var result=new Dictionary<int,string>();var matches=Regex.Matches(text,@"(\d+)\s+`([^`]+)`");
        if(!string.IsNullOrWhiteSpace(Regex.Replace(text,@"\d+\s+`[^`]+`","")))throw new InvalidDataException("Mythology index has unsupported tokens");
        foreach(Match match in matches)if(!result.TryAdd(int.Parse(match.Groups[1].Value,CultureInfo.InvariantCulture),match.Groups[2].Value))
            throw new InvalidDataException("Mythology index repeats an ID");
        return result;
    }
    private static string Path(string root,string relative)
    {
        string result=(root+relative).ToLowerInvariant();
        if(relative.StartsWith('/')||relative.Contains('\\')||relative.Contains("..",StringComparison.Ordinal))throw new InvalidDataException("Mythology path leaves its resource root");
        return result;
    }
}

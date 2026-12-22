using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;
using static Serve100.Infrastructure.Resources.LocalGameplayResourceText;

namespace Serve100.Infrastructure.Resources;

internal static partial class LocalWeiyangDropCatalog
{
    public const string Root="etc/gcontents/200618_miangdevilpalace/";
    // 词条名到编号的顺序取自 100 客户端 sub_145055BC0，编号就是这里的位置；与 odddata.etc 的行序不同。
    private static readonly string[] Names=(
        "all add absolute damage amplify|dark add absolute damage amplify|light add absolute damage amplify|fire add absolute damage amplify|"+
        "water add absolute damage amplify|skill attack bonus amplify|increase critical damage amplify|increase damage amplify|"+
        "all attack bonus amplify|physical_magical attack amplify|equipment attack amplify|all elemental attack amplify|buffer buff status|"+
        "buffer buff status rate|buffer buff equipment damage|buffer buff equipment damage rate|buffer awaken status|buffer awaken status rate|"+
        "hp max|mp max|physical defence|magical defence|physical critical|magical critical|dark element defence|light element defence|"+
        "fire element defence|water element defence|speed|avoid|stuck|jump|hp regen|mp regen|dark element|light element|fire element|"+
        "water element|10_15 skill level up|20_25 skill level up|30_35 skill level up|40_45 skill level up|55_60 skill level up|"+
        "65_70 skill level up|75_80 skill level up|awaken skill 1 level skill up|awaken skill 2 level skill up|awaken skill 3 level skill up|"+
        "inventory max weight|add damage by bleeding|add damage by blind|add damage by burn|add damage by confuse|add damage by curse|"+
        "add damage by freeze|add damage by hold|add damage by lightning|add damage by poison|add damage by sleep|add damage by slow|"+
        "add damage by stone|add damage by stun|add bleeding|add blind|add burn|add confuse|add curse|add freeze|add hold|add lightning|"+
        "add poison|add sleep|add slow|add stone|add stun|add bleeding resist|add blind resist|add burn resist|add confuse resist|"+
        "add curse resist|add freeze resist|add hold resist|add lightning resist|add poison resist|add sleep resist|add slow resist|"+
        "add stone resist|add stun resist|add critical resist|decrease bleeding|decrease blind|decrease burn|decrease confuse|decrease curse|"+
        "decrease freeze|decrease hold|decrease lightning|decrease poison|decrease sleep|decrease slow|decrease stone|decrease stun|"+
        "decrease fire resist|decrease water resist|decrease light resist|decrease dark resist|decrease physical damage reduce|"+
        "decrease magical damage reduce|add damage by counter|super armor|hold immune|add damage by beast|add damage by devil|"+
        "add damage by human|add damage by organic|add damage by spirit|add damage by undead|add damage by back attack|"+
        "aura add all attack bonus rate|aura physical defence|aura magical defence|add damage by oddpower|dochel power|dool power|"+
        "gunggi power|hondon power|dual hpmax physicaldefence|dual hpmax magicaldefence|skill attack bonus|increase critical damage|"+
        "increase damage|all attack bonus|physical_magical attack|equipment attack").Split('|');

    public static LocalWeiyangData Load(PvfResourceProvider resources)
    {
        const int budget=1048576;
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        string Read(string path)
        {
            string text=resources.ReadText(path,budget);
            hash.AppendData(Encoding.UTF8.GetBytes(text));
            return text;
        }
        var ids=Names.Select((name,i)=>(name,Id:(byte)(i+1))).ToDictionary(x=>x.name,x=>x.Id,StringComparer.Ordinal);
        ImmutableArray<LocalWeiyangOddRow> Odd(string text,string tag)
            =>OddRow().Matches(Section(text,tag)).Select(m=>new LocalWeiyangOddRow(ids[m.Groups[1].Value],int.Parse(m.Groups[2].Value),
                int.Parse(m.Groups[3].Value),int.Parse(m.Groups[4].Value))).Where(r=>r.Weight>0).ToImmutableArray();
        static ImmutableArray<LocalWeiyangWeighted> Weighted(string text)
        {
            var fields=Integers(text);
            if(fields.Length%2!=0)throw new InvalidDataException("Invalid Weiyang drop row");
            var rows=fields.Chunk(2).Select(x=>new LocalWeiyangWeighted((uint)x[0],x[1])).Where(x=>x.Weight>0).ToImmutableArray();
            if(rows.Any(r=>LocalWeiyangTicket.Find(r.Item) is null&&LocalWeiyangOdd.Rank(r.Item)==0))throw new InvalidDataException("Unknown Weiyang drop item");
            return rows;
        }
        var floors=ImmutableArray.CreateBuilder<LocalWeiyangFloor>(LocalWeiyangTicket.Floors);
        for(int floor=1;floor<=LocalWeiyangTicket.Floors;floor++)
        {
            string drops=Read(Root+$"droptable/floor_{floor}.etc"),options=Read(Root+$"optiondata/floor_{floor}.etc");
            ImmutableArray<ImmutableArray<LocalWeiyangWeighted>> Groups(string tag)=>[..Blocks(Section(drops,tag),"group").Select(Weighted)];
            var compass=ImmutableArray.CreateBuilder<LocalWeiyangOptionGroup>();
            foreach(string block in Blocks(Section(options,"compass"),"group"))
            {
                var fields=Integers(block);
                if(fields.Length<3||fields.Length%2==0)throw new InvalidDataException("Invalid compass option group");
                var choices=fields.Skip(1).Chunk(2).Where(x=>x[1]>0).Select(x=>(checked((byte)x[0]),x[1])).ToImmutableArray();
                if(fields[0]>0&&!choices.IsEmpty)compass.Add(new(fields[0],choices));
            }
            var row=new LocalWeiyangFloor(Groups("common"),Groups("follower"),Groups("villain"),Groups("boss"),
                Weighted(Section(Section(drops,"boss"),"group single play")),Odd(options,"real"),Odd(options,"virtual red"),
                Odd(options,"virtual green"),Odd(options,"virtual blue"),compass.ToImmutable());
            if(row.Common.Length!=2||row.Boss.Length!=2||row.Tickets.IsEmpty||row.Real.IsEmpty||row.Red.IsEmpty||row.Green.IsEmpty||row.Blue.IsEmpty
                ||row.Compass.Length<8)throw new InvalidDataException($"Incomplete Weiyang floor {floor}");
            floors.Add(row);
        }
        return new(Convert.ToHexString(hash.GetHashAndReset()),floors.MoveToImmutable(),Independent(resources.ReadText("etc/independent_drop.etc",budget)));
    }

    // 试炼首领和藏宝房宝箱怪：owner monster 0 五档概率 四档份数 …，紧跟 [list]。
    private static ImmutableDictionary<uint,ImmutableArray<LocalWeiyangIndependentDrop>> Independent(string text)
    {
        var rows=new Dictionary<uint,List<LocalWeiyangIndependentDrop>>();
        foreach(Match match in IndependentRow().Matches(text))
        {
            var head=Integers(match.Groups[1].Value);
            uint code=(uint)head[1];
            if(code is not (>=407000732 and <=407000767 or >=407001240 and <=407001255))continue;
            var pool=Integers(match.Groups[2].Value).Chunk(2).Select(x=>new LocalWeiyangWeighted((uint)x[0],x[1])).Where(x=>x.Weight>0).ToImmutableArray();
            if(head[0]!=0||head[2]!=0||head[3] is <=0 or >1000000||head[8] is <1 or >8||pool.IsEmpty||pool.Any(r=>LocalWeiyangOdd.Rank(r.Item)==0))
                throw new InvalidDataException($"Unexpected Weiyang independent drop {code}");
            if(!rows.TryGetValue(code,out var list))rows[code]=list=[];
            list.Add(new(head[3],head[8],pool));
        }
        if(rows.Count!=52)throw new InvalidDataException("Missing Weiyang independent drops");
        return rows.ToImmutableDictionary(x=>x.Key,x=>x.Value.ToImmutableArray());
    }

    [GeneratedRegex(@"`([^`]+)`\s+(-?\d+)\s+(-?\d+)\s+(\d+)")] private static partial Regex OddRow();
    [GeneratedRegex(@"(\b0 40700\d{4} 0(?: -?\d+){14,16})\s*\[list\]\s*([\d\s]+?)\s*\[/list\]")] private static partial Regex IndependentRow();
}

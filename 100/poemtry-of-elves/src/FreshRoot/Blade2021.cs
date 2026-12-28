using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using S = FreshRoot.CharStore.BladeSongState;

namespace FreshRoot;

// Keep V34's legacy state intact. Only project the 2021 rows onto N2085.
public sealed class BladeJournal
{
    public Dictionary<int,int> Counts {get;set;}=new();
    public Dictionary<long,int> Equipment {get;set;}=new();
    public string LastDay {get;set;}="";
    public int Experiences {get;set;}
    // One-based active task. Zero also covers existing saves with no accepted task.
    public int ExperienceStarted {get;set;}
    public string AdventureDay {get;set;}="";
    public uint AdventureDailyClears {get;set;}
    public int Points {get;set;}
    public int Earned {get;set;}
    public int Level {get;set;}
    public int Exp {get;set;}
    // Snapshot of chapters already paid automatically by the old server.
    // null means this character has not yet crossed the upgrade boundary.
    public Dictionary<int,int>? PrepaidChapters {get;set;}
    public int PrepaidLevelBoxes {get;set;}
}
internal static class Blade2021
{
    internal sealed record Row(int Id,string Text,int Goal,int Item,int Count,int Limit);
    internal sealed record Node(int Product,int[] From);
    internal sealed record Rules(Row[] Rows,int[][] Chapters,long[][] Gear,Node[] Road);
    // Adapter row range for isolated testing, not a verified V34 native opcode.
    internal const int RoadBase=100;
    internal static bool IsNode(int id)=>id>=RoadBase && id<RoadBase+31;
    internal static Row NodeProduct(int id)=>Get(Config!.Road[id-RoadBase].Product);
    internal static string NodeKey(int i)=>"blade21/node/"+i;
    internal static bool[] Completed(HashSet<string> receipts){
        var done=new bool[31];
        var legacy=new Dictionary<int,int>();
        for(int i=0;i<30;i++){
            int id=Config!.Road[i].Product;
            if(!legacy.ContainsKey(id))legacy[id]=Paid(Get(id),receipts);
            done[i]=receipts.Contains(NodeKey(i)) || legacy[id]>0;
            if(legacy[id]>0)legacy[id]--;
        }
        return done;
    }
    internal static bool Available(int i,bool[] done)=>!done[i] && (i==0||Config!.Road[i].From.Any(p=>done[p]));

    private static readonly string PathName=(AppContext.GetData("FreshRoot.Blade2021Rules") as string) ?? Path.Combine(AppContext.BaseDirectory,"blade2021.json");
    private static readonly Lazy<Rules?> Loaded=new(ReadRules);
    private static Rules? Config=>Loaded.Value;
    private static Rules? ReadRules()
    {
        if(!File.Exists(PathName))return null;
        var c=JsonSerializer.Deserialize<Rules>(File.ReadAllText(PathName))!;
        if(c.Gear.Length!=8||c.Gear.Any(g=>g.Length==0)||c.Rows.Length!=71 || c.Rows.Where((x,i)=>x.Id!=i+1||x.Goal<=0||x.Item<=0||x.Count<=0||x.Limit<1).Any()
          ||c.Chapters.Length!=6||c.Chapters.Where((x,i)=>x.Length!=10||x[0]<1||x[^1]!=c.Rows[Basics[i]-1].Goal||!x.SequenceEqual(x.Distinct().Order())).Any())
            throw new InvalidDataException("blade2021.json");
        if(c.Road is not {Length:31} || c.Road[30].Product!=53 ||
           c.Road.Where((n,i)=>!Shop(n.Product)|| (i!=30 && n.Product==53) || n.From==null ||
              (n.From.Length==0)!=(i==0)||n.From.Any(p=>p<0||p>=i)).Any() ||
           c.Rows.Where(r=>Shop(r.Id)&&r.Id!=53).Any(r=>c.Road.Count(n=>n.Product==r.Id)!=r.Limit) ||
           c.Road.Take(30).Sum(n=>c.Rows[n.Product-1].Goal)!=20000)
            throw new InvalidDataException("Blade road rules");
        return c;
    }
    private sealed record MonsterRoom(uint Id,uint[][] Monsters);
    // [is named monster] from the 2021 Blade mobs referenced by the 150 stage layouts.
    private static readonly HashSet<uint> NamedTypes=[109012355,109012356,109012358,109012477,109012498,109012520,407001596,407001599,407001601,407002150,407002151,407002152,407002153,407002161,407002162,407002171,407002172,407002179,407002182,407002183,407003210,407003211,407003212,407003223,407003224,407003246,407003247,407003257,407003258,407003271,407003272,407003273,407003274,407003275];
    private static readonly Lazy<Dictionary<(uint,uint),bool>> SpecialActors=new(()=>{
        using var stream=PvfAssetCache.Open("FreshRoot.blade-dungeon-rooms.json");
        return JsonSerializer.Deserialize<MonsterRoom[]>(stream)!
            .SelectMany(room=>Packets.BaseRoomMonsters(room.Id)
                .Where(m=>m.Item4>=2 || NamedTypes.Contains(m.Item2))
                .Select(m=>(Key:(room.Id,(uint)m.Item1),Boss:m.Item4>=2)))
            .GroupBy(m=>m.Key).ToDictionary(g=>g.Key,g=>g.Any(m=>m.Boss));
    });
    internal static bool Special(uint room,uint actor)=>SpecialActors.Value.ContainsKey((room,actor));
    internal static void RegisterKills(BladeJournal b,int map,IEnumerable<(uint Room,uint Actor)> kills)
    {
        int bosses=0,rare=0,normal=0;
        foreach(var actor in kills){
            if(Packets.IsStoryExtra(actor.Room,actor.Actor))continue;
            if(!SpecialActors.Value.TryGetValue(actor,out var boss))normal++;
            else if(boss)bosses++;
            else rare++;
        }
        Bump(b,4,normal);
        Bump(b,3,rare+bosses);
        Bump(b,BossTasks[map],bosses);
        if(NamedTasks[map]>0)Bump(b,NamedTasks[map],rare);
    }
    internal static bool Gear(long item)=>Enabled && Config!.Gear.Any(g=>Array.BinarySearch(g,item)>=0);
    internal static long GearAt(int stage, Random rng){
        var g=Config!.Gear[Math.Clamp(stage-1,0,7)];
        return g[rng.Next(g.Length)];
    }
    public static bool Enabled=>Config!=null;
    public static Row Get(int id)=>Config!.Rows[id-1];
    public static readonly int[] Basics=[1,2,3,4,5,20];
    private static readonly int[] BossTasks=[21,22,24,25,26,27,29,30,31,32,34,35,36,37,39];
    private static readonly int[] NamedTasks=[58,59,60,0,61,62,63,64,65,66,67,68,69,70,71];
    internal static IEnumerable<int> Region(int i)=>BossTasks.Skip(i*5).Take(5).Concat(NamedTasks.Skip(i*5).Take(5).Where(x=>x!=0));
    public static readonly int[] Area=Enumerable.Range(0,3).SelectMany(Region).ToArray();
    // N2085 slots 72..74 are the three regional "clear mission" rows.
    // Count earned chapters, independently of when the individual badges are claimed.
    internal const int FirstConqueror=72;
    internal const int RegionCount=3;
    internal static string TitleKey(int area)=>"blade21/title/"+area;
    internal static (int Done,int Goal) Conqueror(BladeJournal journal,int area)
    {
        int done=0,goal=0;
        foreach(int id in Region(area)){
            done+=Chapter(journal,id);
            goal+=ChapterLimit(id);
        }
        return (done,goal);
    }
    public static readonly int[] Levels=[6,11,16,18,23,28,33,38,43,48];
    public static readonly int[] Half=[7,8,9,10,12,13,14,15,17,19];
    private static readonly int[] Regional=[4,11,22,38,60];
    // Server test row IDs are independent of native Roadmap slot positions.
    // Intersection of all three V34 event_21blade_*.shp lists.
    public static bool FoshaItem(long id)=>id is
        490022711 or 490022754 or 490022723 or 490022953 or
        490022955 or 490022740 or 490022724 or 490022714 or
        490022713 or 490022741 or 490022742 or 490022722 or
        490022750 or 490022743 or 490022744 or 490022732 or
        490022735;
    public static bool Shop(int id)=>id is >=40 and <=55 && !Levels.Contains(id);
    public static bool Retired(int id)=>id is 56 or 57;
    public static string Key(int id,int order)=>id==53?$"blade21/road/box/{order}":$"blade21/{id}/{order}";
    private static int Paid(Row r,HashSet<string> receipts)
    {
        int n=0;
        while(n<r.Limit && receipts.Contains(Key(r.Id,n+1)))n++;
        // Pre-consolidation stone receipts must still count against the shared cap.
        if(r.Id==55)
            foreach(var old in new[]{"blade21/56/1","blade21/56/2","blade21/57/1"})
                if(receipts.Contains(old))n++;
        return Math.Min(n,r.Limit);
    }
    public static string NextKey(int id,int paid,HashSet<string> receipts)
    {
        if(id==55) return Enumerable.Range(1,5).Select(x=>Key(id,x)).First(x=>!receipts.Contains(x));
        return Key(id,paid+1);
    }
    internal static int ChapterLimit(int id)=>Basics.Contains(id)?10:Area.Contains(id)?5:0;
    internal static string ChapterReceipt(int id,int number)=>
        number==ChapterLimit(id)?Key(id,1):$"blade21/chapter/{id}/{number}";
    internal static int ClaimedChapters(int id,HashSet<string> receipts){
        int limit=ChapterLimit(id);
        if(limit==0)return 0;
        if(receipts.Contains(Key(id,1)))return limit;
        int count=0;
        while(count<limit && receipts.Contains(ChapterReceipt(id,count+1)))count++;
        return count;
    }
    public static int Chapter(BladeJournal b,int id)
    {
        int i=Array.IndexOf(Basics,id);
        return (i<0?Regional:Config!.Chapters[i]).Count(x=>x<=b.Counts.GetValueOrDefault(id));
    }
    public static int Badges(int id,int chapter)=>id switch {
        1=>10*((chapter+1)/2), 5 or 20=>chapter==10?20:chapter>5?10:5,
        2 or 3 or 4=>5+5*((chapter+1)/2),_=>5};
    public static void Bump(BladeJournal b,int id,int n=1)
    {
        if(n>0)b.Counts[id]=(int)Math.Min(Get(id).Goal,(long)b.Counts.GetValueOrDefault(id)+n);
    }
    public static void Road(BladeJournal b,int step)
    {
        if(step<0||step>=16)return;
        // Experience advances strictly in order. Exploration remains repeatable.
        int prior=(1<<step)-1;
        bool first=(b.Experiences&prior)==prior && (b.Experiences&(1<<step))==0;
        if(first){ b.Experiences|=1<<step; b.ExperienceStarted=0; }
        int gain=first?(step<7?200:step<14?250:500):step switch{6=>100,7 or 12 or 13=>150,14 or 15=>250,_=>15};
        b.Earned=(int)Math.Min(int.MaxValue,(long)b.Earned+gain);
    }
    private static int ChapterXp(int id)=>id switch {
        1=>250, 2 or 3 or 4=>100, 5 or 20=>70, _=>20
    };
    // Run before recording a new login, kill, pickup or dismantle. A saved
    // balance may include several completed but uncollected chapters.
    internal static void PreservePrepaid(S s)
    {
        var b=s.Journal;
        if(b.PrepaidChapters!=null)return;
        b.PrepaidChapters=new();
        if(b.Exp<=0)return;
        int remaining=b.Exp;
        foreach(int id in Basics.Concat(Area)){
            int n=Math.Min(Chapter(b,id),remaining/ChapterXp(id));
            if(n==0)continue;
            b.PrepaidChapters[id]=n;
            remaining-=n*ChapterXp(id);
        }
        if(s.InitialLevel==1)b.PrepaidLevelBoxes=Math.Min(remaining/30,BladeSongShopCatalog.LevelRewards.Count);
    }
    private static int ClaimedXp(S s,HashSet<string> paid)
    {
        var b=s.Journal;
        int boxes=s.InitialLevel==1 ? Math.Max(b.PrepaidLevelBoxes,
            BladeSongShopCatalog.LevelRewards.Count(r=>r.Verified && paid.Contains(r.ClaimId))) : 0;
        int xp=30*boxes;
        bool all=true;
        foreach(int id in Basics.Concat(Area)){
            int chapters=Math.Max(b.PrepaidChapters!.GetValueOrDefault(id),ClaimedChapters(id,paid));
            xp+=chapters*ChapterXp(id);
            all&=chapters==ChapterLimit(id);
        }
        // A cap-level entrant has no growth boxes. Preserve the final threshold
        // adjustment only after every chapter has actually been paid.
        return all ? Math.Max(xp,Get(Levels[^1]).Goal) : xp;
    }
    public static void Refresh(S s,int level,string day,IEnumerable<string> receipts,uint dungeon=0,int raid=0)
    {
        PreservePrepaid(s);
        var b=s.Journal;
        if(day!=b.LastDay){Bump(b,1);b.LastDay=day;}
        if(BladeSongDungeons.IsActivityDungeon(dungeon))Bump(b,2);
        if(level>=100){
            int step=raid switch{6=>14,7=>15,9=>13, _=>dungeon switch{
                >=400001401 and <=400001550=>0,
                100000151 or 100002511=>2,100000178=>4,>=100000179 and <=100000181=>5,
                _=>Packets.IsStorm(dungeon)?3:-1}};
            Road(b,step);
        }
        var paid=receipts.ToHashSet();
        // Rebuild from durable claim receipts. Retries, a lost response and a
        // reconnect between item delivery and the journal save cannot pay twice.
        b.Exp=Math.Max(b.Exp,ClaimedXp(s,paid));
        b.Level=Math.Max(Math.Clamp(b.Level,0,Levels.Length),Levels.Count(x=>Get(x).Goal<=b.Exp));

        var done=Completed(paid);
        long spent=(long)Paid(Get(53),paid)*Get(53).Goal;
        for(int i=0;i<30;i++)if(done[i])spent+=NodeProduct(RoadBase+i).Goal;
        b.Points=(int)Math.Max(0L,b.Earned-spent);
    }
    public static (int Progress,int Paid) Status(BladeJournal b,Row r,HashSet<string> receipts)
    {
        int i=r.Id;
        int paid=Paid(r,receipts);
        int lv=Array.IndexOf(Levels,i)+1;
        if(lv>0&&receipts.Contains("train-"+lv))paid=1;
        if(lv>0 && lv<=b.Level)return (r.Goal,paid);
        int value=Shop(i)?b.Points:
            lv>0||Half.Contains(i)?b.Exp:b.Counts.GetValueOrDefault(i);
        return (paid==r.Limit?r.Goal:Math.Min(value,r.Goal),paid);
    }
    public static List<(long,int)> Grants(Row r)
    {
        var g=new List<(long,int)>{(r.Item,r.Count)};
        switch(Array.IndexOf(Levels,r.Id)+1){
            case 1:case 3:g.Add((490022732,1));break;
            case 2:g.Add((490707373,1));break;
            case 4:g.Add((490022740,1));break;
            case 5:g.Add((490022734,1));break;
            case 6:g.Add((490709323,1));break;
            case 7:g.Add((490022737,1));break;
            case 8:g.Add((490022739,1));break;
            case 9:g.Add((490022754,2));break;
            case 10:g.Add((490022754,3));break;
        }
        return g;
    }
    // Client 0x29F looks up its configured numeric key in event 368.
    // Our isolated fixture assigns slot_0..slot_30 keys 0..30.
    public static Dictionary<ushort,int> RoadCounts(CharRow row)
    {
        var receipts=BladeSongRestrictions.Parse(row).Claimed.ToHashSet();
        var done=Completed(receipts);
        var result=new Dictionary<ushort,int>();
        for(ushort k=0;k<30;k++)if(done[k])result.Add(k,1);
        int repeat=Paid(Get(53),receipts);
        if(repeat>0)result.Add(30,repeat);
        return result;
    }
    public static void Packet(byte[] packet,S s,CharRow row)
    {
        // N2085, mode 0. HUD reads cumulative XP before the 100 mission rows.
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(4,4),s.Journal.Exp);
        var receipts=BladeSongRestrictions.Parse(row).Claimed.ToHashSet();
        foreach(var r in Config!.Rows){
            if(Shop(r.Id))continue;
            if(Retired(r.Id))continue;
            var (value,paid)=Status(s.Journal,r,receipts);
            BitConverter.GetBytes(value).CopyTo(packet,8+8*r.Id);
            // V34 selects its [achieve info] row by this byte. A completed list uses its length.
            packet[12+8*r.Id]=(byte)(ChapterLimit(r.Id)>0?ClaimedChapters(r.Id,receipts):(paid>=r.Limit?1:0));
        }
        for(int area=0;area<RegionCount;area++){
            int at=8+8*(FirstConqueror+area);
            var (done,goal)=Conqueror(s.Journal,area);
            bool delivered=receipts.Contains(TitleKey(area));
            BitConverter.GetBytes(delivered?goal:done).CopyTo(packet,at);
            packet[at+4]=(byte)(delivered?1:0);
        }
    }
}

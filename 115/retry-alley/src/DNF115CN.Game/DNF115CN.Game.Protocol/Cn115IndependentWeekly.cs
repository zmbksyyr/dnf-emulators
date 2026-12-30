#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

// [SERVER_POLICY V5-W96-2] An explicit private compatibility entrance for the independent
// 96-level catalog. Opening quest8734 and native event2548 remain unproven. No native
// N1948 fields are fabricated. Unsupported source facts never become generic clears.
public sealed partial class Cn115IndependentWeekly
{
    private readonly PvfGameContent live;
    private readonly PvfChnWeeklyMissionCatalog catalog;
    private readonly SqliteIndependentWeeklyStore store;
    private readonly Func<uint,uint,IReadOnlyList<MailAttachment>?> planner;
    private readonly Func<DateTimeOffset,MainMissionPeriod> period;
    private readonly IReadOnlyDictionary<int,Weekly96Definition> definitions;
    private readonly ConcurrentDictionary<uint,string> dungeonTypes=new();
    public Func<long,long,DateTimeOffset?>? IsolatedFixtureUtc {get;init;}
    public Cn115IndependentWeekly(PvfGameContent live,SqliteConnectionFactory database,
        Func<uint,uint,IReadOnlyList<MailAttachment>?> planner,Func<DateTimeOffset,MainMissionPeriod> period)
    {
        if(live.Source.Fingerprint!=Cn115LocalActivityCalendar.Baseline)throw new InvalidDataException("Unknown weekly baseline");
        this.live=live;this.planner=planner;this.period=period;store=new(database);catalog=new(live);
        if(catalog.Level!=96 || catalog.OpeningQuest!=8734 || catalog.Missions.Count!=37 || catalog.Groups.Count!=20)
            throw new InvalidDataException("Unknown independent weekly catalog");
        var abyss=catalog.Missions[16];
        if(abyss.Type!=10 || abyss.Values is not [1] || abyss.ClearQuest!=6071 || abyss.Target!=3 ||
           abyss.Dungeons.Length!=1 || !string.Equals(abyss.Dungeons[0],"abaddon for the imprisoned",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Unknown Abaddon weekly mission");
        var courtyard=catalog.Missions[28];
        if(courtyard.Type!=8 || courtyard.Values is not [5] || courtyard.ClearQuest!=12217 || courtyard.Target!=3 ||
           courtyard.Item!=490017516 || courtyard.Quantity!=1 || courtyard.Dungeons is not ["world boss dark dimension dungeon"])
            throw new InvalidDataException("Unknown dark courtyard weekly mission");
        var hope=catalog.Missions[2];var lane=catalog.Missions[17];
        if(hope.Type!=0 || hope.Values is not [0] || hope.ClearQuest!=6170 || hope.Target!=3 || hope.Item!=490017519 || hope.Quantity!=1 ||
           hope.Dungeons is not ["operation hope dungeon"] || lane.Type!=0 || lane.Values is not [0] || lane.ClearQuest!=12172 ||
           lane.Target!=10 || lane.Item!=490017518 || lane.Quantity!=1 || lane.Dungeons is not ["storm lane dungeon"])
            throw new InvalidDataException("Unknown Hope or Storm Lane weekly mission");
        foreach(var entry in new[]{
            (3,3,0,"evildom war dungeon",6352,2,490017521),(12,3,3,"fiend war",8672,2,490017511),
            (14,3,4,"prey",6224,2,490017511),(32,11,5,"siroco",12312,2,490018346),
            (33,4,5,"siroco",12312,2,490018345),(34,12,5,"siroco",12312,1,490018344)})
        {
            var (id,kind,value,dungeon,quest,target,reward)=entry;var m=catalog.Missions[id];
            if(m.Type!=kind || m.Values is not [var actual] || actual!=value || m.Dungeons is not [var category] ||
               !string.Equals(category,dungeon,StringComparison.OrdinalIgnoreCase) || m.ClearQuest!=quest ||
               m.Target!=target || m.Item!=reward || m.Quantity!=1)
                throw new InvalidDataException("Unexpected independent weekly raid assignment");
        }
        var exile=catalog.Missions[36];
        if(exile.Type!=13 || exile.Values is not [100000386,100000381] || exile.Dungeons.Length!=1 ||
            !string.Equals(exile.Dungeons[0],"mt range of exile",StringComparison.OrdinalIgnoreCase) ||
            exile.ClearQuest!=12361 || exile.Target!=2 || exile.Item!=490019773 || exile.Quantity!=1)
            throw new InvalidDataException("Unexpected Exile weekly assignment");
        var challenge=catalog.Missions[37];
        if(challenge.Type!=14 || challenge.Values is not [100000539] || challenge.Dungeons.Length!=0 ||
            challenge.ClearQuest!=12312 || challenge.Target!=2 || challenge.Item!=490018258 || challenge.Quantity!=1)
            throw new InvalidDataException("Unexpected Siroco challenge assignment");
        var detective=catalog.Missions[5];var trace=catalog.Missions[25];var crypt=catalog.Missions[27];
        if(detective.Type!=2 || detective.Values is not [0] || detective.Dungeons.Length!=0 || detective.Target!=3 || detective.ClearQuest!=8710 ||
           trace.Type!=5 || trace.Values is not [0] || trace.Dungeons is not ["dark dimension"] || trace.Target!=15 || trace.ClearQuest!=12217 ||
           crypt.Type!=6 || crypt.Values is not [0] || !crypt.Dungeons.Contains("crypt of pain dungeon") || crypt.Target!=10 || crypt.ClearQuest!=12185 ||
           detective.Item!=490017511 || trace.Item!=490017511 || crypt.Item!=490017516 || new[]{detective,trace,crypt}.Any(m=>m.Quantity!=1))
            throw new InvalidDataException("Unknown detective, trace or challenge weekly mission");
        // [SERVER_POLICY] Require real chapters where available, never synthesize missing
        // quests. The level-50 detective assignment uses the separate 96-level panel gate.
        definitions=catalog.Missions.Values.ToDictionary(m=>m.Id,m=>new Weekly96Definition(m.Id,m.Target,checked((uint)m.Item),checked((uint)m.Quantity))
            { RequiredCharacterQuest=m.Id switch {2=>6045,3 or 12 or 14 or 16 or 32 or 33 or 34=>m.ClearQuest,17=>12122,25 or 27 or 28=>12167,36=>12361,37=>12312,_=>0} });
        store.AttachFloorSettlements(owner=>{var now=Now(owner.Account,owner.Character);return(period(now).Week,now.ToUnixTimeSeconds());},catalog.Level,definitions,
            floor=>catalog.Missions.Values.Where(m=>m.Type==9).ToDictionary(m=>m.Id,m=>Math.Min(m.Target,floor)),planner,
            source=>
            {
                var tower=source.Content=="dazzlement" ? live.GetDazzlement() : null;
                return catalog.Missions.Values.ToDictionary(m=>m.Id,m=>MatchesContent(m,source,tower)?1:0);
            },
            raid=>catalog.Missions.Values.ToDictionary(m=>m.Id,m=>MatchesRaid(m,raid)?1:0));
    }
    // These three compatibility routes are not general dungeon-menu entries. In
    // particular the challenge script forbids ordinary selection. Recheck the current
    // character's weekly assignment before committing any admission or fatigue charge.
    internal bool HasRoute(long account,long character,uint dungeon,int week)
    {
        int mission=dungeon switch {400000096=>5,9650=>25,100000199=>27,>=100000531 and <=100000539=>37,_=>0};
        if(mission==0)return false;
        var view=Run(account,character,null,0,null,()=>{});
        return view.Enabled && view.Week==week && view.Slots.Any(s=>s.Mission==mission);
    }
    public static bool Reserved(string text)=>text=="!weekly96" || text.StartsWith("!weekly96 ",StringComparison.Ordinal);
    private DateTimeOffset Now(long account,long character)=>IsolatedFixtureUtc?.Invoke(account,character)??DateTimeOffset.UtcNow;
    private Weekly96View Run(long account,long character,Weekly96Assignment? start,int claim,Weekly96Fact? fact,Action check)
    {
        var now=Now(account,character);int week=period(now).Week;
        void Current(){check();if(period(Now(account,character)).Week!=week)throw new InvalidDataException("Independent weekly period changed");}
        return store.Run(account,character,week,now.ToUnixTimeSeconds(),catalog.Level,definitions,start,claim,fact,planner,Current);
    }
    public string Command(long account,long character,string text,Action check)
    {
        var a=text.Split(' ',StringSplitOptions.RemoveEmptyEntries);
        if(a is ["!weekly96","catalog",var categoryText] && int.TryParse(categoryText,NumberStyles.None,CultureInfo.InvariantCulture,out int cat))
        {
            check();var groups=catalog.Groups.Where(g=>g.Category==cat).OrderBy(g=>g.Slot).ToArray();
            return groups.Length!=4?"[独立周任务] 非法分类":"[独立周任务][SERVER_POLICY] "+string.Join(" ",groups.Select(g=>$"{g.Slot}={string.Join(',',g.Ids)}"));
        }
        Weekly96Assignment? start=null;int claim=0;
        if(a.Length==7 && a[0]=="!weekly96" && a[1]=="enable")
        {
            if(a.Skip(2).Any(x=>!int.TryParse(x,NumberStyles.None,CultureInfo.InvariantCulture,out _)))return "[独立周任务] 非法参数";
            int category=int.Parse(a[2],CultureInfo.InvariantCulture);var ids=a.Skip(3).Select(x=>int.Parse(x,CultureInfo.InvariantCulture)).ToArray();
            var groups=catalog.Groups.Where(g=>g.Category==category).OrderBy(g=>g.Slot).ToArray();
            if(groups.Length!=4 || !groups.Select((g,i)=>g.Slot==i+1 && g.Ids.Contains(ids[i])).All(x=>x))return "[独立周任务] 非法任务组合";
            start=new(category,ids);
        }
        else if(a is ["!weekly96","claim",var position] && int.TryParse(position,NumberStyles.None,CultureInfo.InvariantCulture,out int slot) && slot is >=1 and <=4)claim=slot;
        else if(!(a is ["!weekly96"] or ["!weekly96","view"]))return "[独立周任务] 用法 !weekly96 view / catalog 分类 / enable 分类 四个任务ID / claim 格号";
        var view=Run(account,character,start,claim,null,check);
        return "[独立周任务][SERVER_POLICY] "+JsonSerializer.Serialize(new{week=view.Week,category=view.Category,enabled=view.Enabled,outcome=view.Outcome,
            slots=view.Slots.Select(s=>new{slot=s.Slot,id=s.Mission,progress=s.Progress,target=s.Target,claimed=s.Claimed}),
            clearTypes=new[]{0,1},floorType=9,typedMissions=new[]{2,3,5,6,9,10,11,12,14,16,17,27,28,32,33,34,36,37},specialMissions=specialAttached?new[]{1,8,25,26}:Array.Empty<int>(),pendingTypes=new[]{3,4,7,11,12}});
    }
    public void Business(long account,long character,MainMissionSignal signal,Action check)
    {
        if(signal.Kind!="dungeon clear" || signal.Dungeon==0 || signal.Amount!=1)return;
        string type=dungeonTypes.GetOrAdd(signal.Dungeon,id=>
        {
            var index=live.Documents.Index("dungeon");
            return index.TryGetValue(checked((int)id),out var relative)?
                Cn115DungeonKinds.ReadPvfType(live.Source.Read(live.Documents.Resolve("dungeon",relative)))??"":"";
        });
        // [SERVER_POLICY V5-W96-3] Recommended content uses the already verified server
        // Proper flag (authored minimum/basis >=100). This does not prove the official relative-level formula.
        var delta=catalog.Missions.Values.ToDictionary(m=>m.Id,m=>MatchesClear(m,signal,type)?1:0);
        string fingerprint=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(signal))));
        Run(account,character,null,0,new(signal.Key,fingerprint,delta),check);
    }
    // Pinned mission_Condition_08 includes solo, _20 is normal, _21 is the deep temple.
    // Mode 6 is retained as unclassified until its authored variant is independently verified.
    // Only one legacy category is possible for a verified final paid run. The
    // challenge dungeon for week 37 and the no-slot assignments are distinct.
    public static bool MatchesRaid(PvfChnWeeklyMissionCatalog.Entry m,Weekly96CompletedRaid source)
    {
        if(m.Quantity!=1)return false;
        return (source.Raid,source.Mode,source.Phase) switch
        {
            (2,0 or 2,0)=>m.Id==12 && m.Type==3 && m.Values is [3] && m.Dungeons is ["fiend war"],
            (3,0 or 2,1)=>m.Id==14 && m.Type==3 && m.Values is [4] && m.Dungeons is ["prey"],
            (6,2 or 3,1)=>m.Id==32 && m.Type==11 && m.Values is [5] && m.Dungeons is ["siroco"],
            (6,0,1)=>m.Id==33 && m.Type==4 && m.Values is [5] && m.Dungeons is ["siroco"],
            (6,1,1)=>m.Id==34 && m.Type==12 && m.Values is [5] && m.Dungeons is ["siroco"],
            _=>false
        };
    }
    public static bool MatchesContent(PvfChnWeeklyMissionCatalog.Entry mission,Weekly96CompletedContent source,
        PvfDazzlementCatalog? tower=null)
    {
        // The single-player counter alias is not a substitute for the actual final dungeon.
        if(source.Content=="semiraid:evildomwar")
            return mission.Id==3 && mission.Type==3 && mission.Values is [0] && mission.Dungeons is ["evildom war dungeon"]
                && (source.Mode,source.Dungeon) is (0,5416u) or (1,5422u) or (2,5436u) or (4,100000225u) or (6,100002670u);
        if(source.Content=="semiraid:exile")
            return mission.Id==36 && mission.Type==13 && mission.Values is [100000386,100000381]
                && (source.Mode,source.Dungeon) is (0,100000381u) or (2,100000386u);
        if(source.Content=="dazzlement")
            return tower!=null && source.Mode>=1 && source.Mode<=tower.MaxLayer && source.Dungeon is >0 and <=int.MaxValue
                && tower.Variants.ContainsKey((int)source.Dungeon) && mission.Type==0 && mission.Values is [0]
                && mission.Dungeons.Contains("tower of dazzlement",StringComparer.OrdinalIgnoreCase);
        if(source.Content!="oculus" || mission.Values.Length!=1 || mission.Values[0]!=0 ||
            !mission.Dungeons.Contains("oculus dungeon",StringComparer.OrdinalIgnoreCase))return false;
        return source.Mode switch
        {
            0=>source.Dungeon==100000007 && mission.Type is 3 or 4,
            2=>source.Dungeon==400000389 && mission.Type==3,
            3=>source.Dungeon==100000213 && mission.Type==7,
            _=>false
        };
    }
    public static bool MatchesClear(PvfChnWeeklyMissionCatalog.Entry mission,MainMissionSignal signal,string type)
    {
        if(signal.Kind!="dungeon clear" || signal.Dungeon==0 || signal.Amount!=1)return false;
        return mission.Type switch
        {
            // These script sections are standalone tags. Do not count a type-only match,
            // an episode using the same name, or another difficulty on either route.
            0 when mission.Id==2=>signal.Dungeon==8523 && signal.Difficulty==2 && mission.Values is [0]
                && mission.Dungeons is ["operation hope dungeon"],
            0 when mission.Id==17=>signal.Dungeon==100000003 && signal.Difficulty==4 && mission.Values is [0]
                && mission.Dungeons is ["storm lane dungeon"],
            0=>!string.Equals(type,"tower of dazzlement",StringComparison.OrdinalIgnoreCase) &&
                mission.Dungeons.Any(t=>string.Equals(t,type,StringComparison.OrdinalIgnoreCase)),
            1=>signal.Proper,
            2=>mission.Id==5 && mission.Values is [0] && mission.Dungeons.Length==0 &&
                signal.Dungeon==400000096 && signal.Difficulty==1,
            // [SERVER_POLICY] First tier of the dedicated challenge script only. The flexible
            // difficulty-table selector is not a wire difficulty, nor is ordinary 178 eligible.
            6=>mission.Id==27 && mission.Values is [0] && signal.Dungeon==100000199 && signal.Difficulty==0 &&
                mission.Dungeons.Contains("crypt of pain dungeon",StringComparer.OrdinalIgnoreCase),
            // mission_Condition_28 requires the fifth floor, not any linked world-boss map.
            // The source uses a standalone section, not a [dungeon type] string.
            8=>mission.Id==28 && mission.Values is [5] && signal.Dungeon==400000901 && signal.Difficulty==4
                && mission.Dungeons is ["world boss dark dimension dungeon"],
            // mission_Condition_11 says floors 3-5: the first two share the PVF type but are ineligible.
            10=>mission.Id==16 && mission.Values is [1] && signal.Dungeon is 100000159 or 100000160 or 100000161
                && string.Equals(type,"abaddon for the imprisoned",StringComparison.OrdinalIgnoreCase)
                && mission.Dungeons.Contains(type,StringComparer.OrdinalIgnoreCase),
            // Type 14 is projected by the verified full-chain transaction, never a lone room clear.
            // A generic clear never proves participation in a settled Exile run.
            13=>false,
            _=>false
        };
    }
}

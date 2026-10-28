using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// Startup-only resource preparation. This recognizes explicit ACT triggers,
// not a general ACT interpreter or a permission inferred from off-screen positions.
internal sealed class LocalDungeonCinematicBindings(PvfResourceProvider resources)
{
    private const int Budget=1048576;
    private readonly Dictionary<(uint Map,bool UpperTerminal),ImmutableArray<LocalDungeonCinematicDestroyRule>> _maps=[];
    private readonly ResourceIndex _index=resources.ReadIndex("map",Budget),_movies=resources.ReadIndex("cinematic",Budget);
    private static MatchCollection All(string text,string pattern)=>Regex.Matches(text,pattern,RegexOptions.Multiline|RegexOptions.Singleline|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(2));
    private static string Hash(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    internal static int? FirstAwakeningEntryBehavior(uint map,string text)
    {
        if(map is not (57791 or 57792))return null;
        var match=All(text,@"\A\s*\[ON START MAP\]\s*\[LIMIT\]\s*1\s*\[WHICH\]\s*\[CHARACTER\]\s*\[DO BEHAVIOR\]\s*\[CHECKUP OBJECT\]\s*(\d+)\s*\z");
        return match.Count==1&&int.TryParse(match[0].Groups[1].Value,out int behavior)?behavior:null;
    }
    internal static int? DelayedEntryBehavior(string text)
    {
        var match=All(text,@"\A\s*\[LIMIT\]\s*1\s*\[DELAY DO BEHAVIOR\]\s*\[ME\]\s*(\d+)\s+100\s*\z");
        return match.Count==1&&int.TryParse(match[0].Groups[1].Value,out int behavior)?behavior:null;
    }
    public LocalDungeonDefinition Bind(LocalDungeonDefinition definition)
    {
        if(definition.QuestConnections.IsEmpty||definition.Id is 100000194 or 100000325)return definition;
        var rooms=definition.Rooms.Select(room=>
        {
            if(definition.Id==21&&definition.MazeIndex==2&&definition.QuestConnections.SetEquals([3198])
                &&room.MapId==53363&&room.X==3&&room.Y==0)
                return CaptiveBeliever(room);
            if(LocalNoireCinematic.SharedLayer(definition,room))
            {
                var noireBindings=Prepare(room.CinematicLayer!,false);
                if(noireBindings.Length!=1||noireBindings[0] is not {Index:0,Movie:426,TriggerIndex:null})
                    throw new InvalidDataException("Noire layer lacks its final movie426 destruction");
                return room with {CinematicDestroys=noireBindings};
            }
            if(room.Monsters.IsEmpty||!room.MapAliases.IsEmpty||room.CinematicLayer is not null&&room.ScriptTransfer is null
                ||room.Monsters.Any(m=>m.Code==107000909))return room;
            bool upperTerminal=definition.Id==100000175&&definition.MazeIndex==1
                &&definition.QuestConnections.SetEquals([6413])&&room.MapId==100000443&&room.X==0&&room.Y==0;
            var key=(room.MapId,upperTerminal);
            if(!_maps.TryGetValue(key,out var bindings))_maps.Add(key,bindings=Prepare(room,upperTerminal));
            return bindings.IsEmpty?room:room with {CinematicDestroys=bindings};
        }).ToImmutableArray();
        if(rooms.All(r=>r.CinematicDestroys.IsEmpty))return definition;
        return definition with {Rooms=rooms,Start=rooms.Single(r=>r.X==definition.Start.X&&r.Y==definition.Start.Y),
            ResourceHash=Hash(definition.ResourceHash+"\n"+string.Join('\n',rooms.SelectMany(r=>r.CinematicDestroys.Select(rule=>$"{r.X},{r.Y},{r.MapId}:{rule}"))))};
    }
    private LocalDungeonRoom CaptiveBeliever(LocalDungeonRoom room)
    {
        if(room.Monsters.Length!=10||room.Monsters[9] is not {Code:61103,Type:0,Dummy:false,AiScriptIndex:null})return room;
        string mapPath=_index.Entries[room.MapId],map=resources.ReadDungeonMapText(mapPath,Budget);
        var reference=All(map,@"^\[basic action\]\s*`([^`]+)`");
        if(reference.Count!=1||reference[0].Groups[1].Value.Replace('\\','/')!="Action/53363.act")return room;
        string actionPath=mapPath[..(mapPath.LastIndexOf('/')+1)]+"Action/53363.act";
        string action=resources.ReadText(actionPath,Budget);
        const string expected="[TRIGGER] [LIMIT] 1 [DELAY DO BEHAVIOR] [ME] 0 100 [/TRIGGER] "
            +"[BEHAVIOR] [CINEMATIC] 202 [/BEHAVIOR] [TRIGGER] [ON END CINEMATIC] 202 "
            +"[WHICH] [MONSTER] [CHECKUP] [IS INDEX] 61103 [/IS INDEX] [/CHECKUP] "
            +"[DO BEHAVIOR] [CHECKUP OBJECT] 1 [/TRIGGER] [BEHAVIOR] [DESTROY] [/BEHAVIOR]";
        if(Regex.Replace(action,@"\s+"," ",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(2)).Trim()!=expected)return room;
        string moviePath=_movies.Entries[202],movie=resources.ReadText(moviePath,Budget);
        // This destruction belongs to the ACT's movie-end trigger, rather than
        // a DESTROY inside the movie. Freeze that exact chain; reason7 alone
        // never authorizes an ordinary monster's removal.
        var rule=new LocalDungeonCinematicDestroyRule(9,202,null,
            Hash(string.Join('\n',mapPath,Hash(map),actionPath,Hash(action),moviePath,Hash(movie))));
        return room with {CinematicDestroys=[rule]};
    }
    private ImmutableArray<LocalDungeonCinematicDestroyRule> Prepare(LocalDungeonRoom room,bool upperTerminal)
    {
        string mapPath=_index.Entries[room.MapId],map=resources.ReadDungeonMapText(mapPath,Budget);
        var reference=All(map,@"^\[basic action\]\s*`([^`]+)`");
        if(reference.Count!=1)return [];
        string relative=reference[0].Groups[1].Value.Replace('\\','/');
        if(relative.StartsWith('/')||relative.Split('/').Any(p=>p is ".." or "." or "")||relative.Contains(':'))return [];
        string actionPath=mapPath[..(mapPath.LastIndexOf('/')+1)]+relative;
        string action;
        try{action=resources.ReadText(actionPath,Budget);}catch(FileNotFoundException){return [];}
        var behaviors=All(action,@"^\[BEHAVIOR\]\s*(.*?)^\[/BEHAVIOR\]");
        var placements=All(map,@"^\[monster\]\s*(.*?)^\[/monster\]");
        if(placements.Count!=1)return [];
        var rows=All(placements[0].Groups[1].Value,@"(\d+)\s+(\d+)\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)\s+(\d+)\s+(\d+)\s+(?:`[^`]+`\s*)+");
        if(rows.Count!=room.Monsters.Count(m=>m.AiScriptIndex is null))return [];
        var rules=new Dictionary<byte,LocalDungeonCinematicDestroyRule>();var ambiguous=new HashSet<byte>();
        foreach(Match trigger in All(action,@"^\[TRIGGER\]\s*(.*?)^\[/TRIGGER\]"))
        {
            string text=trigger.Groups[1].Value;
            var start=All(text,@"\A\s*(?:\[LIMIT\]\s*1\s*)?\[ON START MAP\]\s*\[DO BEHAVIOR\]\s*\[ME\]\s*(\d+)\s*\z");
            var dead=All(text,@"\A\s*(?:\[LIMIT\]\s*1\s*)?\[WHICH\]\s*\[MONSTER\]\s*\[CHECKUP\]\s*\[IS INDEX\]\s*(\d+)\s*\[/IS INDEX\]\s*\[HP\]\s*\[=\]\s*0\s*\[%\]\s*\[/CHECKUP\]\s*\[DO BEHAVIOR\]\s*\[ME\]\s*(\d+)\s*\z");
            int? characterEntry=FirstAwakeningEntryBehavior(room.MapId,text);
            int? delayedEntry=DelayedEntryBehavior(text);
            if(start.Count+dead.Count+(characterEntry is null?0:1)+(delayedEntry is null?0:1)!=1)continue;
            byte? dependency=null;int behavior;
            if(dead.Count==1)
            {
                uint code=uint.Parse(dead[0].Groups[1].Value);var targets=room.Monsters.Select((m,i)=>(m,i)).Where(r=>r.m.Code==code&&r.m is {Type:3,Dummy:false,AiScriptIndex:null}).ToArray();
                if(targets.Length!=1)continue;dependency=checked((byte)targets[0].i);behavior=int.Parse(dead[0].Groups[2].Value);
            }
            else behavior=characterEntry??delayedEntry??int.Parse(start[0].Groups[1].Value);
            if(behavior>=behaviors.Count)continue;
            string behaviorPattern=characterEntry is not null
                ?@"\A\s*\[CINEMATIC\]\s*(\d+)\s*\[NAME HIDE ON\]\s*\z"
                :@"\A\s*\[CINEMATIC\]\s*(\d+)\s*(?:\[KILL ALL MONSTER NOT BOSS\]\s*)?\z";
            var movieRef=All(behaviors[behavior].Groups[1].Value,behaviorPattern);
            if(movieRef.Count!=1||!uint.TryParse(movieRef[0].Groups[1].Value,out uint movieId)||movieId==0||!_movies.Entries.TryGetValue(movieId,out string? moviePath))continue;
            string movie=resources.ReadText(moviePath,Budget);var movieMaps=All(movie,@"^\[MAP\]\s*(\d+)\s*");
            if(movieMaps.Count!=1||uint.Parse(movieMaps[0].Groups[1].Value)!=room.MapId)continue;
            foreach(Match destroy in All(movie,@"\[ACTOR\]\s*\[TYPE\]\s*\[MONSTER\]\s*\[INDEX\]\s*(\d+)\s*\[POS\]\s*(-?\d+)\s+(-?\d+)\s*\[/ACTOR\]\s*\[DESTROY\]\s*\[IS SHOW DIE\]\s*([01])\s*(?:\[IS REWARD\]\s*[01]\s*)?\[/DESTROY\]"))
            {
                // In movie5108, SHOW DIE 1 actors emit ordinary reason0 deaths.
                // Bind only the hidden removal that emits the strict reason7 report.
                if((characterEntry is not null||delayedEntry is not null)&&destroy.Groups[4].Value!="0")continue;
                if(!byte.TryParse(destroy.Groups[1].Value,out byte index)||index>=rows.Count||index==dependency
                    ||room.Monsters[index].AiScriptIndex is not null||room.Monsters[index].Code==107000909
                    ||room.Monsters[index].Code==107009972&&!(upperTerminal&&index==0&&movieId==13803&&dependency is null
                        &&room.Monsters[index] is {Level:100,Type:3,Dummy:true,BlocksRoom:true})
                    ||rows[index].Groups[1].Value!=room.Monsters[index].Code.ToString())continue;
                var rule=new LocalDungeonCinematicDestroyRule(index,movieId,dependency,Hash(string.Join('\n',mapPath,Hash(map),actionPath,Hash(action),moviePath,Hash(movie))));
                if(rules.TryGetValue(index,out var prior)&&prior!=rule)ambiguous.Add(index);else rules[index]=rule;
            }
        }
        return rules.Where(pair=>!ambiguous.Contains(pair.Key)).OrderBy(pair=>pair.Key).Select(pair=>pair.Value).ToImmutableArray();
    }
}

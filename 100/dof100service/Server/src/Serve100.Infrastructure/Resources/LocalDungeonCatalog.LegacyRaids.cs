using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    // Only the ordinary, non-quest selector rows with a backing maze in this PVF.
    // In particular, Anton Awakening's 243..247 have no dungeon index entries.
    internal static int LegacyRaidGate(uint id)=>id switch
    {
        >=9595 and <=9597 or >=9599 and <=9607=>28,
        5096=>41,
        >=5054 and <=5062 or 5064 or 5065 or >=100000153 and <=100000155=>42,
        >=400000032 and <=400000046=>203,
        >=LocalSirocoChallenge.First and <=LocalSirocoChallenge.Last=>LocalSirocoChallenge.Gate,
        _=>-1
    };

    private static bool UnrankedLukeActor(uint id,uint map,string body)
    {
        uint code=(id,map) switch
        {
            (5054 or 100000153,74113)=>56700,
            (5054 or 100000153,74101)=>56063,
            (5055 or 100000154,74136)=>59278,
            _=>0U
        };
        return code!=0&&Match(body,@"\A\s*"+code+@"\s+1\s+0\s+-?\d+\s+-?\d+\s+0\s+1\s+1\s+`\[fixed\]`\s*\z").Success;
    }

    private ImmutableDictionary<uint,LocalDungeonDefinition> BuildLegacyRaids(ResourceIndex worlds,ResourceIndex dungeons,
        ResourceIndex maps,ResourceIndex monsters,ResourceIndex aics,LocalMonsterObjectTypes objectTypes)
    {
        var result=ImmutableDictionary.CreateBuilder<uint,LocalDungeonDefinition>();
        foreach(int gate in new[]{28,41,42,203})
        {
            if(!worlds.Entries.TryGetValue(gate,out string? world))continue;
            foreach(var row in ParseSkySelector(resources.ReadText(world,Budget)))
            {
                if(row.Quest!=-1||row.InProgress||LegacyRaidGate(row.Dungeon)!=gate
                    ||!dungeons.Entries.TryGetValue(row.Dungeon,out string? path))continue;
                var definition=ParseLegacyRaid(row.Dungeon,resources.ReadText(path,Budget),
                    map=>resources.ReadDungeonMapText(maps.Entries[map],Budget),code=>monsters.Entries.ContainsKey(code),
                    code=>aics.Entries.ContainsKey(code),objectTypes.Lookup);
                result.Add(row.Dungeon,definition);
            }
        }
        if(worlds.Entries.TryGetValue(LocalSirocoChallenge.Gate,out var challengeWorld))
        {
            try
            {
                var challenge=ReadSirocoChallenge(resources.ReadText(challengeWorld,Budget),
                    resources.ReadText("etc/dungeonetc/sirocochallenge.etc",Budget),
                    resources.ReadText("etc/sequential_dungeon_info.etc",Budget),
                    id=>resources.ReadText(dungeons.Entries[id],Budget),
                    map=>resources.ReadDungeonMapText(maps.Entries[map],Budget),code=>monsters.Entries.ContainsKey(code),
                    code=>aics.Entries.ContainsKey(code),objectTypes.Lookup);
                foreach(var dungeon in challenge)result.Add(dungeon.Id,dungeon);
            }
            catch(Exception error) when(error is InvalidDataException or IOException or KeyNotFoundException
                or OverflowException or FormatException or System.Text.RegularExpressions.RegexMatchTimeoutException)
            {
                // Do not admit any stage without the complete route and final mail pool.
            }
        }
        return result.ToImmutable();
    }

    public LocalLegacyRoute? OrdinaryRoute(int gate)=>gate is 28 or 42 or 203?Current().OrdinaryRoutes.GetValueOrDefault(gate):null;

    private static bool OrdinaryGate(int gate,LocalCharacter character)=>gate!=203||character is {Town:118,Area:0,Level:>=95}
        &&(character.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)6211)>0||character.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)6219)>0);

    private ImmutableDictionary<int,LocalLegacyRoute> ReadOrdinaryRoutes(ImmutableDictionary<uint,LocalDungeonDefinition> definitions)
    {
        if(definitions.IsEmpty)return ImmutableDictionary<int,LocalLegacyRoute>.Empty;
        var result=ImmutableDictionary.CreateBuilder<int,LocalLegacyRoute>();
        string sequences=resources.ReadText("etc/sequential_dungeon_info.etc",Budget);
        var items=resources.ReadCommerceIndex("stackable").Entries;
        foreach(var (gate,length,count) in new[]{(28,6,4),(42,7,2),(203,5,6)})
        {
            var ids=definitions.Keys.Where(id=>LegacyRaidGate(id)==gate).ToHashSet();
            if(ids.Count==0)continue;
            var body=Match(sequences,@"^\[sequential dungeon\]\s+"+gate+@"\s+(.*?)^\[/sequential dungeon\]").Value;
            var data=Numbers(Block(body,"branched dungeon index check"));
            if(!body.Contains("[next dungeon auto enter]",StringComparison.Ordinal)
                ||data.Length!=1+count*(length+1)||data[0]!=length)
                throw new InvalidDataException($"Unexpected ordinary dungeon routes for {gate}");
            var routes=data.Skip(1).Chunk(length+1).Select((row,i)=>row[0]==i+1
                ?row.Skip(1).Select(x=>checked((uint)x)).ToImmutableArray()
                :throw new InvalidDataException("Invalid ordinary branch")).ToImmutableArray();
            if(!ids.SetEquals(routes.SelectMany(row=>row)))throw new InvalidDataException($"Missing ordinary dungeon for {gate}");
            var boxes=ImmutableArray.CreateBuilder<(LocalItemTemplate Box,int Weight,uint Count)>();
            if(gate!=203)
            {
                var finals=Numbers(Block(body,"rewardable dungeon index")).Select(x=>checked((uint)x)).ToHashSet();
                if(!finals.SetEquals(routes.Select(row=>row[^1])))throw new InvalidDataException("Unexpected final stage");
                foreach(var row in Numbers(Block(body,"clear reward item")).Chunk(3))
                {
                    if(row is not [>0,>0,0 or 1]||!items.TryGetValue(row[1],out var path))
                        throw new InvalidDataException("Unexpected ordinary dungeon reward");
                    string item=resources.ReadText(path,Budget);
                    // These two PVF rows are weighted material rolls, not deliverable boxes.
                    // Keep their outer probability intact by scaling the other weights too.
                    if(row[1] is 10157783 or 10304480)
                    {
                        var rolls=Numbers(Block(item,"int data")).Chunk(3).ToArray();
                        if(!item.Contains("`[upgradable legacy]` 1",StringComparison.Ordinal)
                            ||rolls.Any(r=>r is not [>0,>0,>0])||rolls.Sum(r=>r[1]) is not (100 or 10000))
                            throw new InvalidDataException("Unexpected Anton material roll");
                        long scale=10000/rolls.Sum(r=>r[1]);
                        foreach(var r in rolls)
                        {
                            string target=items[r[0]];
                            var material=LocalPvfGiftItemTemplates.Parse(checked((uint)r[0]),false,resources.ReadText(target,Budget),resources.Probe(target).Sha256);
                            boxes.Add((material,checked((int)(row[0]*r[1]*scale)),checked((uint)r[2])));
                        }
                        continue;
                    }
                    var template=LocalPvfGiftItemTemplates.Parse(checked((uint)row[1]),false,item,resources.Probe(path).Sha256);
                    boxes.Add((template,checked((int)row[0]*10000),1));
                }
                if(boxes.Count==0)throw new InvalidDataException("Missing ordinary dungeon reward");
            }
            result.Add(gate,new(gate,routes,boxes.ToImmutable()));
        }
        return result.ToImmutable();
    }

    internal static LocalDungeonDefinition ParseLegacyRaid(uint id,string text,Func<uint,string> readMap,
        Func<uint,bool> knownMonster,Func<uint,bool> knownAic,Func<uint,string?>? objectTypes=null)
    {
        int gate=LegacyRaidGate(id);
        string? ObjectType(uint code)
        {
            var type=objectTypes?.Invoke(code);
            // The Heart changes animation as HP falls. It is the only killable boss
            // in room 310423 despite carrying a monster object type tag.
            return id==9607&&code==69388&&type=="[change action]"?null:type;
        }
        var definition=ParseDefinition(id,text,readMap,knownMonster,mainline:true,knownAic:knownAic,objectTypes:ObjectType)
            ??throw new InvalidDataException("Missing ordinary Anton or Luke maze");
        var ticket=Numbers(Block(text,"required item",optional:true));
        // WDM 203 writes [difficulty] rather than [designate dungeon difficulty].
        if(gate==203&&Scalar(text,"difficulty",-1)==2)definition=definition with {Difficulty=2};
        bool valid=gate switch
        {
            28=>Match(text,@"^\[anton dungeon\]").Success&&definition is {MinimumLevel:85,BasisLevel:115,EntryFatigueCost:4}
                &&ticket is [3341,8,1],
            41=>Match(text,@"^\[anton dungeon\]").Success&&Match(text,@"^\[awakening dungeon\]").Success
                &&definition is {MinimumLevel:85,BasisLevel:120,EntryFatigueCost:15}&&ticket.Length==0,
            42=>Match(text,@"^\[normal luke dungeon\]").Success&&definition is {MinimumLevel:90,BasisLevel:120,EntryFatigueCost:8}
                &&ticket is [10099829,5,1],
            203=>Match(text,@"^\[dungeon type\]\s+`normal prey dungeon`").Success
                &&definition is {MinimumLevel:95,BasisLevel:130,EntryFatigueCost:10}&&ticket.Length==0,
            _=>false
        };
        if(!valid||gate is 28 or 42&&!Match(text,@"^\[raid normal dungeon\]").Success||definition.Difficulty!=2
            ||definition.RoomFatigueCost!=0||!definition.QuestConnections.IsEmpty
            ||!definition.Rooms.Any(room=>room.X==definition.BossX&&room.Y==definition.BossY
                &&room.Monsters.Any(actor=>actor.BlocksRoom)))
            throw new InvalidDataException($"Unexpected Anton or Luke admission or boss declaration for {id}");
        LocalMainlineDungeonCatalog.RequireReachable(definition);
        // Fixed difficulty mazes retain monster drops but have no ordinary card reward table.
        return definition with {SelectableDifficulties=[definition.Difficulty],UsesOrdinaryRewards=false,
            DisableExperience=definition.DisableExperience||Match(text,@"^\[no experience monster\]").Success,
            EntryMaterialId=ticket.Length==0?0U:(uint)ticket[0],EntryMaterialCount=ticket.Length==0?0U:(uint)ticket[1]};
    }
}

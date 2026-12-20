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
        foreach(int gate in new[]{28,41,42})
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
        bool valid=gate switch
        {
            28=>Match(text,@"^\[anton dungeon\]").Success&&definition is {MinimumLevel:85,BasisLevel:115,EntryFatigueCost:4}
                &&ticket is [3341,8,1],
            41=>Match(text,@"^\[anton dungeon\]").Success&&Match(text,@"^\[awakening dungeon\]").Success
                &&definition is {MinimumLevel:85,BasisLevel:120,EntryFatigueCost:15}&&ticket.Length==0,
            42=>Match(text,@"^\[normal luke dungeon\]").Success&&definition is {MinimumLevel:90,BasisLevel:120,EntryFatigueCost:8}
                &&ticket is [10099829,5,1],
            _=>false
        };
        if(!valid||gate!=41&&!Match(text,@"^\[raid normal dungeon\]").Success||definition.Difficulty!=2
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

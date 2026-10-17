using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    private sealed record FarmingBranch(int Gate,ushort RequiredQuest,LocalDungeonDefinition Dungeon);
    private static bool FarmingAllowed(FarmingBranch branch,LocalCharacter character)=>character.Gameplay.Initialized
        &&character.Level>=branch.Dungeon.MinimumLevel&&character.Gameplay.Quests.Cleared.GetValueOrDefault(branch.RequiredQuest)!=0;

    // The guide is a navigation/qualification source. It does not grant a remote
    // selector, teleport or quest completion. Only the independently prepared
    // Ghent and Memory Land are enabled here; other guide rows retain their owners.
    private static ImmutableArray<FarmingBranch> BuildFarming(string world,string guide,string dungeon,
        Func<uint,string> readMap,Func<uint,bool> knownMonster,Func<uint,bool>? knownAic=null,
        uint id=100000002,int gate=183)
    {
        if(id is not (100000002 or 100000177)||gate!=(id==100000002?183:184))
            throw new InvalidDataException("Farming dungeon does not own this selector");
        var selector=ParseSkySelector(world).Where(row=>row.Dungeon==id).ToArray();
        if(selector.Length!=1||selector[0].InProgress||selector[0].Quest is <=0 or >=30000)
            throw new InvalidDataException("Farming selector requires its completed quest");
        var rows=LocalGameplayResourceText.Blocks(guide,"dungeon info")
            .Where(row=>Scalar(row,"dungeon index",-1)==id).ToArray();
        if(rows.Length is 0 or >5)throw new InvalidDataException("Farming guide difficulty rows are missing or repeated");
        var enabled=Numbers(Section(dungeon,"difficulty level"));
        if(enabled.Length!=5||enabled.Any(value=>value is not (0 or 1)))
            throw new InvalidDataException("Farming difficulty flags require five native entries");
        var difficulties=ImmutableArray.CreateBuilder<byte>();
        var definition=ParseDefinition(id,dungeon,readMap,knownMonster,mainline:true,knownAic:knownAic)
            ??throw new InvalidDataException("Farming ordinary maze is missing");
        LocalMainlineDungeonCatalog.RequireReachable(definition);
        if(!definition.QuestConnections.IsEmpty||definition.Difficulty!=0||definition.RoomFatigueCost!=0)
            throw new InvalidDataException("Farming maze must retain its ordinary entry-only fatigue policy");
        foreach(string row in rows)
        {
            long difficulty=Scalar(row,"difficulty",-1);
            if(difficulty is <0 or >4||enabled[difficulty]!=1||difficulties.Contains((byte)difficulty)
                ||Scalar(row,"necessary questindex",-1)!=selector[0].Quest||Scalar(row,"fatigue",-1)!=definition.EntryFatigueCost)
                throw new InvalidDataException("Farming guide and dungeon qualification difficulty or fatigue disagree");
            difficulties.Add((byte)difficulty);
        }
        byte firstDifficulty=id==100000002?(byte)0:(byte)1;
        if(!difficulties.Contains(firstDifficulty))throw new InvalidDataException("Farming ordinary difficulty is absent from the guide");
        int count=Matches(dungeon,@"^\[maze info\]").Count();
        if(count is <1 or >16)throw new InvalidDataException("Farming maze count exceeds its bounded preparation");
        var branches=ImmutableArray.CreateBuilder<FarmingBranch>(count);
        for(int maze=0;maze<count;maze++)
        {
            var variant=maze==0?definition:ParseDefinition(id,dungeon,readMap,knownMonster,maze,true,knownAic)
                ??throw new InvalidDataException("Farming maze is missing");
            LocalMainlineDungeonCatalog.RequireReachable(variant);
            if(!variant.QuestConnections.IsEmpty||variant.Difficulty!=0||variant.RoomFatigueCost!=0)
                throw new InvalidDataException("Farming maze cannot replace a quest branch");
            string policy=id==100000002?"GhentFarming/v1":"MemoryLandFarming/v1";
            string identity=policy+"\n"+world+"\n"+guide+"\n"+variant.ResourceHash;
            variant=variant with {SelectableDifficulties=difficulties.Order().ToImmutableArray(),
                ResourceHash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))};
            branches.Add(new(gate,(ushort)selector[0].Quest,variant));
        }
        return branches.MoveToImmutable();
    }
    internal static LocalDungeonCatalog ParseFarmingResources(string world,string guide,string dungeon,
        Func<uint,string> readMap,Func<uint,bool> knownMonster,uint id=100000002,int gate=183)
        =>new(null!){_snapshot=new(ImmutableDictionary<uint,ImmutableArray<LocalDungeonDefinition>>.Empty,
            ImmutableDictionary<ushort,SkyBranch>.Empty){Farming=BuildFarming(world,guide,dungeon,readMap,knownMonster,id:id,gate:gate)}};
}

using System.Collections.Immutable;

namespace Serve100.Game;

// 街机玩法的难度、回合与复活次数定义及其资源目录接口。
public sealed record LocalArcadeDefinition(byte Difficulty,int Rounds,int MaximumRevives,
    ImmutableHashSet<uint> Opponents,string SourceHash)
{
    public byte Index {get;init;}=Difficulty;
    public ImmutableDictionary<int,uint> FixedOpponents {get;init;}=ImmutableDictionary<int,uint>.Empty;
    public ImmutableHashSet<uint>? RandomOpponents {get;init;}
}

public interface ILocalArcadeCatalog
{
    LocalArcadeDefinition? Get(LocalCharacter character,byte difficulty);
    LocalArcadeDefinition? GetTraining(LocalCharacter character,ushort questId)=>null;
}

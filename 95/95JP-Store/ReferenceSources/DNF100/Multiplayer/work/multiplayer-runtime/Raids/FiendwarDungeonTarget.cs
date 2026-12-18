// Adapted from https://gitgud.io/licocon/servers5a9, b113652ba895480f4194be9ef1a4081452a88ca0
namespace Dnf100.Multiplayer.Raids;

internal enum FiendwarTargetSide { None, Enemy, Monster, Facility }

// 由原Battle签发；从选图沿Loading传至Run，不能用当前代次替换旧选择。
internal sealed record FiendwarDungeonTarget(Guid Instance, int Area, int Dungeon, long Generation,
    long FacilitySerial, long EnemySerial, long MonsterSerial, int MazeOrdinal)
{
    public FiendwarTargetSide Side { get; init; }
    public int Grade { get; init; } = 1;
    internal Guid TakeoverId { get; init; }
    public long SelectedSerial => Side switch
    {
        FiendwarTargetSide.Enemy => EnemySerial,
        FiendwarTargetSide.Monster => MonsterSerial,
        FiendwarTargetSide.Facility => FacilitySerial,
        _ => 0
    };
}

internal sealed record FiendwarFacilityEncounter(FiendwarDungeonTarget Target, int Boss, int Kind);

internal sealed class FiendwarEntryChangedException() : InvalidOperationException("fiendwar-entry-changed");

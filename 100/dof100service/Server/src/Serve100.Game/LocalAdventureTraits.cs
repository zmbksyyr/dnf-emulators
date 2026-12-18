using System.Collections.Immutable;

namespace Serve100.Game;

// 冒险团能力强化。成品服样本（3060 抓包）：冒险团 Lv4 时总点数 4，适用体力 +1 后剩 3；
// 重登后剩余点数 = 冒险团等级 - 已加点之和。C1/1795 的参数为 I32 项目号（0-3 加点，4 初始化）
// 加 U8 点数；初始化不退任何道具。每项上限 40 来自 100cn 反编译的检查。
public static class LocalAdventureTraits
{
    public const ushort Opcode=1795,StateOpcode=1878;
    public const int Reset=4,Count=4,Maximum=40;
    public static int Encode(int index,byte points)=>index<<8|points;
    public static (int Index,byte Points) Decode(int argument)=>(argument>>8,(byte)argument);
    public static int Level(long experience)=>LocalAdventureProfile.LevelStarts.Count(n=>n<=experience);
    public static ImmutableArray<int> Normalize(ImmutableArray<int> traits)
        =>traits.IsDefault||traits.Length!=Count?[0,0,0,0]:traits;
    public static int Remaining(int level,ImmutableArray<int> traits)=>Math.Max(0,level-Normalize(traits).Sum());
    public static LocalMercenaryState? Apply(LocalMercenaryState state,int level,int argument)
    {
        var (index,points)=Decode(argument);
        var traits=Normalize(state.Traits);
        if(traits.Any(value=>value is <0 or >Maximum))throw new InvalidDataException("Invalid adventure trait state");
        if(index==Reset)return points==0?state with {Traits=[0,0,0,0]}:null;
        if(index is <0 or >=Count||points==0||points>Remaining(level,traits)||traits[index]+points>Maximum)return null;
        return state with {Traits=traits.SetItem(index,traits[index]+points)};
    }
}

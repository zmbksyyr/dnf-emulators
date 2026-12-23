namespace Serve100.Game;

/// <summary>GM“倍率设置”。掉率在开局时冻结到本局，疲劳、入场材料和次数在扣除时读取当前值。</summary>
public sealed record LocalPlayPolicy(int Equipment=100,int World=100,int Epic=100,int Mythic=100,int Fatigue=1,
    bool FreeMaterials=false,bool UnlimitedEntries=false)
{
    public static readonly LocalPlayPolicy Original=new();
    /// <summary>设置页的最高档。神话原概率太低，乘到最高档仍只有 6%，所以这一档改作“必定出神话”。</summary>
    public const int Maximum=10_000;
    /// <summary>足以把神话原概率放大到必出的百分比；按普通百分比冻结进本局，旧局凭证里的 10000 仍按原算法复核。</summary>
    public const int GuaranteedMythic=200_000;
    private static volatile LocalPlayPolicy _current=Original;
    public static LocalPlayPolicy Current {get=>_current;set=>_current=value;}
    /// <summary>按百分比缩放原始概率，封顶为必掉。</summary>
    public static ulong Scale(ulong chance,int percent,ulong denominator)
        =>percent==100?chance:Math.Min(denominator,chance*(ulong)percent/100);
    public ushort FatigueCost(ushort cost)=>(ushort)Math.Min(ushort.MaxValue,cost*Fatigue);
}

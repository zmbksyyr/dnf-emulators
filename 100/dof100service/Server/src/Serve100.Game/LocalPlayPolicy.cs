namespace Serve100.Game;

/// <summary>GM“倍率设置”。掉率在开局时冻结到本局，疲劳、入场材料和次数在扣除时读取当前值。</summary>
public sealed record LocalPlayPolicy(int Equipment=100,int World=100,int Epic=100,int Mythic=100,int Fatigue=1,
    bool FreeMaterials=false,bool UnlimitedEntries=false)
{
    public static readonly LocalPlayPolicy Original=new();
    private static volatile LocalPlayPolicy _current=Original;
    public static LocalPlayPolicy Current {get=>_current;set=>_current=value;}
    /// <summary>按百分比缩放原始概率，封顶为必掉。</summary>
    public static ulong Scale(ulong chance,int percent,ulong denominator)
        =>percent==100?chance:Math.Min(denominator,chance*(ulong)percent/100);
    public ushort FatigueCost(ushort cost)=>(ushort)Math.Min(ushort.MaxValue,cost*Fatigue);
}

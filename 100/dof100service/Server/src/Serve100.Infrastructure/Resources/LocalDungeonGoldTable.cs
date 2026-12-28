using System.Collections.Immutable;
using System.Globalization;

namespace Serve100.Infrastructure.Resources;

internal sealed record LocalDungeonGoldRow(uint Amount,int Variance);

internal sealed class LocalDungeonGoldTable
{
    private readonly ImmutableArray<LocalDungeonGoldRow> _rows;
    internal ImmutableDictionary<byte,LocalDungeonGoldRow> ByLevel {get;}
    private readonly byte _first,_last;
    internal int Count=>_rows.Length;

    internal LocalDungeonGoldTable(string common,bool allowZero=true)
    {
        var tokens=LocalGameplayResourceText.Section(common,"gold drop ref table")
            .Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(tokens.Length is 0 or >765||tokens.Length%3!=0)
            throw new InvalidDataException("Gold table requires complete level/amount/variance rows");
        var rows=ImmutableArray.CreateBuilder<LocalDungeonGoldRow>(tokens.Length/3);
        var levels=ImmutableDictionary.CreateBuilder<byte,LocalDungeonGoldRow>();
        for(int at=0;at<tokens.Length;at+=3)
        {
            if(!byte.TryParse(tokens[at],NumberStyles.None,CultureInfo.InvariantCulture,out byte level)||level==0
                ||!uint.TryParse(tokens[at+1],NumberStyles.None,CultureInfo.InvariantCulture,out uint amount)||!allowZero&&amount==0
                ||!int.TryParse(tokens[at+2],NumberStyles.None,CultureInfo.InvariantCulture,out int variance)||variance is <0 or >99)
                throw new InvalidDataException("Invalid gold reference row");
            var row=new LocalDungeonGoldRow(amount,variance);
            if(!levels.TryAdd(level,row))throw new InvalidDataException("Repeated gold reference level");
            rows.Add(row);
        }
        _rows=rows.MoveToImmutable();
        ByLevel=levels.ToImmutable();
        _first=ByLevel.Keys.Min();_last=ByLevel.Keys.Max();
    }

    // StoryLoot indexes Gold[clamp(level,1,Gold.Length)-1]. Keep explicit
    // levels present in sparse PVF exports. A missing level uses source order.
    internal LocalDungeonGoldRow At(byte level)=>ByLevel.TryGetValue(level,out var exact)?exact:
        _rows[level<_first?0:Math.Clamp((int)level,1,_rows.Length)-1];
    internal byte Bound(byte level)=>Math.Clamp(level,_first,_last);
}

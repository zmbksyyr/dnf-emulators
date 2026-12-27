using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    // Some DGN files repeat the table after individual mazes, others declare it
    // only once after the last maze. Use only unambiguous, all-difficulty rows.
    private static Dictionary<int,(uint Item,int Weight)>? MaterialTable(string text)
    {
        Dictionary<int,(uint Item,int Weight)>? table=null;
        foreach(var section in Matches(text,@"^\[special passive object item\]\s*(.*?)^\[/special passive object item\]"))
        {
            var values=section.Groups[1].Value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            for(int i=0;i<values.Length;i+=5)
            {
                if(i+5>values.Length||!int.TryParse(values[i],out int id)||id<0||values[i+1]!="-1"||values[i+2]!="1"
                    ||!uint.TryParse(values[i+3],out uint item)||item==0||!int.TryParse(values[i+4],out int weight)
                    ||weight is <=0 or >10000)return null;
                table??=[];
                if(table.TryGetValue(id,out var prior)&&prior!=(item,weight))return null;
                table[id]=(item,weight);
            }
        }
        return table;
    }

    private static ImmutableArray<LocalDungeonMaterialSource> MaterialPlacements(string map,Dictionary<int,(uint Item,int Weight)>? table)
    {
        if(table is null)return [];
        var result=ImmutableArray.CreateBuilder<LocalDungeonMaterialSource>();
        var unsupported=new HashSet<uint>();
        int slot=0;
        foreach(var section in Matches(map,@"^\[special passive object\]\s*(.*?)^\[/special passive object\]"))
        {
            var tokens=section.Groups[1].Value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            for(int i=0;i<tokens.Length;slot++)
            {
                if(i+5>tokens.Length||!uint.TryParse(tokens[i],out uint code)||code==0
                    ||!int.TryParse(tokens[i+4],out int actions)||actions<0||actions>(tokens.Length-i-5)/6)return [];
                if(actions==1&&tokens[i+5].Trim((char)96)=="[item]"&&int.TryParse(tokens[i+6],out int id)
                    &&tokens[i+7]=="1"&&tokens[i+8]=="-1"&&tokens[i+9]=="-1"&&tokens[i+10]=="-1"
                    &&table.TryGetValue(id,out var row))
                    result.Add(new(code,slot,row.Item,row.Weight));
                else unsupported.Add(code);
                i+=5+actions*6;
            }
        }
        return result.Where(o=>!unsupported.Contains(o.Code)).ToImmutableArray();
    }
}

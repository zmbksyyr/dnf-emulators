using System.Collections.Immutable;

namespace Dnf100.Multiplayer.Raids;

internal static class LateRaidInitialSymbols100
{
    internal static ImmutableArray<(uint Symbol,uint Value)> Read(IReadOnlyList<RaidResourceToken> script,
        IReadOnlyList<RaidResourceToken> declarations,bool ozma,int phaseIndex=0)
    {
        if(phaseIndex is <0 or >1)throw new ArgumentOutOfRangeException(nameof(phaseIndex));
        var names=ReadNames(declarations);
        var fields=RaidScriptParser.Fields(script,RaidResourceTokens.Resolver(script),
            (code,index,detail)=>throw new InvalidDataException($"Invalid late raid initialization {code} at {index} ({detail})"));
        int phaseStart=fields.Select((row,index)=>(row,index)).Where(entry=>entry.row.Tag=="[phase]")
            .Select(entry=>entry.index).ElementAt(phaseIndex);
        var first=fields.Skip(phaseStart+1).TakeWhile(row=>row.Tag!="[/phase]").ToArray();
        string phaseInit=phaseIndex==0?"[1phase init]":"[2phase init]";
        int trigger=Array.FindIndex(first,row=>row.Tag=="[trigger]");
        if(trigger<0||first.Length<trigger+6||first[trigger+1].Tag!="[if]"||
           first[trigger+2] is not {Values:[{Type:0,Number:0}]}||first[trigger+2].Tag!=phaseInit||
           first[trigger+3].Tag!="[/trigger]"||first[trigger+4].Tag!="[behavior]")
            throw new InvalidDataException("Late raid resource has no authored ordinary phase initialization");
        var setup=new Dictionary<uint,uint>();
        for(int i=trigger+5;i<first.Length&&first[i].Tag!="[/behavior]";i++)
        {
            if(first[i].Tag!="[set]")continue;
            if(++i>=first.Length||first[i].Values is not [{Type:0,Number:>=0} value]||
               !names.TryGetValue(first[i].Tag,out uint symbol)||!setup.TryAdd(symbol,(uint)value.Number))
                throw new InvalidDataException("Unsupported initial symbol assignment in late raid");
        }
        if(!setup.TryGetValue(names[phaseInit],out uint initialized)||initialized!=1)
            throw new InvalidDataException("Late raid phase initialization did not commit its phase flag");
        // The 2.2 guide capture writes this symbol explicitly as 1.
        // The paid ordinary route owns mode 0.
        if(ozma&&phaseIndex==0)setup.Add(names["[single raid type]"],0);
        return setup.Select(row=>(row.Key,row.Value)).OrderBy(row=>row.Key).ToImmutableArray();
    }

    internal static Dictionary<string,uint> ReadNames(IReadOnlyList<RaidResourceToken> declarations)
    {
        var names=new Dictionary<string,uint>(StringComparer.Ordinal);
        var ids=new HashSet<uint>();
        for(int i=0;i<declarations.Count;i+=2)
        {
            if(i+1>=declarations.Count||declarations[i] is not {Type:0,Value:>0} id||
               declarations[i+1] is not {Type:3,StringValue:{} name}||
               !ids.Add((uint)id.Value)||!names.TryAdd(RaidScriptParser.Tag(name),(uint)id.Value))
                throw new InvalidDataException("Invalid late raid symbol declaration");
        }
        return names;
    }
}

using System.Collections.Immutable;
using PvfLib;
using static Dnf100.Multiplayer.Raids.SiroccoOpeningGates100;

namespace Dnf100.Multiplayer.Raids;

internal sealed record SiroccoSecondOpening100(uint Floor,ImmutableArray<int> Dungeons,
    ImmutableArray<(int Dungeon,RaidDungeonState State)> NextBoard,SiroccoConsciousnessPlan100 Consciousness,SiroccoFinalPlan100 Final)
{
    internal static SiroccoSecondOpening100 Read(IReadOnlyList<RaidResourceToken> script,
        IReadOnlyList<RaidResourceToken> declarations,SiroccoRaidPhase100 stage,
        IReadOnlyDictionary<(int Dungeon,int Maze),NativeRaidLayout> layouts,Cn20210930WorldResourceReader reader,
        Func<string,IReadOnlyList<RaidResourceToken>> readAction)
    {
        var fields=RaidScriptParser.Fields(script,RaidResourceTokens.Resolver(script),
            (code,index,detail)=>throw new InvalidDataException($"Invalid Sirocco second-phase rule {code} at {index} ({detail})"));
        int start=fields.Select((row,index)=>(row,index)).Where(entry=>entry.row.Tag=="[phase]").Select(entry=>entry.index).ElementAt(1);
        var phase=fields.Skip(start+1).TakeWhile(row=>row.Tag!="[/phase]").ToImmutableArray();
        var rules=ReadRules(phase);
        var gates=stage.InitiallyOpen;
        var board=ReadBoard(rules.Single(rule=>rule.Trigger.Any(row=>row.Tag=="[on change symbol]")&&
            HasAssignment(rule.Trigger,"[if]","[floor]",5)).Effect);
        if(gates.Length!=4||!gates.ToHashSet().SetEquals(board.Where(row=>row.State==RaidDungeonState.Hide).Select(row=>row.Dungeon))||
           board.Count(row=>row.State==RaidDungeonState.Open)!=4||board.Any(row=>!stage.Dungeons.Contains(row.Dungeon)))
            throw new InvalidDataException("Sirocco second phase does not connect its four opening dungeons to the next floor");
        foreach(int dungeon in gates)
            if(!rules.Any(rule=>Matches(rule.Trigger,"[on change dungeon state]",dungeon)&&
                gates.All(gate=>rule.Trigger.Any(row=>row is {Tag:"[check dungeon state]",Values:[{Type:0} id,{Type:6,Text:"clear"}]}&&
                    id.Number==gate))&&HasAssignment(rule.Effect,"[set]","[floor]",5)))
                throw new InvalidDataException("The second-phase Sirocco opening lost one of its four authored clear conditions");
        var symbols=LateRaidInitialSymbols100.ReadNames(declarations);
        var consciousness=SiroccoConsciousnessPlan100.Read(rules,symbols,board,stage);
        return new(symbols["[floor]"],gates,board,consciousness,
            SiroccoFinalPlan100.Read(rules,fields,symbols,stage,consciousness,layouts,reader,readAction));
    }
}

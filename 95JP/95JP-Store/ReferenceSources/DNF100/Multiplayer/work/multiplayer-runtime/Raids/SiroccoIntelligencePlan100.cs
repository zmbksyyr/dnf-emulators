using System.Collections.Immutable;
using static Dnf100.Multiplayer.Raids.SiroccoOpeningGates100;

namespace Dnf100.Multiplayer.Raids;

internal sealed record SiroccoSupportPlan100(int Dungeon,uint Debuff,LateRaidTimer100 StackTimer,
    RaidDungeonState AfterClear,LateRaidTimer100? ReopenTimer);
internal sealed record SiroccoIntelligencePlan100(int MainDungeon,uint MainEntered,uint Floor,
    ImmutableArray<SiroccoSupportPlan100> Supports,ImmutableArray<(int Dungeon,RaidDungeonState State)> NextBoard)
{
    internal static SiroccoIntelligencePlan100 Read(List<(ImmutableArray<RaidField> Trigger,ImmutableArray<RaidField> Effect)> rules,
        Dictionary<string,uint> symbols,ImmutableArray<(int Dungeon,RaidDungeonState State)> openingBoard)
    {
        const string mainEntered="[intelgate dungeon open]";
        var entry=rules.Single(rule=>HasAssignment(rule.Trigger,"[if]",mainEntered,0)&&HasAssignment(rule.Effect,"[set]",mainEntered,1));
        if(entry.Trigger.Single(row=>row.Tag=="[on enter dungeon]").Values is not [{Type:0,Number:>0} main])
            throw new InvalidDataException("Sirocco intelligence entry lacks its main dungeon");
        var retreat=rules.Single(rule=>Matches(rule.Trigger,"[on giveup dungeon]",main.Number)&&HasAssignment(rule.Trigger,"[if]",mainEntered,1));
        var victory=rules.Single(rule=>Matches(rule.Trigger,"[on clear dungeon]",main.Number)&&HasAssignment(rule.Effect,"[set]","[floor]",2));
        var supports=ImmutableArray.CreateBuilder<SiroccoSupportPlan100>();
        foreach(var timerRow in entry.Effect.Where(row=>row.Tag=="[set timer]"))
        {
            var stack=Timer(timerRow);
            int dungeon=checked((int)stack.Owner);
            var ticking=rules.Single(rule=>TimerMatches(rule.Trigger,"[check timer end]",stack.Kind,dungeon));
            if(ticking.Effect is not [{Tag:"[set]"},{Values:[] } debuff,{Tag:"[+]",Values:[{Type:0,Number:1}]},var repeat]||
               Timer(repeat)!=stack||!HasAssignment(entry.Effect,"[set]",debuff.Tag,0)||
               !HasAssignment(retreat.Effect,"[set]",debuff.Tag,0)||!Matches(retreat.Effect,"[kick out dungeon]",dungeon)||
               !Matches(victory.Effect,"[kick out dungeon no penalty]",dungeon))
                throw new InvalidDataException("Sirocco intelligence support timer is missing its original effect");
            var clear=rules.Single(rule=>Matches(rule.Trigger,"[on clear dungeon]",dungeon)).Effect;
            if(!TimerMatches(clear,"[reset timer]",stack.Kind,dungeon)||!HasAssignment(clear,"[set]",debuff.Tag,0)||
               ReadBoard(clear) is not [(var target,var state)]||target!=dungeon||state is not (RaidDungeonState.Close or RaidDungeonState.Clear))
                throw new InvalidDataException("Sirocco support clear lost its original debuff reset");
            LateRaidTimer100? reopen=null;
            if(state==RaidDungeonState.Close)
            {
                reopen=Timer(clear.Single(row=>row.Tag=="[set timer]"));
                if(reopen.Value.Owner!=stack.Owner||!clear.Any(row=>row.Tag=="[reserve dungeon state]"&&
                    row.Values is [{Type:0} targetId,{Type:6,Text:"open"},{Type:0} delay]&&
                    targetId.Number==dungeon&&delay.Number==reopen.Value.Seconds))
                    throw new InvalidDataException("Sirocco support respawn is missing its reserve timer");
            }
            supports.Add(new(dungeon,symbols[debuff.Tag],stack,state,reopen));
        }
        var expected=supports.Select(row=>row.Dungeon).Append(main.Number).ToHashSet();
        var next=rules.Single(rule=>rule.Trigger.Any(row=>row.Tag=="[on change symbol]")&&HasAssignment(rule.Trigger,"[if]","[floor]",2));
        var nextBoard=ReadBoard(next.Effect);
        if(supports.Count!=3||expected.Count!=4||!expected.SetEquals(openingBoard.Where(row=>row.State==RaidDungeonState.Open).Select(row=>row.Dungeon))||
           !expected.SetEquals(ReadBoard(retreat.Effect).Where(row=>row.State==RaidDungeonState.Open).Select(row=>row.Dungeon))||
           !expected.SetEquals(nextBoard.Where(row=>row.State==RaidDungeonState.Hide).Select(row=>row.Dungeon))||
           nextBoard.Count(row=>row.State==RaidDungeonState.Open)!=4||!HasAssignment(retreat.Effect,"[set]",mainEntered,0))
            throw new InvalidDataException("Sirocco intelligence maps do not connect the two original floors");
        return new(main.Number,symbols[mainEntered],symbols["[floor]"],supports.ToImmutable(),nextBoard);

        static LateRaidTimer100 Timer(RaidField row)=>row is {Tag:"[set timer]",Values:[{Type:0,Number:>0} kind,
            {Type:0,Number:>0} owner,{Type:0,Number:>0} duration]}?
            new(checked((byte)kind.Number),checked((uint)owner.Number),duration.Number):
            throw new InvalidDataException("Sirocco intelligence timer has invalid operands");
    }
}

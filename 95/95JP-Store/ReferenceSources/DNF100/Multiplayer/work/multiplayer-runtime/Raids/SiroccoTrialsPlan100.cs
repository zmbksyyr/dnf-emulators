using System.Collections.Immutable;
using static Dnf100.Multiplayer.Raids.SiroccoOpeningGates100;

namespace Dnf100.Multiplayer.Raids;

internal sealed record SiroccoMirrorPlan100(int Dungeon,LateRaidTimer100 Failure,LateRaidTimer100 Reopen);
internal sealed record SiroccoShapePlan100(int Main,int Support,int BossMap,uint Buff);
internal sealed record SiroccoTrialsPlan100(uint Floor,uint FloorFail,uint Success,ImmutableArray<int> FirstBosses,
    ImmutableArray<SiroccoMirrorPlan100> Mirrors,ImmutableArray<SiroccoShapePlan100> Shapes,
    ImmutableArray<(int Dungeon,RaidDungeonState State)> SecondBoard)
{
    internal IEnumerable<int> Dungeons=>FirstBosses.Concat(Mirrors.Select(row=>row.Dungeon))
        .Concat(Shapes.SelectMany(row=>new[]{row.Main,row.Support}));

    internal static SiroccoTrialsPlan100 Read(
        List<(ImmutableArray<RaidField> Trigger,ImmutableArray<RaidField> Effect)> rules,
        Dictionary<string,uint> symbols,SiroccoIntelligencePlan100 intelligence)
    {
        var firstOpen=intelligence.NextBoard.Where(row=>row.State==RaidDungeonState.Open).Select(row=>row.Dungeon).ToArray();
        var second=ReadBoard(rules.Single(rule=>HasAssignment(rule.Trigger,"[if]","[floor]",3)&&
            rule.Trigger.Any(row=>row.Tag=="[on change symbol]")).Effect);
        var firstBosses=second.Where(row=>row.State==RaidDungeonState.Hide).Select(row=>row.Dungeon).ToImmutableArray();
        var mirrors=firstOpen.Except(firstBosses).Select(Mirror).ToImmutableArray();
        var shapes=second.Where(row=>row.State==RaidDungeonState.Open).Select(row=>Shape(row.Dungeon)).ToImmutableArray();
        if(firstBosses.Length!=2||mirrors.Length!=2||shapes.Length!=2||
           !second.Where(row=>row.State==RaidDungeonState.Close).Select(row=>row.Dungeon).ToHashSet()
               .SetEquals(shapes.Select(row=>row.Support)))
            throw new InvalidDataException("Sirocco trials lack their two linked routes per floor");
        foreach(int dungeon in firstBosses)
            if(!rules.Any(rule=>Matches(rule.Trigger,"[on change dungeon state]",dungeon)&&
                firstBosses.All(other=>DungeonState(rule.Trigger,"[check dungeon state]",other,"clear"))&&
                HasAssignment(rule.Effect,"[set]","[floor]",3)))
                throw new InvalidDataException("The Sirocco trial floor no longer requires both bosses");
        foreach(var shape in shapes)
            if(!rules.Any(rule=>Matches(rule.Trigger,"[on change dungeon state]",shape.Main)&&
                shapes.All(other=>DungeonState(rule.Trigger,"[check dungeon state]",other.Main,"clear"))&&
                HasAssignment(rule.Effect,"[set]","[1phase success]",1)&&rule.Effect.Any(row=>row.Tag=="[clear phase]")&&
                mirrors.Select(row=>row.Dungeon).Concat(shapes.Select(row=>row.Support))
                    .All(dungeon=>Matches(rule.Effect,"[kick out dungeon no penalty]",dungeon))))
                throw new InvalidDataException("The second Sirocco trial floor omits the original phase clear");
        return new(symbols["[floor]"],symbols["[floor fail]"],symbols["[1phase success]"],firstBosses,mirrors,shapes,second);

        SiroccoMirrorPlan100 Mirror(int dungeon)
        {
            var opened=rules.Single(rule=>Matches(rule.Trigger,"[on change dungeon state]",dungeon)&&
                DungeonState(rule.Trigger,"[check dungeon state]",dungeon,"open")).Effect;
            var cleared=rules.Single(rule=>Matches(rule.Trigger,"[on clear dungeon]",dungeon)).Effect;
            var failure=Timer(opened,dungeon);
            var reopen=Timer(cleared,dungeon);
            if(failure.Kind==reopen.Kind||!TimerMatches(cleared,"[reset timer]",failure.Kind,dungeon)||
               !ReadBoard(cleared).Contains((dungeon,RaidDungeonState.Close))||
               !cleared.Any(row=>row.Tag=="[reserve dungeon state]"&&row.Values is
                   [{Type:0} target,{Type:6,Text:"open"},{Type:0} delay]&&target.Number==dungeon&&delay.Number==reopen.Seconds))
                throw new InvalidDataException("A Sirocco mirror lacks the original failure or reopen timer");
            foreach(int floor in new[]{2,3})
            {
                var expired=rules.Single(rule=>TimerMatches(rule.Trigger,"[check timer end]",failure.Kind,dungeon)&&
                    HasAssignment(rule.Trigger,"[if]","[floor]",floor)).Effect;
                if(!HasAssignment(expired,"[set]","[floor]",floor)||
                   !HasAssignment(expired,"[set]","[kick out character]",1)||
                   floor==3&&!HasAssignment(expired,"[set]","[floor fail]",3))
                    throw new InvalidDataException("A Sirocco trial floor omits the original mirror failure");
            }
            return new(dungeon,failure,reopen);
        }

        SiroccoShapePlan100 Shape(int dungeon)
        {
            var retreat=rules.Single(rule=>Matches(rule.Trigger,"[on giveup dungeon]",dungeon)).Effect;
            if(ReadBoard(retreat) is not [(var support,RaidDungeonState.Close)])
                throw new InvalidDataException("A Sirocco trial boss lacks its linked suppression dungeon");
            var boost=rules.Single(rule=>Matches(rule.Trigger,"[on clear dungeon]",support)).Effect;
            if(boost is not [{Tag:"[set]"},{Values:[]} buff,{Tag:"[+]",Values:[{Type:0,Number:1}]}])
                throw new InvalidDataException("A Sirocco suppression dungeon omits its original buff");
            var activate=rules.Single(rule=>rule.Trigger.Any(row=>row.Tag=="[on enter map]")&&
                ReadBoard(rule.Effect).Contains((support,RaidDungeonState.Open))).Trigger;
            var victory=rules.Single(rule=>Matches(rule.Trigger,"[on clear dungeon]",dungeon)).Effect;
            if(activate.Single(row=>row.Tag=="[on enter map]").Values is not [{Type:0,Number:>0} map]||
               !HasAssignment(retreat,"[set]",buff.Tag,0)||!HasAssignment(victory,"[set]",buff.Tag,0)||
               !Matches(retreat,"[kick out dungeon]",support)||!Matches(victory,"[kick out dungeon no penalty]",support)||
               !ReadBoard(victory).Contains((support,RaidDungeonState.Clear)))
                throw new InvalidDataException("The Sirocco trial boss is not bound to its original support dungeon");
            return new(dungeon,support,map.Number,symbols[buff.Tag]);
        }

        static bool DungeonState(ImmutableArray<RaidField> rows,string tag,int dungeon,string state)=>
            rows.Any(row=>row.Tag==tag&&row.Values is [{Type:0} id,{Type:6} value]&&
                id.Number==dungeon&&value.Text==state);

        static LateRaidTimer100 Timer(ImmutableArray<RaidField> rows,int dungeon)=>
            rows.Single(row=>row.Tag=="[set timer]").Values is [{Type:0,Number:>0} kind,{Type:0} owner,{Type:0,Number:>0} seconds]&&
                owner.Number==dungeon?new(checked((byte)kind.Number),checked((uint)dungeon),seconds.Number):
                throw new InvalidDataException("Invalid Sirocco mirror timer");
    }
}

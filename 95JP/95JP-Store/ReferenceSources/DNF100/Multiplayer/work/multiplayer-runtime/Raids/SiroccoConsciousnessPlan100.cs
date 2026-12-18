using System.Collections.Immutable;
using static Dnf100.Multiplayer.Raids.SiroccoOpeningGates100;

namespace Dnf100.Multiplayer.Raids;

internal sealed record SiroccoConsciousnessSide100(int Main,int Support,uint Groggy,LateRaidTimer100 Reopen);
internal sealed record SiroccoConsciousnessPlan100(uint Floor,ImmutableArray<SiroccoConsciousnessSide100> Sides,
    ImmutableArray<(int Dungeon,RaidDungeonState State)> FinalBoard)
{
    internal static SiroccoConsciousnessPlan100 Read(
        List<(ImmutableArray<RaidField> Trigger,ImmutableArray<RaidField> Effect)> rules,
        Dictionary<string,uint> symbols,ImmutableArray<(int Dungeon,RaidDungeonState State)> board,SiroccoRaidPhase100 stage)
    {
        var opened=board.Where(row=>row.State==RaidDungeonState.Open).Select(row=>row.Dungeon).ToImmutableArray();
        var final=rules.Single(rule=>rule.Trigger is [{Tag:"[on change symbol]"},{Tag:"[floor]"},..]&&
            HasAssignment(rule.Trigger,"[if]","[floor]",6));
        var finalBoard=ReadBoard(final.Effect);
        var sides=ImmutableArray.CreateBuilder<SiroccoConsciousnessSide100>();
        for(int index=1;index<=2;index++)
        {
            string groggy=$"[concoffin{index} groggy]";
            int support=opened.Single(dungeon=>rules.Any(rule=>Matches(rule.Trigger,"[on clear dungeon]",dungeon)&&
                HasAssignment(rule.Effect,"[set]",groggy,1)));
            int main=opened.Single(dungeon=>rules.Any(rule=>Matches(rule.Trigger,"[on clear dungeon]",dungeon)&&
                Matches(rule.Effect,"[kick out dungeon no penalty]",support)&&HasAssignment(rule.Effect,"[set]",groggy,0)));
            var supportClear=rules.Single(rule=>Matches(rule.Trigger,"[on clear dungeon]",support)&&
                HasAssignment(rule.Effect,"[set]",groggy,1)).Effect;
            if(supportClear.Single(row=>row.Tag=="[set timer]").Values is not
               [{Type:0,Number:>0} kind,{Type:0} owner,{Type:0,Number:>0} delay]||owner.Number!=support||
               !supportClear.Any(row=>row.Tag=="[reserve dungeon state]"&&row.Values is
                  [{Type:0} id,{Type:6,Text:"open"},{Type:0} duration]&&id.Number==support&&duration.Number==delay.Number)||
               !ReadBoard(supportClear).Contains((support,RaidDungeonState.Close))||
               !rules.Any(rule=>Matches(rule.Trigger,"[on change dungeon state]",support)&&
                  HasState(rule.Trigger,support,"open")&&HasAssignment(rule.Effect,"[set]",groggy,0))||
               !rules.Any(rule=>Matches(rule.Trigger,"[on giveup dungeon]",main)&&HasAssignment(rule.Effect,"[set]",groggy,0)))
                throw new InvalidDataException("Sirocco consciousness support is missing its original groggy cycle");
            var mainClear=rules.Single(rule=>Matches(rule.Trigger,"[on clear dungeon]",main)).Effect;
            if(!ReadBoard(mainClear).Contains((support,RaidDungeonState.Close))||
               !TimerMatches(mainClear,"[reset timer]",kind.Number,support)||
               !TimerMatches(final.Effect,"[reset timer]",kind.Number,support)||
               !HasAssignment(final.Effect,"[set]",groggy,0))
                throw new InvalidDataException("Sirocco consciousness main clear is missing its linked support reset");
            sides.Add(new(main,support,symbols[groggy],new(checked((byte)kind.Number),checked((uint)support),delay.Number)));
        }
        if(sides.SelectMany(row=>new[]{row.Main,row.Support}).Distinct().Count()!=4||
           !opened.ToHashSet().SetEquals(finalBoard.Where(row=>row.State==RaidDungeonState.Hide).Select(row=>row.Dungeon))||
           finalBoard.Count(row=>row.State==RaidDungeonState.Open)!=6||
           finalBoard.Any(row=>!stage.Dungeons.Contains(row.Dungeon))||
           !final.Effect.Any(row=>row.Tag=="[set boss type]"))
            throw new InvalidDataException("Sirocco consciousness is missing the six original final battle routes");
        foreach(var side in sides)
            if(!rules.Any(rule=>Matches(rule.Trigger,"[on change dungeon state]",side.Main)&&
                sides.All(other=>HasState(rule.Trigger,other.Main,"clear")&&Matches(rule.Effect,"[kick out dungeon no penalty]",other.Support))&&
                HasAssignment(rule.Effect,"[set]","[floor]",6)))
                throw new InvalidDataException("The final Sirocco routes must require both consciousness dungeons to clear");
        return new(symbols["[floor]"],sides.ToImmutable(),finalBoard);

        static bool HasState(ImmutableArray<RaidField> rows,int dungeon,string state)=>
            rows.Any(row=>row is {Tag:"[check dungeon state]",Values:[{Type:0} id,{Type:6} value]}&&
                id.Number==dungeon&&value.Text==state);
    }
}

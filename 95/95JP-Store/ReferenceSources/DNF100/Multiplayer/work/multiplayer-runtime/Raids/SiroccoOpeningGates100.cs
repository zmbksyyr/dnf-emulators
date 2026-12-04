using System.Collections.Immutable;
using System.Security.Cryptography;
using PvfLib;

namespace Dnf100.Multiplayer.Raids;

internal sealed record SiroccoOpeningGate100(int Dungeon,int BossMap,uint Template,uint RankSymbol,uint DefeatedSymbol);
internal record SiroccoGatePlan100(ImmutableArray<SiroccoOpeningGate100> Doors,int ClearWindowSeconds,int AdvanceDelaySeconds,
    uint FloorSymbol,uint RevivalSymbol,uint FailureSymbol,uint EnteredSymbol,ImmutableArray<(int Dungeon,RaidDungeonState State)> FloorOneBoard,
    LateRaidTimer100 EntryTimer,LateRaidTimer100 AdvanceTimer)
{
    internal ImmutableArray<(uint Symbol,uint Value)> AssignRanks()
    {
        var ranks=new uint[]{1,2,3,4};
        for(int i=ranks.Length-1;i>0;i--)
        {
            int choice=RandomNumberGenerator.GetInt32(i+1);
            (ranks[i],ranks[choice])=(ranks[choice],ranks[i]);
        }
        return Doors.Select((door,index)=>(door.RankSymbol,ranks[index])).ToImmutableArray();
    }
}

internal sealed record SiroccoOpeningGates100(ImmutableArray<SiroccoOpeningGate100> Doors,int ClearWindowSeconds,int AdvanceDelaySeconds,
    uint FloorSymbol,uint RevivalSymbol,uint FailureSymbol,uint EnteredSymbol,ImmutableArray<(int Dungeon,RaidDungeonState State)> FloorOneBoard,
    LateRaidTimer100 EntryTimer,LateRaidTimer100 AdvanceTimer,SiroccoIntelligencePlan100 Intelligence,SiroccoTrialsPlan100 Trials):
    SiroccoGatePlan100(Doors,ClearWindowSeconds,AdvanceDelaySeconds,FloorSymbol,RevivalSymbol,FailureSymbol,EnteredSymbol,FloorOneBoard,EntryTimer,AdvanceTimer)
{

    internal static SiroccoOpeningGates100 Read(IReadOnlyList<RaidResourceToken> script,IReadOnlyList<RaidResourceToken> declarations,
        ImmutableArray<NativeRaidLayout> layouts,Cn20210930WorldResourceReader reader,Func<string,IReadOnlyList<RaidResourceToken>> action)
    {
        var symbols=LateRaidInitialSymbols100.ReadNames(declarations);
        var fields=RaidScriptParser.Fields(script,RaidResourceTokens.Resolver(script),
            (code,index,detail)=>throw new InvalidDataException($"Invalid Sirocco opening rule {code} at {index} ({detail})"));
        var phase=fields.SkipWhile(row=>row.Tag!="[phase]").Skip(1).TakeWhile(row=>row.Tag!="[/phase]").ToImmutableArray();
        var rules=ReadRules(phase);
        var doors=ImmutableArray.CreateBuilder<SiroccoOpeningGate100>();
        var durations=new HashSet<(int Kind,int Owner,int Seconds)>();
        if(layouts.Length!=4)throw new InvalidDataException("The ordinary Sirocco first floor must have four authored doors");
        for(int index=0;index<layouts.Length;index++)
        {
            var layout=layouts[index];
            string rank=$"[gate{index+1} object]",defeated=$"[gate{index+1} kill boss monster]";
            var boss=layout.Rooms.Single(room=>room.Boss);
            var targets=boss.Actors.Where(actor=>actor.CountsForClear&&!actor.Attached).ToArray();
            if(targets is not [var target])throw new InvalidDataException("The Sirocco gate room must have one authored guardian");
            var source=reader.ReadMonster(checked((int)target.Template)).Document;
            string scriptFile=source.Fields.Single(row=>row.Tag=="[etc action]"&&row.Values is [{Type:6},..]).Values[0].Reference??
                throw new InvalidDataException("The Sirocco gate guardian has no authored entrance action");
            string parent=source.Source.Path[..(source.Source.Path.LastIndexOf('/')+1)];
            VerifyRankAction(action((parent+scriptFile).Replace('\\','/').ToLowerInvariant()),symbols[rank]);
            var entry=rules.Single(rule=>Matches(rule.Trigger,"[on enter dungeon]",layout.Dungeon)&&
                HasAssignment(rule.Trigger,"[if]","[gate of rule enter]",0)&&HasAssignment(rule.Effect,"[set]","[gate of rule enter]",1));
            var timer=Timer(entry.Effect,"[set timer]");
            durations.Add(timer);
            if(!rules.Any(rule=>Matches(rule.Trigger,"[on giveup dungeon]",layout.Dungeon)&&
                HasAssignment(rule.Trigger,"[if]",defeated,1)&&HasAssignment(rule.Effect,"[set]","[revival boss monster]",1)))
                throw new InvalidDataException("The Sirocco guardian is not linked to its authored defeat and revival flags");
            doors.Add(new(layout.Dungeon,boss.Map,target.Template,symbols[rank],symbols[defeated]));
        }
        if(durations.ToArray() is not [(var deadlineKind,var deadlineOwner,var seconds)]||
           !rules.Any(rule=>TimerMatches(rule.Trigger,"[check timer end]",deadlineKind,deadlineOwner)&&
               HasAssignment(rule.Effect,"[set]","[floor fail]",1)&&doors.All(door=>Matches(rule.Effect,"[kick out dungeon]",door.Dungeon))))
            throw new InvalidDataException("The Sirocco openings do not share their authored failure clock");
        var allCleared=rules.Where(rule=>HasEveryDefeat(rule.Trigger,doors.Count)&&rule.Trigger.Any(row=>row.Tag=="[on change symbol]")&&
            TimerMatches(rule.Effect,"[reset timer]",deadlineKind,deadlineOwner)).Select(rule=>Timer(rule.Effect,"[set timer]")).Distinct().ToArray();
        if(allCleared is not [(var successKind,var successOwner,var delay)]||
           !rules.Any(rule=>TimerMatches(rule.Trigger,"[check timer end]",successKind,successOwner)&&HasAssignment(rule.Effect,"[set]","[floor]",1)))
            throw new InvalidDataException("The Sirocco first floor has no authored timer after the four defeats");
        var floor=rules.Single(rule=>HasAssignment(rule.Trigger,"[if]","[floor]",1)&&rule.Trigger.Any(row=>row.Tag=="[on change symbol]"));
        var board=ReadBoard(floor.Effect);
        if(board.Length!=8||doors.Any(door=>!board.Contains((door.Dungeon,RaidDungeonState.Hide)))||board.Distinct().Count()!=board.Length)
            throw new InvalidDataException("The Sirocco next-floor board does not retire the four previous dungeons");
        var intelligence=SiroccoIntelligencePlan100.Read(rules,symbols,board);
        return new(doors.ToImmutable(),seconds,delay,symbols["[floor]"],symbols["[revival boss monster]"],symbols["[floor fail]"],
            symbols["[gate of rule enter]"],board,new(checked((byte)deadlineKind),checked((uint)deadlineOwner),seconds),
            new(checked((byte)successKind),checked((uint)successOwner),delay),intelligence,SiroccoTrialsPlan100.Read(rules,symbols,intelligence));
    }

    internal static void VerifyRankAction(IReadOnlyList<RaidResourceToken> action,uint symbol)
    {
        var checks=action.Select((token,index)=>(token,index)).Where(row=>row.token.StringValue?.Equals("[check raid symbol]",StringComparison.OrdinalIgnoreCase)==true)
            .Select(row=>row.index).ToArray();
        if(checks.Length!=4||checks.Any(index=>index+3>=action.Count))
            throw new InvalidDataException("The original guardian action omits a door rank comparison");
        var operands=checks.Select(index=>(Symbol:action[index+1],Comparator:action[index+2].StringValue,Rank:action[index+3])).ToArray();
        if(operands.Any(row=>row.Symbol.Type!=0||row.Symbol.Value!=symbol||row.Rank.Type!=0)||
           !operands.Select(row=>(row.Comparator??string.Empty,row.Rank.Value)).SequenceEqual(new[]{("[<=]",1),("[=]",2),("[=]",3),("[>=]",4)}))
            throw new InvalidDataException("The original guardian action does not consume the expected door rank");
    }

    internal static List<(ImmutableArray<RaidField> Trigger,ImmutableArray<RaidField> Effect)> ReadRules(ImmutableArray<RaidField> rows)
    {
        var result=new List<(ImmutableArray<RaidField>,ImmutableArray<RaidField>)>();
        for(int index=0;index<rows.Length;index++)
        {
            if(rows[index].Tag!="[trigger]")continue;
            int end=index+1;
            while(end<rows.Length&&rows[end].Tag!="[/trigger]")end++;
            if(end+1>=rows.Length||rows[end+1].Tag!="[behavior]")throw new InvalidDataException("Sirocco trigger lacks its original behavior");
            int stop=end+2;
            while(stop<rows.Length&&rows[stop].Tag!="[/behavior]")stop++;
            if(stop==rows.Length)throw new InvalidDataException("Sirocco behavior is not closed");
            result.Add((rows[(index+1)..end],rows[(end+2)..stop]));
            index=stop;
        }
        return result;
    }

    private static bool HasEveryDefeat(ImmutableArray<RaidField> trigger,int count)=>
        Enumerable.Range(1,count).All(number=>HasAssignment(trigger,"[if]",$"[gate{number} kill boss monster]",1));

    internal static bool HasAssignment(ImmutableArray<RaidField> rows,string verb,string symbol,int value)=>
        Enumerable.Range(1,Math.Max(0,rows.Length-1)).Any(index=>rows[index-1].Tag==verb&&rows[index].Tag==symbol&&
            rows[index].Values is [{Type:0} operand]&&operand.Number==value);

    internal static bool Matches(ImmutableArray<RaidField> rows,string tag,int number)=>
        rows.Any(row=>row.Tag==tag&&row.Values is [{Type:0} item]&&item.Number==number);

    private static (int Kind,int Owner,int Seconds) Timer(ImmutableArray<RaidField> rows,string tag)=>rows.Single(row=>row.Tag==tag).Values switch
    {
        [{Type:0,Number:>0} kind,{Type:0,Number:>0} owner,{Type:0,Number:>0} seconds] => (kind.Number,owner.Number,seconds.Number),
        _ => throw new InvalidDataException("Sirocco timer operands differ from their authored widths")
    };

    internal static bool TimerMatches(ImmutableArray<RaidField> rows,string tag,int kind,int owner)=>rows.Any(row=>row.Tag==tag&&
        row.Values is [{Type:0} timer,{Type:0} source]&&timer.Number==kind&&source.Number==owner);

    internal static ImmutableArray<(int Dungeon,RaidDungeonState State)> ReadBoard(ImmutableArray<RaidField> rows)=>
        rows.Where(row=>row.Tag=="[set dungeon state]").Select(row=>row.Values switch
        {
            [{Type:0,Number:>0} dungeon,{Type:6,Text:"hide"}] => (dungeon.Number,RaidDungeonState.Hide),
            [{Type:0,Number:>0} dungeon,{Type:6,Text:"open"}] => (dungeon.Number,RaidDungeonState.Open),
            [{Type:0,Number:>0} dungeon,{Type:6,Text:"close"}] => (dungeon.Number,RaidDungeonState.Close),
            [{Type:0,Number:>0} dungeon,{Type:6,Text:"clear"}] => (dungeon.Number,RaidDungeonState.Clear),
            _ => throw new InvalidDataException("Unrecognized Sirocco dungeon state")
        }).ToImmutableArray();
}

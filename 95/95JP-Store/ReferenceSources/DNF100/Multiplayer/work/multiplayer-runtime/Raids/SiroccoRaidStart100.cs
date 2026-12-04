using System.Collections.Immutable;
using PvfLib;

namespace Dnf100.Multiplayer.Raids;

internal sealed record SiroccoRaidPhase100(ImmutableArray<int> Dungeons,ImmutableArray<int> InitiallyOpen,
    ImmutableArray<int> RequiredClears,ImmutableArray<int> SharedBossDungeons,string? TerminalSymbol,int MinimumClears)
{
    internal ImmutableDictionary<int,RaidDungeonState> InitialStates {get;init;}=ImmutableDictionary<int,RaidDungeonState>.Empty;
    internal ImmutableDictionary<int,int> SquadLimits {get;init;}=ImmutableDictionary<int,int>.Empty;
    internal ImmutableArray<RaidReward> BaseClearRewards {get;init;}=[];
}

internal sealed record SiroccoRaidStart100(RaidWaitingRoom Camp,RaidCost Fee,int Minimum,int Capacity,int AuthoredPartyMax,
    int StartDelay,ImmutableArray<int> PhaseSeconds,bool AuthoredHardBidding,int WorldMap,
    RaidCost HardFee,int HardPartyLimit,ImmutableArray<SiroccoRaidPhase100> OrdinaryPhases,ImmutableArray<SiroccoRaidPhase100> HardPhases,
    int PhaseBreakSeconds,int MovieSeconds,int RejoinSeconds)
{
    internal static SiroccoRaidStart100 Read(IReadOnlyList<RaidResourceToken> tokens,Cn20210930WorldResourceReader reader)
    {
        var fields=RaidScriptParser.Fields(tokens,RaidResourceTokens.Resolver(tokens),
            (code,index,detail)=>throw new InvalidDataException($"Invalid CN100 Sirocco admission {code} at {index} ({detail})"));
        int[] room=ReadNumbers("[waiting room]",2);
        int[] fee=ReadNumbers("[entry cost]",2);
        int[] hardFee=ReadNumbers("[hard entry cost]",2);
        int minimum=ReadNumbers("[raid start minimum member]",1)[0];
        int capacity=ReadNumbers("[raid member max]",1)[0];
        int partyMax=ReadNumbers("[raid party max]",1)[0];
        int[] seconds=ReadNumbers("[phase time over]",ReadNumbers("[phase max]",1)[0]);
        if(seconds.Length!=2||minimum>capacity||capacity%4!=0||capacity>partyMax*4)
            throw new InvalidDataException("Sirocco admission does not match the ordinary two-phase raid");
        int biddingStart=fields.IndexOf(fields.Single(row=>row.Tag=="[bidding reward count]"));
        int biddingEnd=fields.IndexOf(fields.Single(row=>row.Tag=="[/bidding reward count]"));
        var hardBidding=biddingEnd>biddingStart&&fields[(biddingStart+1)..biddingEnd].Any(row=>row.Tag=="[hard]");
        var gate=reader.ReadTown(room[0]).Areas.Single(area=>area.Id==room[1]);
        if(gate.AreaType!="[dungeon gate]"||gate.TypeArguments is not [>0])
            throw new InvalidDataException("CN100 Sirocco camp lacks its authored dungeon gate");
        int worldMap=gate.TypeArguments[0];
        var gateDungeons=Cn20210930WorldResourceReader.ProjectWorldMapDungeons(reader.ReadWorldMapDocument(worldMap))
            .Where(row=>row.ExtraMap is null).Select(row=>row.DungeonId).ToHashSet();
        var ordinary=Phases("[phase]","[/phase]","[siroco die]");
        var hard=Phases("[raid phase of hardmode]","[/raid phase of hardmode]","[siroco hp]");
        if(ordinary.SelectMany(phase=>phase.Dungeons).Intersect(hard.SelectMany(phase=>phase.Dungeons)).Any())
            throw new InvalidDataException("CN100 Sirocco ordinary and hard dungeon identities overlap");
        int phaseBreak=ReadNumbers("[phase break time]",1)[0],movie=ReadNumbers("[movie end time]",4)[0];
        if(movie>=phaseBreak)throw new InvalidDataException("Sirocco phase break ends before the authored movie");
        return new(new(room[0],room[1]),new(fee[0],fee[1]),minimum,capacity,partyMax,ReadNumbers("[start delay time]",1)[0],
            seconds.ToImmutableArray(),hardBidding,worldMap,new(hardFee[0],hardFee[1]),ReadNumbers("[hard raid party max]",1)[0],
            ordinary,hard,phaseBreak,movie,ReadNumbers("[disconn member wait time]",1)[0]);

        int[] ReadNumbers(string tag,int count)
        {
            var fieldsAtTag=fields.Where(field=>field.Tag==tag).ToArray();
            if(fieldsAtTag is not [var field]||field.Values.Length!=count||field.Values.Any(value=>value.Type!=0||value.Number<=0))
                throw new InvalidDataException($"Invalid CN100 Sirocco admission field {tag}");
            return field.Values.Select(value=>value.Number).ToArray();
        }

        ImmutableArray<SiroccoRaidPhase100> Phases(string open,string close,string terminal)
        {
            var result=ImmutableArray.CreateBuilder<SiroccoRaidPhase100>();
            for(int at=0;at<fields.Length;at++)
            {
                if(fields[at].Tag!=open)continue;
                int end=End(fields,at,close);
                result.Add(Phase(fields[(at+1)..end],result.Count==1?terminal:null,gateDungeons));
                at=end;
            }
            if(result.Count!=seconds.Length)throw new InvalidDataException($"CN100 Sirocco has the wrong phase count in {open}");
            return result.ToImmutable();
        }
    }

    private static SiroccoRaidPhase100 Phase(ImmutableArray<RaidField> fields,string? terminal,HashSet<int> gateDungeons)
    {
        if(fields.Single(field=>field.Tag=="[minimal dungeon clear count]").Values is not [{Type:0,Number:>0} minimum])
            throw new InvalidDataException("CN100 Sirocco has no authored phase reward qualification");
        int rewardStart=fields.IndexOf(fields.Single(field=>field.Tag=="[clear reward item]"));
        int rewardEnd=End(fields,rewardStart,"[/clear reward item]");
        var baseRewards=fields[(rewardStart+1)..rewardEnd].Where(field=>field.Tag=="[state reward]"&&
            field.Values[0].Text is "party_card" or "squad_item").Select(field=>field.Values switch
        {
            [{Type:6,Text:{} kind},{Type:0,Number:var tier},{Type:0,Number:>0} weight,
             {Type:0,Number:>0} template,{Type:0,Number:var style},{Type:0,Number:var option}]
                =>new RaidReward(kind,tier,weight.Number,template.Number,style){RawE=option},
            _=>throw new InvalidDataException("CN100 Sirocco clear reward row differs")
        }).ToImmutableArray();
        var dungeons=ImmutableArray.CreateBuilder<int>();
        var open=ImmutableArray.CreateBuilder<int>();
        var bossRooms=ImmutableArray.CreateBuilder<int>();
        var initialStates=ImmutableDictionary.CreateBuilder<int,RaidDungeonState>();
        var squadLimits=ImmutableDictionary.CreateBuilder<int,int>();
        ImmutableArray<int> required=[];
        bool terminalFires=false;
        for(int at=0;at<fields.Length;at++)
        {
            if(fields[at].Tag=="[dungeon info]")
            {
                int end=End(fields,at,"[/dungeon info]");
                var dungeon=fields[(at+1)..end];
                if(dungeon.Single(row=>row.Tag=="[index]").Values is not [{Type:0,Number:>0} id]||
                   !gateDungeons.Contains(id.Number)||dungeons.Contains(id.Number))
                    throw new InvalidDataException("CN100 Sirocco dungeon is repeated or outside the authored gate");
                dungeons.Add(id.Number);
                var state=dungeon.Single(row=>row.Tag=="[init state]").Values switch
                {
                    [{Type:6,Text:"open"}]=>RaidDungeonState.Open,
                    [{Type:6,Text:"close"}]=>RaidDungeonState.Close,
                    [{Type:6,Text:"hide"}]=>RaidDungeonState.Hide,
                    _=>throw new InvalidDataException("Sirocco dungeon has an unsupported initial state")
                };
                initialStates.Add(id.Number,state);
                if(dungeon.Single(row=>row.Tag=="[party max]").Values is not [{Type:0,Number:>0} limit])
                    throw new InvalidDataException("Sirocco dungeon has no authored squad limit");
                squadLimits.Add(id.Number,limit.Number);
                if(state==RaidDungeonState.Open)open.Add(id.Number);
                if(dungeon.Any(row=>row.Tag=="[type]"&&row.Values is [{Type:6,Text:"true coffin of consciousness"}]))
                    bossRooms.Add(id.Number);
                at=end;
            }
            else if(fields[at].Tag=="[trigger]")
            {
                int stop=End(fields,at,"[/trigger]");
                if(stop+1>=fields.Length||fields[stop+1].Tag!="[behavior]")throw new InvalidDataException("Sirocco trigger is missing its behavior");
                int end=End(fields,stop+1,"[/behavior]");
                var trigger=fields[(at+1)..stop];
                bool clear=fields[(stop+2)..end].Any(row=>row.Tag=="[clear phase]"&&row.Values.IsEmpty);
                at=end;
                if(!clear)continue;
                if(terminal is not null)
                {
                    if(trigger.Length>=4&&trigger[0].Tag=="[on change symbol]"&&trigger[1].Tag==terminal&&
                       trigger[2].Tag=="[if]"&&trigger[3].Tag==terminal)
                        terminalFires|=terminal=="[siroco die]"?
                            trigger.Length==4&&trigger[3].Values is [{Type:0,Number:1}]:
                            trigger.Length==5&&trigger[3].Values.IsEmpty&&trigger[4] is {Tag:"[<=]",Values:[{Type:0,Number:0}]};
                    continue;
                }
                var checkedDungeons=trigger.Where(row=>row.Tag=="[check dungeon state]"&&
                    row.Values is [{Type:0,Number:>0},{Type:6,Text:"clear"}]).Select(row=>row.Values[0].Number).Order().ToImmutableArray();
                if(trigger.IsEmpty||trigger[0] is not {Tag:"[on change dungeon state]",Values:[{Type:0,Number:>0} changed]}||
                   !checkedDungeons.Contains(changed.Number)||(!required.IsEmpty&&!required.SequenceEqual(checkedDungeons)))
                    throw new InvalidDataException("CN100 Sirocco phase clear rules disagree");
                required=checkedDungeons;
            }
        }
        if(dungeons.Count==0||open.Count==0||required.Any(id=>!dungeons.Contains(id))||
           (terminal is null?required.IsEmpty:!terminalFires||bossRooms.Count!=3))
            throw new InvalidDataException("CN100 Sirocco phase lacks its original entry or completion targets");
        return new(dungeons.ToImmutable(),open.ToImmutable(),required,bossRooms.ToImmutable(),terminal,minimum.Number)
            {InitialStates=initialStates.ToImmutable(),SquadLimits=squadLimits.ToImmutable(),BaseClearRewards=baseRewards};
    }

    private static int End(ImmutableArray<RaidField> fields,int start,string close)
    {
        for(int at=start+1;at<fields.Length;at++)if(fields[at].Tag==close)return at;
        throw new InvalidDataException("Unclosed Sirocco resource block "+fields[start].Tag);
    }
}

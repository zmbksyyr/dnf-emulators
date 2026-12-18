using System.Collections.Immutable;
using static Dnf100.Multiplayer.Raids.SiroccoOpeningGates100;

namespace Dnf100.Multiplayer.Raids;

internal enum SiroccoHardEvent100 { Initialize, Enter, LoadMap, Retreat, Clear, DungeonState, Symbol, Timer }
internal enum SiroccoHardCondition100 { Equal, AtLeast, AtMost, DungeonState, OccupiedDoors }
internal enum SiroccoHardAction100
{
    Set, Add, Subtract, SubtractSymbol, SetState, SetTimer, ResetTimer, ReserveState,
    Eject, EjectWithoutPenalty, AssignForms, RotateForms, ClearPhase
}

internal readonly record struct SiroccoHardCue100(SiroccoHardEvent100 Event,int Key=0,int Owner=0);
internal readonly record struct SiroccoHardTest100(SiroccoHardCondition100 Condition,int Key,int Value);
internal readonly record struct SiroccoHardEffect100(SiroccoHardAction100 Action,int Key=0,int Value=0,int Duration=0);
internal sealed record SiroccoHardRule100(ImmutableArray<SiroccoHardTest100> Conditions,ImmutableArray<SiroccoHardEffect100> Effects);
internal sealed record SiroccoHardPhaseRules100(SiroccoRaidPhase100 Source,
    ImmutableDictionary<SiroccoHardCue100,ImmutableArray<SiroccoHardRule100>> Rules,
    ImmutableHashSet<int> Doors,ImmutableDictionary<int,ImmutableHashSet<int>> Maps,
    uint Floor,uint KickOut,uint Initializer);

internal static class SiroccoHardRules100
{
    internal static ImmutableArray<SiroccoHardPhaseRules100> Read(IReadOnlyList<RaidResourceToken> script,
        IReadOnlyList<RaidResourceToken> declarations,ImmutableArray<SiroccoRaidPhase100> phases,
        IReadOnlyDictionary<(int Dungeon,int Maze),NativeRaidLayout> layouts)
    {
        var names=LateRaidInitialSymbols100.ReadNames(declarations).ToDictionary(row=>row.Key,row=>checked((int)row.Value));
        var fields=RaidScriptParser.Fields(script,RaidResourceTokens.Resolver(script),
            (code,index,detail)=>throw new InvalidDataException($"Invalid Sirocco hard rule {code} at {index} ({detail})"));
        var starts=fields.Select((row,index)=>(row,index)).Where(row=>row.row.Tag=="[raid phase of hardmode]").Select(row=>row.index).ToArray();
        if(starts.Length!=2||phases.Length!=2)throw new InvalidDataException("Sirocco hard must have both authored phases");
        return starts.Select((offset,index)=>ReadPhase(offset,index)).ToImmutableArray();

        SiroccoHardPhaseRules100 ReadPhase(int offset,int index)
        {
            var phase=phases[index];
            var rows=fields.Skip(offset+1).TakeWhile(row=>row.Tag!="[/raid phase of hardmode]").ToImmutableArray();
            var maps=phase.Dungeons.ToImmutableDictionary(dungeon=>dungeon,dungeon=>layouts
                .Where(row=>row.Key.Dungeon==dungeon).SelectMany(row=>row.Value.Rooms.Select(room=>room.Map)
                    .Concat(row.Value.RandomBoss?.Placements.SelectMany(placement=>placement.BossMaps)??[])).ToImmutableHashSet());
            if(maps.Values.Any(list=>list.IsEmpty))throw new InvalidDataException("Sirocco hard dungeon lacks compiled maps");
            var doors=ReadDoors(rows,phase.Dungeons);
            var rules=new List<(SiroccoHardCue100 Cue,SiroccoHardRule100 Rule)>();
            foreach(var (trigger,effect) in ReadRules(rows))
            {
                if(trigger.IsEmpty||effect.IsEmpty)throw new InvalidDataException("Sirocco hard rule must declare a trigger and behavior");
                var cue=ReadCue(trigger,out int at);
                var conditions=ImmutableArray.CreateBuilder<SiroccoHardTest100>();
                while(at<trigger.Length)conditions.Add(ReadCondition(trigger,ref at));
                var actions=ImmutableArray.CreateBuilder<SiroccoHardEffect100>();
                for(at=0;at<effect.Length;)actions.Add(ReadEffect(effect,ref at));
                foreach(var reserved in actions.Where(action=>action.Action==SiroccoHardAction100.ReserveState))
                    if(!actions.Contains(new(SiroccoHardAction100.SetTimer,2,reserved.Key,reserved.Duration)))
                        throw new InvalidDataException("Sirocco hard reserved state lacks its authored timer");
                rules.Add((cue,new(conditions.ToImmutable(),actions.ToImmutable())));
            }
            uint initializer=(uint)names[index==0?"[1phase init]":"[2phase init]"];
            if(rules.Count(row=>row.Cue.Event==SiroccoHardEvent100.Initialize)!=1||
               !rules.Any(row=>row.Rule.Effects.Any(action=>action.Action==SiroccoHardAction100.ClearPhase)))
                throw new InvalidDataException("Sirocco hard phase lacks its authored initial or terminal rule");
            return new(phase,rules.GroupBy(row=>row.Cue).ToImmutableDictionary(group=>group.Key,
                group=>group.Select(row=>row.Rule).ToImmutableArray()),doors,maps,
                (uint)names["[floor]"],(uint)names["[kick out character]"],initializer);

            int Dungeon(int dungeon)=>maps.ContainsKey(dungeon)?dungeon:throw new InvalidDataException($"Sirocco hard references dungeon {dungeon} outside its phase");
            int Map(int map)=>maps.Values.Any(list=>list.Contains(map))?map:throw new InvalidDataException($"Sirocco hard references map {map} outside its phase");
            int Symbol(RaidField field)=>names.TryGetValue(field.Tag,out int key)?key:throw Unsupported(field);

            SiroccoHardCue100 ReadCue(ImmutableArray<RaidField> range,out int at)
            {
                var first=range[0];at=1;
                switch(first.Tag)
                {
                    case "[if]":
                        at=0;return new(SiroccoHardEvent100.Initialize);
                    case "[on enter dungeon]": return new(SiroccoHardEvent100.Enter,Dungeon(Positive(first)));
                    case "[on enter map]": return new(SiroccoHardEvent100.LoadMap,Map(Positive(first)));
                    case "[on giveup dungeon]": return new(SiroccoHardEvent100.Retreat,Dungeon(Positive(first)));
                    case "[on clear dungeon]": return new(SiroccoHardEvent100.Clear,Dungeon(Positive(first)));
                    case "[on change dungeon state]": return new(SiroccoHardEvent100.DungeonState,Dungeon(Positive(first)));
                    case "[on change symbol]" when first.Values.IsEmpty&&range.Length>1&&range[1].Values.IsEmpty:
                        at=2;return new(SiroccoHardEvent100.Symbol,Symbol(range[1]));
                    case "[check timer end]":
                        var timer=ReadTimer(first,false);return new(SiroccoHardEvent100.Timer,timer.Kind,timer.Owner);
                    default:throw Unsupported(first);
                }
            }

            SiroccoHardTest100 ReadCondition(ImmutableArray<RaidField> range,ref int at)
            {
                var clause=range[at++];
                if(clause is {Tag:"[check dungeon state]",Values:[{Type:0} dungeon,{Type:6,Text:{} state}]})
                    return new(SiroccoHardCondition100.DungeonState,Dungeon(dungeon.Number),(int)State(state));
                if(clause is {Tag:"[check dungeon type incount]",Values:[{Type:6,Text:"gate of rule"},{Type:0,Number:>=0} count]}&&!doors.IsEmpty)
                    return new(SiroccoHardCondition100.OccupiedDoors,0,count.Number);
                if(clause.Tag!="[if]"||!clause.Values.IsEmpty||at>=range.Length)throw Unsupported(clause);
                var subject=range[at++];
                int key=Symbol(subject);
                if(subject.Values is [{Type:0,Number:>=0} equals])return new(SiroccoHardCondition100.Equal,key,equals.Number);
                if(!subject.Values.IsEmpty||at>=range.Length)throw Unsupported(subject);
                var comparator=range[at++];
                return new(comparator.Tag switch
                {
                    "[>=]"=>SiroccoHardCondition100.AtLeast,
                    "[<=]"=>SiroccoHardCondition100.AtMost,
                    _=>throw Unsupported(comparator)
                },key,Nonnegative(comparator));
            }

            SiroccoHardEffect100 ReadEffect(ImmutableArray<RaidField> range,ref int at)
            {
                var clause=range[at++];
                switch(clause)
                {
                    case {Tag:"[set]",Values.IsEmpty:true} when at<range.Length:
                        var subject=range[at++];
                        int key=Symbol(subject);
                        if(subject.Values is [{Type:0,Number:>=0} value])return new(SiroccoHardAction100.Set,key,value.Number);
                        if(!subject.Values.IsEmpty||at>=range.Length)throw Unsupported(subject);
                        var arithmetic=range[at++];
                        return new(arithmetic.Tag switch
                        {
                            "[+]"=>SiroccoHardAction100.Add,
                            "[-]"=>SiroccoHardAction100.Subtract,
                            _=>throw Unsupported(arithmetic)
                        },key,Positive(arithmetic));
                    case {Tag:"[sub]",Values.IsEmpty:true} when at+1<range.Length&&range[at].Values.IsEmpty&&range[at+1].Values.IsEmpty:
                        return new(SiroccoHardAction100.SubtractSymbol,Symbol(range[at++]),Symbol(range[at++]));
                    case {Tag:"[set dungeon state]",Values:[{Type:0} dungeon,{Type:6,Text:{} state}]}:
                        return new(SiroccoHardAction100.SetState,Dungeon(dungeon.Number),(int)State(state));
                    case {Tag:"[reserve dungeon state]",Values:[{Type:0} dungeon,{Type:6,Text:{} state},{Type:0,Number:>0} seconds]}:
                        return new(SiroccoHardAction100.ReserveState,Dungeon(dungeon.Number),(int)State(state),seconds.Number);
                    case {Tag:"[set timer]"}:
                        var timer=ReadTimer(clause,true);return new(SiroccoHardAction100.SetTimer,timer.Kind,timer.Owner,timer.Duration);
                    case {Tag:"[reset timer]"}:
                        var reset=ReadTimer(clause,false);return new(SiroccoHardAction100.ResetTimer,reset.Kind,reset.Owner);
                    case {Tag:"[kick out dungeon]"}:return new(SiroccoHardAction100.Eject,Dungeon(Positive(clause)));
                    case {Tag:"[kick out dungeon no penalty]"}:return new(SiroccoHardAction100.EjectWithoutPenalty,Dungeon(Positive(clause)));
                    case {Tag:"[set boss type]",Values.IsEmpty:true}:return new(SiroccoHardAction100.AssignForms);
                    case {Tag:"[change boss type]",Values.IsEmpty:true}:return new(SiroccoHardAction100.RotateForms);
                    case {Tag:"[clear phase]",Values.IsEmpty:true}:return new(SiroccoHardAction100.ClearPhase);
                    default:throw Unsupported(clause);
                }
            }

            (int Kind,int Owner,int Duration) ReadTimer(RaidField field,bool hasDuration)
            {
                if(field.Values.Length!=(hasDuration?3:2)||field.Values.Any(value=>value.Type!=0||value.Number<=0)||
                   field.Values[0].Number>byte.MaxValue)throw Unsupported(field);
                int kind=field.Values[0].Number,owner=field.Values[1].Number;
                if((kind,owner) is not ((7,88888) or (7 or 13 or 14,99999)))_=Dungeon(owner);
                return (kind,owner,hasDuration?field.Values[2].Number:0);
            }
        }
    }

    private static ImmutableHashSet<int> ReadDoors(ImmutableArray<RaidField> fields,ImmutableArray<int> dungeons)
    {
        var doors=ImmutableHashSet.CreateBuilder<int>();
        for(int at=0;at<fields.Length;at++)
        {
            if(fields[at].Tag!="[dungeon info]")continue;
            var block=fields.Skip(at+1).TakeWhile(row=>row.Tag!="[/dungeon info]").ToArray();
            if(block.Any(row=>row is {Tag:"[type]",Values:[{Type:6,Text:"gate of rule"}]}))
                doors.Add(Positive(block.Single(row=>row.Tag=="[index]")));
        }
        if(doors.Any(dungeon=>!dungeons.Contains(dungeon)))throw new InvalidDataException("Sirocco hard gate is outside its phase");
        return doors.ToImmutable();
    }

    private static int Positive(RaidField field)=>Nonnegative(field)>0?field.Values[0].Number:throw Unsupported(field);
    private static int Nonnegative(RaidField field)=>field.Values is [{Type:0,Number:>=0} value]?value.Number:throw Unsupported(field);

    private static RaidDungeonState State(string name)=>name switch
    {
        "open"=>RaidDungeonState.Open,"close"=>RaidDungeonState.Close,"hide"=>RaidDungeonState.Hide,"clear"=>RaidDungeonState.Clear,
        _=>throw new InvalidDataException($"Invalid Sirocco hard dungeon state {name}")
    };

    private static InvalidDataException Unsupported(RaidField field)=>new($"Unsupported Sirocco hard rule {field.Tag} at token {field.TokenIndex}");
}

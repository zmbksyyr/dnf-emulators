using System.Collections.Immutable;
using PvfLib;
using static Dnf100.Multiplayer.Raids.SiroccoOpeningGates100;

namespace Dnf100.Multiplayer.Raids;

internal sealed record SiroccoHardCombatPlan100(ImmutableArray<SiroccoHardPhaseRules100> Phases,
    SiroccoGatePlan100 GateOrder,ImmutableArray<SiroccoFinalCoffin100> Coffins,
    ImmutableArray<SiroccoFinalForm100> Forms,uint Controller,uint OriginType,uint MatchingType,uint Health,uint MaximumHealth,
    LateRaidTimer100 ResonanceTimer)
{
    internal ImmutableArray<SiroccoOpeningGate100> Gates=>GateOrder.Doors;
    internal static SiroccoHardCombatPlan100 Read(IReadOnlyList<RaidResourceToken> script,IReadOnlyList<RaidResourceToken> declarations,
        ImmutableArray<SiroccoRaidPhase100> phases,IReadOnlyDictionary<(int Dungeon,int Maze),NativeRaidLayout> layouts,
        Cn20210930WorldResourceReader world,Func<string,IReadOnlyList<RaidResourceToken>> readAction)
    {
        var rules=SiroccoHardRules100.Read(script,declarations,phases,layouts);
        var names=LateRaidInitialSymbols100.ReadNames(declarations);
        var fields=RaidScriptParser.Fields(script,RaidResourceTokens.Resolver(script),
            (code,index,detail)=>throw new InvalidDataException($"Invalid Sirocco hard combat data {code} at {index} ({detail})"));
        var damage=SiroccoFinalPlan100.ReadDamageSources(fields,names);
        var gates=phases[0].InitiallyOpen.Select((dungeon,index)=>ReadGate(dungeon,index+1)).ToImmutableArray();
        var controllers=new HashSet<uint>();
        var coffins=phases[1].SharedBossDungeons.Select((dungeon,index)=>ReadCoffin(dungeon,index+1)).ToImmutableArray();
        if(gates.Length!=4||coffins.Length!=3||controllers.ToArray() is not [var controller])
            throw new InvalidDataException("Sirocco hard requires four guardians and three coffins with one original controller");
        var summons=Action(controller,"[proc action]");
        var forms=SiroccoFinalPlan100.ReadForms(summons,coffins,world,names["[siroco groggy]"],hard:true);
        uint health=names["[siroco hp]"];
        var init=rules[1].Rules[new(SiroccoHardEvent100.Initialize)].Single().Effects;
        int maximum=init.Single(row=>row.Action==SiroccoHardAction100.Set&&row.Key==health).Value;
        var first=rules[0];
        var enterTimers=gates.SelectMany(gate=>first.Rules[new(SiroccoHardEvent100.Enter,gate.Dungeon)])
            .SelectMany(rule=>rule.Effects).Where(row=>row.Action==SiroccoHardAction100.SetTimer).Distinct().ToArray();
        var advanceTimers=gates.SelectMany(gate=>first.Rules[new(SiroccoHardEvent100.Symbol,(int)gate.DefeatedSymbol)])
            .SelectMany(rule=>rule.Effects).Where(row=>row.Action==SiroccoHardAction100.SetTimer).Distinct().ToArray();
        if(enterTimers is not [var entry]||advanceTimers is not [var advance])
            throw new InvalidDataException("Sirocco hard guardians do not share their two original clocks");
        var floor=first.Rules[new(SiroccoHardEvent100.Symbol,(int)first.Floor)].Single(rule=>
            rule.Conditions.Contains(new(SiroccoHardCondition100.Equal,(int)first.Floor,1)));
        var board=floor.Effects.Where(row=>row.Action==SiroccoHardAction100.SetState)
            .Select(row=>(row.Key,(RaidDungeonState)row.Value)).ToImmutableArray();
        var gateOrder=new SiroccoGatePlan100(gates,entry.Duration,advance.Duration,first.Floor,names["[revival boss monster]"],
            names["[floor fail]"],names["[gate of rule enter]"],board,Timer(entry),Timer(advance));
        uint matching=names["[matching siroco type]"];
        var resonance=rules[1].Rules.Where(pair=>pair.Key.Event==SiroccoHardEvent100.Clear).SelectMany(pair=>pair.Value)
            .Single(rule=>rule.Conditions.Contains(new(SiroccoHardCondition100.Equal,(int)matching,1)));
        var resonanceClock=Timer(resonance.Effects.Single(row=>row.Action==SiroccoHardAction100.SetTimer));
        return new(rules,gateOrder,coffins,forms,controller,names["[origin type]"],matching,health,checked((uint)maximum),resonanceClock);

        static LateRaidTimer100 Timer(SiroccoHardEffect100 row)=>new(checked((byte)row.Key),(uint)row.Value,row.Duration);

        SiroccoOpeningGate100 ReadGate(int dungeon,int order)
        {
            var room=layouts[(dungeon,0)].Rooms.Single(map=>map.Boss);
            var guardian=room.Actors.Single(actor=>actor.CountsForClear&&!actor.Attached);
            uint rank=names[$"[gate{order} object]"];
            VerifyRankAction(Action(guardian.Template,"[etc action]"),rank);
            return new(dungeon,room.Map,guardian.Template,rank,names[$"[gate{order} kill boss monster]"]);
        }

        SiroccoFinalCoffin100 ReadCoffin(int dungeon,int order)
        {
            var room=layouts[(dungeon,0)].Rooms.Single(map=>map.Boss);
            uint controller=room.Actors.Single(actor=>actor.Type==3&&actor.CountsForClear&&!actor.Attached).Template;
            uint flag=names[$"[truecoffin{order} enter boss map]"],damageSymbol=names[$"[truecoffin{order} damage]"];
            if(damage.GetValueOrDefault(dungeon)!=damageSymbol||
               !rules[1].Rules.TryGetValue(new(SiroccoHardEvent100.LoadMap,room.Map),out var load)||
               !load.Any(rule=>rule.Effects.Contains(new(SiroccoHardAction100.Set,(int)flag,1))))
                throw new InvalidDataException("Sirocco hard coffin does not own its actual boss map and shared damage operand");
            controllers.Add(controller);
            return new(dungeon,room.Map,names[$"[truecoffin{order} type]"],names[$"[truecoffin{order} enter]"],flag,damageSymbol);
        }

        IReadOnlyList<RaidResourceToken> Action(uint actor,string tag)
        {
            var monster=world.ReadMonster(checked((int)actor)).Document;
            var action=monster.Fields.Single(row=>row.Tag==tag&&row.Values is [{Type:6,Reference:not null},..]);
            string folder=monster.Source.Path[..(monster.Source.Path.LastIndexOf('/')+1)];
            return readAction(RaidResourceTokens.NormalizePath(folder+action.Values[0].Reference));
        }
    }
}

using System.Collections.Immutable;

namespace Dnf100.Multiplayer.Raids;

internal sealed class PreyFlightProjection100(ImmutableDictionary<string,uint> symbols)
{
    // CN100 registers N570 at 4ed1caf, with handler 4ea03a0.
    // The original CN100 Ozma start trace confirms the shared u8/u32/u32 rows.
    internal const ushort Opcode=570;

    internal static PreyFlightProjection100 Read(IReadOnlyList<RaidResourceToken> source)
    {
        var names=ImmutableDictionary.CreateBuilder<string,uint>(StringComparer.Ordinal);
        var ids=new HashSet<uint>();
        for(int i=0;i<source.Count;i+=2)
        {
            if(i+1>=source.Count||source[i] is not {Type:0,Value:>0} id||
               source[i+1] is not {Type:3,StringValue:{} name}||
               !ids.Add((uint)id.Value)||!names.TryAdd(RaidScriptParser.Tag(name),(uint)id.Value))
                throw new InvalidDataException("Invalid CN100 Prey symbol declaration");
        }
        var required=Enumerable.Range(1,20).SelectMany(i=>new[]{$"[area_{i}]",$"[area_{i}_dgn_type]"})
            .Concat(new[]{"[slenikon speed]","[slenikon from area]","[slenikon to area]","[slenikon arrival time]"});
        if(required.Any(name=>!names.ContainsKey(name)))throw new InvalidDataException("CN100 Prey navigation symbols are incomplete");
        return new(names.ToImmutable());
    }

    // Called for an activated phase; the start instant is owned by the raid,
    // and the recipient's existing native channel clock converts its deadline.
    internal byte[] Build(PreyRaidDefinition100 definition,PreyFlightPlan100 plan,int phase,
        DateTimeOffset phaseStarted,DateTimeOffset now,Func<DateTimeOffset,uint> clientSeconds)
    {
        if(phase<0||phase>=definition.Phases.Length||phase>=plan.Phases.Length||now<phaseStarted)
            throw new InvalidDataException("Cannot publish a Prey flight before phase activation");
        var route=plan.Phases[phase];
        var actual=plan.ArrivalAt(phase,phaseStarted,now,0);
        int next=route.Stops[(int)((actual?.Flight??0)%route.Stops.Length)];
        uint end=clientSeconds(actual?.Departure??phaseStarted.AddSeconds(route.FlightSeconds));
        var rows=new List<(uint Symbol,uint Value)>(44);
        Put("[slenikon speed]",(uint)route.FlightSeconds);
        Put("[slenikon from area]",(uint)(actual?.Stop??0));
        Put("[slenikon to area]",(uint)next);
        Put("[slenikon arrival time]",end);
        for(int slot=1;slot<=20;slot++)
        {
            int dungeon=route.Targets.GetValueOrDefault(300+slot);
            var target=definition.Phases[phase].Dungeons.SingleOrDefault(row=>row.Id==dungeon);
            if(dungeon!=0&&target is null)throw new InvalidDataException("Prey map points outside its current phase");
            Put($"[area_{slot}]",(uint)dungeon);
            Put($"[area_{slot}_dgn_type]",target is null?7u:target.Kind switch{
                "magic tower"=>1u,"garden"=>2u,"big garden"=>3u,"sanctuary"=>4u,"slenikon defence"=>5u,"boss"=>6u,_=>0u});
        }
        return FiendwarClient100Packets.Symbols(rows.OrderBy(row=>row.Symbol).ToArray());

        void Put(string name,uint value)=>rows.Add((symbols[name],value));
    }
}

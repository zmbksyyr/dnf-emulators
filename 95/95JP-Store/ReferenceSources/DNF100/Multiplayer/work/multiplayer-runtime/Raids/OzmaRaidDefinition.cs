using System.Collections.Immutable;
using PvfLib;

namespace Dnf100.Multiplayer.Raids;

internal sealed record OzmaRaidDungeon(int Id,RaidDungeonState InitialState,int SquadLimit,
    ImmutableArray<int> EntranceMaps,ImmutableArray<int> BossMaps,OzmaRaidRoomSource Route);
internal sealed record OzmaKhazanRules(int BossDungeon,int ReliefDungeon,int ReliefSeconds,int ReopenSeconds,int VerifiedGuardSeconds,int CampReturnSeconds,
    uint ShieldSymbol,uint GuardSymbol,uint HealthSymbol,uint DefeatedSymbol,uint PhaseSuccessSymbol)
{
    internal ImmutableArray<LateRaidTimer100> ReliefTimers {get;init;}=[];
}
internal sealed record OzmaChaosRoute100(int Approach,int Switch,int Main,uint Reserved,uint Entered,uint Completed,uint SwitchHealth);
internal sealed record OzmaSanityStart100(int Current,int Maximum);
internal sealed record OzmaAreaBuff(int Dungeon,uint Symbol,LateRaidTimer100 Reopen,LateRaidTimer100 Expires,
    int SanityMaximum,uint MaximumSymbol,uint ExpandedSymbol,int HealInterval,int HealAmount);
internal sealed record OzmaThroneRoom100(int Dungeon,int BossMap,int BossTemplate,uint Entered,uint Damage,int CoreTemplate);
internal sealed record OzmaThroneHealth100(uint Maximum,uint Boss,uint Pattern,uint PatternMaximum,
    uint RecoveryState,LateRaidTimer100 Recovery,uint RecoveryAmount,int AstarosDungeon,int AstarosBossMap,
    uint AstarosAt,uint ProtectionAt,uint Form,uint Protection,uint Defeated,uint KillDungeon);
internal sealed record OzmaThronePlan100(ImmutableArray<OzmaThroneRoom100> Rooms,uint PartyCount,uint Started,uint EntranceSymbol,
    int ArmisDungeon,int ArmisBossMap,uint ArmisBuff,LateRaidTimer100 ArmisReopen,LateRaidTimer100 ArmisExpires,
    OzmaThroneHealth100 Health);
internal sealed record OzmaRaidPhase(int Seconds,int MinimumClears,
    ImmutableArray<OzmaRaidDungeon> Dungeons,ImmutableArray<int> CompletionDungeons,
    ImmutableDictionary<int,ImmutableArray<int>> ClearPrerequisites,int? RouteResetStackCount)
{
    internal ImmutableDictionary<int,ImmutableArray<int>> OpenAfterClears {get;init;}=ImmutableDictionary<int,ImmutableArray<int>>.Empty;
    internal ImmutableArray<RaidReward> Rewards {get;init;}=[];
}
internal sealed record OzmaRaidDefinition(int WorldMap,int StartMinimum,int Capacity,int MaxSquads,
    RaidWaitingRoom Camp,RaidCost Fee,int StartDelay,ImmutableArray<OzmaRaidPhase> Phases,ImmutableArray<OzmaRaidMap> RoomMaps,
    OzmaKhazanRules Khazan,int PhaseBreakSeconds,int FirstMovieSeconds,int FinalMovieSeconds,
    OzmaThronePlan100 Throne,uint ChaosSymbol,ImmutableArray<OzmaChaosRoute100> ChaosRoutes,OzmaSanityStart100 SanityStart)
{
    internal const string Script="contents/2021/ozma_raid/etc/ozma.etc";
    internal ImmutableDictionary<int,OzmaAreaBuff> AreaBuffs {get;init;}=ImmutableDictionary<int,OzmaAreaBuff>.Empty;
    internal int RejoinSeconds {get;init;}

    // ServerS5A9 separates raid selection from the ordinary world-map route.
    // Read the installed CN100 phase rules, then resolve those DGN references
    // using the same PVF reader as native gameplay. This does not grant entry.
    internal static OzmaRaidDefinition Read(IReadOnlyList<RaidResourceToken> tokens,IReadOnlyList<RaidResourceToken> symbolTokens,
        Cn20210930WorldResourceReader reader)
    {
        var fields=RaidScriptParser.Fields(tokens,RaidResourceTokens.Resolver(tokens),
            (code,index,detail)=>throw new InvalidDataException($"Invalid Ozma resource {code} at {index} ({detail})"));
        var ordinary=Blocks(fields,"[phase]","[/phase]");
        int declaredPhases=Numbers(Unique(fields,"[phase max]"),1)[0];
        if(ordinary.Length!=2||ordinary.Length!=declaredPhases)
            throw new InvalidDataException("The ordinary Ozma raid must declare two phases");
        var header=fields.TakeWhile(field=>field.Tag!="[phase]").ToImmutableArray();
        int minimum=Numbers(Unique(header,"[raid start minimum member]"),1)[0];
        int capacity=Numbers(Unique(header,"[raid member max]"),1)[0];
        int maxSquads=Numbers(Unique(header,"[raid party max]"),1)[0];
        int startDelay=Numbers(Unique(header,"[start delay time]"),1)[0];
        int[] seconds=Numbers(Unique(header,"[phase time over]"),ordinary.Length);
        int[] room=Numbers(Unique(header,"[waiting room]"),2);
        int[] fee=Numbers(Unique(header,"[entry cost]"),2);
        var town=reader.ReadTown(room[0]);
        var area=town.Areas.Single(a=>a.Id==room[1]);
        if(area.AreaType!="[dungeon gate]"||area.TypeArguments is not [>0]||minimum>capacity||capacity>maxSquads*4)
            throw new InvalidDataException("Ozma waiting area or squad counts differ from the original resource");
        int worldMap=area.TypeArguments[0];
        var mapDungeons=Cn20210930WorldResourceReader.ProjectWorldMapDungeons(reader.ReadWorldMapDocument(worldMap))
            .Where(d=>d.ExtraMap is null).Select(d=>d.DungeonId).ToHashSet();
        var declared=new HashSet<int>();
        var phases=ImmutableArray.CreateBuilder<OzmaRaidPhase>();
        var routes=new OzmaRaidRoomReader(reader);
        for(int phase=0;phase<ordinary.Length;phase++)
        {
            var block=ordinary[phase];
            var dungeons=ImmutableArray.CreateBuilder<OzmaRaidDungeon>();
            foreach(var declaration in Blocks(block,"[dungeon info]","[/dungeon info]"))
            {
                int id=Numbers(Unique(declaration,"[index]"),1)[0];
                int squadLimit=Numbers(Unique(declaration,"[party max]"),1)[0];
                RaidDungeonState initial=Unique(declaration,"[init state]").Values switch
                {
                    [{Type:6,Text:"open"}]=>RaidDungeonState.Open,
                    [{Type:6,Text:"close"}]=>RaidDungeonState.Close,
                    [{Type:6,Text:"hide"}]=>RaidDungeonState.Hide,
                    _=>throw new InvalidDataException("Unrecognized initial Ozma dungeon state")
                };
                if(!mapDungeons.Contains(id)||!declared.Add(id)||squadLimit>maxSquads)
                    throw new InvalidDataException("Ozma dungeon is repeated, unreachable, or has an invalid squad limit");
                var route=routes.Read(id,phase+1);
                var entrances=route.Mazes.SelectMany(maze=>maze.StartMaps).Distinct().Order().ToImmutableArray();
                var bosses=route.Mazes.SelectMany(maze=>maze.BossMaps).Distinct().Order().ToImmutableArray();
                dungeons.Add(new(id,initial,squadLimit,entrances,bosses,route));
            }
            var completion=CompletionDungeons(block,phase==ordinary.Length-1);
            if(completion.IsEmpty||completion.Any(id=>!dungeons.Any(d=>d.Id==id&&d.Route.Mazes.All(maze=>!maze.Hunt.IsEmpty))))
                throw new InvalidDataException("Ozma phase completion does not match its original boss map");
            var routeDungeons=dungeons.ToImmutable();
            var prerequisites=RequiredClears(block,routeDungeons,completion);
            phases.Add(new(seconds[phase],Numbers(Unique(block,"[minimal dungeon clear count]"),1)[0],routeDungeons,completion,
                prerequisites,phase==0?ReadRouteReset(block,prerequisites):null)
                {OpenAfterClears=ReadDirectOpenings(block,routeDungeons),Rewards=ReadRewards(block)});
        }
        var symbols=LateRaidInitialSymbols100.ReadNames(symbolTokens);
        var khazan=ReadKhazan(ordinary[0],phases[0],symbols);
        var throne=ReadThrone(ordinary[1],phases[1],symbols,reader);
        int[] movies=Numbers(Unique(header,"[movie end time]"),4);
        return new(worldMap,minimum,capacity,maxSquads,new(room[0],room[1]),new(fee[0],fee[1]),startDelay,phases.ToImmutable(),routes.Maps,
            khazan,Numbers(Unique(header,"[phase break time]"),1)[0],movies[0],movies[1],
            throne,symbols["[hardmode clear count]"],
            ReadChaosRoutes(ordinary[0],phases[0],symbols),ReadSanityStart(fields)){AreaBuffs=ReadAreaBuffs(ordinary[0],fields,symbols),
                RejoinSeconds=Numbers(Unique(header,"[disconn member wait time]"),1)[0]};
    }

    private static ImmutableDictionary<int,OzmaAreaBuff> ReadAreaBuffs(ImmutableArray<RaidField> first,
        ImmutableArray<RaidField> fields,Dictionary<string,uint> symbols)
    {
        var rules=Rules(first).ToArray();
        var gauge=Blocks(fields,"[sanity gauge]","[/sanity gauge]").Single();
        int[] heal=Numbers(Unique(gauge,"[sanity heal buff]"),3);
        var buffs=ImmutableDictionary.CreateBuilder<int,OzmaAreaBuff>();
        foreach(var dungeon in Blocks(first,"[dungeon info]","[/dungeon info]"))
        {
            if(!dungeon.Any(field=>field.Tag=="[type]"&&field.Values is [{Text:"area buff"}]))continue;
            int id=Numbers(Unique(dungeon,"[index]"),1)[0];
            var clear=rules.Single(rule=>ReadOptionalStateTarget(rule.Trigger,"[check dungeon state]","clear")==id).Effect;
            string buff=clear.Single(field=>symbols.ContainsKey(field.Tag)&&HasSignal(clear,"[set]",field.Tag,1)).Tag;
            var reserve=Unique(clear,"[reserve dungeon state]").Values;
            if(ReadStateTarget(clear,"[set dungeon state]","close")!=id||reserve is not [{Type:0} target,{Text:"open"},{Number:>0} delay]||target.Number!=id)
                throw new InvalidDataException($"Missing area buff cooldown for {id}");
            var timers=clear.Where(field=>field.Tag=="[set timer]").Select(field=>Numbers(field,3))
                .Select(row=>new LateRaidTimer100(checked((byte)row[0]),checked((uint)row[1]),row[2])).ToArray();
            var reopen=timers.Single(t=>t.Owner==id&&t.Seconds==delay.Number);
            var expires=timers.Single(t=>t.Owner==id&&rules.Any(r=>r.Trigger is [{Tag:"[check timer end]",Values:[var kind,var owner]}]&&
                kind.Number==t.Kind&&owner.Number==id&&HasSignal(r.Effect,"[set]",buff,0)));
            bool restores=rules.Any(r=>HasSignal(r.Trigger,"[on change symbol]",buff)&&HasSignal(r.Trigger,"[if]",buff,1)&&r.Effect.Any(e=>e.Tag=="[sanity gage recovery]"));
            int maximum=restores?Numbers(Unique(gauge,"[limit expand max]"),1)[0]:0;
            if(restores&&(heal[0]<=0||heal[1]<=0||heal[2]!=expires.Seconds||
               !rules.Any(r=>HasSignal(r.Trigger,"[on change symbol]",buff)&&HasSignal(r.Effect,"[set]","[sanity max]",maximum))))
                throw new InvalidDataException($"Inconsistent sanity recovery for {id}");
            buffs.Add(id,new(id,symbols[buff],reopen,expires,maximum,symbols["[sanity max]"],symbols["[sanity max buff]"],heal[0],heal[1]));
        }
        if(buffs.Count!=2)throw new InvalidDataException("Missing phase-one area buff dungeons");
        return buffs.ToImmutable();
    }

    private static OzmaSanityStart100 ReadSanityStart(ImmutableArray<RaidField> fields)
    {
        var sanity=Blocks(fields,"[sanity gauge]","[/sanity gauge]").Single();
        int current=Numbers(Unique(sanity,"[start]"),1)[0];
        int maximum=Numbers(Unique(sanity,"[start max]"),1)[0];
        if(current>maximum)throw new InvalidDataException("Ozma initial sanity exceeds its maximum");
        return new(current,maximum);
    }

    private static ImmutableArray<RaidReward> ReadRewards(ImmutableArray<RaidField> phase)
    {
        var blocks=Blocks(phase,"[clear reward item]","[/clear reward item]");
        if(blocks.Length!=1||blocks[0].IsEmpty)throw new InvalidDataException("Ozma has no authored phase reward block");
        return blocks[0].Select(row=>row switch
        {
            {Tag:"[state reward]",Values:[{Type:6,Text:{} kind},{Type:0,Number:var tier},{Type:0,Number:>0} weight,
             {Type:0,Number:var template},{Type:0,Number:>=0} style,{Type:0,Number:0}]} when template>0||
                kind=="trophy_shop"&&template==-1 =>new RaidReward(kind,tier,weight.Number,template,style.Number){RawE=0},
            _=>throw new InvalidDataException("CN100 Ozma clear reward row differs")
        }).ToImmutableArray();
    }

    private static ImmutableArray<OzmaChaosRoute100> ReadChaosRoutes(ImmutableArray<RaidField> first,OzmaRaidPhase phase,
        Dictionary<string,uint> symbols)
    {
        var rules=Rules(first).ToArray();
        var routeBlocks=Blocks(first,"[dungeon info]","[/dungeon info]");
        var switches=routeBlocks.Where(row=>row.Any(field=>field is {Tag:"[type]",Values:[{Type:6,Text:"hard switch"}]}))
            .Select(row=>Numbers(Unique(row,"[index]"),1)[0]).ToHashSet();
        var routes=ImmutableArray.CreateBuilder<OzmaChaosRoute100>();
        for(int area=1;area<=3;area++)
        {
            string reserved=$"[area{area} hardmode clear]",entered=$"[enter area{area} hardmode]",completed=$"[clear area{area} hardmode]";
            var start=rules.Where(rule=>HasSignal(rule.Effect,"[set]",reserved,1)&&HasSignal(rule.Effect,"[set]",entered,1)&&
                HasSignal(rule.Effect,"[set]","[hardmode clear count]")).ToArray();
            if(start.Length!=2)throw new InvalidDataException("Ozma chaos switch lacks its two authored entry cases");
            int source=Numbers(Unique(start[0].Trigger,"[on enter dungeon]"),1)[0];
            int main=StateTarget(start[0].Effect,"[set dungeon state]","hide");
            int approach=phase.ClearPrerequisites[main].Single();
            var switchRoute=phase.Dungeons.Single(row=>row.Id==source&&row.SquadLimit==1);
            var switchHealth=routeBlocks.Single(block=>Numbers(Unique(block,"[index]"),1)[0]==source)
                .SkipWhile(row=>row.Tag!="[hp info]").Skip(1).First();
            if(switchHealth is not {Tag:var hp,Values:[{Type:0,Number:1}]}||hp!=$"[{source} dgn hp]"||!switches.Remove(source)||
               switchRoute.Route.Mazes.Any(maze=>maze.Hunt.IsEmpty)||
               !start.All(rule=>Source(rule.Trigger,"[on enter dungeon]",source))||
               !rules.Any(rule=>Source(rule.Trigger,"[on enter dungeon]",approach)&&HasSignal(rule.Trigger,"[if]",reserved,0)&&
                    HasState(rule.Effect,"[set dungeon state]",source,"hide"))||
               !rules.Any(rule=>Source(rule.Trigger,"[on change dungeon state]",source)&&HasState(rule.Trigger,"[check dungeon state]",source,"clear")&&
                    HasSignal(rule.Effect,"[set]",entered,0)&&HasSignal(rule.Effect,"[set]",completed,1))||
               !rules.Any(rule=>Source(rule.Trigger,"[on giveup dungeon]",source)&&HasSignal(rule.Effect,"[set]",reserved,0)&&
                    HasSignal(rule.Effect,"[set]",entered,0))||
               !rules.Any(rule=>Source(rule.Trigger,"[on giveup dungeon]",main)&&HasSignal(rule.Trigger,"[if]",completed,1)&&
                    HasState(rule.Effect,"[set dungeon state]",source,"open")&&HasSignal(rule.Effect,"[set]",reserved,0)))
                throw new InvalidDataException("Ozma chaos switch entry, clear, or rollback differs from the authored route");
            routes.Add(new(approach,source,main,symbols[reserved],symbols[entered],symbols[completed],symbols[hp]));
        }
        if(switches.Count!=0)throw new InvalidDataException("An Ozma chaos route did not resolve to the authored area");
        return routes.ToImmutable();

        static int StateTarget(ImmutableArray<RaidField> rows,string tag,string state)=>
            rows.Single(row=>row.Tag==tag&&row.Values is [{Type:0},{Type:6} value]&&value.Text==state).Values[0].Number;
        static bool HasState(ImmutableArray<RaidField> rows,string tag,int dungeon,string state)=>
            rows.Any(row=>row.Tag==tag&&row.Values is [{Type:0} id,{Type:6} value]&&id.Number==dungeon&&value.Text==state);
        static bool Source(ImmutableArray<RaidField> rows,string tag,int dungeon)=>
            rows.Any(row=>row.Tag==tag&&row.Values is [{Type:0} id]&&id.Number==dungeon);
    }

    private static OzmaThronePlan100 ReadThrone(ImmutableArray<RaidField> second,OzmaRaidPhase phase,Dictionary<string,uint> symbols,
        Cn20210930WorldResourceReader reader)
    {
        const string count="[thronechaos in party count]",started="[thronechaos start]",buff="[armis buff]";
        var rules=Rules(second).ToArray();
        var start=rules.Single(rule=>rule.Trigger is [{Tag:"[on change symbol]"},{Tag:count},..]&&
            HasSignal(rule.Trigger,"[if]",count,1)&&HasSignal(rule.Trigger,"[if]",started,0)&&
            HasSignal(rule.Effect,"[set]",started,1)).Effect;
        int armis=ReadStateTarget(start,"[set dungeon state]","open");
        var support=phase.Dungeons.Single(row=>row.Id==armis&&row.InitialState==RaidDungeonState.Hide);
        var cleared=rules.Single(rule=>ReadOptionalStateTarget(rule.Trigger,"[check dungeon state]","clear")==armis&&
            HasSignal(rule.Effect,"[set]",buff,1)).Effect;
        if(ReadStateTarget(cleared,"[set dungeon state]","close")!=armis||
           cleared.Single(row=>row.Tag=="[reserve dungeon state]").Values is not
               [{Type:0} target,{Type:6,Text:"open"},{Type:0,Number:>0} delay]||target.Number!=armis)
            throw new InvalidDataException("Armis is missing its original restart rule");
        var timers=cleared.Where(row=>row.Tag=="[set timer]").Select(row=>Numbers(row,3))
            .Select(row=>new LateRaidTimer100(checked((byte)row[0]),checked((uint)row[1]),row[2])).ToArray();
        if(timers.Length!=2||timers.Any(timer=>timer.Owner!=armis)||timers.Select(timer=>timer.Kind).Distinct().Count()!=2)
            throw new InvalidDataException("Armis timers do not belong to their source dungeon");
        var reopen=timers.Single(timer=>timer.Seconds==delay.Number);
        var expires=timers.Single(timer=>rules.Any(rule=>rule.Trigger.Any(row=>row is {Tag:"[check timer end]",Values:[{Type:0} kind,{Type:0} id]}&&
            kind.Number==timer.Kind&&id.Number==armis)&&HasSignal(rule.Effect,"[set]",buff,0)));
        var seats=phase.CompletionDungeons.Select((dungeon,index)=>
        {
            var route=phase.Dungeons.Single(row=>row.Id==dungeon&&row.InitialState==RaidDungeonState.Open);
            int map=route.BossMaps.Single();
            string entered=$"[thronechaos{index+1} enter]";
            string damage=$"[thronechaos{index+1} damage]";
            var entry=rules.Single(rule=>Source(rule.Trigger,"[on enter map]",map)&&HasSignal(rule.Trigger,"[if]",entered,0)&&
                HasSignal(rule.Effect,"[set]",count)&&HasSignal(rule.Effect,"[set]",entered,1)).Effect;
            var leave=rules.Single(rule=>Source(rule.Trigger,"[on giveup dungeon]",dungeon)&&HasSignal(rule.Trigger,"[if]",entered,1)&&
                HasSignal(rule.Effect,"[set]",entered,0)).Effect;
            if(entry is not [{Tag:"[set]"},{Tag:count},{Tag:"[+]",Values:[{Type:0,Number:1}]},..]||
               leave is not [{Tag:"[set]"},{Tag:count},{Tag:"[-]",Values:[{Type:0,Number:1}]},..]||
               route.Route.Mazes.Single().Hunt is not [{Count:1} targetBoss])
                throw new InvalidDataException("Ozma throne entry and retreat must update the original party count");
            int group=HealthGroup(targetBoss.Template)??throw new InvalidDataException("Ozma has no shared health group");
            int core=reader.ReadMap(map).Monsters.Where(m=>!m.Dummy&&!m.PresenceExcluded&&m.MonsterId!=targetBoss.Template)
                .Select(m=>m.MonsterId).Distinct().Single(id=>HealthGroup(id)==group&&
                    reader.ReadMonster(id).Document.Fields.Any(field=>field.Tag=="[pseudo boss]"));
            return new OzmaThroneRoom100(dungeon,map,targetBoss.Template,symbols[entered],symbols[damage],core);
        }).ToImmutableArray();
        if(seats.Length!=3||expires==reopen||seats.Select(row=>row.Entered).Distinct().Count()!=3)
            throw new InvalidDataException("Ozma second phase lacks its original throne and support routes");
        return new(seats,symbols[count],symbols[started],symbols["[thronechaos enterable boss map]"],
            armis,support.BossMaps.Single(),symbols[buff],reopen,expires,ReadHealth());

        int? HealthGroup(int template)=>reader.ReadMonster(template).Document.Fields
            .FirstOrDefault(field=>field.Tag=="[hp share monster group]")?.Values is [{Type:0,Value:>0} value]?value.Value:null;

        OzmaThroneHealth100 ReadHealth()
        {
            const string boss="[ozma hp]",pattern="[ozma pattern hp]",patternMax="[ozma pattern max hp]";
            const string recovery="[ozma hp recovery state]",recoverTick="[ozma recovery hp]";
            const string form="[ozma 2phase]",protection="[ozma deathless buff]";
            const string defeated="[ozma die]",killDungeon="[kill dungeon]";
            string[] lanes=["[thronechaos1 damage]","[thronechaos2 damage]","[thronechaos3 damage]"];
            int maximum=Numbers(Unique(rules.Single(rule=>HasSignal(rule.Trigger,"[if]","[2phase init]",0)).Effect,boss),1)[0];
            var withdrawal=rules.Single(rule=>HasSignal(rule.Trigger,"[on change symbol]",count)&&
                HasSignal(rule.Trigger,"[if]",count,0)&&HasSignal(rule.Trigger,"[if]",started,1)).Effect;
            if(!lanes.All(lane=>rules.Any(rule=>HasSignal(rule.Trigger,"[on change symbol]",lane)&&
                       rule.Effect is [{Tag:"[sub max]"},{Tag:patternMax},{Tag:pattern},
                           {Tag:"[thronechaos1 damage]"},{Tag:"[thronechaos3 damage]"}])&&
                   Subtracts(withdrawal,boss,lane)&&Subtracts(withdrawal,patternMax,lane)&&HasSignal(withdrawal,"[set]",lane,0))||
               !HasSignal(withdrawal,"[set]",recovery,1)||!rules.Any(rule=>HasSignal(rule.Trigger,"[on change symbol]",boss)&&
                   rule.Trigger.Any(row=>row is {Tag:"[<=]",Values:[{Type:0,Number:0}]})&&HasSignal(rule.Effect,"[set]",boss,1)))
                throw new InvalidDataException("Ozma throne health does not match the authored lane and withdrawal rules");

            int[] timer=Numbers(Unique(withdrawal,"[set timer]"),3);
            var healing=rules.Single(rule=>HasSignal(rule.Trigger,"[on change symbol]",recoverTick)&&
                HasSignal(rule.Trigger,"[if]",recoverTick,1)).Effect;
            int amount=Numbers(healing.SkipWhile(row=>row.Tag!=boss).Skip(1).First(row=>row.Tag=="[+]"),1)[0];
            if(!rules.Any(rule=>HasSignal(rule.Trigger,"[on change symbol]",count)&&HasSignal(rule.Trigger,"[if]",count,1)&&
                   HasSignal(rule.Trigger,"[if]",started,1)&&HasSignal(rule.Effect,"[set]",recovery,0)&&
                   rule.Effect.Any(row=>row is {Tag:"[reset timer]",Values:[{Type:0} kind,{Type:0} owner]}&&
                       kind.Number==timer[0]&&owner.Number==timer[1]))||
               healing.Count(row=>row.Tag=="[+]"&&row.Values is [{Type:0} delta]&&delta.Number==amount)!=3)
                throw new InvalidDataException("Ozma recovery does not match the authored timer and shared health increments");

            var opens=rules.Single(rule=>HasSignal(rule.Trigger,"[on change symbol]",pattern)&&
                ReadOptionalStateTarget(rule.Trigger,"[check dungeon state]","hide") is not null);
            int astaros=ReadStateTarget(opens.Effect,"[set dungeon state]","open");
            var astarosRoute=phase.Dungeons.Single(row=>row.Id==astaros&&row.InitialState==RaidDungeonState.Hide);
            int threshold=Numbers(Unique(opens.Trigger,"[<=]"),1)[0];
            var shield=rules.Single(rule=>HasSignal(rule.Trigger,"[on change symbol]",pattern)&&HasSignal(rule.Effect,"[set]",protection,1));
            int shieldThreshold=Numbers(Unique(shield.Trigger,"[<=]"),1)[0];
            if(astaros==armis||shieldThreshold>=threshold||threshold>=maximum||
               !HasSignal(opens.Trigger,"[if]",form,0)||!HasSignal(shield.Trigger,"[if]",form,0)||
               ReadStateTarget(opens.Trigger,"[check dungeon state]","hide")!=astaros||
               !rules.Any(rule=>Source(rule.Trigger,"[on change dungeon state]",astaros)&&
                   ReadOptionalStateTarget(rule.Trigger,"[check dungeon state]","clear")==astaros&&
                   HasSignal(rule.Effect,"[set]",form,1)&&HasSignal(rule.Effect,"[set]",protection,0)))
                throw new InvalidDataException("Astaros does not match the authored opening and defeat rules");
            var victory=rules.Single(rule=>HasSignal(rule.Trigger,"[on change symbol]",defeated)&&
                HasSignal(rule.Trigger,"[if]",defeated,1)&&rule.Effect.Any(row=>row.Tag=="[clear phase]")).Effect;
            if(!seats.All(seat=>rules.Any(rule=>Source(rule.Trigger,"[on change dungeon state]",seat.Dungeon)&&
                    ReadOptionalStateTarget(rule.Trigger,"[check dungeon state]","clear")==seat.Dungeon&&
                    HasSignal(rule.Trigger,"[if]",defeated,0)&&HasSignal(rule.Effect,"[set]",defeated,1)&&
                    HasSignal(rule.Effect,"[set]",killDungeon,seat.Dungeon))&&Source(victory,"[kick out dungeon clear]",seat.Dungeon))||
               !Source(victory,"[kick out dungeon no penalty]",astaros)||!Source(victory,"[kick out dungeon no penalty]",armis))
                throw new InvalidDataException("Ozma final clear is not backed by the authored throne and support return rules");
            return new((uint)maximum,symbols[boss],symbols[pattern],symbols[patternMax],symbols[recovery],
                new(checked((byte)timer[0]),(uint)timer[1],timer[2]),(uint)amount,astaros,astarosRoute.BossMaps.Single(),
                (uint)threshold,(uint)shieldThreshold,symbols[form],symbols[protection],symbols[defeated],symbols[killDungeon]);
        }

        static bool Subtracts(ImmutableArray<RaidField> rows,string destination,string operand)=>
            Enumerable.Range(0,rows.Length-2).Any(i=>rows[i].Tag=="[sub]"&&rows[i+1].Tag==destination&&rows[i+2].Tag==operand);

        static bool Source(ImmutableArray<RaidField> rows,string tag,int id)=>
            rows.Any(row=>row.Tag==tag&&row.Values is [{Type:0} target]&&target.Number==id);
    }

    private static int ReadStateTarget(ImmutableArray<RaidField> rows,string tag,string state)=>
        ReadOptionalStateTarget(rows,tag,state)??throw new InvalidDataException("Ozma support state target is absent");
    private static int? ReadOptionalStateTarget(ImmutableArray<RaidField> rows,string tag,string state)=>
        rows.FirstOrDefault(row=>row.Tag==tag&&row.Values is [{Type:0},{Type:6} value]&&value.Text==state)?.Values[0].Number;

    private static OzmaKhazanRules ReadKhazan(ImmutableArray<RaidField> first,OzmaRaidPhase phase,Dictionary<string,uint> symbols)
    {
        const string shield="[khazan deathless buff]",guard="[khazan deathless server check]",hp="[khazan hp]",dead="[khazan die]";
        const string success="[1phase success]";
        var rules=Rules(first).ToArray();
        var relief=rules.Single(rule=>HasSignal(rule.Effect,"[set]",shield,0));
        int dungeon=Numbers(Unique(relief.Trigger,"[on change dungeon state]"),1)[0];
        int boss=phase.CompletionDungeons.Single();
        if(!HasSignal(relief.Effect,"[set]",guard,1)||!ChecksState(relief.Trigger,dungeon,"clear")||
           !SetsState(relief.Effect,dungeon,"close")||!phase.OpenAfterClears.ContainsKey(dungeon)||
           !phase.Dungeons.Single(row=>row.Id==dungeon).Route.Mazes.All(maze=>!maze.Hunt.IsEmpty)||
           !rules.Any(rule=>ChecksState(rule.Trigger,boss,"clear")&&HasSignal(rule.Effect,"[set]",success,1)&&
               rule.Effect.Any(row=>row.Tag=="[clear phase]"))||
           !rules.Any(rule=>HasSignal(rule.Trigger,"[if]",shield,0)&&HasSignal(rule.Effect,"[set]",dead,1)))
            throw new InvalidDataException("Ozma Khazan protection does not match the authored death and relief rules");
        int vulnerable=TimerFor(shield),verified=TimerFor(guard);
        if(Unique(relief.Effect,"[reserve dungeon state]").Values is not
            [{Type:0} source,{Type:6,Text:"open"},{Type:0,Number:>0} delay]||source.Number!=dungeon||
            vulnerable>=verified||verified>=delay.Number)
            throw new InvalidDataException("Ozma Khazan protection timers are inconsistent");
        var bossInfo=Blocks(first,"[dungeon info]","[/dungeon info]").Single(info=>Numbers(Unique(info,"[index]"),1)[0]==boss);
        return new(boss,dungeon,vulnerable,delay.Number,verified,Numbers(Unique(bossInfo,"[return village time]"),1)[0],
            symbols[shield],symbols[guard],symbols[hp],symbols[dead],symbols[success]){
                ReliefTimers=relief.Effect.Where(row=>row.Tag=="[set timer]").Select(row=>Numbers(row,3))
                    .Select(time=>new LateRaidTimer100(checked((byte)time[0]),checked((uint)time[1]),time[2])).ToImmutableArray()};

        int TimerFor(string symbol)
        {
            int[] timer=Numbers(Unique(rules.Single(rule=>rule.Trigger.Length==1&&rule.Trigger[0].Tag=="[check timer end]"&&
                rule.Trigger[0].Values is [{Type:0},{Type:0} owner]&&owner.Number==dungeon&&HasSignal(rule.Effect,"[set]",symbol,1)).Trigger,
                "[check timer end]"),2);
            return Numbers(relief.Effect.Single(row=>row.Tag=="[set timer]"&&row.Values is [{Type:0} kind,{Type:0} owner,{Type:0}]&&
                kind.Number==timer[0]&&owner.Number==dungeon),3)[2];
        }

        static bool ChecksState(ImmutableArray<RaidField> rows,int id,string state)=>rows.Any(row=>row.Tag=="[check dungeon state]"&&
            row.Values is [{Type:0} dungeon,{Type:6} value]&&dungeon.Number==id&&value.Text==state);
        static bool SetsState(ImmutableArray<RaidField> rows,int id,string state)=>rows.Any(row=>row.Tag=="[set dungeon state]"&&
            row.Values is [{Type:0} dungeon,{Type:6} value]&&dungeon.Number==id&&value.Text==state);
    }

    private static ImmutableDictionary<int,ImmutableArray<int>> ReadDirectOpenings(ImmutableArray<RaidField> phase,
        ImmutableArray<OzmaRaidDungeon> dungeons)
    {
        var declared=dungeons.Select(dungeon=>dungeon.Id).ToHashSet();
        var openings=ImmutableDictionary.CreateBuilder<int,ImmutableArray<int>>();
        foreach(var (trigger,effect) in Rules(phase))
        {
            if(trigger.Length<2||trigger[0] is not {Tag:"[on change dungeon state]",Values:[{Type:0} source]}||
               trigger.Skip(1).Any(row=>row is not {Tag:"[check dungeon state]",Values:[{Type:0},{Type:6,Text:"clear"}]}))continue;
            var required=trigger.Skip(1).Select(row=>row.Values[0].Number).Distinct().Order().ToImmutableArray();
            if(!required.Contains(source.Number)||required.Any(dungeon=>!declared.Contains(dungeon)))continue;
            foreach(var row in effect)
            {
                if(row is not {Tag:"[set dungeon state]",Values:[{Type:0} destination,{Type:6,Text:"open"}]}||
                   !declared.Contains(destination.Number))continue;
                if(openings.TryGetValue(destination.Number,out var existing)&&!existing.SequenceEqual(required))
                    throw new InvalidDataException("Ozma direct route has conflicting authored clear gates");
                openings[destination.Number]=required;
            }
        }
        return openings.ToImmutable();
    }

    private static int ReadRouteReset(ImmutableArray<RaidField> phase,ImmutableDictionary<int,ImmutableArray<int>> prerequisites)
    {
        const string stack="[special dungeon stack count]";
        var resets=Rules(phase).Where(rule=>HasSignal(rule.Trigger,"[on change symbol]",stack)&&
            HasSignal(rule.Effect,"[set]",stack,0)&&HasSignal(rule.Effect,"[set]","[kick out character]",1)).ToArray();
        if(resets is not [var reset])throw new InvalidDataException("Ozma route reset has no unique authored behavior");
        int threshold=Enumerable.Range(1,reset.Trigger.Length-1)
            .Where(i=>reset.Trigger[i-1].Tag=="[if]"&&reset.Trigger[i].Tag==stack)
            .Select(i=>Numbers(reset.Trigger[i],1)[0]).Single();
        foreach(var (dungeon,required) in prerequisites)
        {
            string state=required.IsEmpty?"open":"hide";
            if(!reset.Effect.Any(row=>row.Tag=="[set dungeon state]"&&
               row.Values is [{Type:0} id,{Type:6} value]&&id.Number==dungeon&&value.Text==state))
                throw new InvalidDataException("Ozma route reset does not restore its authored entry gates");
        }
        return threshold;
    }

    // The raid engine still owns live symbols, timers and visibility changes.
    // Here we extract the clear checks common to every scripted opening of a required dungeon.
    private static ImmutableDictionary<int,ImmutableArray<int>> RequiredClears(ImmutableArray<RaidField> phase,
        ImmutableArray<OzmaRaidDungeon> dungeons,ImmutableArray<int> completion)
    {
        var openings=new Dictionary<int,List<ImmutableArray<int>>>();
        foreach(var (trigger,effect) in Rules(phase))
        {
            var checks=trigger.Where(row=>row.Tag=="[check dungeon state]"&&row.Values is [{Type:0},{Type:6,Text:"clear"}])
                .Select(row=>row.Values[0].Number).Distinct().Order().ToImmutableArray();
            foreach(var row in effect.Where(row=>row.Tag=="[set dungeon state]"&&row.Values is [{Type:0},{Type:6,Text:"open"}]))
            {
                int dungeon=row.Values[0].Number;
                if(!openings.TryGetValue(dungeon,out var gates))openings.Add(dungeon,gates=[]);
                gates.Add(checks);
            }
        }
        var required=ImmutableDictionary.CreateBuilder<int,ImmutableArray<int>>();
        var pending=new HashSet<int>();
        foreach(int dungeon in completion)Visit(dungeon);
        return required.ToImmutable();

        void Visit(int dungeon)
        {
            if(required.ContainsKey(dungeon))return;
            if(!pending.Add(dungeon))throw new InvalidDataException("Cyclic Ozma completion route");
            var declaration=dungeons.SingleOrDefault(d=>d.Id==dungeon);
            if(declaration is null||declaration.Route.Mazes.Any(maze=>maze.Hunt.IsEmpty))
                throw new InvalidDataException("Ozma required clear has no original boss target");
            ImmutableArray<int> prerequisites=[];
            if(declaration.InitialState!=RaidDungeonState.Open)
            {
                if(!openings.TryGetValue(dungeon,out var alternatives)||alternatives[0].IsEmpty||
                   alternatives.Any(gate=>!gate.SequenceEqual(alternatives[0])))
                    throw new InvalidDataException("Ozma required clear has ambiguous opening rules");
                prerequisites=alternatives[0];
                foreach(int prerequisite in prerequisites)Visit(prerequisite);
            }
            pending.Remove(dungeon);
            required.Add(dungeon,prerequisites);
        }
    }

    private static ImmutableArray<int> CompletionDungeons(ImmutableArray<RaidField> phase,bool last)
    {
        bool defeatClearsPhase=false;
        var sources=ImmutableArray.CreateBuilder<int>();
        foreach(var (trigger,effect) in Rules(phase))
        {
            bool clears=effect.Any(row=>row.Tag=="[clear phase]"&&row.Values.IsEmpty);
            if(clears&&HasSignal(trigger,"[on change symbol]","[ozma die]")&&HasSignal(trigger,"[if]","[ozma die]",1))
                defeatClearsPhase=true;
            if((last?HasSignal(effect,"[set]","[ozma die]",1):clears)&&
               trigger.SingleOrDefault(row=>row.Tag=="[on change dungeon state]") is {} changed)
            {
                int id=Numbers(changed,1)[0];
                if(!trigger.Any(row=>row.Tag=="[check dungeon state]"&&
                    row.Values is [{Type:0} checkedId,{Type:6,Text:"clear"}]&&checkedId.Number==id)||sources.Contains(id))
                    throw new InvalidDataException("Ozma completion hook lacks the matching clear state");
                sources.Add(id);
            }
        }
        if(last&&!defeatClearsPhase)throw new InvalidDataException("Ozma defeat has no terminal phase behavior");
        return sources.ToImmutable();
    }

    private static IEnumerable<(ImmutableArray<RaidField> Trigger,ImmutableArray<RaidField> Effect)> Rules(ImmutableArray<RaidField> phase)
    {
        for(int at=0;at<phase.Length;at++)
        {
            if(phase[at].Tag=="[behavior]")throw new InvalidDataException("Ozma behavior has no preceding trigger");
            if(phase[at].Tag!="[trigger]")continue;
            int triggerEnd=FindEnd(phase,at,"[/trigger]");
            int behaviorStart=triggerEnd+1;
            if(behaviorStart>=phase.Length||phase[behaviorStart].Tag!="[behavior]")
                throw new InvalidDataException("Ozma trigger has no paired behavior");
            int behaviorEnd=FindEnd(phase,behaviorStart,"[/behavior]");
            yield return(phase.Slice(at+1,triggerEnd-at-1),phase.Slice(behaviorStart+1,behaviorEnd-behaviorStart-1));
            at=behaviorEnd;
        }
    }

    private static bool HasSignal(ImmutableArray<RaidField> rows,string verb,string signal,int? value=null)
    {
        for(int i=1;i<rows.Length;i++)
            if(rows[i-1].Tag==verb&&rows[i].Tag==signal&&
               (value is null?rows[i].Values.IsEmpty:rows[i].Values is [{Type:0} symbol]&&symbol.Number==value))return true;
        return false;
    }

    private static int FindEnd(ImmutableArray<RaidField> phase,int start,string end)
    {
        for(int i=start+1;i<phase.Length;i++)
            if(phase[i].Tag==end)return i;
        throw new InvalidDataException("Unclosed Ozma rule "+phase[start].Tag);
    }

    private static ImmutableArray<RaidField>[] Blocks(ImmutableArray<RaidField> fields,string open,string close)
    {
        var blocks=new List<ImmutableArray<RaidField>>();
        int start=-1;
        for(int i=0;i<fields.Length;i++)
        {
            if(fields[i].Tag==open){if(start>=0)throw new InvalidDataException("Nested Ozma block "+open);start=i;}
            if(fields[i].Tag!=close)continue;
            if(start<0)throw new InvalidDataException("Unexpected closing Ozma block "+close);
            blocks.Add(fields.Slice(start+1,i-start-1));start=-1;
        }
        if(start>=0)throw new InvalidDataException("Unclosed Ozma block "+open);
        return blocks.ToArray();
    }

    private static RaidField Unique(ImmutableArray<RaidField> fields,string tag)=>
        fields.Where(row=>row.Tag==tag).ToArray() is [var row]?row:throw new InvalidDataException("Missing or duplicate Ozma field "+tag);
    private static int[] Numbers(RaidField row,int length)=>row.Values.Length==length&&row.Values.All(value=>value.Type==0&&value.Number>0)
        ?row.Values.Select(value=>value.Number).ToArray():throw new InvalidDataException("Invalid Ozma numeric field "+row.Tag);
}

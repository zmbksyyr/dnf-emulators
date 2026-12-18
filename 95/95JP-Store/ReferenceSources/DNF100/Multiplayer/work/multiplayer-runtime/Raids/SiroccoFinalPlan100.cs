using System.Collections.Immutable;
using PvfLib;
using static Dnf100.Multiplayer.Raids.SiroccoOpeningGates100;

namespace Dnf100.Multiplayer.Raids;

internal sealed record SiroccoFinalCoffin100(int Dungeon,int Map,uint Type,uint Entered,uint BossLoaded,uint Damage);
internal sealed record SiroccoFinalForm100(byte Type,int Template,byte MapPhase,NativeRaidSpawnPoint100 Position);
internal sealed record SiroccoFinalSupport100(int Dungeon,ImmutableHashSet<int> BossMaps,LateRaidTimer100 Reopen);
internal sealed record SiroccoFinalPlan100(ImmutableArray<SiroccoFinalCoffin100> Coffins,
    ImmutableArray<SiroccoFinalForm100> Forms,ImmutableArray<int> Supports,uint Floor,uint Started,uint FloorFail,
    uint Health,uint FullHealth,uint Groggy,uint Defeated,uint ItemDamage,LateRaidTimer100 EntryClock,LateRaidTimer100 WardClock,
    SiroccoFinalSupport100 Denial,SiroccoFinalSupport100 Suppression,SiroccoFinalSupport100 Roxy,
    uint OriginType,uint MatchingType,LateRaidTimer100 GroggyClock,uint ControllerTemplate)
{
    internal int WardDungeon=>Denial.Dungeon;
    internal int WardMap=>Denial.BossMaps.Single();
    internal LateRaidTimer100 WardReopen=>Denial.Reopen;

    internal static SiroccoFinalPlan100 Read(List<(ImmutableArray<RaidField> Trigger,ImmutableArray<RaidField> Effect)> rules,
        ImmutableArray<RaidField> fields,Dictionary<string,uint> symbols,SiroccoRaidPhase100 stage,SiroccoConsciousnessPlan100 consciousness,
        IReadOnlyDictionary<(int Dungeon,int Maze),NativeRaidLayout> layouts,
        Cn20210930WorldResourceReader reader,Func<string,IReadOnlyList<RaidResourceToken>> readAction)
    {
        var opened=consciousness.FinalBoard.Where(row=>row.State==RaidDungeonState.Open).Select(row=>row.Dungeon).ToArray();
        var supports=opened.Except(stage.SharedBossDungeons).ToImmutableArray();
        var damageSources=ReadDamageSources(fields,symbols);
        var coffins=ImmutableArray.CreateBuilder<SiroccoFinalCoffin100>();
        var entryClocks=new HashSet<LateRaidTimer100>();
        var wardClocks=new HashSet<LateRaidTimer100>();
        var summoners=new HashSet<uint>();
        for(int i=0;i<stage.SharedBossDungeons.Length;i++)
        {
            int dungeon=stage.SharedBossDungeons[i];
            string entered=$"[truecoffin{i+1} enter]",bossLoaded=$"[truecoffin{i+1} enter boss map]",
                damage=$"[truecoffin{i+1} damage]";
            var boss=layouts[(dungeon,0)].Rooms.Single(room=>room.Boss);
            var entry=rules.Single(rule=>Matches(rule.Trigger,"[on enter dungeon]",dungeon)&&rule.Effect.Any(row=>row.Tag=="[set timer]"));
            var first=rules.Single(rule=>rule.Trigger is [{Tag:"[on change symbol]"},var flag,..]&&flag.Tag==entered&&
                HasAssignment(rule.Trigger,"[if]",entered,1)&&HasAssignment(rule.Trigger,"[if]","[truecoffin start]",0)&&
                HasAssignment(rule.Effect,"[set]","[truecoffin start]",1)&&rule.Effect.Any(row=>row.Tag=="[set timer]"));
            if(damageSources.GetValueOrDefault(dungeon)!=symbols[damage]||!HasAssignment(entry.Effect,"[set]","[item damage count]",0)||
               !rules.Any(rule=>Matches(rule.Trigger,"[on enter dungeon]",dungeon)&&HasAssignment(rule.Effect,"[set]",entered,1))||
               !rules.Any(rule=>Matches(rule.Trigger,"[on enter map]",boss.Map)&&HasAssignment(rule.Effect,"[set]",bossLoaded,1))||
               !rules.Any(rule=>Matches(rule.Trigger,"[on giveup dungeon]",dungeon)&&HasAssignment(rule.Effect,"[set]",entered,0)&&
                   HasAssignment(rule.Effect,"[set]",bossLoaded,0)&&HasAssignment(rule.Effect,"[set]",damage,0)))
                throw new InvalidDataException("The Sirocco final room is missing one of its original entry or retreat rules");
            entryClocks.Add(Timer(entry.Effect));
            wardClocks.Add(Timer(first.Effect));
            summoners.Add(boss.Actors.Single(actor=>actor.Type==3&&actor.CountsForClear&&!actor.Attached).Template);
            coffins.Add(new(dungeon,boss.Map,symbols[$"[truecoffin{i+1} type]"],symbols[entered],symbols[bossLoaded],symbols[damage]));
        }
        if(coffins.Count!=3||supports.Length!=3||entryClocks.ToArray() is not [var entryClock]||
           wardClocks.ToArray() is not [var wardClock]||!supports.Contains(checked((int)wardClock.Owner))||
           summoners.ToArray() is not [var summoner])
            throw new InvalidDataException("Sirocco final routes do not share their original summon and clock rules");
        if(stage.TerminalSymbol is not {} defeated||
           !coffins.All(coffin=>rules.Any(rule=>Matches(rule.Trigger,"[on clear dungeon]",coffin.Dungeon)&&
               HasAssignment(rule.Trigger,"[if]",defeated,0)&&HasAssignment(rule.Effect,"[set]",defeated,1))))
            throw new InvalidDataException("Sirocco final routes do not declare a defeat after the original dungeon clear");
        var victory=rules.Single(rule=>rule.Trigger is [{Tag:"[on change symbol]"},var flag,..]&&flag.Tag==defeated&&
            HasAssignment(rule.Trigger,"[if]",defeated,1)&&
            rule.Effect.Any(row=>row is {Tag:"[clear phase]",Values.IsEmpty:true}));
        if(!supports.All(dungeon=>Matches(victory.Effect,"[kick out dungeon no penalty]",dungeon)))
            throw new InvalidDataException("Sirocco final clear does not release all supporting dungeons as declared");
        var timeout=rules.Single(rule=>TimerMatches(rule.Trigger,"[check timer end]",wardClock.Kind,(int)wardClock.Owner));
        var noTime=rules.Single(rule=>TimerMatches(rule.Trigger,"[check timer end]",entryClock.Kind,(int)entryClock.Owner));
        if(!HasAssignment(timeout.Effect,"[set]","[floor]",6)||!HasAssignment(timeout.Effect,"[set]","[truecoffin start]",0)||
           !HasAssignment(timeout.Effect,"[set]","[siroco hp]",10000)||!opened.All(dungeon=>Matches(timeout.Effect,"[kick out dungeon]",dungeon))||
           !HasAssignment(noTime.Effect,"[set]","[floor fail]",7)||
           !coffins.All(coffin=>Matches(noTime.Effect,"[kick out dungeon]",coffin.Dungeon)))
            throw new InvalidDataException("Sirocco final deadlines lack the original encounter resets");
        int ward=checked((int)wardClock.Owner);
        var wardClear=rules.Single(rule=>Matches(rule.Trigger,"[on clear dungeon]",ward)).Effect;
        var denial=ReadSupport(ward,wardClear);
        var renewed=rules.Single(rule=>Matches(rule.Trigger,"[on change dungeon state]",ward)&&
            HasAssignment(rule.Trigger,"[if]","[truecoffin start]",1));
        if(!TimerMatches(wardClear,"[reset timer]",wardClock.Kind,ward)||denial.Reopen.Kind==wardClock.Kind||
           !renewed.Trigger.Any(row=>row.Tag=="[check dungeon state]"&&row.Values is
               [{Type:0,Number:var id},{Type:6,Text:"open"}]&&id==ward)||Timer(renewed.Effect)!=wardClock||
           !TimerMatches(timeout.Effect,"[reset timer]",denial.Reopen.Kind,ward))
            throw new InvalidDataException("Sirocco ward clear does not match the original restart of the failure clock");
        var rotation=rules.Single(rule=>rule.Effect.Any(row=>row.Tag=="[change boss type]")&&
            HasAssignment(rule.Trigger,"[if]","[siroco groggy]",0));
        int suppression=supports.Single(dungeon=>Matches(rotation.Trigger,"[on clear dungeon]",dungeon));
        int roxy=supports.Single(dungeon=>dungeon!=ward&&dungeon!=suppression);
        var suppressionPlan=ReadSupport(suppression,rotation.Effect);
        var roxyPlan=ReadSupport(roxy,rules.Single(rule=>rule.Trigger.Length==1&&Matches(rule.Trigger,"[on clear dungeon]",roxy)).Effect);
        var resonance=rules.Single(rule=>Matches(rule.Trigger,"[on clear dungeon]",roxy)&&
            HasAssignment(rule.Trigger,"[if]","[matching siroco type]",1)).Effect;
        var groggy=Timer(resonance);
        var groggyEnd=rules.Single(rule=>TimerMatches(rule.Trigger,"[check timer end]",groggy.Kind,roxy)).Effect;
        var damageDebits=Enumerable.Range(0,groggyEnd.Length-2).Where(i=>groggyEnd[i].Tag=="[sub]"&&
                groggyEnd[i+1].Tag=="[siroco hp]")
            .Select(i=>symbols[groggyEnd[i+2].Tag]);
        var minimum=rules.Single(rule=>rule.Trigger is [{Tag:"[on change symbol]"},{Tag:"[siroco hp]"},..]&&
            HasAssignment(rule.Effect,"[set]","[siroco hp]",1));
        if(groggy.Owner!=roxy||groggy.Kind==roxyPlan.Reopen.Kind||
           !damageDebits.SequenceEqual(coffins.Select(coffin=>coffin.Damage))||
           !minimum.Trigger.Any(row=>row is {Tag:"[<=]",Values:[{Type:0,Number:0}]})||
           !HasAssignment(resonance,"[set]","[siroco groggy]",1)||!Matches(resonance,"[kick out dungeon no penalty]",suppression)||
           !HasAssignment(groggyEnd,"[set]","[siroco groggy]",0)||!groggyEnd.Any(row=>row.Tag=="[set boss type]")||
           !coffins.Select(row=>row.Dungeon).Append(suppression).Append(ward)
               .All(dungeon=>Matches(groggyEnd,"[kick out dungeon no penalty]",dungeon))||
           !ReadBoard(groggyEnd).SequenceEqual(new[]{(suppression,RaidDungeonState.Open),(roxy,RaidDungeonState.Open)})||
           !new[]{suppressionPlan,roxyPlan}.All(support=>TimerMatches(groggyEnd,"[reset timer]",support.Reopen.Kind,support.Dungeon)&&
               TimerMatches(timeout.Effect,"[reset timer]",support.Reopen.Kind,support.Dungeon)))
            throw new InvalidDataException("Sirocco resonance is missing an original start, expiration or cooldown reset");
        var source=reader.ReadMonster(checked((int)summoner)).Document;
        if(source.Fields.Single(row=>row.Tag=="[proc action]").Values is not [{Type:6,Reference:{} file}])
            throw new InvalidDataException("The original Sirocco final summoner has no procedure action");
        string parent=source.Source.Path[..(source.Source.Path.LastIndexOf('/')+1)];
        var forms=ReadForms(readAction(RaidResourceTokens.NormalizePath(parent+file)),coffins,reader,symbols["[siroco groggy]"]);
        return new(coffins.ToImmutable(),forms,supports,symbols["[floor]"],symbols["[truecoffin start]"],symbols["[floor fail]"],
            symbols["[siroco hp]"],10000,symbols["[siroco groggy]"],symbols[defeated],symbols["[item damage count]"],
            entryClock,wardClock,denial,suppressionPlan,roxyPlan,symbols["[origin type]"],symbols["[matching siroco type]"],groggy,summoner);

        SiroccoFinalSupport100 ReadSupport(int dungeon,ImmutableArray<RaidField> effect)
        {
            var reopen=Timer(effect);
            if(reopen.Owner!=dungeon||!ReadBoard(effect).SequenceEqual(new[]{(dungeon,RaidDungeonState.Close)})||
               !effect.Any(row=>row.Tag=="[reserve dungeon state]"&&row.Values is
                   [{Type:0,Number:var id},{Type:6,Text:"open"},{Type:0,Number:var delay}]&&id==dungeon&&delay==reopen.Seconds))
                throw new InvalidDataException($"Sirocco support {dungeon} has inconsistent authored reopen rules");
            var layout=layouts[(dungeon,0)];
            var maps=layout.RandomBoss is {} random?random.Placements.SelectMany(row=>row.BossMaps).ToImmutableHashSet():
                layout.Rooms.Where(room=>room.Boss).Select(room=>room.Map).ToImmutableHashSet();
            if(maps.Count==0)throw new InvalidDataException($"Sirocco support {dungeon} has no authored boss map");
            return new(dungeon,maps,reopen);
        }

        static LateRaidTimer100 Timer(ImmutableArray<RaidField> fields)=>
            fields.Single(row=>row.Tag=="[set timer]").Values is
                [{Type:0,Number:>0} type,{Type:0,Number:>0} owner,{Type:0,Number:>0} secs]
                ?new(checked((byte)type.Number),checked((uint)owner.Number),secs.Number)
                :throw new InvalidDataException("Invalid Sirocco final timer");
    }

    internal static Dictionary<int,uint> ReadDamageSources(ImmutableArray<RaidField> fields,Dictionary<string,uint> symbols)
    {
        int begin=fields.IndexOf(fields.Single(row=>row.Tag=="[boss hp share dungeon]"));
        int end=fields.IndexOf(fields.Single(row=>row.Tag=="[/boss hp share dungeon]"));
        var sources=new Dictionary<int,uint>();
        for(int i=begin;i<end-1;i++)
            if(fields[i].Values is not [{Type:0,Number:>0} dungeon]||
               !symbols.TryGetValue(fields[i+1].Tag,out uint symbol)||!sources.TryAdd(dungeon.Number,symbol))
                throw new InvalidDataException("Sirocco dungeon does not own a unique authored damage symbol");
        return sources;
    }

    internal static ImmutableArray<SiroccoFinalForm100> ReadForms(IReadOnlyList<RaidResourceToken> action,
        IEnumerable<SiroccoFinalCoffin100> seats,Cn20210930WorldResourceReader reader,uint groggy,bool hard=false)
    {
        var initial=action.TakeWhile(token=>!Tag(token,"[/trigger]")).ToArray();
        foreach(var seat in seats)
        {
            int index=Enumerable.Range(0,initial.Length-2).Single(i=>Tag(initial[i],"[dungeon index]")&&
                initial[i+1] is {Type:0} id&&id.Value==seat.Dungeon&&Tag(initial[i+2],"[/dungeon index]"));
            var block=initial.Skip(index+3).TakeWhile(token=>!Tag(token,"[end if]")).ToArray();
            var checks=Enumerable.Range(0,Math.Max(0,block.Length-6)).Where(i=>Tag(block[i],"[check raid symbol]")).ToArray();
            if(checks.Length!=3||checks.Where((i,type)=>block[i+1].Type!=0||block[i+1].Value!=seat.Type||
                !Tag(block[i+2],"[=]")||block[i+3] is not {Type:0} value||value.Value!=type||
                !Tag(block[i+4],"[do behavior]")||!Tag(block[i+5],"[me]")||
                block[i+6] is not {Type:0} behavior||behavior.Value!=type).Any())
                throw new InvalidDataException("Sirocco final action does not select the original form for each coffin symbol");
        }
        var positions=Enumerable.Range(initial.Length+1,action.Count-initial.Length-1).Where(i=>Tag(action[i],"[behavior]")).ToArray();
        var forms=ImmutableArray.CreateBuilder<SiroccoFinalForm100>();
        var healthGroups=new HashSet<int>();
        for(int i=0;i<3;i++)
        {
            var behavior=action.Skip(positions[i]+1).TakeWhile(token=>!Tag(token,"[/behavior]")).ToArray();
            int mapPhase=Number(behavior,"[phase shift map]",1);
            int summon=Number(behavior,"[index]",1);
            var pos=new NativeRaidSpawnPoint100(Number(behavior,"[pos]",1),Number(behavior,"[pos]",2),Number(behavior,"[pos]",3));
            if(reader.ReadMonster(summon).Document.Fields.Single(row=>row.Tag=="[hp share monster group]").Values is not
               [{Type:0,Value:>0} group])
                throw new InvalidDataException("The summoned Sirocco form has no authored shared health group");
            healthGroups.Add(group.Value);
            forms.Add(new(checked((byte)i),summon,checked((byte)mapPhase),pos));
        }
        if(forms.Count!=3||healthGroups.Count!=1||forms.Select(row=>row.Template).Distinct().Count()!=3||
           !forms.Select(row=>row.MapPhase).Order().SequenceEqual(new byte[]{0,1,2}))
            throw new InvalidDataException("Sirocco final summoner did not expose three distinct original forms");
        if(hard)
        {
            foreach(var seat in seats)
            {
                int start=Enumerable.Range(0,action.Count-5).Single(i=>Tag(action[i],"[on change raid symbol]")&&
                    action[i+1] is {Type:0} symbol&&symbol.Value==seat.Type&&Tag(action[i+2],"[dungeon index]")&&
                    action[i+3] is {Type:0} dungeon&&dungeon.Value==seat.Dungeon&&Tag(action[i+4],"[/dungeon index]"));
                var section=action.Skip(start+5).TakeWhile(token=>!Tag(token,"[/trigger]")).ToArray();
                var triggers=Enumerable.Range(0,Math.Max(0,section.Length-10)).Where(i=>Tag(section[i],"[check raid symbol]")).ToArray();
                if(triggers.Length!=3)throw new InvalidDataException("Sirocco hard form change lacks its three original branches");
                foreach(var form in forms)
                {
                    int at=triggers[form.Type],summon=3+2*form.Type,shift=summon+1;
                    if(section[at+1] is not {Type:0} selected||selected.Value!=seat.Type||!Tag(section[at+2],"[=]")||
                       section[at+3] is not {Type:0} formType||formType.Value!=form.Type||
                       !Tag(section[at+4],"[delay do behavior]")||!Tag(section[at+5],"[checkup object]")||
                       section[at+6] is not {Type:0} summonAction||summonAction.Value!=summon||
                       !Tag(section[at+8],"[do behavior]")||!Tag(section[at+9],"[me]")||
                       section[at+10] is not {Type:0} shiftAction||shiftAction.Value!=shift)
                        throw new InvalidDataException("Sirocco hard coffin form rotation differs from its original action");
                    var replacement=Behavior(summon);
                    if(Number(replacement,"[index]",1)!=form.Template||Number(Behavior(shift),"[phase shift map]",1)!=form.MapPhase||
                       !replacement.Any(token=>Tag(token,"[summon master copy]"))||!replacement.Any(token=>Tag(token,"[hp]")))
                        throw new InvalidDataException("Sirocco hard form rotation does not retain the shared monster health");
                }
            }
            return forms.ToImmutable();
        }
        int trigger=Enumerable.Range(0,action.Count-7).Single(i=>Tag(action[i],"[check raid symbol]")&&action[i+1].Type==0&&
            action[i+1].Value==groggy&&Tag(action[i+2],"[=]")&&action[i+3] is {Type:0,Value:1}&&
            Tag(action[i+4],"[do behavior]")&&Tag(action[i+5],"[me]")&&action[i+6].Type==0);
        var inner=action.Skip(positions[action[trigger+6].Value]+1).TakeWhile(token=>!Tag(token,"[/behavior]")).ToArray();
        int innerTemplate=Number(inner,"[index]",1);
        if(!inner.Any(token=>Tag(token,"[summon master copy]"))||!inner.Any(token=>Tag(token,"[hp]"))||
           reader.ReadMonster(innerTemplate).Document.Fields.Single(row=>row.Tag=="[hp share monster group]").Values is
               not [{Type:0,Value:>0} innerGroup]||!healthGroups.Contains(innerGroup.Value))
            throw new InvalidDataException("Sirocco resonance did not retain the original shared health when summoning the inner form");
        return forms.ToImmutable();

        RaidResourceToken[] Behavior(int index)=>action.Skip(positions[index]+1).TakeWhile(token=>!Tag(token,"[/behavior]")).ToArray();

        static int Number(RaidResourceToken[] body,string tag,int distance)
        {
            int index=Enumerable.Range(0,body.Length).Single(i=>Tag(body[i],tag))+distance;
            return index<body.Length&&body[index] is {Type:0} value?value.Value:
                throw new InvalidDataException($"Missing Sirocco final action operand for {tag}");
        }
        static bool Tag(RaidResourceToken token,string tag)=>string.Equals(token.StringValue,tag,StringComparison.OrdinalIgnoreCase);
    }
}

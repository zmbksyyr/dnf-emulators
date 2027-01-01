using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static class CompanionTeamTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Companion team real healers, empty seats, leader settings and level limits",Roles);
        yield return ("Companion team bundled map requires its matching PVF fingerprint",BundledMap);
        yield return ("Companion team mixed parties share N29 actors in ordinary and raid rooms",Projection);
        yield return ("Companion team follow carries C37 actors without extra N29 rows and only replaces fallen members",Follow);
        yield return ("Companion team C37 binds only the sent room and C39 rejects absent or dead helpers",Attribution);
        yield return ("Companion team fallen helpers preserve earlier kills and settlement across rooms",LocalDungeonSettlementTests.FallenHelper);
    }

    private static readonly LocalCompanionPlayer Owner=new(1,0,3,100,LocalCompanionSettings.Empty with {Enabled=true});
    private static readonly LocalCompanionPlayer Mate=new(2,2,2,90,LocalCompanionSettings.Empty);
    private static readonly LocalCompanionMap Map=new(460000017,4);

    private static Task BundledMap()
    {
        string path=Path.Combine(Program.Root,"Data","Pvf","CompanionMaps.json");
        string expected=File.ReadAllText(path+".sha256").Trim();
        Check.True(expected.Length==64&&expected.All(Uri.IsHexDigit));
        Check.True(LocalCompanionTeam.Configure(path,expected)==null&&LocalCompanionTeam.Available);
        string wrong=(expected[0]=='0'?"1":"0")+expected[1..];
        Check.True(LocalCompanionTeam.Configure(path,wrong)?.Contains("不匹配")==true&&!LocalCompanionTeam.Available);
        Check.True(LocalCompanionTeam.Configure(path+".missing",expected)?.Contains("CompanionMaps.json")==true&&!LocalCompanionTeam.Available);
        return Task.CompletedTask;
    }

    private static Task Roles()
    {
        Check.True(LocalCompanionTeam.Choose([]).IsEmpty);
        Check.True(LocalCompanionTeam.Choose([Mate,Owner]).IsEmpty);
        Check.True(LocalCompanionTeam.Choose([Owner]).SequenceEqual([6,3,4]));
        Check.True(LocalCompanionTeam.Choose([Owner,Mate]).SequenceEqual([6,4]));
        foreach(var (job,grow) in new (byte,byte)[]{(4,0x31),(14,0x21),(3,0x15)})
        {
            var healer=Mate with {Job=job,Grow=grow};
            Check.True(LocalCompanionTeam.Choose([Owner,healer]).SequenceEqual([3,4]));
            Check.True(LocalCompanionTeam.Choose([healer with {Settings=Owner.Settings}]).SequenceEqual([1,3,4]));
        }
        var fighter=Mate with {Id=3,Job=1,Grow=1};
        Check.True(LocalCompanionTeam.Choose([Owner,Mate,fighter]).SequenceEqual([6]));
        Check.True(LocalCompanionTeam.Choose([Owner,Mate,fighter,Mate with {Id=4}]).IsEmpty);
        var custom=Owner with {Settings=Owner.Settings with {Members=[21,10,3]}};
        Check.True(LocalCompanionTeam.Choose([custom,Mate]).SequenceEqual([21,10]));
        foreach(var (level,slots) in new[]{(1,1),(29,1),(30,2),(59,2),(60,3),(100,3)})
            Check.Equal(slots,LocalCompanionTeam.Choose([Owner with {Level=level}]).Length);
        var run=Run(2,3);
        var low=LocalCompanionTeam.Plan(run,run.Room!,[Owner with {Level=20},Mate with {Id=65534}],Map)!;
        Check.True(low.Actors is [{Id:6,Level:25,Actor:65532}]);
        Check.Equal(LocalCompanionRoster.Template(6,25),low.Actors[0].Template);
        return Task.CompletedTask;
    }

    private static LocalDungeonState Run(int gate,uint dungeon)
    {
        var room=new LocalDungeonRoom(0,0,100,[new(71,100,0)])
            {Companions=[new(2012,23,5,0)],PassiveObjectCodes=[65533]};
        var second=new LocalDungeonRoom(1,0,101,[new(72,100,3)]);
        var definition=new LocalDungeonDefinition(dungeon,1,0,1,0,room){Rooms=[room,second]};
        return new(Guid.NewGuid(),1,Owner.Id,LocalDungeonPhase.Ready,gate,[dungeon],definition,42)
        {
            RunId=Guid.NewGuid(),Room=room,PartyMemberCount=2,PartyActors=ImmutableHashSet.Create(Owner.Id,Mate.Id),
            InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))
        };
    }

    private static Task Projection()
    {
        foreach(var (gate,id) in new (int,uint)[]{(2,3),(LocalClassicRaidRun.FiendGate,291100350),
            (LocalClassicRaidRun.PreyGate,4995),(LocalSirocoRun.Gate,100000231),(LocalOzmaGuide.Gate,100000592)})
        {
            var run=Run(gate,id);
            var room=run.Room!;
            var players=ImmutableArray.Create(Owner,Mate);
            var plan=LocalCompanionTeam.Plan(run,room,players,Map)!;
            var follower=run with {Owner=Guid.NewGuid(),CharacterId=Mate.Id};
            var other=LocalCompanionTeam.Plan(follower,room,players,Map)!;
            Check.True(plan.Actors.SequenceEqual(other.Actors)&&plan.Actors.Length==2);
            Check.True(plan.Actors.Select(a=>a.Actor).SequenceEqual(new ushort[]{65534,65532}));
            Check.True(plan.Actors.All(a=>a.Level==100)&&plan.Actors[0].Id==6);
            var wire=new LocalDungeonWireRun(id,0,1,0,0,0,room.MapId,run.Seed,[new(71,100,0)])
                {Companions=[new(2012,23,5,0)]};
            byte[] Encode(LocalCompanionRoom projection)=>LocalDungeonFlow.CompanionStart(wire,projection);
            var body=Encode(plan);
            Check.Bytes(body,Encode(other));
            int width=NativeGameCodec.Enabled?22:21;
            Check.Equal(23+4*width,body.Length);
            Check.Equal(Map.Alias,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(14)));
            Check.Equal((byte)4,body[18]);
            Check.Bytes(LocalDungeonPackets.Start(wire).AsSpan(19,2*width).ToArray(),body.AsSpan(19,2*width).ToArray());
            for(int i=0;i<plan.Actors.Length;i++)
            {
                var row=body.AsSpan(19+(i+2)*width,width);
                Check.Equal((uint)(Map.First+i),BinaryPrimitives.ReadUInt32LittleEndian(row[2..]));
                Check.Equal(plan.Actors[i].Actor,BinaryPrimitives.ReadUInt16LittleEndian(row[6..]));
                Check.Equal(plan.Actors[i].Template,BinaryPrimitives.ReadUInt32LittleEndian(row[8..]));
                Check.True(row[12]==100&&row[13]==5&&row[^1]==1);
            }
            var loaded=LocalCompanionTeam.Load(run,plan);
            Check.True(loaded.Room==room&&loaded.PartyMemberCount==2&&loaded.PartyActors.SetEquals(run.PartyActors));
            var repeated=LocalCompanionTeam.Plan(loaded,room,[Owner],Map)!;
            Check.True(repeated.Joined.IsEmpty&&repeated.Actors.SequenceEqual(plan.Actors));
            Check.True(LocalCompanionTeam.Plan(run,room with {PresentationOnly=true},players,Map) is null);
            Check.True(LocalCompanionTeam.Plan(run,room,players,Map with {First=0}) is null);
            Check.True(LocalCompanionTeam.Plan(run,room,players,Map with {First=63}) is null);
        }
        return Task.CompletedTask;
    }

    private static Task Follow()
    {
        var run=Run(2,3);
        var first=run.Room!;
        var next=run.Definition!.Rooms[1];
        var entry=LocalCompanionTeam.Plan(run,first,[Owner],Map)!;
        Check.True(entry.Joined.Length==3&&run.Companions==null);
        Check.True(LocalCompanionTeam.Plan(run,first,[Owner],Map)!.Joined.SequenceEqual(entry.Joined));
        var loaded=LocalCompanionTeam.Load(run,entry);
        var moved=loaded with {Room=next};
        var wire=new LocalDungeonWireRun(3,0,1,0,1,0,next.MapId,42,[new(72,100,3)]);
        var carried=LocalCompanionTeam.Plan(moved,next,[Owner],Map)!;
        Check.True(carried.Joined.IsEmpty&&carried.Actors.SequenceEqual(entry.Actors));
        Check.True(moved.Companions!.Here(moved).IsEmpty);
        Check.Bytes(LocalDungeonPackets.Start(wire),LocalDungeonFlow.CompanionStart(wire,carried));
        var confirmed=LocalCompanionTeam.Load(moved,carried);
        Check.True(confirmed.Companions!.Here(confirmed).SequenceEqual(entry.Actors));
        var lost=entry.Actors[1];
        var team=confirmed.Companions!;
        var back=confirmed with {Room=first,Companions=team with {Fallen=team.Fallen.Add(lost.Actor)}};
        var cached=LocalCompanionTeam.Plan(back,first,[Owner],Map,false)!;
        Check.True(cached.Joined.IsEmpty&&cached.Actors.Length==2);
        var oldWire=wire with {X=0,Map=first.MapId,CreateRoom=false};
        Check.Bytes(LocalDungeonPackets.Start(oldWire),LocalDungeonFlow.CompanionStart(oldWire,cached));
        back=LocalCompanionTeam.Load(back,cached);
        Check.True(back.Companions!.Rooms[(0,0,first.MapId)].Actors.Contains(lost));
        Check.True(!back.Companions.Here(back).Contains(lost));
        var third=next with {X=2,MapId=102};
        var thirdRun=back with {Room=third};
        var noAlias=LocalCompanionTeam.Plan(thirdRun,third,[Owner],null)!;
        Check.True(noAlias.Joined.IsEmpty&&noAlias.Actors.SequenceEqual(cached.Actors));
        var joined=LocalCompanionTeam.Plan(thirdRun,third,[Owner],Map)!;
        var replacement=joined.Joined.Single();
        Check.True(replacement.Id==lost.Id&&replacement.Actor!=lost.Actor&&replacement.ScriptIndex==Map.First+1);
        Check.True(joined.Actors.Length==3&&joined.Actors.Select(c=>c.Id).Distinct().Count()==3);
        Check.True(cached.Actors.All(c=>joined.Actors.Contains(c)));
        byte[] bytes=LocalDungeonFlow.CompanionStart(wire with {X=2,Map=102},joined);
        Check.Equal((byte)2,bytes[18]);
        Check.Equal(Map.Alias,BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(14)));
        var staticPlan=LocalCompanionTeam.Plan(run,first,[Owner],Map with {Follow=false})!;
        var staticRun=LocalCompanionTeam.Load(run,staticPlan) with {Room=next};
        var fresh=LocalCompanionTeam.Plan(staticRun,next,[Owner],Map)!;
        Check.True(fresh.Joined.Length==3&&fresh.Actors.All(c=>staticPlan.Actors.All(s=>s.Actor!=c.Actor)));
        var mixedBack=LocalCompanionTeam.Load(staticRun,fresh) with {Room=first};
        var mixed=LocalCompanionTeam.Plan(mixedBack,first,[Owner],Map with {Follow=false},false)!;
        Check.True(mixed.Joined.IsEmpty&&mixed.Actors.SequenceEqual(fresh.Actors));
        return Task.CompletedTask;
    }

    private static Task Attribution()
    {
        var run=Run(LocalSirocoRun.Gate,100000231);
        var room=run.Room!;
        var plan=LocalCompanionTeam.Plan(run,room,[Owner,Mate],Map)!;
        Check.True(LocalCompanionTeam.Load(run,plan with {RunId=Guid.NewGuid()}).Companions is null);
        Check.True(LocalCompanionTeam.Load(run,plan with {Map=101}).Companions is null);
        var loaded=LocalCompanionTeam.Load(run,plan);
        ushort actor=plan.Actors[0].Actor;
        LocalDungeonDeathCommand Report(ushort kind=0xF111,byte hits=1)
        {
            byte[] body=new byte[88];
            BinaryPrimitives.WriteUInt32LittleEndian(body,402);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),ushort.MaxValue);
            body[30]=1;
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(31),kind);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(33),actor);
            body[35]=1;
            body[43]=hits;
            return new(402,ushort.MaxValue,[..body]);
        }
        Check.Equal((ushort)0,LocalDungeonCombatRules.ReportedCompanion(run,Report()));
        Check.Equal(actor,LocalDungeonCombatRules.ReportedCompanion(loaded,Report()));
        Check.Equal(actor,LocalDungeonCombatRules.ReportedCompanion(loaded,Report(0x0111)));
        Check.Equal((ushort)0,LocalDungeonCombatRules.ReportedCompanion(loaded,Report(0x0211)));
        Check.Equal((ushort)0,LocalDungeonCombatRules.ReportedCompanion(loaded,Report(hits:0)));
        var bots=loaded.Companions!;
        var fallen=loaded with {Companions=bots with {Fallen=bots.Fallen.Add(actor)}};
        Check.Equal((ushort)0,LocalDungeonCombatRules.ReportedCompanion(fallen,Report()));
        var next=fallen with {Room=run.Definition!.Rooms[1]};
        var fresh=LocalCompanionTeam.Plan(next,next.Room!,[Owner,Mate],Map with {Alias=460000018})!;
        Check.True(fresh.Joined.Length==1&&fresh.Joined[0].Actor!=actor&&fresh.Actors.Contains(plan.Actors[1]));
        Check.Equal((ushort)0,LocalDungeonCombatRules.ReportedCompanion(LocalCompanionTeam.Load(next,fresh),Report()));
        return Task.CompletedTask;
    }
}

internal static partial class LocalDungeonSettlementTests
{
    internal static async Task FallenHelper()
    {
        var f=await UnattributedFixture("fallen-helper");
        var room=f.Run.Room!;
        var player=new LocalCompanionPlayer(f.Account.Selected!.Id,0,3,100,LocalCompanionSettings.Empty with {Enabled=true});
        var plan=LocalCompanionTeam.Plan(f.Run,room,[player],new(460000017,4))!;
        f.Run=LocalCompanionTeam.Load(f.Run,plan);
        ushort first=plan.Actors[0].Actor,second=plan.Actors[1].Actor;
        async Task Fall(ushort actor,LocalDungeonCombatStatus expected)
        {
            var revision=f.Assets.Revision;
            var outcome=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,Death(actor,ushort.MaxValue))).Outcome!;
            Check.Equal(expected,outcome.Result);
            Check.Equal(revision,f.Assets.Revision);
            Check.True(f.Run.Companions!.Fallen.Contains(actor)&&!f.Run.DeadActors.Contains(actor));
        }
        await Fall(first,LocalDungeonCombatStatus.Accepted);
        await Fall(first,LocalDungeonCombatStatus.Replay);
        LocalDungeonSettlementRules.ValidateConfirmationDeaths(f.Account,f.Assets,f.Run);
        var report=Death(403,ushort.MaxValue,rows:2);
        var body=report.CompleteBody.ToArray();
        for(int i=0;i<2;i++)
        {
            int row=31+i*14;
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(row),0xF111);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(row+2),i==0?first:second);
            body[row+4]=body[row+12]=1;
        }
        report=report with {CompleteBody=[..body]};
        Check.Equal(second,LocalDungeonCombatRules.ReportedCompanion(f.Run,report));
        var kill=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,report)).Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Accepted,kill.Result);
        Check.Equal(LocalDungeonCombatRules.CompanionVersion,kill.ProvenanceVersion);
        await Fall(second,LocalDungeonCombatStatus.Accepted);
        Check.Equal((ushort)0,LocalDungeonCombatRules.ReportedCompanion(f.Run,report));
        LocalDungeonSettlementRules.ValidateConfirmationDeaths(f.Account,f.Assets,f.Run);
        await Kill(f,402);
        var next=LocalDungeonNavigation.Destination(f.Run,1,0);
        f.Run=f.Run with {Room=next,InitializedRooms=f.Run.InitializedRooms.Add((1,0))};
        f.Run=LocalCompanionTeam.Load(f.Run,LocalCompanionTeam.Plan(f.Run,next,[player],new(460000018,4)));
        Check.True(f.Run.Companions!.Fallen.SetEquals([first,second])&&f.Run.Companions.Rooms.Count==2);
        LocalDungeonSettlementRules.ValidateConfirmationDeaths(f.Account,f.Assets,f.Run);
        Check.Equal(kill.ExperienceAward,LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,f.Run,room,403).ExperienceAward);
    }
}

using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static class RaidPacketTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Raid creation and control requests preserve the 100CN tail and reject truncated fields",Requests);
        yield return("Guide room creation matches the 100CN Siroco and Ozma capture records",GuideCreation);
        yield return("Raid leader roster and inspection share the complete 100CN member shape",Roster);
        yield return("Raid query counters, rejection, departure and state reset have independent byte vectors",Responses);
        yield return("Ozma guide starts once and coalesces late clock ticks through expiration",Countdown);
        yield return("Normal Ozma checks room exits and allows throne side maps during death countdown",NormalOzma);
        yield return("Ozma guide notices track stage time, board, entry and sanity",Ozma);
        foreach(var item in RaidProgressPacketTests.Cases())yield return item;
        yield return("Native raid entrance flags respect level and active quests without changing completion records",EntranceFlags);
        if(File.Exists(Path.Combine(Program.Root,"Data/Pvf/Script.pvf")))
            yield return("Siroco 12312 quest book and acceptance preserve both real story branches without changing raid eligibility",SirocoStory);
        yield return("Native character list keeps raid flags per row before selection and after reconnect",RaidReselection);
        yield return("Fiendwar and Prey camps require separate quest clears, bound movement and restore ordinary town",RaidCampTests.EnterAndReturn);
    }

    private static Task GuideCreation()
    {
        // 12/18 conn11 and conn08: lengths are decoded, padded native bodies.
        // The high byte is the server group in those sessions, not the guide mode.
        var cases=new[]{
            ("06050000007369723031010000070000",new LocalRaidCreateRequest(6,"sir01",1,0,0,7),0x01440003u,"0103004401"),
            ("0707000000736F6C6F30316F01000007",new LocalRaidCreateRequest(7,"solo01o",1,0,0,7),0x014E0006u,"0106004E01")
        };
        foreach(var (body,request,key,reply) in cases)
        {
            var bytes=Convert.FromHexString(body);
            int length=9+BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(1));
            Check.Equal(request,LocalRaidPackets.ReadCreate(bytes.AsSpan(0,length)));
            Check.Bytes(Convert.FromHexString(reply),LocalRaidPackets.Created(key));
            Check.Equal(key,LocalRaidPackets.ReadInspect(Convert.FromHexString(reply)));
            var state=new LocalRaidState(key,new(request.Raid,request.Title,request.Option0,
                request.Option1,request.Option2,request.Filter)){Siroco=request.Raid==6?new(true):null};
            Check.True(request.Raid==6?state.ValidSiroco:state.ValidOzma);
            Check.Equal(request.Raid==6?(byte)68:(byte)78,state.Channel);
            Check.True(state.Available(0).Contains(request.Raid==6?100000387u:LocalOzmaGuide.Entrance));
        }
        LocalRaidPackets.ReadStart([]);
        Check.Equal((byte)1,LocalRaidPackets.StartAccepted()[0]);
        Check.Bytes([0,2,0],LocalRaidPackets.StartRejected());
        return Task.CompletedTask;
    }

    private sealed class GuideClock:TimeProvider
    {
        public long Seconds {get;set;}
        public override long TimestampFrequency=>1;
        public override long GetTimestamp()=>Seconds;
        public override DateTimeOffset GetUtcNow()=>DateTimeOffset.FromUnixTimeSeconds(1700000000+Seconds);
    }
    private static Task NormalOzma()
    {
        var first=new LocalOzmaRun{Normal=true};
        var room=new LocalDungeonRoom(1,2,100002966,[]);
        var run=LocalDungeonState.Empty with {Gate=196,Phase=LocalDungeonPhase.Ready,Room=room,
            Definition=new(100000592,100,0,1,2,room),InitializedRooms=ImmutableHashSet.Create((room.X,room.Y))};
        Check.True(first.CanSwitch(run,100000594,1));
        foreach(var (exit,target) in new (uint,uint)[]{(100002250,100000604),(100002237,100000606)})
        {
            var door=room with {MapId=exit,Monsters=[new(109013005,100,0)]};
            var junction=run with {Room=door,Definition=new(100000602,100,0,1,2,door)};
            var enter=new LocalDungeonEnterCommand(target,true,0){Difficulty=2};
            Check.True(LocalOzmaRun.NormalDifficulty(junction,enter));
            Check.True(!LocalOzmaRun.NormalDifficulty(run,enter)&&!LocalOzmaRun.NormalDifficulty(junction,enter with {Dungeon=100000605}));
            Check.True(!first.CanSwitch(junction,target,1));
            Check.True(first.CanSwitch(junction with {ClearedRooms=junction.InitializedRooms},target,1));
        }
        Check.True(!first.CanSwitch(run,100000593,1)&&!first.Open(100000596,1));
        Check.True(!(first with {Cleared=[100000596]}).Open(100000597,1));
        Check.True((first with {Cleared=[100000596,100000603]}).Open(100000597,1));
        var second=first with {Cleared=[100000594,100000596,100000604,100000603,100000599,100000601]};
        Check.True(!second.Open(100000608,0)&&!second.Open(100000609,0));
        second=second.AdvanceThrone(0,1,1,true);
        foreach(uint throne in new uint[]{100000610,100000611,100000612})
        {
            var inside=run with {Definition=run.Definition! with {Id=throne}};
            Check.True(!second.CanSwitch(inside,100000608,1));
            Check.True((second with {Battle=second.Battle with {Support=true}}).CanSwitch(inside,100000608,1));
            Check.True(second.CanSwitch(inside with {Death=new(0,0,0,1,"dead")},100000609,1));
            Check.True(!second.CanSwitch(inside,100000609,1200)&&!second.CanSwitch(inside,100000594,1));
            Check.True(!second.CanSwitch(inside,400001555,1)&&!second.CanSwitch(inside,throne,1));
        }
        return Task.CompletedTask;
    }
    private static Task Countdown()
    {
        var time=new GuideClock();
        var starting=LocalRaidTimer.Begin(time);
        time.Seconds=2;
        Check.True(starting.Advance(time) is null);
        time.Seconds=3;
        var running=starting.Advance(time)!;
        Check.True(running is {Running:true,Reported:0,StartedAt:1700000003});
        time.Seconds=7;
        Check.True(running.Advance(time) is null);
        time.Seconds=8;
        var first=running.Advance(time)!;
        Check.Equal(5,first.Reported);
        time.Seconds=305;
        var delayed=first.Advance(time)!;
        Check.Equal(300,delayed.Reported);
        Check.Equal(running.StartedAt,delayed.StartedAt);
        Check.True(!delayed.Due(time));
        time.Seconds=4000;
        var final=delayed.Advance(time)!;
        Check.Equal(3600,final.Reported);
        Check.True(!final.Due(time));
        return Task.CompletedTask;
    }
    private static Task EntranceFlags()
    {
        var character=new LocalCharacter(735,0,"RAID",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"");
        var quests=LocalQuestState.Empty with {Cleared=LocalQuestState.Empty.Cleared.Add(1,7)};
        LocalCharacter With(LocalQuestState state)=>character with {Gameplay=character.Gameplay with {Quests=state}};
        var actor=With(quests);
        Check.Bytes([2,0,0,0,0,7],LocalQuestsModule.NativeCleared(actor with {Level=99}));
        var expected=new byte[4+12423];
        BinaryPrimitives.WriteUInt32LittleEndian(expected,12423);
        expected[5]=7;
        Check.Bytes(expected,LocalQuestsModule.NativeCleared(actor));
        Check.Equal((byte)1,LocalRaid.EntryFlags(actor)[12312]);
        Check.Equal((byte)1,LocalRaid.EntryFlags(actor)[12422]);
        var ranked=new LocalChannelState(LocalChannelKind.RankedDuel);
        var arcade=LocalQuestsModule.NativeCleared(actor,ranked);
        for(int id=2669;id<=2679;id++)Check.Equal((byte)(id is >=2670 and <=2678?1:0),arcade[4+id]);
        Check.Bytes(expected,LocalQuestsModule.NativeCleared(actor,new(LocalChannelKind.FreeDuel)));
        Check.Bytes(expected,LocalQuestsModule.NativeCleared(With(quests with
            {Active=quests.Active.Add(2672,new("training",[],ImmutableHashSet<string>.Empty))}),ranked));
        // 风铃 C34 后和重进无双频道时，下一环尚未接取，N342 必须保留两条链的真实进度。
        foreach((ushort first,ushort last) in new (ushort,ushort)[]{(2670,2674),(2675,2678)})
        {
            var state=quests;
            for(ushort id=first;id<last;id++)
            {
                state=state with {Cleared=state.Cleared.Add(id,1)};
                var current=With(state);
                Check.Bytes(LocalQuestsModule.NativeCleared(current),LocalQuestsModule.NativeCleared(current,ranked));
                Check.Equal((byte)0,LocalQuestsModule.NativeCleared(current,ranked)[4+id+1]);
            }
            var finished=With(state with {Cleared=state.Cleared.Add(last,1)});
            Check.Bytes(arcade,LocalQuestsModule.NativeCleared(finished,ranked));
        }
        Check.Equal(1,actor.Gameplay.Quests.Cleared.Count);
        Check.True(actor.Gameplay.Quests.Active.IsEmpty);
        var active=new LocalActiveQuest("active",[],ImmutableHashSet<string>.Empty);
        foreach(var state in new[]{quests with {Cleared=quests.Cleared.Add(12167,1)},
            quests with {Active=quests.Active.Add(12301,active)},quests with {Cleared=quests.Cleared.Add(12301,1).Add(12308,1)}})
        {
            var inStory=With(state);
            Check.Equal((byte)0,LocalQuestsModule.NativeCleared(inStory)[4+12312]);
            Check.Equal((byte)1,LocalRaid.EntryFlags(inStory)[12312]);
        }
        Check.Bytes(expected,LocalQuestsModule.NativeCleared(With(quests with {Active=quests.Active.Add(12312,active)})));
        var pending=quests with {Active=quests.Active.Add(12422,active),Cleared=quests.Cleared.Add(12312,3)};
        expected[4+12312]=3;
        Check.Bytes(expected,LocalQuestsModule.NativeCleared(With(pending)));
        expected[4+12422]=2;
        Check.Bytes(expected,LocalQuestsModule.NativeCleared(With(quests with {Cleared=pending.Cleared.Add(12422,2)})));
        // 希洛克交付后、流放者主线开始前，以及独立剧情中均不能预填下一条链的终点。
        var story=quests with {Cleared=quests.Cleared.Add(12312,1)};
        Check.Equal((byte)0,LocalQuestsModule.NativeCleared(With(story))[4+12422]);
        foreach(ushort id in new ushort[]{12350,12360,12363,12371,12392,12401,12403,12408,12411,12421,12428})
            foreach(var state in new[]{story with {Active=story.Active.Add(id,active)},story with {Cleared=story.Cleared.Add(id,1)}})
            {
                var inStory=With(state);
                Check.Equal((byte)0,LocalQuestsModule.NativeCleared(inStory)[4+12422]);
                Check.Equal((byte)1,LocalRaid.EntryFlags(inStory)[12422]);
                Check.Equal((byte)2,LocalQuestsModule.NativeCleared(With(state with {Cleared=state.Cleared.Add(12422,2)}))[4+12422]);
            }
        return Task.CompletedTask;
    }

    private static async Task SirocoStory()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        bool native=NativeGameCodec.Enabled,strict=ResourcePins.Strict;
        try
        {
            NativeGameCodec.Enabled=true;
            ResourcePins.Strict=!string.Equals(effective.Settings["Resources:StrictContentPins"],"false",StringComparison.OrdinalIgnoreCase);
            var catalog=new LocalQuestCatalog(resources);
            catalog.Prepare([12311,12312,12323,12350]);
            var story=catalog.Get(12312)!;
            Check.True(story is {Grade:"epic",Kind:LocalQuestKind.ReachRange,UnsupportedReason:null,
                NpcRangeTarget:{NpcId:100000374,Town:40,Area:3,X:515,Y:102}},story.UnsupportedReason??"Missing Grandis story target");
            Check.True(story.Required is [[12311],[12323]]);
            var towns=new LocalTownRoutes(resources);towns.Prepare();
            foreach(ushort prior in new ushort[]{12311,12323})
            {
                var f=await QuestCinematicTests.Fixture.Create("siroco-story-"+prior,catalog:catalog);
                f.Towns=towns;
                var actor=f.Account.Selected!;
                var first=actor with {Level=100};
                var push=NativeFinishedTemplates.AfterTownLoading.Single(p=>p.Opcode==342);
                var initial=NativeFinishedModule.PushBody(push,f.Account with {Selected=first},quests:catalog);
                Check.Equal((byte)0,initial[4+12312]);
                Check.Equal((byte)0,initial[4+12422]);
                var cleared=actor.Gameplay.Quests.Cleared.Add(3159,1).Add(12151,1).Add(12166,1).Add(12301,1)
                    .Add(prior==12311?(ushort)12303:(ushort)12315,1);
                await f.Save(actor with {Level=100,Gameplay=actor.Gameplay with {Quests=actor.Gameplay.Quests with {Cleared=cleared}}});
                await f.Position(76,0,474,234);
                await f.Reject(new LocalQuestAcceptCommand(12312));
                actor=f.Account.Selected!;
                await f.Save(actor with {Gameplay=actor.Gameplay with {Quests=actor.Gameplay.Quests with {Cleared=cleared.Add(prior,1)}}});
                actor=f.Account.Selected!;
                var rows=LocalQuestsModule.ProjectionPackets(actor,f.Assets,catalog);
                Check.Bytes(LocalQuestsPackets.Available(100,[12312]),rows.Single(p=>p.Opcode==21).Body);
                var flags=rows.Single(p=>p.Opcode==342).Body;
                Check.Equal((byte)1,flags[4+prior]);
                Check.Equal((byte)0,flags[4+12312]);
                Check.Equal((byte)0,flags[4+12422]);
                Check.Equal((byte)1,LocalRaid.EntryFlags(actor)[12312]);
                Check.True(!actor.Gameplay.Quests.Cleared.ContainsKey(12312));
                var accepted=await f.Apply(new LocalQuestAcceptCommand(12312),LocalGameplayStatus.Accepted);
                Check.Equal(1u,accepted.Remaining);
                await f.Apply(new LocalQuestAcceptCommand(12312),LocalGameplayStatus.Accepted);
                await f.Reject(new LocalQuestCompleteCommand(12312));
                await f.Reject(new LocalQuestAcceptCommand(12350));
                await f.Reconnect(Guid.NewGuid());
                actor=f.Account.Selected!;
                Check.True(actor.Gameplay.Quests.Active.ContainsKey(12312));
                Check.Equal((byte)0,LocalQuestsModule.NativeCleared(actor)[4+12312]);
                await f.Position(40,2,515,102);
                var away=await f.Apply(new LocalQuestTriggerCommand(12312,0,0),LocalGameplayStatus.Progressed);
                Check.Equal(1u,away.Remaining);
                await f.Position(40,3,515,102);
                await f.Apply(new LocalQuestTriggerCommand(12312,0,0),LocalGameplayStatus.Progressed);
                Check.True(LocalQuestTownRange.HasArrival(f.Account.Selected!.Gameplay.Quests.Active[12312],story));
                var gold=f.Assets.Gold;
                await f.Apply(new LocalQuestCompleteCommand(12312),LocalGameplayStatus.Completed);
                Check.Equal(gold+story.GoldAward,f.Assets.Gold);
                Check.True(f.Assets.Receipts.ContainsKey("quest:12312"));
                var once=f.Facts();
                await f.Apply(new LocalQuestCompleteCommand(12312),LocalGameplayStatus.Completed);
                Check.Equal(once,f.Facts());
                await f.Reconnect(Guid.NewGuid());
                var completed=f.Account.Selected!;
                Check.Equal((byte)1,LocalQuestsModule.NativeCleared(completed)[4+12312]);
                Check.Equal((byte)0,LocalQuestsModule.NativeCleared(completed)[4+12422]);
                await f.Apply(new LocalQuestAcceptCommand(12350),LocalGameplayStatus.Accepted);
            }
        }
        finally{NativeGameCodec.Enabled=native;ResourcePins.Strict=strict;}
    }

    private static async Task RaidReselection()
    {
        var f=await QuestCinematicTests.Fixture.Create("raid-reselection");
        await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        f.Sql("UPDATE local_entry_characters SET level=100");
        var templates=new LocalEntryTests.SyntheticTemplates();
        var hero=f.Account.Characters.Single() with {Level=100,Stats=templates.Get(0)!.Stats};
        var quests=LocalQuestState.Empty;
        var active=new LocalActiveQuest("active",[],ImmutableHashSet<string>.Empty);
        var completed=quests with {Cleared=quests.Cleared.Add(12312,3).Add(12422,2)};
        var pending=new LocalTutorialProgress(777,new string('A',64),new(38,0,1677,222,5));
        LocalCharacter Row(ushort id,LocalQuestState q,byte level=100,bool opening=false)=>hero with
        {
            Id=id,Name="TEST",Level=level,StorageSlot=(byte)(id-1),
            Gameplay=hero.Gameplay with {Quests=q,Tutorial=opening?pending:null}
        };
        var rows=LocalAccountSnapshot.Empty(Guid.NewGuid()) with {Characters=[
            Row(1,quests),Row(2,quests with {Active=quests.Active.Add(12312,active)}),
            Row(3,quests with {Active=quests.Active.Add(12422,active)}),Row(4,completed),
            Row(5,completed,99),Row(6,completed,opening:true)]};
        var previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=false;
            Check.Bytes(LocalEntryPackets.Roster(rows.Characters.Select(LocalEntryModule.View).ToArray()),LocalEntryModule.RosterBody(rows));
            NativeGameCodec.Enabled=true;
            var list=LocalEntryModule.RosterBody(rows);
            int offset=15;
            foreach(var pair in new (byte Siroco,byte Ozma)[]{(1,1),(0,1),(1,0),(1,1),(0,0),(0,0)})
            {
                // index + 4-byte ASCII name block + flags/job/grow/level/padding + no appearance rows
                offset+=17;
                Check.Equal((byte)0,list[offset++]);
                var tail=new byte[68];tail[36]=0x0C;tail[55]=pair.Siroco;tail[58]=pair.Ozma;tail[63]=1;
                Check.Bytes(tail,list.AsSpan(offset,68).ToArray());
                offset+=68;
            }
            Check.Equal(list.Length,offset+10);
            Check.True(rows.Characters[0].Gameplay.Quests.Cleared.IsEmpty);

            const string script="""
                [server]
                0
                19 `#ch.19` 22 `[town]` 0 0 0 0 0 0 100 0 0 0 0 ``
                501 `free` 13 `[pvp]`
                252 `ranked` 8 `[pvp]` 0 0 0 0 0 50 90 0 0 0 0 ``
                [/server]
                """;
            var catalog=LocalChannelCatalog.Parse(script,includeRaids:true);
            using var module=new LocalEntryModule(f.Store,catalog.ChannelScript,()=>10019,catalog,id=>10000+id);
            var routes=NativeFinishedModule.Routes(module.Routes()).Where(r=>r.Key.Transport==TransportKind.Game)
                .ToDictionary(r=>r.Key.Opcode,r=>r.Value);
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await using var old=new GameSession(8,new LocalAdventureExecutor(f.Store,AdventureStoreTests.Rules,new LocalEntryExecutor(f.Store,templates)));
            await using var replacement=new GameSession(8,new LocalAdventureExecutor(f.Store,AdventureStoreTests.Rules,new LocalEntryExecutor(f.Store,templates)));
            // The first owner returns to the roster on 76. The second opens
            // a new connection to 19 without an orderly C3 from the old owner.
            foreach(var kind in new[]{LocalChannelKind.Ozma,LocalChannelKind.Town})
            {
                var owner=kind==LocalChannelKind.Ozma?old:replacement;
                var frames=new List<WirePacket>();
                var context=new RouteContext(owner,(bytes,_)=>{
                    frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));
                    return ValueTask.CompletedTask;
                },(_,_)=>ValueTask.CompletedTask){ChannelId=kind==LocalChannelKind.Ozma?76:19,NativePartyNotices=true,NativeChannelInformation=true};
                async Task Dispatch(ushort opcode,byte[] body)
                {
                    frames.Clear();
                    var request=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,opcode,1,false,body,[]);
                    await routes[opcode].HandleAsync(request,context,timeout.Token);
                }
                await module.OpenedAsync(TransportKind.Game,context,timeout.Token);
                Check.True(frames.Single() is {Class:0,Opcode:1});
                await Dispatch(1554,[]);
                Check.True(owner.Snapshot.Get<LocalAccountSnapshot>()==null);
                if(owner==replacement)Check.True(old.Snapshot.Active);
                await Dispatch(1,[]);
                Check.Equal(kind==LocalChannelKind.Ozma?(byte)76:(byte)1,frames.Single(p=>p is {Class:1,Opcode:1}).Body[3]);
                if(kind==LocalChannelKind.Ozma)
                {
                    await Dispatch(4,[0,0]);
                    await Dispatch(120,[]);await Dispatch(120,[]);
                    await Dispatch(7,[]);
                    Check.True(frames.Single() is {Class:1,Opcode:7});
                }
                await Dispatch(8,[255,255,2]);
                var roster=frames.Single(p=>p is {Class:0,Opcode:2}).Body;
                int tailOffset=roster.Length-10-68;
                Check.Equal((byte)1,roster[tailOffset+55]);Check.Equal((byte)1,roster[tailOffset+58]);
                if(owner==replacement)
                {
                    // Finish the old socket cleanup after the new list but before the new selection.
                    Check.True(old.Completion.IsCompleted);
                    await module.ClosedAsync(TransportKind.Game,old);
                    // An abandoned extra connection must not retire the owner already showing the list.
                    await using var probe=new GameSession(8,new LocalEntryExecutor(f.Store,templates));
                    await module.OpenedAsync(TransportKind.Game,context with {Session=probe},timeout.Token);
                    await module.ClosedAsync(TransportKind.Game,probe);
                    Check.True(owner.Snapshot.Active);
                    var epoch=owner.Snapshot.Get<LocalAccountSnapshot>()!.Epoch;
                    await Dispatch(1,[]);
                    Check.Equal(0,frames.Count);
                    Check.Equal(epoch,owner.Snapshot.Get<LocalAccountSnapshot>()!.Epoch);
                    await Dispatch(4,[1,0]);
                    Check.Equal((byte)0,frames.Single(p=>p is {Class:1,Opcode:4}).Body[0]);
                    Check.Equal(LocalEntryPhase.CharacterList,owner.Snapshot.Get<LocalAccountSnapshot>()!.Phase);
                }
                await Dispatch(4,[0,0]);
                Check.Equal((byte)1,frames.Single(p=>p is {Class:1,Opcode:4}).Body[0]);
                await Dispatch(120,[]);await Dispatch(120,[]);
                Check.Equal(kind,owner.Snapshot.Get<LocalChannelState>()!.Kind);
                Check.Equal(LocalEntryPhase.TownReady,owner.Snapshot.Get<LocalAccountSnapshot>()!.Phase);
            }
            await module.ClosedAsync(TransportKind.Game,replacement);
        }
        finally{NativeGameCodec.Enabled=previous;}
    }

    private static Task Requests()
    {
        Check.True(!LocalRaidPackets.ReadyNotices(19).Any());
        foreach(int channel in new[]{67,68,76,78})
        {
            var ready=LocalRaidPackets.ReadyNotices(channel).ToArray();
            Check.True(ready.Select(n=>n.Opcode).SequenceEqual(channel==78?new ushort[]{1220,1762,1330}:new ushort[]{1220,1330}));
            foreach(var row in ready[..^1])Check.Bytes(new byte[16],row.Body);
        }
        var search=new byte[21];search[5]=5;search[8]=1;search[9]=7;
        Check.Equal((0u,(byte)7,""),LocalRaidPackets.ReadSearch(search));
        search[10]=54;search[11]=78;search[17]=3;
        Check.Equal((0u,(byte)7,"abc"),LocalRaidPackets.ReadSearch([..search,97,98,99]));
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadSearch(search));
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadSearch(search[..20]));
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadSearch([..search,97,98,99,100]));
        var squad=Convert.FromHexString("0705000000B9A5BCE1580100030700");
        var request=new LocalRaidCreateRequest(7,"攻坚X",1,0,3,7);
        Check.Equal(request,LocalRaidPackets.ReadCreate(squad));
        Check.Equal(request,LocalRaidPackets.ReadCreate(squad.AsSpan(0,squad.Length-1)));
        Check.Equal(new LocalRaidCreateRequest(6,"ABC123",0,0,0,7),
            LocalRaidPackets.ReadCreate(Convert.FromHexString("06060000004142433132330000000700")));
        Check.Equal(new LocalRaidCreateRequest(7,"X",1,4,3,0x34),
            LocalRaidPackets.ReadCreate(Convert.FromHexString("07010000005801040334")));
        var aligned=Convert.FromHexString("0707000000434F4D5041435401000007");
        Check.Equal(new LocalRaidCreateRequest(7,"COMPACT",1,0,0,7),LocalRaidPackets.ReadCreate(aligned));

        bool previous=NativeGameCodec.Enabled;
        NativeGameCodec.Enabled=true;
        try
        {
            _=LocalRaidModule.Routes().ToArray();
            var probe=BodyProbes.For(656)!;
            WirePacket? Select(byte[] padded)
            {
                var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,656,1,padded);
                return NativeGameCodec.LengthCandidates(raw)
                    .Select(bytes=>PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ClientToServer))
                    .FirstOrDefault(probe.Accepts);
            }
            Check.Bytes(aligned,Select(aligned)!.Body);
            Check.Bytes(squad[..^1],Select([..squad,0])!.Body);
            Check.True(Select([..squad,1]) is null);
            Check.True(Select([..squad[..^1],1,0]) is null);
            for(int i=0;i<squad.Length-1;i++)
                Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadCreate(squad.AsSpan(0,i)));
            foreach(string bad in new[]{"07FFFFFFFF580100030700","0701000000000100030700","0701000000580104033412",
                "0701000000810100030700","07010000000A0100030700","0701000000200100030700"})
                Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadCreate(Convert.FromHexString(bad)));
            Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadCreate([..squad,0]));
            Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadCreate([..squad,1]));
            Check.Equal((byte)0,LocalRaidPackets.ReadQuery([0]));
            Check.Equal((byte)1,LocalRaidPackets.ReadQuery([1]));
            Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadQuery([]));
            Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadQuery([2]));
            Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadQuery([0,0]));
            Check.Equal(0x085D1234u,LocalRaidPackets.ReadInspect([1,0x34,0x12,0x5D,8]));
            Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadInspect([0,0x34,0x12,0x5D,8]));
            Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadInspect([1,0x34,0x12,0x5D]));
            Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadInspect([1,0,0,0x5D,8]));
            Check.Equal((ushort)735,LocalRaidPackets.ReadLeave([0xDF,2]));
            Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadLeave([1]));
            Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadLeave([0,0]));
            Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadLeave([0xFF,0xFF]));
            LocalRaidPackets.ReadStart([]);
            Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadStart([0]));
        }
        finally{NativeGameCodec.Enabled=previous;}
        return Task.CompletedTask;
    }

    private static Task Roster()
    {
        const uint key=0x085D1234;
        var request=new LocalRaidCreateRequest(7,"攻坚X",1,0,3,7);
        var leader=new LocalRaidMember(735,"队长",9,0x25,97);
        // Synthetic key, title and leader. Each 74-byte member has its own name length and reserved tail.
        const string member="DF020004000000B6D3B3A40925010000000000FF0061"+
            "00000000000000000000000000000000FFFF00000000000000000000000000000000000000000000000000000000000000000000";
        const string header="34125D080000000034125D0805000000B9A5BCE1580700FF00000000010003000000070000000000";
        Check.Bytes(Convert.FromHexString(header+member+"01"+member),LocalRaidPackets.Roster(key,request,leader));
        const string started="34125D080000000034125D0805000000B9A5BCE15807020000000000010003000000070000000000";
        Check.Bytes(Convert.FromHexString(started+member+"01"+member),LocalRaidPackets.Roster(key,request,leader,started:true));
        Check.Bytes(Convert.FromHexString("010134125D0801"+member+"00"),LocalRaidPackets.Inspection(key,leader));
        Check.Bytes(Convert.FromHexString("0134125D08"),LocalRaidPackets.Created(key));
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.Roster(key,request with{Title=new string('团',128)},leader));
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.Inspection(key,leader with{Name=new string('团',16)}));
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.Roster(key,request,leader with{Actor=0}));
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.Created(0x085DFFFF));
        return Task.CompletedTask;
    }

    private static Task Responses()
    {
        var notices=LocalRaidPackets.QueryNotifications(735).ToArray();
        Check.True(notices.Select(n=>n.Opcode).SequenceEqual(new ushort[]{585,1434,1448,1449,1615}));
        Check.Bytes(Convert.FromHexString("01000000DF02000000"),notices[0].Body);
        Check.Bytes(Convert.FromHexString("01000000DF02010100"),LocalRaidPackets.QueryNotifications(735,true,1).First().Body);
        Check.Bytes(Convert.FromHexString("01000000DF0201FF7F"),LocalRaidPackets.QueryNotifications(735,true,uint.MaxValue).First().Body);
        Check.Bytes([0,0,0,0],LocalRaidPackets.QueryNotifications(null).First().Body);
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.QueryNotifications(ushort.MaxValue).First());
        var counters=new byte[64];
        counters[0]=4;counters[1]=2;counters[15]=3;counters[29]=6;counters[43]=7;
        Check.Bytes(counters,notices[1].Body);
        Check.Bytes(Convert.FromHexString("0100C74C9D0000000000A00F00000000"),notices[2].Body);
        Check.Bytes(Convert.FromHexString("0100C74C9D00000000008A0200000000"),notices[3].Body);
        Check.Bytes([0,0],notices[4].Body);
        Check.Bytes([1],LocalRaidPackets.QueryAccepted());
        Check.Bytes([0,2,0],LocalRaidPackets.StartRejected());
        Check.Bytes(Convert.FromHexString("01000000000000000000000000000000"),LocalRaidPackets.StartAccepted());
        Check.Bytes([],LocalRaidPackets.StartNotice());
        Check.Bytes(Convert.FromHexString("01FF0000000000000000000000000000"),LocalRaidPackets.StartingState());
        Check.Bytes(Convert.FromHexString("02000000000000000000000000000000"),LocalRaidPackets.RunningState());
        Check.Bytes([0,0x34,0x12],LocalRaidPackets.Rejected(0x1234));
        Check.Bytes([1,0],LocalRaidPackets.Left());
        Check.Bytes([0x34,0x12,0x5D,8,1,0,0,0],LocalRaidPackets.Removed(0x085D1234));
        Check.Bytes([0,0xFF],LocalRaidPackets.ClearedState());
        return Task.CompletedTask;
    }

    private static Task Ozma()
    {
        const uint start=0x60000000,entrance=400001551;
        var leader=new LocalRaidMember(735,"队长",9,0x25,100);
        var clock=new LocalRaidClock(start,0);
        var opening=LocalRaidPackets.OzmaNotices(clock,leader,opening:true).ToArray();
        Check.True(opening.Select(n=>n.Opcode).SequenceEqual(new ushort[]{583,570,572,584,574,2066,1615,1330}));
        Check.Bytes(Convert.FromHexString("01128AD7172C0100602C010000"),opening[0].Body);
        Check.Equal(801,opening[1].Body.Length);
        var symbols=new PacketReader(opening[1].Body);
        Check.Equal((byte)100,symbols.U8());
        int[] ids=[
            51,52,53,54,55,56,57,58,59,60,61,62,63,64,65,66,67,68,69,70,71,
            102,103,104,105,106,107,121,122,123,124,125,126,129,140,
            201,202,203,204,205,206,207,208,209,210,211,212,213,214,215,216,217,218,219,220,221,222,223,
            227,228,229,230,231,232,233,234,235,236,237,238,239,240,241,242,
            245,246,247,248,249,250,251,252,253,254,255,256,257,258,259,260,261,262,263,264,
            300,301,302,303,304,305];
        foreach(int id in ids)
        {
            Check.Equal(id,symbols.I32());
            Check.Equal(id is 107 or 129?1:0,symbols.I32());
        }
        symbols.End();
        CheckBoard(opening[2].Body,0,false);
        Check.Bytes(Convert.FromHexString("00100E0000"),opening[3].Body);
        Check.Bytes(LocalRaidPackets.RunningState(),opening[4].Body);
        Check.Bytes(Convert.FromHexString("01000000DF020000640000006400000000"),opening[5].Body);
        Check.Bytes(Convert.FromHexString("01000B000000010004000000B6D3B3A400000000"),opening[6].Body);
        Check.Bytes(Convert.FromHexString("01010000000000000000000000000000"),opening[7].Body);

        var tick=LocalRaidPackets.OzmaNotices(clock with{ElapsedSeconds=5},leader).ToArray();
        Check.True(tick.Select(n=>n.Opcode).SequenceEqual(new ushort[]{583,572,584,2066}));
        Check.Bytes(Convert.FromHexString("01128AD7172C01006027010000"),tick[0].Body);
        CheckBoard(tick[1].Body,0,false);
        Check.Bytes(Convert.FromHexString("000B0E0000"),tick[2].Body);
        Check.Bytes(opening[5].Body,tick[3].Body);

        var inDungeon=clock with{CurrentDungeon=entrance,ElapsedSeconds=299};
        var entry=LocalRaidPackets.OzmaNotices(inDungeon,leader,includeParticipants:true,includeStatus:true).ToArray();
        Check.True(entry.Select(n=>n.Opcode).SequenceEqual(new ushort[]{571,583,572,584,2066,1330}));
        Check.Bytes(Convert.FromHexString("010F8AD7170101DF02"),entry[0].Body);
        Check.Bytes(Convert.FromHexString("01128AD7172C01006001000000"),entry[1].Body);
        CheckBoard(entry[2].Body,entrance,false);
        var unlock=LocalRaidPackets.OzmaNotices(inDungeon with{ElapsedSeconds=300},leader,includeStatus:true).ToArray();
        Check.True(unlock.Select(n=>n.Opcode).SequenceEqual(new ushort[]{583,572,584,2066,1330}));
        Check.Bytes(Convert.FromHexString("02128AD717580200602C010000"),unlock[0].Body);
        CheckBoard(unlock[1].Body,entrance,true);
        Check.Bytes(Convert.FromHexString("00E40C0000"),unlock[2].Body);
        var fourth=LocalRaidPackets.OzmaNotices(inDungeon with{ElapsedSeconds=1199},leader).ToArray();
        Check.Bytes(Convert.FromHexString("02128AD717B004006001000000"),fourth[0].Body);
        var fifth=LocalRaidPackets.OzmaNotices(inDungeon with{ElapsedSeconds=1200},leader).ToArray();
        Check.Bytes(Convert.FromHexString("01128AD717DC0500602C010000"),fifth[0].Body);
        CheckBoard(fifth[1].Body,entrance,true);
        var stop=LocalRaidPackets.OzmaNotices(inDungeon with{ElapsedSeconds=1500},leader).ToArray();
        Check.True(stop.Select(n=>n.Opcode).SequenceEqual(new ushort[]{572,584,2066}));
        CheckBoard(stop[0].Body,entrance,true);
        var last=LocalRaidPackets.OzmaNotices(inDungeon with{ElapsedSeconds=3600},leader).ToArray();
        Check.True(last.Select(n=>n.Opcode).SequenceEqual(new ushort[]{572,584,2066}));
        Check.Bytes(new byte[5],last[1].Body);

        foreach(var bad in new LocalRaidClock[]{new(0,0),new(uint.MaxValue,0),new(start,-1),new(start,3601),new(start,0,1)})
            Check.Throws<ProtocolException>(()=>LocalRaidPackets.OzmaNotices(bad,leader).ToArray());
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.OzmaNotices(inDungeon,leader,opening:true).ToArray());
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.OzmaNotices(clock,leader,includeParticipants:true).ToArray());
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.OzmaNotices(clock,leader with{Actor=0}).ToArray());
        return Task.CompletedTask;

        static void CheckBoard(byte[] body,uint current,bool unlocked)
        {
            Check.Equal(86,body.Length);
            Check.Equal((byte)0,body[0]);
            Check.Equal((byte)16,body[1]);
            uint[] rooms=[100000593,100000594,100000595,100000596,100000598,100000599,100000600,100000601,
                100000603,100000604,100000605,100000606,400001551,400001552,400001553,400001554];
            for(int i=0;i<rooms.Length;i++)
            {
                Check.Equal(rooms[i],BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(2+i*5)));
                Check.Equal((byte)(i<3||i==12||i==15&&unlocked?0:2),body[6+i*5]);
            }
            Check.Equal(current,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(82)));
        }
    }
}

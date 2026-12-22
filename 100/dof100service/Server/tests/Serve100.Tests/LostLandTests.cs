using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LostLandTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        foreach(var test in LostLandChestTests.Cases())yield return test;
        foreach(var test in LostLandShopTests.Cases())yield return test;
        foreach(var test in LostLandQuestTests.Cases())yield return test;
        yield return("Lost Land TCP Joann through island drops chest capsule timeout and town return",LostLandRouteTests.Tcp);
        yield return("Lost Land TCP death revive and timeout between rooms still permits return",LostLandRouteTests.LoadingTimeout);
        yield return("Lost Land TCP disconnect keeps rewards and spent admission without resuming old island",LostLandRouteTests.Disconnect);
        yield return("Lost Land Joann five clears consume only on a committed eligible award",LocalDungeonSettlementTests.JoannClear);
        yield return("Lost Land ticket and free entry share a character ledger across rollback reconnect and 06 reset",Admission);
        yield return("Lost Land three layouts preserve actors and open only the qualifying guard route",Routes);
        yield return("Lost Land first load clock grouped placements night hunter and visit replay",Spawns);
    }

    private sealed class Clock:TimeProvider
    {
        public long Milliseconds;
        public override long TimestampFrequency=>1000;
        public override long GetTimestamp()=>Milliseconds;
    }
    private sealed class Pick(int tower):Random
    {
        public override int Next(int minValue,int maxValue)
        {Check.Equal(11247,minValue);Check.Equal(11250,maxValue);return tower;}
    }
    private static readonly DateTimeOffset Now=new(2026,12,22,5,59,0,TimeSpan.FromHours(8));
    private static readonly LocalChannelState Town=new(LocalChannelKind.Town,true);

    private static async Task<QuestCinematicTests.Fixture> Camp(string test)
    {
        var f=await QuestCinematicTests.Fixture.Create("land-"+test);
        await f.Save(f.Account.Selected! with {Level=25});await f.Position(40,0,845,155);
        return f;
    }
    private static async Task Commit(QuestCinematicTests.Fixture f,LocalAssetsSnapshot next)
    {
        using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default);
        write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
    }
    private static async Task<LocalLostLandRun> Open(QuestCinematicTests.Fixture f,Clock clock,int tower)
    {
        var run=Guid.NewGuid();
        var next=LocalLostLandAdmission.PlanEntry(f.Account,f.Assets,run,Now,Town,true,new Pick(tower));
        Check.Throws<InvalidDataException>(()=>LocalLostLandAdmission.Open(f.Account,next,run,clock));
        await Commit(f,next);
        return LocalLostLandAdmission.Open(f.Account,f.Assets,run,clock);
    }

    private static async Task Admission()
    {
        var f=await Camp("admit");
        LocalAssetsSnapshot Enter(Guid id)=>LocalLostLandAdmission.PlanEntry(f.Account,f.Assets,id,Now,Town,true);
        LocalLostLandCount Left()=>LocalLostLandAdmission.Read(f.Assets,Now);
        Check.Equal(new LocalLostLandCount(true,false),Left());
        await f.Save(f.Account.Selected! with {Level=24});
        Check.Throws<InvalidDataException>(()=>Enter(Guid.NewGuid()));
        await f.Save(f.Account.Selected! with {Level=25});await f.Position(40,1,845,155);
        Check.Throws<InvalidDataException>(()=>Enter(Guid.NewGuid()));
        await f.Position(40,0,845,155);
        Check.Throws<InvalidDataException>(()=>LocalLostLandAdmission.PlanEntry(f.Account,f.Assets,Guid.NewGuid(),Now,Town,false));
        Check.Throws<InvalidDataException>(()=>LocalLostLandAdmission.PlanEntry(f.Account,f.Assets,Guid.NewGuid(),Now,
            new(LocalChannelKind.Oculus,true),true));
        LocalAssetGrant Ticket(uint id)=>new(new(id,LocalItemKind.Stackable,57,104,ushort.MaxValue,100,0,1,1,new string('A',64)),1,new(0,0));
        await Commit(f,LocalAssetMutations.PlanGrant(f.Account,f.Assets,Ticket(10093452),Ticket(10147358)));
        var first=f.Assets.Items.Single(i=>i.Template.TemplateId==10093452);
        var second=f.Assets.Items.Single(i=>i.Template.TemplateId==10147358);
        LocalAssetsSnapshot Buy(LocalItemAsset item)=>LocalLostLandAdmission.PlanTicket(f.Account,f.Assets,Guid.NewGuid(),Now,item.Slot,item.InstanceId);
        Check.Throws<InvalidDataException>(()=>Buy(first with {Slot=second.Slot}));
        var planned=Buy(first);
        using(var discard=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,planned,default)){}
        Check.True(LocalItemRules.SameAssets(f.Assets,await f.Store.ReadAssetsAsync(f.Account,default)));
        await Commit(f,planned);
        Check.True(f.Assets.Items.All(i=>i.InstanceId!=first.InstanceId));Check.Equal(new LocalLostLandCount(true,true),Left());
        Check.Throws<InvalidDataException>(()=>Buy(second));
        var free=Guid.NewGuid();await Commit(f,Enter(free));Check.Equal(new LocalLostLandCount(false,true),Left());
        Check.Throws<InvalidDataException>(()=>Enter(free));
        await f.Reconnect(Guid.NewGuid());
        Check.Throws<InvalidDataException>(()=>LocalLostLandAdmission.Open(f.Account,f.Assets,free));
        Check.Equal(new LocalLostLandCount(false,true),Left());
        await Commit(f,Enter(Guid.NewGuid()));Check.Equal((byte)0,Left().Remaining);
        Check.Throws<InvalidDataException>(()=>Enter(Guid.NewGuid()));
        await Commit(f,Buy(second));Check.Equal(new LocalLostLandCount(false,true),Left());
        Check.Equal(new LocalLostLandCount(true,false),LocalLostLandAdmission.Read(f.Assets,Now.AddMinutes(1)));
        Check.Throws<InvalidDataException>(()=>LocalLostLandAdmission.Read(f.Assets,Now.AddDays(-1)));
        var key=f.Assets.Receipts.Keys.First(k=>k.StartsWith("lost-land:",StringComparison.Ordinal));
        var tampered=f.Assets with {Receipts=f.Assets.Receipts.SetItem(key,f.Assets.Receipts[key] with {Result="{}"})};
        Check.Throws<InvalidDataException>(()=>LocalLostLandAdmission.Read(tampered,Now));
        Check.Bytes([160,15,0,0,2,255],LocalLostLandPackets.Count(2));
        Check.Throws<ProtocolException>(()=>LocalLostLandPackets.Count(3));
    }

    private static LocalLostLandRun Step(LocalAccountSnapshot a,LocalLostLandRun r,LocalDungeonRoom next)
    {
        var move=r.Move(a,r.Visit,new(next.X,next.Y));
        return move.Load(a,move.Visit);
    }

    // Explore the actual movement transitions, not just a static adjacency table.
    private static Dictionary<uint,LocalLostLandRun> Reach(LocalAccountSnapshot a,LocalLostLandRun start)
    {
        var reached=new Dictionary<uint,LocalLostLandRun>{{start.Room.MapId,start}};
        var queue=new Queue<LocalLostLandRun>();queue.Enqueue(start);
        while(queue.TryDequeue(out var run))
            foreach(var next in run.Exits)
            {
                if(reached.ContainsKey(next.MapId))continue;
                var visit=Step(a,run,next);reached.Add(next.MapId,visit);queue.Enqueue(visit);
            }
        return reached;
    }

    private static async Task Routes()
    {
        int index=0;
        foreach(int tower in new[]{11247,11248,11249})
        {
            var f=await Camp("route");var clock=new Clock();var pending=await Open(f,clock,tower);
            var a=f.Account;var loaded=pending.Load(a,pending.Visit);
            Check.Equal((uint)tower,loaded.Tower);Check.Equal((uint)11200,loaded.Room.MapId);
            Check.Equal(86,loaded.Rooms.Count());Check.Equal(591,loaded.Rooms.Sum(r=>r.Monsters.Length));
            Check.True(loaded.Rooms.All(r=>r.Monsters.All(m=>m.Level>0)));
            Check.Equal(85,Reach(a,loaded).Count);
            Check.Throws<InvalidDataException>(()=>loaded.Move(a,loaded.Visit,new(7,0)));
            Check.Throws<InvalidDataException>(()=>loaded.Move(a,loaded.Visit,new(9,6)));
            Check.Throws<LocalEntryLeaseException>(()=>loaded.Load(a with {Epoch=a.Epoch+1},loaded.Visit));
            var dead=loaded.Defeat(a,loaded.Visit,804);
            var exit=Step(a,dead,dead.Exits.First(r=>r.MapId==11251));
            var back=Step(a,exit,loaded.Room);
            Check.True(!back.Living.ContainsKey(804));Check.Equal(2,back.Living.Count);
            Check.Throws<LocalEntryLeaseException>(()=>back.Defeat(a,loaded.Visit,805));
            Check.Throws<InvalidDataException>(()=>back.Defeat(a,back.Visit,804));
            Check.Throws<InvalidDataException>(()=>back.Defeat(a,back.Visit,452));
            var captains=new (uint Map,uint Code,uint Guard)[]{
                (11219,69646,69700),(38045,69584,69701),(38047,69591,69708),
                (38000,69625,69702),(38062,69660,69703),(11232,69619,69704)};
            // Both forest routes satisfy the regional key independently.
            foreach(var target in captains.Skip(index).Take(2))
            {
                var run=back;
                foreach(var step in captains.Where(p=>p!=target&&p.Map!=(target.Map==38047?38045:38047)).Append(target))
                {
                    run=Reach(a,run)[step.Map];
                    ushort guard=run.Living.Single(pair=>pair.Value.Code==step.Guard).Key;
                    Check.Throws<InvalidDataException>(()=>run.Defeat(a,run.Visit,guard));
                    run=run.Defeat(a,run.Visit,run.Living.Single(pair=>pair.Value.Code==step.Code).Key);
                }
                Check.True(run.GuardsUnlocked);Check.True(run.TowerFrom is null);
                Check.Throws<InvalidDataException>(()=>run.Move(a,run.Visit,new(7,0)));
                run=run.Defeat(a,run.Visit,run.Living.Single(pair=>pair.Value.Code==target.Guard).Key);
                Check.Equal(target.Map,run.TowerFrom!.Value);
                var all=Reach(a,run);Check.Equal(86,all.Count);
                var other=all[target.Map==11219?11232u:11219u];
                Check.Throws<InvalidDataException>(()=>other.Move(a,other.Visit,new(7,0)));
                var top=all[run.Tower];Check.Equal(target.Map,top.Exits.Single().MapId);
                Check.Throws<InvalidDataException>(()=>Step(a,top,other.Room));
                Check.Equal(target.Map,Step(a,top,run.Room).Room.MapId);
            }
            index+=2;
        }
    }
    private static async Task Spawns()
    {
        var f=await Camp("clock");var clock=new Clock();var run=await Open(f,clock,11247);
        var a=f.Account;
        var input=new PacketWriter(19).U16(0).U32(69639).U32(48).U32(18234).U32(77).U8(2).Bytes();
        var (monster,token,source,field,count)=LocalLostLandPackets.ReadSummon(input);
        Check.Throws<ProtocolException>(()=>LocalLostLandPackets.ReadSummon(input.AsSpan(1)));
        Check.Throws<ProtocolException>(()=>LocalLostLandPackets.ReadSummon(input.Append((byte)0).ToArray()));
        var group=new LocalLostLandSpawn(monster,token,source,field,count);
        var hunter=new LocalLostLandSpawn(59822,68,37246,0,1);
        LocalLostLandWave Spawn(LocalLostLandSpawn request)
        {
            var pair=run.Summon(a,run.Visit,request);run=pair.Run;return pair.Wave;
        }
        clock.Milliseconds=5000;Check.Equal(0L,run.Time.ElapsedMs);
        Check.Throws<InvalidDataException>(()=>Spawn(group));
        run=run.Load(a,run.Visit);
        void At(long ms)=>clock.Milliseconds=5000+ms;
        At(29749);Check.Throws<InvalidDataException>(()=>Spawn(group));
        At(29750);Check.Throws<InvalidDataException>(()=>Spawn(group with {Count=3}));
        Check.Throws<InvalidDataException>(()=>Spawn(group with {Monster=69640}));
        Check.Throws<InvalidDataException>(()=>Spawn(group with {Source=18233}));
        var wave=Spawn(group);Check.Equal((ushort)8000,wave.First);Check.Equal((byte)20,wave.Level);
        Check.Equal(wave,Spawn(group));Check.Equal(5,run.Living.Count);
        Check.Bytes([1,48,0,0,0,2,64,31,7,16,1,0,0,20,0,65,31,7,16,1,0,0,20,0],
            LocalLostLandPackets.Summoned(token,wave.First,monster,wave.Level,count));
        Check.Bytes([0,48,0,0,0],LocalLostLandPackets.Reject(token));
        Check.Throws<InvalidDataException>(()=>Spawn(group with {Field14=99}));
        run=run.Defeat(a,run.Visit,wave.First);
        Check.Throws<InvalidDataException>(()=>Spawn(group));
        At(59749);Check.Throws<InvalidDataException>(()=>Spawn(group with {Token=49}));
        At(59750);Check.Equal((ushort)8002,Spawn(group with {Token=49}).First);
        At(119999);Check.True(!run.Time.Night);Check.Throws<InvalidDataException>(()=>Spawn(hunter));
        var nightOnly=new LocalLostLandSpawn(69599,88,18284,0,1);
        var forest=Reach(a,run)[11204];
        Check.Throws<InvalidDataException>(()=>forest.Summon(a,forest.Visit,nightOnly));
        At(120000);Check.True(run.Time.Night);Check.True(run.ActiveHunter is null);
        Check.True(ReferenceEquals(run,run.Load(a,run.Visit)));
        var chase=Spawn(hunter);Check.Equal((byte)85,chase.Level);Check.Equal(chase.First,run.ActiveHunter!.Value);
        Check.Equal(chase,Spawn(hunter));
        Check.Throws<InvalidDataException>(()=>Spawn(hunter with {Token=69}));
        Check.Throws<InvalidDataException>(()=>run.Defeat(a,run.Visit,chase.First));
        run=run.RemoveHunter(a,run.Visit,chase.First);
        Check.Throws<InvalidDataException>(()=>Spawn(hunter));
        At(150000);Check.Equal((uint)69599,forest.Summon(a,forest.Visit,nightOnly).Wave.Request.Monster);
        Spawn(hunter with {Token=69});
        At(240000);Check.True(!run.Time.Night&&run.ActiveHunter is null);
        var start=run.Room;run=Step(a,run,run.Exits.First(r=>r.MapId==11251));run=Step(a,run,start);
        Check.Equal(3,run.Living.Count);
        At(270000);Check.Throws<InvalidDataException>(()=>Spawn(group with {Token=49}));
        Check.Equal((ushort)8006,Spawn(group with {Token=50}).First);
        At(1500000);Check.Equal(5,run.Time.MinutesLeft);
        At(1799999);Check.Equal(1,run.Time.MinutesLeft);Check.True(!run.Time.Expired);
        At(1800000);Check.True(run.Time.Expired);Check.Equal(0,run.Time.MinutesLeft);
        Check.Throws<InvalidDataException>(()=>run.Load(a,run.Visit));
        Check.Throws<InvalidDataException>(()=>run.Move(a,run.Visit,new(7,9)));
        Check.Throws<InvalidDataException>(()=>run.Defeat(a,run.Visit,805));
        Check.Throws<InvalidDataException>(()=>Spawn(group with {Token=51}));
    }
}

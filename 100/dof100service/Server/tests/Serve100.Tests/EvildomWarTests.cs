using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class EvildomWarTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Evildom clear reward commits once to SQLite and never half grants",RewardStorage);
        yield return("Evildom hard maze repair is narrow and hidden roll preserves five roles",Hidden);
        yield return("Evildom rotten street remains selectable when the laboratory replaces its encounter",RottenStreet);
        yield return("Evildom rotten street PVF accepts all four supported mode entrances",RottenStreetMaps);
        yield return("Evildom live node expiry rejects late boss and retains return identity",Expiry);
        yield return("Evildom native stones, rune, booster and unopened box commit with one receipt",()=>NativeRewards(false));
        yield return("Evildom full bag sends the original boxes together by mail without duplicate stones",()=>NativeRewards(true));
        yield return("Evildom member joins the leader's war and follows into the same map",Members);
        yield return("Evildom reward table draws each card kind once by weight",RewardTable);
        yield return("Evildom N1659 keeps state, subtype, seconds and complete five-row snapshot",SnapshotVector);
        yield return("Evildom N1661 writes elapsed time, member slots and thirteen-byte reward rows",ResultVector);
        yield return("Evildom N537, C1644 and C1645 keep the native fixed bodies",FixedVectors);
        yield return("Evildom party, start, node entry, clear and final movie follow one frozen route",Flow);
        yield return("Evildom final node stays sealed until key and seal nodes are cleared",FinalSealed);
        yield return("Evildom solo retreat reopens the throne on the same challenge",SoloRetreat);
        yield return("PVF entry limits drive Hope, Evildom and Black Crow admission quotas",EntryLimits);
    }

    private static Task EntryLimits()
    {
        byte hopeDaily=LocalOperationHope.DailyLimit,hopeWeekly=LocalOperationHope.WeeklyLimit;
        byte warDaily=LocalEvildomWarAdmission.DailyLimit,warWeekly=LocalEvildomWarAdmission.WeeklyLimit;
        byte crowDaily=LocalBlackCrowCounts.DailyLimit,crowWeekly=LocalBlackCrowCounts.WeeklyLimit;
        byte preyWeekly=LocalClassicRewards.PreyWeeklyLimit,fiendWeekly=LocalClassicRewards.FiendwarWeeklyLimit;
        byte sirocoWeekly=LocalSirocoRun.WeeklyLimit,sirocoHard=LocalSirocoRun.HardWeeklyLimit,ozmaWeekly=LocalOzmaRun.WeeklyLimit;
        try
        {
            var assets=new LocalAssetsSnapshot(Guid.Empty,0,0,0,[]);
            var now=DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
            LocalOperationHope.SetEntryLimits(7,31);
            Check.Equal((byte)7,LocalOperationHope.DailyLimit);Check.Equal((byte)31,LocalOperationHope.WeeklyLimit);
            Check.Equal(((byte)7,(byte)31),LocalHopeAdmission.Remaining(assets,now));
            LocalEvildomWarAdmission.SetEntryLimits(2,3);
            Check.Equal(new LocalEvildomWarCounts(2,3),LocalEvildomWarAdmission.Read(assets,now));
            LocalBlackCrowCounts.SetEntryLimits(2,4);
            Check.Equal(new LocalBlackCrowCounts(2,4,LocalBlackCrowCounts.RewardLimit),LocalBlackCrowCounts.Read(assets,now));
            LocalClassicRewards.SetWeeklyLimit(true,1);
            Check.Equal((byte)1,LocalClassicRewards.WeeklyLimit(new LocalClassicRaidRun(true,false)));
            LocalSirocoRun.SetWeeklyLimits(3,2);
            Check.Equal((byte)3,LocalSirocoRun.WeeklyLimit);Check.Equal((byte)2,LocalSirocoRun.HardWeeklyLimit);
            Check.Equal(1,LocalSirocoRun.NextWeeklyOrdinal(assets,now));Check.Equal(1,LocalSirocoRun.NextHardWeeklyOrdinal(assets,now));
            LocalOzmaRun.SetWeeklyLimit(1);
            Check.Equal((byte)1,LocalOzmaRun.WeeklyLimit);Check.Equal(1,LocalOzmaRun.NextWeeklyOrdinal(assets,now));
            Check.Throws<InvalidDataException>(()=>LocalOperationHope.SetEntryLimits(0,30));
            Check.Throws<InvalidDataException>(()=>LocalEvildomWarAdmission.SetEntryLimits(1,256));
            Check.Throws<InvalidDataException>(()=>LocalBlackCrowCounts.SetEntryLimits(1,-1));
            Check.Throws<InvalidDataException>(()=>LocalClassicRewards.SetWeeklyLimit(true,0));
            Check.Throws<InvalidDataException>(()=>LocalSirocoRun.SetWeeklyLimits(1,0));
            Check.Throws<InvalidDataException>(()=>LocalOzmaRun.SetWeeklyLimit(256));
        }
        finally
        {
            LocalOperationHope.SetEntryLimits(hopeDaily,hopeWeekly);
            LocalEvildomWarAdmission.SetEntryLimits(warDaily,warWeekly);
            LocalBlackCrowCounts.SetEntryLimits(crowDaily,crowWeekly);
            LocalClassicRewards.SetWeeklyLimit(true,preyWeekly);LocalClassicRewards.SetWeeklyLimit(false,fiendWeekly);
            LocalSirocoRun.SetWeeklyLimits(sirocoWeekly,sirocoHard);LocalOzmaRun.SetWeeklyLimit(ozmaWeekly);
        }
        return Task.CompletedTask;
    }

    private static Task SnapshotVector()
    {
        Check.Bytes(Convert.FromHexString("00000000000000000000"),LocalEvildomWarPackets.Snapshot(0,0,0,[]));
        var body=LocalEvildomWarPackets.Snapshot(2,0,2995,[new(5416,0,4,0),new(5417,0,1,2),new(5418,0,0,1),new(5419,0,3,0),new(5420,0,2,0)]);
        Check.Equal(45,body.Length);
        Check.Bytes(Convert.FromHexString("0200B30B000005000000"+"28150000000400"+"29150000000102"+"2A150000000001"+"2B150000000300"+"2C150000000200"),body);
        Check.Throws<ProtocolException>(()=>LocalEvildomWarPackets.Snapshot(2,0,-1,[]));
        Check.Throws<ProtocolException>(()=>LocalEvildomWarPackets.Snapshot(2,0,0,[new(uint.MaxValue,0,0,0)]));
        return Task.CompletedTask;
    }

    private static Task ResultVector()
    {
        Check.Bytes(Convert.FromHexString("E803000001"+"0000"),LocalEvildomWarPackets.Result(1000,[new(0,[])]));
        var body=LocalEvildomWarPackets.Result(61000,[new(0,[new(1,490014021,3,0),new(0,10310785,1,7)])]);
        Check.Equal(5+2+26,body.Length);
        Check.Bytes(Convert.FromHexString("48EE000001"+"0002"+"01"+"4505351D"+"03000000"+"00000000"+"00"+"81549D00"+"01000000"+"07000000"),body);
        Check.Throws<ProtocolException>(()=>LocalEvildomWarPackets.Result(0,[new(0,[]),new(1,[]),new(2,[]),new(3,[]),new(4,[])]));
        return Task.CompletedTask;
    }

    private static Task FixedVectors()
    {
        Check.Bytes(Convert.FromHexString("341500000101"),LocalEvildomWarPackets.Remaining(5428,1,1));
        LocalEvildomWarPackets.ReadStart([]);
        Check.Throws<ProtocolException>(()=>LocalEvildomWarPackets.ReadStart([0]));
        LocalEvildomWarPackets.ReadMovieClosed([1]);
        Check.Throws<ProtocolException>(()=>LocalEvildomWarPackets.ReadMovieClosed([0]));
        Check.Throws<ProtocolException>(()=>LocalEvildomWarPackets.ReadMovieClosed([1,0]));
        Check.Bytes([1],LocalEvildomWarPackets.Accepted());
        Check.Bytes([0,3,1],LocalEvildomWarPackets.Rejected(259));
        return Task.CompletedTask;
    }

    private static Task RewardTable()
    {
        const string text="[reward group items]\n0 0 1 10 4 5000 0 1 10 5 5000 1 0 20 15 10000 3 0 -1 0 9372 3 1 30 1 500 \n[/reward group items]\n"
            +"[reward group items]\n1 2 1 20 1 100 \n[/reward group items]\n[reward data list]\n6 0 \n[/reward data list]\n[reward data list]\n4 0 1 \n[/reward data list]";
        var table=Serve100.Infrastructure.Resources.LocalEvildomWarCatalog.Rewards(text);
        Check.Equal(1,table[6].Length);Check.Equal(2,table[4].Length);
        // 三种牌型各抽一次：权重边界落在下一行，-1 表示没有。
        var draws=new Queue<uint>([5000,0,9371]);
        Check.Equal("0:10x5 1:20x15",string.Join(' ',LocalEvildomWarRewards.Roll(table[6],draws.Dequeue).Select(r=>$"{r.Kind}:{r.Item}x{r.Count}")));
        draws=new([4999,0,9372,0]);
        Check.Equal("0:10x4 1:20x15 3:30x1 2:20x1",string.Join(' ',LocalEvildomWarRewards.Roll(table[4],draws.Dequeue).Select(r=>$"{r.Kind}:{r.Item}x{r.Count}")));
        draws=new([0,0,9872,100]);
        Check.Equal("10,20",string.Join(',',LocalEvildomWarRewards.Roll(table[4],draws.Dequeue).Select(r=>r.Item)));
        return Task.CompletedTask;
    }

    private sealed class RewardTemplates(bool narrow=false):ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint template)=>template==30?null
            :new(template,LocalItemKind.Stackable,121,narrow?(ushort)121:(ushort)176,ushort.MaxValue,uint.MaxValue,0,1,ushort.MaxValue,new string('B',64));
    }
    private sealed class WarStones:ILocalTalismanCatalog
    {
        public LocalRuneBox? Box(uint id)=>id switch{10310783=>new(id,1,0),10310786=>new(id,0,0),_=>null};
        public int EquipmentRarity(uint id)=>0;
        public LocalTalismanRules Rules {get;}=new(
            [new(100400002,1,3,0,1,15,95,0),new(100400003,0,2,0,1,16,95,1)],[],
            [new(1,0,10000,[(3,10000)]),new(0,0,10000,[(2,10000)])],[]);
    }

    private static async Task NativeRewards(bool narrow)
    {
        var source=await LocalGmGameTests.New("evildom-native",weight:1000000);
        string path=Path.Combine(Program.Work,"evildom-"+Guid.NewGuid().ToString("N"),"players.sqlite3");
        await SqliteStateStore.CreatePlayersAsync(path,source.Path,null,default);
        var store=SqliteStateStore.OpenPlayers(path,Path.GetDirectoryName(path)!);
        await store.InitializeLocalEntryAsync(default);
        var now=new DateTimeOffset(2026,12,24,12,0,0,TimeSpan.FromHours(8));
        var templates=new RewardTemplates(narrow);
        var mode=new Fixture().Mode;
        var rules=new LocalEvildomWarRules(ImmutableDictionary<ushort,LocalEvildomWarMode>.Empty.Add(6,mode))
        {
            Talismans=new WarStones(),
            Rewards=ImmutableDictionary<ushort,ImmutableArray<ImmutableArray<LocalEvildomWarRewardRow>>>.Empty.Add(6,
                [[new(0,1,10310783,2,10000),new(1,0,10310786,15,10000),new(2,1,10310786,1,10000),new(3,1,10310788,1,10000)]]),
            Boosters=ImmutableDictionary<uint,ImmutableArray<LocalEvildomWarBooster>>.Empty.Add(10310788,
                LocalEvildomWarCatalog.Booster("[etc]\n1 10310789 1000 1 10310791 1000 1\n[/etc]")),
            PrepareBooster=templates.Get
        };
        await using var session=new GameSession(8,new Seed(new LocalEvildomWarExecutor(rules,new Unused(),()=>now,()=>0,store,templates)));
        LocalAccountSnapshot a;
        using(var login=await store.PrepareLoginAsync(session.Id,default)){login.Commit();a=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(a,a with {Phase=LocalEntryPhase.TownReady,Selected=a.Characters.Single()},false,default))
        {select.Commit();a=select.Proposed;}
        var assets=await store.ReadAssetsAsync(a,default);
        using(var save=await store.PrepareGameplayChangeAsync(a,assets,a.Selected! with {Level=100},assets,default))
        {save.Commit();a=save.ProposedAccount;}
        await session.SubmitAsync(new SeedCommand(a));
        await session.SubmitAsync(new SeedCommand(new LocalChannelState(LocalChannelKind.Town){SelectionGeneration=1}));
        await session.SubmitAsync(new LocalEvildomWarCreateCommand(6,1));
        var start=(LocalEvildomWarOutcome)(await session.SubmitAsync(new LocalEvildomWarStartCommand())).Outcome!;
        Check.Equal("Started",start.Status);
        var closed=start.State! with {Phase=LocalEvildomWarPhase.MovieClosed};
        await session.SubmitAsync(new SeedCommand(closed));
        var result=(LocalEvildomWarOutcome)(await session.SubmitAsync(new LocalEvildomWarRewardedCommand())).Outcome!;
        Check.True(result.Reason is null,"Grant failed: "+result.Reason);
        var (rows,bag)=await store.ReadTalismanRowsAsync(result.Account,true,default);
        Check.True(bag!.Receipts.ContainsKey($"evildom-war:{closed.Challenge:N}"));
        if(narrow)
        {
            Check.True(result.MailId>0&&rows.IsEmpty);
            var mail=result.Account.Selected!.Gameplay.Mailbox.Mails.Single(m=>m.MailId==result.MailId);
            Check.Equal(4,mail.Attachments.Length);
            Check.True(bag.Items.All(i=>i.Template.TemplateId is not (10310783 or 10310786 or 10310789)));
        }
        else
        {
            Check.Equal("0,1,80",string.Join(',',rows.Select(r=>r.Slot)));
            Check.Equal(3,session.Snapshot.Get<LocalTalismanState>()!.Rows.Length);
            Check.Equal(15U,bag.Items.Single(i=>i.Template.TemplateId==10310786).Count);
            Check.True(bag.Items.Any(i=>i.Template.TemplateId==10310789));
            Check.True(bag.Items.All(i=>i.Template.TemplateId!=10310783));
            Check.Equal("100400002,100400002,10310786,100400003,10310789",string.Join(',',result.Rewards.Select(r=>r.Item)));
        }
        await session.SubmitAsync(new SeedCommand(closed));
        var replay=(LocalEvildomWarOutcome)(await session.SubmitAsync(new LocalEvildomWarRewardedCommand())).Outcome!;
        Check.True(replay.Rewards.IsEmpty&&replay.Reason is not null);
        var (again,after)=await store.ReadTalismanRowsAsync(result.Account,true,default);
        Check.Equal(rows.Length,again.Length);Check.Equal(bag.Revision,after!.Revision);
    }
    internal sealed class RewardCharacters:ILocalCharacterTemplates
    {
        public LocalCharacterTemplate? Get(byte job)
        {
            var stats=ImmutableDictionary.CreateBuilder<string,long>();
            foreach(string key in new[]{"strength","vitality","intelligence","spirit","fire_resistance","water_resistance","dark_resistance","light_resistance","inventory_limit","hp_regen_speed","mp_regen_speed","move_speed","attack_speed","cast_speed","hit_recovery","jump_power","weight"})stats[key]=0;
            stats["hp_max"]=200;stats["mp_max"]=90;return new(job,new(stats.ToImmutable()),new string('A',64))
                {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100}}};
        }
    }
    internal sealed record SeedCommand(IModuleState State):SessionCommand;
    internal sealed record SeedOutcome(IModuleState State):IModuleOutcome
    {public string Status=>"Seeded";public ImmutableArray<IModuleState> StateChanges=>[State];}
    internal sealed class Seed(ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is SeedCommand seed?ValueTask.FromResult(new CommandEffect("Seed",new SeedOutcome(seed.State))):inner.ExecuteAsync(command,context,token);
    }

    private static async Task RewardStorage()
    {
        var store=new Serve100.Infrastructure.Storage.SqliteStateStore(Path.Combine(Program.Work,"evildom-"+Guid.NewGuid().ToString("N")+".sqlite"));
        await store.InitializeLocalEntryAsync(default);
        var mode=new Fixture().Mode;
        LocalEvildomWarRules Rules(uint third)=>new(ImmutableDictionary<ushort,LocalEvildomWarMode>.Empty.Add(6,mode))
            {Rewards=ImmutableDictionary<ushort,ImmutableArray<ImmutableArray<LocalEvildomWarRewardRow>>>.Empty.Add(6,[[new(0,1,10,5,1),new(1,0,20,15,1),new(3,1,third,1,1),new(4,1,LocalEvildomWarAdmission.Ticket,1,1)]])};
        var now=new DateTimeOffset(2026,12,24,12,0,0,TimeSpan.FromHours(8));
        foreach(uint third in new uint[]{0,30})
        {
            await using var session=new GameSession(8,new Seed(new LocalEvildomWarExecutor(Rules(third),new LocalEntryExecutor(store,new RewardCharacters()),
                clock:()=>now,random:()=>0,store:store,templates:new RewardTemplates())));
            await session.SubmitAsync(new LocalLoginCommand());await session.SubmitAsync(new LocalListCommand());
            if(third==0)await session.SubmitAsync(new LocalCreateCommand(0,"魔界验收"));
            foreach(SessionCommand command in new SessionCommand[]{new LocalSelectCommand(0),new LocalTownSyncCommand(),new LocalTownSyncCommand()})await session.SubmitAsync(command);
            var account=session.Snapshot.Get<LocalAccountSnapshot>()!;
            var channel=new LocalChannelState(LocalChannelKind.Town){SelectionGeneration=3};
            await session.SubmitAsync(new SeedCommand(channel));
            var recruiting=new LocalEvildomWarState(account.OwnerGuid,account.Epoch,account.Selected!.Id,3,6,LocalEvildomWarPhase.Recruiting,[]);
            await session.SubmitAsync(new SeedCommand(recruiting));
            async Task<LocalEvildomWarOutcome> Submit(SessionCommand command)=>(LocalEvildomWarOutcome)(await session.SubmitAsync(command)).Outcome!;
            var admitted=await Submit(new LocalEvildomWarStartCommand());
            Check.Equal("Started",admitted.Status);
            Check.Equal((ushort)(account.Selected.Gameplay.Progression.Fatigue-30),admitted.Account.Selected!.Gameplay.Progression.Fatigue);
            Check.Equal(new LocalEvildomWarCounts(0,0),admitted.State!.Counts);
            Check.Equal("StartReplay",(await Submit(new LocalEvildomWarStartCommand())).Status);
            var paid=await store.ReadAssetsAsync(admitted.Account,default);
            Check.True(LocalEvildomWarAdmission.Paid(paid,admitted.State));
            Check.Equal(new LocalEvildomWarCounts(1,0),LocalEvildomWarAdmission.Read(paid,now.AddDays(1)));
            Check.Equal(new LocalEvildomWarCounts(1,1),LocalEvildomWarAdmission.Read(paid,now.AddDays(7)));
            await session.SubmitAsync(new SeedCommand(recruiting));
            Check.Equal("DailyLimit",(await Submit(new LocalEvildomWarStartCommand())).Reason);
            var final=mode.Nodes[0];
            var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,account.Selected.Id,LocalDungeonPhase.Ready,
                LocalEvildomWarRules.Gate,[],final,77){RunId=Guid.NewGuid()};
            var running=admitted.State with {Phase=LocalEvildomWarPhase.Running,ActiveRun=run.RunId,ActiveDungeon=final.Id,
                Nodes=admitted.State.Nodes.Select(n=>n with {Cleared=n.Kind!=4}).ToImmutableArray()};
            LocalExileBossDrop? Drop(LocalEvildomWarState state,LocalAssetsSnapshot assets)=>LocalEvildomWarRewards.PlanDrop(
                state,admitted.Account,channel,assets,run,final.Start,final.Start.Monsters.Single(),0,new RewardTemplates().Get,now.AddSeconds(10));
            var drop=Drop(running,paid)!;
            Check.Equal(LocalEvildomWarRewards.BossMaterial,drop.Rewards.Single().Template!.TemplateId);
            Check.True(Drop(running,paid with {Receipts=paid.Receipts.Add(drop.Receipt.Key,drop.Receipt)}) is null);
            Check.True(Drop(running with {ActiveRun=Guid.NewGuid()},paid) is null);
            Check.True(Drop(running with {Challenge=Guid.NewGuid()},paid) is null);
            await session.SubmitAsync(new SeedCommand(admitted.State with {Phase=LocalEvildomWarPhase.MovieClosed}));
            var result=(LocalEvildomWarOutcome)(await session.SubmitAsync(new LocalEvildomWarRewardedCommand())).Outcome!;
            // 无论能否入包，挑战都进入已结算；缺模板时整批不发，不会只发一半。
            Check.Equal("Rewarded",result.Status);Check.Equal(LocalEvildomWarPhase.Rewarded,session.Snapshot.Get<LocalEvildomWarState>()!.Phase);
            Check.Equal(third==0?3:0,result.Rewards.Length);Check.True(third==0==(result.Reason is null));
            var saved=await store.ReadAssetsAsync(session.Snapshot.Get<LocalAccountSnapshot>()!,default);
            Check.Equal("10x5 20x15",string.Join(' ',LocalItemRules.All(saved).Where(i=>i.Template.TemplateId is 10 or 20 or 30).OrderBy(i=>i.Template.TemplateId).Select(i=>$"{i.Template.TemplateId}x{i.Count}")));
            // 重复结算不再发奖。
            Check.Equal("Rejected",((LocalEvildomWarOutcome)(await session.SubmitAsync(new LocalEvildomWarRewardedCommand())).Outcome!).Status);
            if(third==0)
            {
                var ticket=saved.Items.Single(i=>i.Template.TemplateId==LocalEvildomWarAdmission.Ticket);
                var command=new LocalEvildomWarTicketCommand(new(1,ticket.Slot,0,77,LocalEvildomWarAdmission.Ticket));
                Check.Equal("Rejected",(await Submit(command with {Use=command.Use with {List=7}})).Status);
                var restored=await Submit(command);
                Check.Equal("Restored",restored.Status);
                var after=await store.ReadAssetsAsync(restored.Account,default);
                Check.True(!after.Items.Any(i=>i.InstanceId==ticket.InstanceId)&&!LocalEvildomWarAdmission.Paid(after,admitted.State));
                Check.Equal(new LocalEvildomWarCounts(1,1),LocalEvildomWarAdmission.Read(after,now));
                Check.Equal("Rejected",(await Submit(command)).Status);
            }
        }
    }

    private sealed class Fixture
    {
        public readonly Guid Session=Guid.NewGuid();
        public DateTimeOffset Now=new(2026,12,22,12,0,0,TimeSpan.Zero);
        public ImmutableDictionary<Type,IModuleState> Modules;
        public readonly LocalEvildomWarExecutor Executor;
        public LocalAccountSnapshot Account;
        public readonly LocalEvildomWarMode Mode;
        public Fixture(int hiddenRate=0,Func<uint>? random=null,LocalEvildomWarMode? prepared=null)
        {
            var character=new LocalCharacter(1,0,"EVIL",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"")
                {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100}}};
            Account=new LocalAccountSnapshot("local",Session,1,LocalEntryPhase.TownReady,[character],character);
            Modules=ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),Account)
                .Add(typeof(LocalChannelState),new LocalChannelState(LocalChannelKind.Town){SelectionGeneration=3});
            LocalDungeonDefinition Node(uint id)
            {
                var room=new LocalDungeonRoom(0,0,900+id,[new(11,95,3)]);
                return new LocalDungeonDefinition(id,95,0,0,0,room){Rooms=[room],ResourceHash=new('A',64),EntryFatigueCost=0,RoomFatigueCost=0,DedicatedDropsOnly=true};
            }
            var mode=prepared??new LocalEvildomWarMode(6,1,95,[Node(100002670),Node(100002671),Node(100002672),Node(100002673),Node(100002674)],Node(100002675)){HiddenRate=hiddenRate};
            Mode=mode;
            uint draw=0x12345678;
            Executor=new LocalEvildomWarExecutor(new(ImmutableDictionary<ushort,LocalEvildomWarMode>.Empty.Add(mode.Mode,mode)),new Unused(),()=>Now,random??(()=>draw++));
        }
        public LocalEvildomWarState? State=>Modules.GetValueOrDefault(typeof(LocalEvildomWarState)) as LocalEvildomWarState;
        public LocalDungeonState? Run=>Modules.GetValueOrDefault(typeof(LocalDungeonState)) as LocalDungeonState;
        public async Task<LocalEvildomWarOutcome> Submit(SessionCommand command)
        {
            var effect=await Executor.ExecuteAsync(command,new(Session,new SessionSnapshot(true,0,null,Modules)),CancellationToken.None);
            var outcome=(LocalEvildomWarOutcome)effect.Outcome!;
            foreach(var change in outcome.StateChanges)Modules=Modules.SetItem(change.GetType(),change);
            return outcome;
        }
        public void Clear()=>Modules=Modules.SetItem(typeof(LocalDungeonState),Run! with {Phase=LocalDungeonPhase.Ready,DungeonCleared=true});
        public void Exit()=>Modules=Modules.SetItem(typeof(LocalDungeonState),LocalDungeonState.Empty);
    }
    private sealed class Unused:ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>throw new InvalidOperationException("Evildom tests must not reach the inner executor");
    }

    private static async Task Hidden()
    {
        const string text="[size]\n[greed]\n[map specification]\n[/map specification]\n[start map]\n[boss map]";
        Check.Equal(text,LocalEvildomWarCatalog.NormalizeMaze(5423,text));
        Check.Equal("[maze info]\n"+text,LocalEvildomWarCatalog.NormalizeMaze(5424,text));
        Check.Equal("[maze info]\n"+text,LocalEvildomWarCatalog.NormalizeMaze(5424,"[maze info]\n"+text));
        Check.Equal(text+"\n[size]",LocalEvildomWarCatalog.NormalizeMaze(5424,text+"\n[size]"));
        int rate=LocalEvildomWarCatalog.HiddenRate("[hidden dungeon]\n1 5427 1000 6 100002675 1000\n[/hidden dungeon]",6,100002675);
        Check.Equal(1000,rate);
        var draws=new Queue<uint>([77,999,2,100,77,1000]);
        var f=new Fixture(rate,draws.Dequeue);
        await f.Submit(new LocalEvildomWarCreateCommand(6,1));await f.Submit(new LocalEvildomWarStartCommand());
        Check.Equal("0,1,2,3,4",string.Join(',',f.State!.Nodes.Select(n=>n.Kind).Order()));
        Check.Equal(f.Mode.Hidden.Id,f.State.Nodes[3].Dungeon);
        f.Now=f.Now.AddSeconds(6);await f.Submit(new LocalEvildomWarTickCommand());
        Check.Equal("Rejected",(await f.Submit(new LocalEvildomWarEnterCommand(5420))).Status);
        Check.True(await f.Submit(new LocalEvildomWarEnterCommand(f.Mode.Hidden.Id)) is {Status:"Entered",Entry.PrepareSelector:true});
        Check.Equal(f.Mode.Hidden,f.Run!.Definition);
        f.Clear();await f.Submit(new LocalEvildomWarClearedCommand());f.Exit();
        await f.Submit(new LocalEvildomWarCloseCommand());
        await f.Submit(new LocalEvildomWarCreateCommand(6,1));await f.Submit(new LocalEvildomWarStartCommand());
        Check.True(f.State!.Nodes.All(n=>n.Dungeon!=f.Mode.Hidden.Id));
    }

    private static async Task RottenStreetMaps()
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),
            Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var catalog=LocalEvildomWarCatalog.Load(resources)!;
        foreach(var (mode,id,map) in new (ushort,uint,uint)[]{(0,5420,500111),(1,5426,500115),(2,5440,500268),(6,100002674,100004118)})
        {
            var f=new Fixture(random:()=>9999,prepared:catalog.Modes[mode]);
            Check.Equal("Created",(await f.Submit(new LocalEvildomWarCreateCommand(mode,f.Mode.Capacity))).Status);
            Check.Equal("Started",(await f.Submit(new LocalEvildomWarStartCommand())).Status);
            f.Now=f.Now.AddSeconds(LocalEvildomWarRules.CountdownSeconds+1);
            await f.Submit(new LocalEvildomWarTickCommand());
            Check.Equal(id,f.State!.Entrance(4));
            Check.Equal("Selected",(await f.Submit(new LocalEvildomWarSelectCommand(id))).Status);
            var entered=await f.Submit(new LocalEvildomWarEnterCommand(id));
            Check.True(entered is {Status:"Entered",Entry.PrepareSelector:false});
            Check.Equal(id,f.Run!.Definition!.Id);Check.Equal(map,f.Run.Room!.MapId);
        }
    }

    private static async Task RottenStreet()
    {
        var draws=new Queue<uint>([77,999,3,100]);
        var f=new Fixture(1000,draws.Dequeue);
        await f.Submit(new LocalEvildomWarCreateCommand(6,1));await f.Submit(new LocalEvildomWarStartCommand());
        f.Now=f.Now.AddSeconds(6);await f.Submit(new LocalEvildomWarTickCommand());
        var state=f.State!;
        Check.Equal(100002675u,state.Nodes[4].Dungeon);
        var board=LocalEvildomWarModule.Snapshot(state,f.Now);
        Check.Equal(100002674u,BitConverter.ToUInt32(board,10+4*7));
        Check.Equal("Selected",(await f.Submit(new LocalEvildomWarSelectCommand(100002674))).Status);
        Check.True(await f.Submit(new LocalEvildomWarEnterCommand(100002674)) is {Status:"Entered",Entry.PrepareSelector:false});
        Check.Equal(f.Mode.Hidden,f.Run!.Definition);
        f.Clear();await f.Submit(new LocalEvildomWarClearedCommand());f.Exit();
        Check.True(f.State!.Nodes[4].Cleared&&!f.State.Selectable(100002674)&&!f.State.Selectable(100002675));
    }

    private static async Task Expiry()
    {
        var f=new Fixture();
        await f.Submit(new LocalEvildomWarCreateCommand(6,1));await f.Submit(new LocalEvildomWarStartCommand());
        f.Now=f.Now.AddSeconds(5);await f.Submit(new LocalEvildomWarEnterCommand(f.State!.Nodes[1].Dungeon));
        f.Now=f.Now.AddSeconds(LocalEvildomWarRules.LimitSeconds);
        Check.Equal("StaleTimeout",(await f.Submit(new LocalEvildomWarTickCommand{Challenge=Guid.NewGuid()})).Reason);
        Check.Equal(LocalEvildomWarPhase.Running,f.State!.Phase);
        await f.Submit(new LocalEvildomWarTickCommand{Challenge=f.State.Challenge});
        Check.Equal(LocalEvildomWarPhase.Failed,f.State!.Phase);
        Check.Equal(f.Run!.RunId,f.State.ActiveRun);
        Check.Equal((byte)5,LocalEvildomWarModule.Snapshot(f.State,f.Now)[0]);
        f.Clear();
        Check.Equal("Rejected",(await f.Submit(new LocalEvildomWarClearedCommand())).Status);
        Check.Equal("Rejected",(await f.Submit(new LocalEvildomWarRewardedCommand())).Status);
    }

    private static async Task Members()
    {
        var leader=new Fixture();var member=new Fixture();
        await leader.Submit(new LocalEvildomWarCreateCommand(6,1));await leader.Submit(new LocalEvildomWarStartCommand());
        leader.Now=member.Now=leader.Now.AddSeconds(6);await leader.Submit(new LocalEvildomWarTickCommand());
        Check.Equal("Started",(await member.Submit(new LocalEvildomWarJoinCommand(leader.State!,true))).Status);
        var node=leader.State!.Nodes[1].Dungeon;
        Check.True((await leader.Submit(new LocalEvildomWarEnterCommand(node))).Accepted);
        var followed=await member.Submit(new LocalEvildomWarFollowCommand(leader.State!,new(leader.Run!,2,[1,2])));
        Check.True(followed.Accepted&&followed.Entry is not null);
        Check.Equal((node,leader.Run!.Seed,(byte)2),(member.Run!.Definition!.Id,member.Run.Seed,member.Run.PartyMemberCount));
        // 已经在图里时不会被重复带进去。
        Check.True(!(await member.Submit(new LocalEvildomWarFollowCommand(leader.State!,new(leader.Run!,2,[1,2])))).Accepted);
        foreach(var f in new[]{leader,member}){f.Clear();Check.True((await f.Submit(new LocalEvildomWarClearedCommand())).Accepted);f.Exit();}
        Check.True(member.State!.Nodes.SequenceEqual(leader.State!.Nodes));
    }

    private static async Task Flow()
    {
        var f=new Fixture();
        Check.Equal("Rejected",(await f.Submit(new LocalEvildomWarCreateCommand(6,4))).Status);
        Check.Equal("Rejected",(await f.Submit(new LocalEvildomWarCreateCommand(1,4))).Status);
        Check.Equal("Created",(await f.Submit(new LocalEvildomWarCreateCommand(6,1))).Status);
        Check.Bytes(new byte[10],LocalEvildomWarModule.Snapshot(f.State!,f.Now));
        Check.Equal("Started",(await f.Submit(new LocalEvildomWarStartCommand())).Status);
        var state=f.State!;
        Check.Equal(LocalEvildomWarPhase.Countdown,state.Phase);
        Check.Equal(4,state.Nodes[0].Kind);
        Check.Equal("0,1,2,3",string.Join(',',state.Nodes.Skip(1).Select(n=>n.Kind).Order()));
        Check.Equal(5,state.RemainingSeconds(f.Now));
        Check.Equal("StartReplay",(await f.Submit(new LocalEvildomWarStartCommand())).Status);
        // 倒计时内不能选图。
        Check.Equal("Rejected",(await f.Submit(new LocalEvildomWarSelectCommand(state.Nodes[1].Dungeon))).Status);
        f.Now=f.Now.AddSeconds(6);
        Check.Equal(LocalEvildomWarPhase.Running,(await f.Submit(new LocalEvildomWarTickCommand())).State!.Phase);
        Check.Equal(LocalEvildomWarRules.LimitSeconds-1,f.State!.RemainingSeconds(f.Now));
        foreach(var node in f.State!.Nodes.Skip(1).ToArray())
        {
            Check.Equal("Selected",(await f.Submit(new LocalEvildomWarSelectCommand(node.Dungeon))).Status);
            var entered=await f.Submit(new LocalEvildomWarEnterCommand(node.Dungeon));
            Check.Equal("Entered",entered.Status);
            Check.Equal(LocalEvildomWarRules.Gate,f.Run!.Gate);Check.Equal(node.Dungeon,f.Run.Definition!.Id);
            Check.Equal((ushort)0,f.Run.Definition.EntryFatigueCost);
            var rows=LocalEvildomWarModule.Snapshot(f.State!,f.Now);
            Check.Equal(45,rows.Length);
            // 进行中的节点必须在快照里标成 1，未清除前不能被记成清除。
            Check.Equal("Rejected",(await f.Submit(new LocalEvildomWarClearedCommand())).Status);
            f.Clear();
            var cleared=await f.Submit(new LocalEvildomWarClearedCommand());
            Check.Equal("NodeCleared",cleared.Status);Check.True(!cleared.FinalCleared);
            Check.True(f.State!.Nodes.Single(n=>n.Dungeon==node.Dungeon).Cleared);
            f.Exit();
        }
        Check.True(f.State!.FinalOpen);
        uint final=f.State!.Nodes[0].Dungeon;
        Check.Equal("Entered",(await f.Submit(new LocalEvildomWarEnterCommand(final))).Status);
        f.Now=f.Now.AddSeconds(55);f.Clear();
        var done=await f.Submit(new LocalEvildomWarClearedCommand());
        Check.True(done.FinalCleared);Check.Equal(LocalEvildomWarPhase.FinalCleared,f.State!.Phase);
        Check.Equal(55000U+1000U,f.State!.ClearMilliseconds);
        var finished=LocalEvildomWarModule.Snapshot(f.State!,f.Now);
        Check.Equal((byte)3,finished[0]);Check.Equal((byte)1,finished[1]);
        Check.Equal("Rejected",(await f.Submit(new LocalEvildomWarRewardedCommand())).Status);
        Check.Equal("MovieClosed",(await f.Submit(new LocalEvildomWarMovieClosedCommand())).Status);
        Check.Equal("MovieReplay",(await f.Submit(new LocalEvildomWarMovieClosedCommand())).Status);
        Check.Equal("Rewarded",(await f.Submit(new LocalEvildomWarRewardedCommand())).Status);
        f.Exit();
        var closed=await f.Submit(new LocalEvildomWarCloseCommand());
        Check.Equal("Closed",closed.Status);Check.Equal(LocalEvildomWarPhase.Recruiting,f.State!.Phase);
        Check.True(f.State!.Nodes.All(n=>!n.Cleared));
        // 通关回城后队伍已解散：不能直接再开始，重新建队后可以。
        Check.Equal("NoParty",(await f.Submit(new LocalEvildomWarStartCommand())).Reason);
        Check.Equal("Created",(await f.Submit(new LocalEvildomWarCreateCommand(6,1))).Status);
        Check.Equal("Started",(await f.Submit(new LocalEvildomWarStartCommand())).Status);
    }

    private static async Task SoloRetreat()
    {
        var f=new Fixture();
        await f.Submit(new LocalEvildomWarCreateCommand(6,1));
        await f.Submit(new LocalEvildomWarStartCommand());
        f.Now=f.Now.AddSeconds(6);await f.Submit(new LocalEvildomWarTickCommand());
        foreach(var node in f.State!.Nodes.Skip(1).ToArray())
        {
            await f.Submit(new LocalEvildomWarEnterCommand(node.Dungeon));
            f.Clear();await f.Submit(new LocalEvildomWarClearedCommand());f.Exit();
        }
        var open=f.State!;
        uint throne=open.Entrance(0);
        Check.True(open.Selectable(throne));
        await f.Submit(new LocalEvildomWarEnterCommand(throne));
        Check.True(!f.State!.Selectable(throne));
        var first=f.Run!.RunId;
        f.Exit();
        var refreshed=(await f.Submit(new LocalEvildomWarTickCommand{Challenge=open.Challenge})).State!;
        Check.Bytes(LocalEvildomWarModule.Snapshot(open,f.Now),LocalEvildomWarModule.Snapshot(refreshed,f.Now));
        Check.Equal("Selected",(await f.Submit(new LocalEvildomWarSelectCommand(throne))).Status);
        Check.Equal("Entered",(await f.Submit(new LocalEvildomWarEnterCommand(throne))).Status);
        Check.True(f.Run!.RunId!=first&&f.State!.Challenge==open.Challenge&&f.State.Counts==open.Counts);
    }

    private static async Task FinalSealed()
    {
        var f=new Fixture();
        await f.Submit(new LocalEvildomWarCreateCommand(6,1));await f.Submit(new LocalEvildomWarStartCommand());
        f.Now=f.Now.AddSeconds(6);await f.Submit(new LocalEvildomWarTickCommand());
        uint final=f.State!.Nodes[0].Dungeon;
        Check.Equal("Rejected",(await f.Submit(new LocalEvildomWarEnterCommand(final))).Status);
        foreach(var node in f.State!.Nodes.Where(n=>n.Kind is 2 or 3).ToArray())
        {
            await f.Submit(new LocalEvildomWarEnterCommand(node.Dungeon));f.Clear();await f.Submit(new LocalEvildomWarClearedCommand());f.Exit();
        }
        Check.True(!f.State!.FinalOpen);
        Check.Equal(30,f.State.DamageBuffPercent);
        Check.Equal((byte)1,LocalEvildomWarModule.Snapshot(f.State,f.Now)[16]);
        Check.Equal("Rejected",(await f.Submit(new LocalEvildomWarSelectCommand(final))).Status);
        // 未知地图与已清除节点同样拒绝。
        Check.Equal("Rejected",(await f.Submit(new LocalEvildomWarEnterCommand(5416))).Status);
        uint done=f.State!.Nodes.First(n=>n.Cleared).Dungeon;
        Check.Equal("Rejected",(await f.Submit(new LocalEvildomWarEnterCommand(done))).Status);
        // 时间耗尽后挑战失败，节点不再开放。
        f.Now=f.Now.AddSeconds(LocalEvildomWarRules.LimitSeconds+1);
        Check.Equal(LocalEvildomWarPhase.Failed,(await f.Submit(new LocalEvildomWarTickCommand())).State!.Phase);
    }
}

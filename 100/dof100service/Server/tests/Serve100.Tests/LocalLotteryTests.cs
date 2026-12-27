using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalLotteryTests
{
    private static readonly LocalItemTemplate Source=new(7110,LocalItemKind.Stackable,65,120,ushort.MaxValue,uint.MaxValue,0,1,ushort.MaxValue,new string('B',64))
        {PvfGiftItem=true,WeaponQualification=LocalWeaponQualification.None};
    private static readonly LocalItemTemplate GoldSource=Source with {TemplateId=7819};
    private static LocalItemTemplate Reward(uint id)=>EquipmentRepairTests.Template(id) with {PvfGiftItem=true};
    private sealed class Catalog(LocalLotteryDefinition? definition=null):ILocalLotteryCatalog
    {
        public LocalLotteryDefinition Definition {get;}=definition??new(new(Source,-1,[])
            {RandomUse=true,RandomPools=[new(1,[new(2,new(20,1,Reward(20))),new(3,new(30,1,Reward(30)))])]});
        public LocalLotteryDefinition? FindLottery(uint id)=>id==7110?Definition:null;
    }
    private sealed class GoldCatalog:ILocalLotteryCatalog
    {
        public LocalGoldPotDefinition Definition {get;}=new(7819,new string('C',64),[new(2,100),new(3,500)],5)
            {NoticeThreshold=LocalPvfLotteryCatalog.GoldNoticeThreshold(new("[chat notice gold]\n0 500\n[/chat notice gold]\n"))};
        public LocalLotteryDefinition? FindLottery(uint id)=>null;
        public LocalGoldPotDefinition? FindGoldPot(uint id)=>id==7819?Definition:null;
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Lottery complete pool weighted boundaries capacity and source qualification before draw",Rules);
        yield return("Lottery atomic source reward rollback abort cold restore and lease",Storage);
        yield return("Lottery daily weekly acquisition deadlines and existing source lifetime survive opening and cold restore",Calendar);
        yield return("Lottery native place qualifiers reject scene8 before any draw or write",Places);
        yield return("Lottery actual C27 handler ACK before N13 replay rejected and committed reward core",Handler);
        yield return("Gold pot C27 wire form weighted payout native gold reply and bag sync with N86 threshold and replay",GoldPot);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual100 legacy1 family full pool registration and explicit unavailable source ledger",Actual);}
    private static async Task<QuestCinematicTests.Fixture> Create(LocalItemTemplate? source=null,DateTimeOffset? acquired=null)
    {
        var f=await QuestCinematicTests.Fixture.Create("lottery");
        var seeded=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[LocalGiftBoxRules.Grant(source??Source,3,acquired??DateTimeOffset.UtcNow)],new(Gold:100-f.Assets.Gold));
        using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seeded,default);
        write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;return f;
    }
    private static ushort SourceSlot(LocalAssetsSnapshot assets)=>LocalItemRules.All(assets).Single(x=>x.Template.TemplateId==7110).Slot;
    private static uint SourceCount(LocalAssetsSnapshot assets)=>LocalItemRules.All(assets).Where(x=>x.Template.TemplateId==7110).Aggregate(0u,(sum,x)=>checked(sum+x.Count));
    private static ushort GoldSlot(LocalAssetsSnapshot assets)=>LocalItemRules.All(assets).Single(x=>x.Template.TemplateId==7819).Slot;
    private static uint GoldCount(LocalAssetsSnapshot assets)=>LocalItemRules.All(assets).Where(x=>x.Template.TemplateId==7819).Aggregate(0u,(sum,x)=>checked(sum+x.Count));
    private static async Task Rules()
    {
        LocalPvfLotteryCatalog.RequireDefaultBroadcast(new("[name]\n`x`\n"));
        LocalPvfLotteryCatalog.RequireDefaultBroadcast(new("[broadcast type]\n1\n"));
        foreach(string text in new[]{"[broadcast type]\n0\n","[broadcast type]\n2\n","[broadcast type]\n-1\n",
            "[broadcast type]\n1 0\n","[broadcast type]\n1\n[broadcast type]\n1\n",
            "[broadcast type]\n1\n[/broadcast type]\n","[/broadcast type]\n"})
            Check.Throws<InvalidDataException>(()=>LocalPvfLotteryCatalog.RequireDefaultBroadcast(new(text)));
        LocalPvfLotteryCatalog.RequireDefaultFixedUpgrade(new("[name]\n`x`\n"));
        LocalPvfLotteryCatalog.RequireDefaultFixedUpgrade(new("[fix upgrade]\n0\n"));
        foreach(string text in new[]{"[fix upgrade]\n1\n","[fix upgrade]\n-1\n","[fix upgrade]\n0 1\n",
            "[fix upgrade]\n0\n[fix upgrade]\n0\n","[fix upgrade]\n0\n[/fix upgrade]\n"})
            Check.Throws<InvalidDataException>(()=>LocalPvfLotteryCatalog.RequireDefaultFixedUpgrade(new(text)));
        var f=await Create();var c=new Catalog();var now=DateTimeOffset.UtcNow;var command=new LocalLotteryOpenCommand(1,SourceSlot(f.Assets));
        foreach(ulong pick in new ulong[]{0,1,2,4})
        {
            int calls=0;var plan=LocalLotteryRules.Plan(f.Account,f.Assets,command,c,now,total=>{calls++;Check.Equal(5UL,total);return pick;});
            Check.Equal(1,calls);Check.Equal(2u,SourceCount(plan.Assets));
            var row=LocalItemRules.All(plan.Assets).Single(x=>x.Template.TemplateId!=7110);
            Check.Equal(pick<2?20u:30u,row.Template.TemplateId);Check.Equal(119,row.Raw119.Length);
            Check.Equal(row.Template.MaximumDurability,row.Attributes.Durability);Check.True(row.Attributes.QualitySeed>0);
            Check.Equal(f.Assets.Gold,plan.Assets.Gold);Check.Equal(f.Assets.Cera,plan.Assets.Cera);
        }
        Check.Throws<InvalidDataException>(()=>LocalLotteryRules.Plan(f.Account,f.Assets,command,c,now,_=>5));
        Check.Throws<InvalidDataException>(()=>LocalLotteryRules.Plan(f.Account,f.Assets,command with {DoubleReward=true},c,now));
        Check.Throws<InvalidDataException>(()=>LocalLotteryRules.Plan(f.Account,f.Assets,command with {SourceSlot=120},c,now));
        int draws=0;
        var badReward=new LocalGiftBoxReward(999,1,null,"missing dependency");
        var badPool=new LocalGiftBoxRandomPool(1,[new(2,new(20,1,Reward(20))),new(3,badReward)]);
        var bad=c.Definition with {Gift=c.Definition.Gift with {RandomPools=[badPool]}};
        Check.Throws<InvalidDataException>(()=>LocalLotteryRules.Plan(f.Account,f.Assets,command,new Catalog(bad),now,_=>{draws++;return 0;}));Check.Equal(0,draws);
        var locked=LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets).Select(x=>x with {Attributes=x.Attributes with {Locked=true}}));
        Check.Throws<InvalidDataException>(()=>LocalLotteryRules.Plan(f.Account,locked,command,c,now,_=>{draws++;return 0;}));Check.Equal(0,draws);
        int capacity=LocalItemRules.BagLastSlot(Reward(30),f.Assets)-Reward(30).FirstBagSlot+1;
        var filled=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],Enumerable.Range(0,capacity).Select(_=>LocalGiftBoxRules.Grant(Reward(30),1,now)).ToImmutableArray(),new());
        using(var full=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,filled,default))
        {
            Check.Throws<InvalidDataException>(()=>LocalLotteryRules.Plan(full.ProposedAccount,full.ProposedAssets,command,c,now,_=>{draws++;return 0;}));
            Check.Equal(0,draws);
        }
        Check.Throws<InvalidDataException>(()=>LocalLotteryRules.Plan(f.Account,f.Assets,command,new Catalog(c.Definition with {GoldCost=101}),now,_=>{draws++;return 0;}));Check.Equal(0,draws);
        var missingMaterial=c.Definition with {Gift=c.Definition.Gift with {Materials=[new(7110,3)]}};
        Check.Throws<InvalidDataException>(()=>LocalLotteryRules.Plan(f.Account,f.Assets,command,new Catalog(missingMaterial),now,_=>{draws++;return 0;}));Check.Equal(0,draws);
    }
    private sealed class Towns:ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }
    private static async Task Places()
    {
        LocalPvfLotteryCatalog.RequireEventCategory(new("[name]\n`box`\n"));
        LocalPvfLotteryCatalog.RequireEventCategory(new("[item category]\n`event`\n[/item category]\n"));
        foreach(string bad in new[]{"[item category]\n`must use at pcbang`\n[/item category]\n","[item category]\n`event`\n",
            "[item category]\n`event` `event`\n[/item category]\n","[item category]\n`event`\n[/item category]\n[item category]\n`event`\n[/item category]\n"})
            Check.Throws<InvalidDataException>(()=>LocalPvfLotteryCatalog.RequireEventCategory(new(bad)));
        string Place(string value)=>"[action usable place]\n"+value+"\n[/action usable place]\n";
        Check.True(!LocalPvfLotteryCatalog.RequireTownPlaces(new("[name]\n`box`\n")));
        Check.True(!LocalPvfLotteryCatalog.RequireTownPlaces(new(Place("`[village]` `[seria room]`"))));
        Check.True(LocalPvfLotteryCatalog.RequireTownPlaces(new(Place("`[seria room]` `[village]` `[dont use assult]`"))));
        foreach(string bad in new[]{Place("`[dungeon]`"),Place("`[village]` `[dont use assult]`"),Place("`[village]` `[seria room]` junk"),
            Place("`[village]` `[seria room]` `[village]`"),"[action usable place]\n`[village]` `[seria room]`\n",
            Place("`[village]` `[seria room]`")+Place("`[village]` `[seria room]`")})
            Check.Throws<InvalidDataException>(()=>LocalPvfLotteryCatalog.RequireTownPlaces(new(bad)));
        var f=await Create();var catalog=new Catalog(new Catalog().Definition with {ForbidScene8=true});int draws=0;string facts=f.Facts();
        var command=new LocalLotteryOpenCommand(1,SourceSlot(f.Assets));var context=f.Context();
        var executor=new LocalLotteryExecutor(f.Store,catalog,new FoundationExecutor(),random:_=>{draws++;return 0;},towns:new Towns());
        foreach(var invalid in new[]{context,context with {Snapshot=context.Snapshot with
            {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalChannelState),new LocalChannelState(LocalChannelKind.FreeDuel))}}})
        {
            var effect=await executor.ExecuteAsync(command,invalid,default);
            Check.Equal(LocalLotteryStatus.Rejected,((LocalLotteryOutcome)effect.Outcome!).Result);
            Check.True(effect.Prepared is null);Check.Equal(0,draws);Check.Equal(facts,f.Facts());
        }
        var town=context with {Snapshot=context.Snapshot with
            {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalChannelState),new LocalChannelState(LocalChannelKind.Town))}};
        var accepted=await executor.ExecuteAsync(command,town,default);using var pending=accepted.Prepared;
        Check.True(pending is not null);Check.Equal(1,draws);Check.Equal(facts,f.Facts());
    }
    private static async Task Calendar()
    {
        const string text="[name]\n`Synthetic calendar lottery`\n[stackable type]\n`[upgradable legacy]` 1\n[usable job]\n`[all]`\n[/usable job]\n";
        foreach(string field in new[]{"[daily delete item]\n1\n","[weekly delete item]\n4\n"})
        {
            LocalPvfLotteryCatalog.RequireDeletionCalendar(new(text+field));
            var parsed=LocalPvfGiftItemTemplates.Parse(7110,false,text+field,new string('B',64),lotteryCatalogSource:true);
            Check.True(parsed.DailyDeletion||parsed.WeeklyDeletionDay==4);
        }
        foreach(string field in new[]{"[daily delete item]\n0\n","[daily delete item]\n1 1\n",
            "[weekly delete item]\n7\n","[weekly delete item]\n-1\n","[weekly delete item]\n",
            "[weekly delete item]\n4\n[weekly delete item]\n4\n","[daily delete item]\n1\n[daily delete item]\n1\n",
            "[weekly delete item]\n4\n[/weekly delete item]\n","[/daily delete item]\n",
            "[daily delete item]\n1\n[weekly delete item]\n4\n"})
            Check.Throws<InvalidDataException>(()=>LocalPvfLotteryCatalog.RequireDeletionCalendar(new(text+field)));
        // The writer also checks the real UTC clock; keep the synthetic period in the future.
        var offset=TimeSpan.FromHours(8);var thursday=DateTimeOffset.UtcNow.AddDays(7).ToOffset(offset).Date;
        while(thursday.DayOfWeek!=DayOfWeek.Thursday)thursday=thursday.AddDays(1);
        var deadline=new DateTimeOffset(thursday.AddHours(6),offset);
        var acquired=deadline.AddHours(-7);
        foreach(bool daily in new[]{true,false})
        {
            var template=Source with {DailyDeletion=daily,WeeklyDeletionDay=daily?null:(byte)4};
            var f=await Create(template,acquired);var saved=LocalItemRules.All(f.Assets).Single();
            Check.Equal(deadline.ToUnixTimeSeconds(),saved.Attributes.ExpiresAt!.Value);
            Check.Equal(deadline.ToUnixTimeSeconds(),(long)BinaryPrimitives.ReadInt32LittleEndian(saved.Raw119.AsSpan(56,4)));
            // At the boundary a newly acquired source belongs to the next period;
            // an existing source expires instead of inheriting that new deadline.
            var fresh=LocalGiftBoxRules.Grant(template,1,deadline);
            Check.Equal(deadline.AddDays(daily?1:7).ToUnixTimeSeconds(),fresh.Attributes.ExpiresAt!.Value);
            var definition=new Catalog().Definition;var catalog=new Catalog(definition with {Gift=definition.Gift with {Template=template}});
            var command=new LocalLotteryOpenCommand(1,saved.Slot);int draws=0;
            foreach(var expired in new[]{deadline,deadline.AddSeconds(1)})
                Check.Throws<InvalidDataException>(()=>LocalLotteryRules.Plan(f.Account,f.Assets,command,catalog,expired,_=>{draws++;return 0;}));
            Check.Equal(0,draws);
            var plan=LocalLotteryRules.Plan(f.Account,f.Assets,command,catalog,deadline.AddSeconds(-1),_=>0);
            using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,plan.Character,plan.Assets,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            var remaining=LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==7110);
            Check.Equal(2u,remaining.Count);Check.Equal(saved.InstanceId,remaining.InstanceId);
            Check.Equal(saved.Template,remaining.Template);Check.Equal(saved.Attributes,remaining.Attributes);
            Check.Bytes(saved.Raw119.ToArray(),remaining.Raw119.ToArray());
            Check.True(LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==20).Attributes.ExpiresAt is null);
            await f.Reconnect(Guid.NewGuid());
            Check.True(LocalItemRules.Same(remaining,LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==7110)));
            Check.Throws<InvalidDataException>(()=>LocalLotteryRules.Plan(f.Account,f.Assets,command,catalog,deadline,_=>{draws++;return 0;}));
            Check.Equal(0,draws);
        }
    }
    private static async Task Storage()
    {
        var f=await Create();var before=f.Assets;var definition=new Catalog().Definition;
        var paid=new Catalog(definition with {GoldCost=7,Gift=definition.Gift with {Materials=[new(7110,1)]}});
        var plan=LocalLotteryRules.Plan(f.Account,before,new(1,SourceSlot(before)),paid,DateTimeOffset.UtcNow,_=>0);
        Check.Equal(93L,plan.Assets.Gold);Check.Equal(1u,SourceCount(plan.Assets));
        using(var aborted=await f.Store.PrepareGameplayChangeAsync(f.Account,before,plan.Character,plan.Assets,default)){}
        Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
        string facts=f.Facts();f.Sql("CREATE TRIGGER reject_lottery BEFORE INSERT ON local_weapon_assets WHEN NEW.template_id=20 BEGIN SELECT RAISE(ABORT,'lottery rollback'); END");
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,before,plan.Character,plan.Assets,default);write.Commit();});
        Check.Equal(facts,f.Facts());Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));f.Sql("DROP TRIGGER reject_lottery");
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,before,plan.Character,plan.Assets,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var reward=LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==20);Check.Equal(1u,SourceCount(f.Assets));Check.Equal(93L,f.Assets.Gold);
        var stale=f.Account;await f.Reconnect(Guid.NewGuid());var restored=LocalItemRules.All(f.Assets).Single(x=>x.InstanceId==reward.InstanceId);
        Check.Equal(reward.Attributes,restored.Attributes);Check.Bytes(reward.Raw119.ToArray(),restored.Raw119.ToArray());Check.Equal(1u,SourceCount(f.Assets));Check.Equal(93L,f.Assets.Gold);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{await f.Store.ReadAssetsAsync(stale,default);});
    }
    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"Boot";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture fixture,ICommandExecutor inner):ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        =>command is ObserveFrameCommand {Name:"LotteryBoot"}?ValueTask.FromResult(new CommandEffect("LotteryBoot",new Boot(fixture.Account,fixture.Assets))):inner.ExecuteAsync(command,context,token);}
    private static async Task Handler()
    {
        var parameters=new GiftResourceScript("[notice legacy with rarity]\n2\n[notice legacy with upgrade]\n10\n");
        byte? Level(string fields)=>LocalPvfLotteryCatalog.EquipmentNoticeLevel(parameters,new(fields));
        Check.Equal((byte)0,Level("[rarity]\n2\n")!.Value);
        Check.Equal((byte)10,Level("[rarity]\n1\n")!.Value);
        foreach(int flag in new[]{0,1})Check.True(Level($"[rarity]\n4\n[random option]\n{flag}\n") is null);
        var f=await Create();int draws=0;var catalog=new Catalog(new Catalog().Definition with
            {GoldCost=7,NoticeLevels=ImmutableDictionary<uint,byte>.Empty.Add(20,0)});
        var duplicate=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[LocalGiftBoxRules.Grant(Reward(20),1,DateTimeOffset.UtcNow,77)],new());
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,duplicate,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var existing=LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==20);
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalLotteryExecutor(f.Store,catalog,new FoundationExecutor(),random:_=>{draws++;return 0;})));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("LotteryBoot"));
        var frames=new List<WirePacket>();var context=new RouteContext(owner,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        using var notices=new LocalGmOperatorService(Program.Work,new LocalGmPolicy([]),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<LocalGmOperatorService>.Instance,route:_=>context);
        notices.Register(owner);
        var handler=LocalLotteryModule.Routes(notices).Single().Value;byte[] body=new byte[4];BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2),SourceSlot(f.Assets));
        WirePacket Packet(ushort seq)=>PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,27,seq,body),TransportKind.Game,PacketDirection.ClientToServer);
        await handler.HandleAsync(Packet(10),context,default);
        Check.True(frames.Select(x=>(x.Class,x.Opcode)).SequenceEqual(new (byte,ushort)[]{(1,27),(0,13),(0,86)}));Check.Equal((byte)1,frames[0].Body[0]);
        Check.Bytes(new PacketWriter().U8(2).U8(1).U16(f.Account.Selected!.Id).U32(7110).U32(20).U8(0).Bytes(),frames[2].Body);
        var assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;var reward=LocalItemRules.All(assets).Single(x=>x.Template.TemplateId==20&&x.InstanceId!=existing.InstanceId);
        Check.True(reward.InstanceId!=Guid.Empty&&reward.Slot!=existing.Slot);
        var low=catalog.Definition with {NoticeLevels=ImmutableDictionary<uint,byte>.Empty.Add(20,10)};
        Check.True(!low.Announces(reward with {Attributes=reward.Attributes with {Reinforcement=9}}));
        Check.True(low.Announces(reward with {Attributes=reward.Attributes with {Reinforcement=10}}));
        Check.True(LocalItemRules.Same(existing,LocalItemRules.All(assets).Single(x=>x.InstanceId==existing.InstanceId)));
        Check.Bytes(LocalAssetsPackets.ItemRow(LocalAssetsModule.ItemView(reward)),frames[0].Body.AsSpan(3,119).ToArray());Check.Equal(2u,SourceCount(assets));Check.Equal(1,draws);
        Check.Equal(93L,assets.Gold);Check.Equal(93u,BinaryPrimitives.ReadUInt32LittleEndian(frames[1].Body.AsSpan(11,4)));
        string facts=f.Facts();frames.Clear();await handler.HandleAsync(Packet(10),context,default);
        Check.Equal(2,frames.Count);
        Check.Equal((byte)0,frames[0].Body[0]);Check.Equal((ushort)13,frames[1].Opcode);Check.Equal(facts,f.Facts());Check.Equal(1,draws);
        frames.Clear();await handler.HandleAsync(Packet(11),context,default);Check.Equal((byte)1,frames[0].Body[0]);Check.Equal(2,draws);
        Check.Equal(1u,SourceCount(owner.Snapshot.Get<LocalAssetsSnapshot>()!));
        Check.Equal(86L,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);
    }
    private static async Task GoldPot()
    {
        var f=await Create(GoldSource);
        var catalog=new GoldCatalog();var now=DateTimeOffset.UtcNow;var slot=GoldSlot(f.Assets);
        Check.Equal(500,catalog.Definition.NoticeThreshold);
        Check.True(!catalog.Definition.Announces(499)&&catalog.Definition.Announces(500)&&catalog.Definition.Announces(501));
        foreach(string field in new[]{"","[chat notice gold]\n100 0\n","[chat notice gold]\n100 -1\n"})
            Check.True(!(catalog.Definition with {NoticeThreshold=LocalPvfLotteryCatalog.GoldNoticeThreshold(new(field))}).Announces(500));
        Check.Throws<InvalidDataException>(()=>LocalPvfLotteryCatalog.GoldNoticeThreshold(new("[chat notice gold]\n500\n")));
        var command=new LocalLotteryOpenCommand(1,slot);
        Check.Equal(100L,f.Assets.Gold);Check.Equal(3u,GoldCount(f.Assets));
        foreach(var pair in new (ulong Pick,long Gold)[]{(0,200),(1,200),(2,600),(3,600),(4,600)})
        {
            int calls=0;var plan=LocalLotteryRules.PlanGold(f.Account,f.Assets,command,catalog.Definition,now,_=>{calls++;return pair.Pick;});
            Check.Equal(1,calls);Check.Equal(pair.Gold,plan.Gold);Check.Equal(2u,GoldCount(plan));
            Check.Equal(f.Assets.Coin,plan.Coin);Check.Equal(f.Assets.Cera,plan.Cera);
            Check.Equal(1u,LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==7819).Count
                -LocalItemRules.All(plan).Single(x=>x.Template.TemplateId==7819).Count);
        }
        Check.Throws<InvalidDataException>(()=>LocalLotteryRules.PlanGold(f.Account,f.Assets,command,catalog.Definition,now,_=>5));
        Check.Throws<InvalidDataException>(()=>LocalLotteryRules.PlanGold(f.Account,f.Assets,command with {DoubleReward=true},catalog.Definition,now,_=>0));
        Check.Throws<InvalidDataException>(()=>LocalLotteryRules.PlanGold(f.Account,f.Assets,command with {SourceSlot=120},catalog.Definition,now,_=>0));
        int draws=0;
        var executor=new LocalLotteryExecutor(f.Store,catalog,new FoundationExecutor(),random:_=>{draws++;return 2;});
        var effect=await executor.ExecuteAsync(command,f.Context(),default);
        using var pending=effect.Prepared!;
        var outcome=(LocalLotteryOutcome)pending.Success.Outcome!;
        Check.Equal(LocalLotteryStatus.Opened,outcome.Result);Check.Equal(500u,outcome.GoldWon);Check.True(outcome.Reward is null);
        Check.Equal(1,draws);Check.Equal(600L,outcome.Assets!.Gold);Check.Equal(2u,GoldCount(outcome.Assets!));
        Check.True(pending.Commit() is null);f.Account=outcome.Account;f.Assets=outcome.Assets!;

        var h=await Create(GoldSource);int hdraws=0;
        await using var owner=new GameSession(8,new Bootstrap(h,new LocalLotteryExecutor(h.Store,catalog,new FoundationExecutor(),random:_=>hdraws++==0?3UL:0UL)));
        await h.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("LotteryBoot"));
        var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        using var notices=new LocalGmOperatorService(Program.Work,new LocalGmPolicy([]),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<LocalGmOperatorService>.Instance,route:_=>context);
        notices.Register(owner);
        var handler=LocalLotteryModule.Routes(notices).Single().Value;
        byte[] body=new byte[8];BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2),GoldSlot(h.Assets));
        WirePacket Packet(ushort seq)=>PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,27,seq,body),TransportKind.Game,PacketDirection.ClientToServer);
        await handler.HandleAsync(Packet(10),context,default);
        Check.True(frames.Select(x=>(x.Class,x.Opcode)).SequenceEqual(new (byte,ushort)[]{(1,27),(0,13),(0,86)}));
        ushort actor=h.Account.Selected!.Id;
        Check.Bytes([13,(byte)(actor&255),(byte)(actor>>8),0x8b,0x1e,0,0,0xf4,1,0,0],frames[2].Body);
        Check.Equal(160,frames[0].Body.Length);Check.Equal((byte)1,frames[0].Body[0]);
        Check.Equal(GoldSlot(h.Assets),BinaryPrimitives.ReadUInt16LittleEndian(frames[0].Body.AsSpan(1,2)));
        Check.Bytes(new byte[153],frames[0].Body.AsSpan(3,153).ToArray());
        Check.Equal(500u,BinaryPrimitives.ReadUInt32LittleEndian(frames[0].Body.AsSpan(156,4)));
        var assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal(600L,assets.Gold);Check.Equal(2u,GoldCount(assets));Check.Equal(1,hdraws);
        Check.Equal(600u,BinaryPrimitives.ReadUInt32LittleEndian(frames[1].Body.AsSpan(11,4)));
        string facts=h.Facts();frames.Clear();await handler.HandleAsync(Packet(10),context,default);
        Check.Equal((byte)0,frames[0].Body[0]);Check.Equal((ushort)13,frames[1].Opcode);Check.Equal(facts,h.Facts());Check.Equal(1,hdraws);
        Check.Equal(2,frames.Count);
        frames.Clear();await handler.HandleAsync(Packet(11),context,default);
        Check.Equal(700L,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);
        Check.Equal(2,hdraws);Check.Equal(2,frames.Count); // 余额达标，本次只抽到100，不发 N86。
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalPvfLotteryCatalog(provider);catalog.Prepare([7110,2682272,2683808,490708133,490707167]);
        var box=catalog.FindLottery(7110)??throw new InvalidDataException(catalog.Unavailable.GetValueOrDefault(7110u,"7110 absent"));
        Check.Equal(33,box.Gift.RandomPools.Single().Entries.Length);Check.Equal(98002UL,box.Gift.RandomPools.Single().Entries.Aggregate(0UL,(sum,x)=>sum+x.Weight));
        Check.Equal((byte)0,box.NoticeLevels[20053]);Check.Equal((byte)10,box.NoticeLevels[20002]);
        Check.True(box.Gift.RandomPools.Single().Entries.All(x=>x.Reward.Template is {Kind:LocalItemKind.Equipment}&&x.Reward.Count==1));
        Check.True(catalog.FindLottery(2682272) is null&&catalog.FindLottery(2683808) is null&&catalog.FindLottery(490708133) is null);
        var fixedDefault=catalog.FindLottery(490707167)??throw new InvalidDataException(catalog.Unavailable.GetValueOrDefault(490707167u,"default fix upgrade absent"));
        Check.Equal(5,fixedDefault.Gift.RandomPools.Single().Entries.Length);
        Check.Equal(500UL,fixedDefault.Gift.RandomPools.Single().Entries.Aggregate(0UL,(sum,x)=>sum+x.Weight));
        Check.True(fixedDefault.Gift.RandomPools.Single().Entries.All(x=>x.Reward.Upgrades.IsEmpty));
        var commerce=new LocalCommerceCatalog(provider);Check.True(commerce.PrepareLottery([])>0);
        var pot=commerce.FindGoldPot(7819)??throw new InvalidDataException(commerce.GoldPotUnavailable.GetValueOrDefault(7819u,"7819 absent"));
        Check.Equal(232,pot.Entries.Length);
        Check.Equal(1_000_000,pot.NoticeThreshold);
        Check.Equal(100000000u,pot.Entries.Max(x=>x.Gold));
        Check.True(commerce.FindLottery(7110) is not null);Check.True(commerce.LotteryUnavailable.Count>0);
        uint[] broadcastIds=[..Enumerable.Range(490020889,37).Select(x=>(uint)x),490020947,490020948,490020949];
        var broadcast=new List<object>();int broadcastReady=0;
        foreach(uint id in broadcastIds)
        {
            string sourcePath=$"stackable/490020001/chn_{id}.stk";
            var script=new GiftResourceScript(provider.ReadText(sourcePath,1024*1024));
            Check.Equal("1",script.Section("broadcast type"));
            LocalPvfLotteryCatalog.RequireDefaultBroadcast(script);
            var definition=commerce.FindLottery(id);string? reason=commerce.LotteryUnavailable.GetValueOrDefault(id);
            if(definition is not null)
            {
                broadcastReady++;Check.Equal(provider.Probe(sourcePath).Sha256,definition.Gift.Template.ResourceHash);
                LocalPvfLotteryCatalog.RequireDeletionCalendar(script);
                Check.Equal(LocalPvfDeletionCalendar.Weekly(script.Section("weekly delete item")),definition.Gift.Template.WeeklyDeletionDay!.Value);
                uint[] original=GiftResourceScript.Integers(script.Section("int data"));
                var actual=definition.Gift.RandomPools.Single().Entries;
                Check.Equal(original.Length/3,actual.Length);
                for(int at=0;at<actual.Length;at++)
                {Check.Equal(original[at*3],actual[at].Reward.TemplateId);Check.Equal((ulong)original[at*3+1],actual[at].Weight);Check.Equal(original[at*3+2],actual[at].Reward.Count);}
            }
            else Check.True(!string.IsNullOrEmpty(reason)&&!reason.Contains("broadcast",StringComparison.Ordinal));
            broadcast.Add(new {Id=id,Registered=definition is not null,Reason=reason});
        }
        Check.Equal(40,broadcastIds.Length);
        uint[] placeIds=[490708997u,490709086u,490709087u,490709088u,490709089u,490709090u,490709091u,490709092u,490709093u,490709094u,
            490709095u,490709096u,490709478u,490709479u,490709480u,490709481u,490709482u,490709483u,490709484u,490709485u,
            490709486u,490709487u,490709488u,490709521u,490018690u,490019021u,490019023u,490019024u,490019025u,490019026u,
            490019027u,490019028u,490019029u,490019030u,490019031u,490019032u,490019033u,490019034u,490019035u,490019036u,
            490019037u,490019038u,490019176u,490020191u,490021180u,490021703u,490021801u,490022030u,490022042u,490023477u];
        var places=new List<object>();int placesReady=0;var sourceIndex=provider.ReadCommerceIndex("stackable").Entries;
        foreach(uint id in placeIds)
        {
            string sourcePath=sourceIndex[id];var script=new GiftResourceScript(provider.ReadText(sourcePath,1024*1024));
            var definition=commerce.FindLottery(id);string? reason=commerce.LotteryUnavailable.GetValueOrDefault(id);
            if(id==490021703)
            {Check.True(definition is null);Check.Throws<InvalidDataException>(()=>LocalPvfLotteryCatalog.RequireTownPlaces(script));}
            else
            {
                bool negative=LocalPvfLotteryCatalog.RequireTownPlaces(script);
                if(definition is not null)
                {
                    placesReady++;Check.Equal(negative,definition.ForbidScene8);
                    Check.Equal(provider.Probe(sourcePath).Sha256,definition.Gift.Template.ResourceHash);
                    uint[] original=GiftResourceScript.Integers(script.Section("int data"));var actual=definition.Gift.RandomPools.Single().Entries;
                    Check.Equal(original.Length/3,actual.Length);
                    for(int at=0;at<actual.Length;at++)
                    {Check.Equal(original[at*3],actual[at].Reward.TemplateId);Check.Equal((ulong)original[at*3+1],actual[at].Weight);Check.Equal(original[at*3+2],actual[at].Reward.Count);}
                }
                else Check.True(!string.IsNullOrEmpty(reason)&&!reason.Contains("native place owner",StringComparison.Ordinal));
            }
            places.Add(new {Id=id,Registered=definition is not null,Reason=reason});
        }
        string path=Path.Combine(Program.Work,"lottery-family-availability.json");File.WriteAllText(path,JsonSerializer.Serialize(new
            {Unavailable=commerce.LotteryUnavailable,BroadcastDefaultSources=40,BroadcastDefaultRegistered=broadcastReady,BroadcastDefault=broadcast,
                TownPlaceSources=50,TownPlaceRegistered=placesReady,TownPlaces=places},new JsonSerializerOptions{WriteIndented=true}));
        return Task.CompletedTask;
    }
}

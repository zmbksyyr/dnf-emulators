using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
namespace Serve100.Tests;
internal static class AutomaticRepairTests
{
    private sealed class Catalog:ILocalCommerceCatalog
    {
        public LocalCashOffer ResolveCash(LocalCharacter c,uint id)=>id==100817?new(id,2682205,1,200)
            {Premium=new(106,604800,LocalCharacterServiceRules.AutoRepairHash)}:throw new InvalidDataException();
        public LocalEquipmentRepairDefinition? FindRepair(uint id)=>new EquipmentRepairTests.Catalog().FindRepair(id);
        public LocalNpcOffer ResolveNpc(LocalCharacter c,uint n,uint s,uint t)=>throw new InvalidDataException();
        public uint SalePrice(uint t)=>throw new InvalidDataException();
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint t,Random? r=null)=>throw new InvalidDataException();
        public void RequireNpc(LocalCharacter c,uint n)=>throw new InvalidDataException();
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Automatic repair native7B and service897 expiry U8 usage reserved fields day boundary",Wire);
        yield return("Automatic repair purchase quota repair one transaction forged plans rollback and cold restore",Storage);
        yield return("Automatic repair native23 handler repair then service897 and immediate repeat no extra quota",Handler);
        yield return("Automatic repair only covers worn and quickbar equipment like the oracle",Scope);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual100 automatic repair SKU100817 seven day service6 daily6 and complete source",Actual);}
    private static Task Wire()
    {
        LocalCharacterServicePackets.ReadAutomaticRepair(Convert.FromHexString("00FFFFFFFF0100"));
        foreach(string hex in new[]{"","00FFFFFFFF0000","00FFFFFFFF010000","030C0001000100"})
            Check.Throws<ProtocolException>(()=>LocalCharacterServicePackets.ReadAutomaticRepair(Convert.FromHexString(hex)));
        var now=new DateTimeOffset(2026,10,18,5,59,59,TimeSpan.FromHours(8));long expiry=now.AddDays(7).ToUnixTimeSeconds();
        var deadline=LocalServiceDeadlines.Empty.With(6,expiry);var usage=new LocalServiceUsage(LocalProgressionRules.DayKey(now),Slot6:5);
        byte[] body=LocalCharacterServiceModule.Packet(deadline,usage,now);Check.Equal(77,body.Length);
        Check.Bytes(new byte[]{1,1,0,0,0},body.AsSpan(0,5).ToArray());
        Check.Equal((uint)expiry,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(3+6+6*9)));
        Check.Equal((byte)5,body[3+10+6*9]);
        Check.Equal((byte)0,LocalCharacterServiceModule.Packet(deadline,usage,now.AddSeconds(1))[3+10+6*9]);
        for(int slot=0;slot<8;slot++)Check.Bytes(new byte[4],body.AsSpan(3+2+slot*9,4).ToArray());
        Check.Equal(0u,BinaryPrimitives.ReadUInt32LittleEndian(LocalCharacterServiceModule.Packet(deadline,usage,now.AddDays(8)).AsSpan(3+6+6*9)));
        return Task.CompletedTask;
    }
    private static async Task<(QuestCinematicTests.Fixture F,Catalog C,DateTimeOffset Now)> Create()
    {
        var f=await QuestCinematicTests.Fixture.Create("automatic-repair");var c=new Catalog();var now=DateTimeOffset.UtcNow;
        var seeded=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],
            [new LocalAssetGrant(EquipmentRepairTests.Template(30),1,new(123,0)),new LocalAssetGrant(EquipmentRepairTests.Template(20),1,new(99,10))],new(Cera:1000-f.Assets.Cera));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seeded,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var worn=LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets).Select(row=>row.Template.TemplateId==30?row with {Location=3,Slot=14}:row));
        using(var write=await f.Store.PrepareAssetsAsync(f.Account,f.Assets,worn,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        // 第二件装备放到快捷栏 3，代表 C23 自动修复覆盖的快捷栏装备。
        var quick=LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets).Select(row=>row.Template.TemplateId==20?row with {Location=0,Slot=3}:row));
        using(var write=await f.Store.PrepareAssetsAsync(f.Account,f.Assets,quick,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var buy=new LocalPremiumPurchase([new(100817,0,255,255)],now);
        var plan=LocalPremiumRules.Plan(f.Account,f.Assets,buy,c);
        using(var write=await f.Store.PreparePremiumAsync(f.Account,f.Assets,plan,buy,c,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.Equal(800L,f.Assets.Cera);Check.Equal(now.ToUnixTimeSeconds()+604800,f.Account.Premium.Services.Slot6);
        Check.Equal(2,LocalItemRules.All(f.Assets).Length);return(f,c,now);
    }
    private static async Task Storage()
    {
        var(f,c,now)=await Create();var before=f.Assets;var plan=LocalAutomaticRepairRules.Plan(f.Account,before,new(20),null,c,now);
        Check.Equal(2,plan.Targets.Length);Check.Equal((byte)1,plan.Character.Gameplay.CharacterServices.Slot6);
        Check.True(LocalItemRules.All(plan.Assets).All(row=>row.Attributes.Durability==row.Template.MaximumDurability));
        Check.Equal(before.Cera,plan.Assets.Cera);Check.Equal(before.Gold,plan.Assets.Gold);
        using(var abort=await f.Store.PrepareAutomaticRepairAsync(f.Account,before,plan,default)){}
        Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
        foreach(var forged in new[]{plan with {Assets=plan.Assets with {Gold=1}},plan with {Character=plan.Character with {Gameplay=plan.Character.Gameplay with {CharacterServices=plan.Character.Gameplay.CharacterServices with {Slot6=2}}}}})
            await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.Store.PrepareAutomaticRepairAsync(f.Account,before,forged,default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,before,plan.Character,plan.Assets,default);});
        var exhausted=f.Account.Selected! with {Gameplay=f.Account.Selected!.Gameplay with {CharacterServices=new(LocalProgressionRules.DayKey(now),Slot6:6)}};
        Check.Throws<InvalidDataException>(()=>LocalCharacterServiceRules.Consume(f.Account,exhausted,6,6,now));
        Check.Equal((byte)1,LocalCharacterServiceRules.Consume(f.Account,exhausted,6,6,now.AddDays(1)).Slot6);
        Check.Throws<InvalidDataException>(()=>LocalAutomaticRepairRules.Plan(f.Account,before,new(20),null,c,now.AddDays(8)));
        string facts=f.Facts();f.Sql("CREATE TRIGGER reject_auto BEFORE UPDATE OF attributes_json ON local_item_assets BEGIN SELECT RAISE(ABORT,'auto rollback'); END");
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var write=await f.Store.PrepareAutomaticRepairAsync(f.Account,before,plan,default);write.Commit();});
        Check.Equal(facts,f.Facts());Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
        f.Sql("DROP TRIGGER reject_auto");
        using(var write=await f.Store.PrepareAutomaticRepairAsync(f.Account,before,plan,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var noOp=LocalAutomaticRepairRules.Plan(f.Account,f.Assets,new(21),null,c,now);Check.True(noOp.Targets.IsEmpty);
        Check.Equal((byte)1,noOp.Character.Gameplay.CharacterServices.Slot6);
        await f.Reconnect(Guid.NewGuid());Check.Equal((byte)1,f.Account.Selected!.Gameplay.CharacterServices.Slot6);
        Check.Equal(now.ToUnixTimeSeconds()+604800,f.Account.Premium.Services.Slot6);
        Check.True(LocalItemRules.All(f.Assets).All(row=>row.Attributes.Durability==row.Template.MaximumDurability));
    }
    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"Boot";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        =>command is ObserveFrameCommand {Name:"AutoBoot"}?ValueTask.FromResult(new CommandEffect("AutoBoot",new Boot(f.Account,f.Assets))):inner.ExecuteAsync(command,context,token);}
    private static async Task Handler()
    {
        var(f,c,now)=await Create();await using var owner=new GameSession(8,new Bootstrap(f,new LocalAutomaticRepairExecutor(f.Store,c,new FoundationExecutor(),()=>now)));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("AutoBoot"));
        var handler=LocalCharacterServiceModule.Routes(LocalAutomaticRepairModule.Routes(LocalCommerceModule.Routes()),()=>now)
            .Single(row=>row.Key.Opcode==23).Value;
        var frames=new List<WirePacket>();var context=new RouteContext(owner,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,23,42,Convert.FromHexString("00FFFFFFFF0100")),TransportKind.Game,PacketDirection.ClientToServer);
        await handler.HandleAsync(packet,context,default);
        Check.True(frames.Select(p=>(p.Class,p.Opcode)).SequenceEqual(new (byte,ushort)[]{(1,23),(0,13),(0,14),(1,897)}));
        Check.Equal((byte)1,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.CharacterServices.Slot6);
        string facts=f.Facts();frames.Clear();await handler.HandleAsync(packet,context,default);Check.Equal(facts,f.Facts());
        Check.True(frames.All(p=>p.Opcode!=897));Check.Equal((byte)1,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.CharacterServices.Slot6);
    }
    private static async Task Scope()
    {
        var(f,c,now)=await Create();
        // 普通背包中的受损装备不属于自动修复范围（参考服只修穿戴与快捷栏 3..8）。
        var bag=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[new LocalAssetGrant(EquipmentRepairTests.Template(20),1,new(77,10))],new());
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,bag,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var bagItem=LocalItemRules.All(f.Assets).Single(row=>row.Location==0&&!LocalItemQuickSlots.Slot(row.Slot)&&row.Template.Kind!=LocalItemKind.Stackable);
        Check.True(bagItem.Attributes.Durability<bagItem.Template.MaximumDurability);
        var plan=LocalAutomaticRepairRules.Plan(f.Account,f.Assets,new(30),null,c,now);
        Check.Equal(2,plan.Targets.Length);
        Check.True(!plan.Targets.Contains(bagItem.InstanceId));
        Check.Equal(bagItem.Attributes.Durability,LocalItemRules.All(plan.Assets).Single(row=>row.InstanceId==bagItem.InstanceId).Attributes.Durability);
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var c=new LocalCommerceCatalog(provider);var strict=ResourcePins.Strict;
        try
        {
            ResourcePins.Strict=!string.Equals(config.Settings["Resources:StrictContentPins"],"false",StringComparison.OrdinalIgnoreCase);
            c.Prepare();
        }
        finally{ResourcePins.Strict=strict;}
        var character=new LocalCharacter(1,0,"auto",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"");
        var offer=c.ResolveCash(character,100817);LocalPremiumRules.RequireOffer(offer);
        Check.Equal(200u,offer.Cera);Check.Equal((byte)106,offer.Premium!.Type);Check.Equal(604800u,offer.Premium.Seconds);
        Check.Equal(0u,LocalServerActivities.InactivePurchaseMileage(2,LocalServerActivities.Current));
        Check.Bytes(LocalFatePackets.EventVisibility108(new ushort[]{4171,2520,2554}),LocalFatePackets.EventVisibility108(LocalServerActivities.Current));
        Check.Throws<InvalidDataException>(()=>LocalServerActivities.InactivePurchaseMileage(2,[4171,266]));
        Check.Throws<ProtocolException>(()=>LocalFatePackets.EventVisibility108(new ushort[]{4171,266}));
        // SKU 100538 is now registered, but it must remain slot 5, not automatic repair.
        Check.True(LocalFreeStaminaService.Matches(c.ResolveCash(character,100538)));
        return Task.CompletedTask;
    }
}

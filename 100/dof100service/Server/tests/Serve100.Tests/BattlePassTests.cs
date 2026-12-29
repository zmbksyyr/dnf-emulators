using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static class BattlePassTests
{
    private static readonly LocalBattlePassDefinition Definition=new(new string('A',64),490705043,490705044,70289,
        Enumerable.Range(1,100).ToImmutableDictionary(i=>i,i=>ImmutableArray.Create(new LocalBattlePassReward(10,1,0),new LocalBattlePassReward(10,2,1))),
        Enumerable.Range(1,100).Select(i=>i==100?0:1000).ToImmutableArray())
        {Schedule=new(1,int.MaxValue)};
    private sealed class Items:ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>id==10?new(10,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,new string('B',64)):null;
    }
    private sealed class Catalog:ILocalCommerceCatalog
    {
        public LocalCashOffer ResolveCash(LocalCharacter c,uint id)=>id switch
        {105659=>new(id,490705043,1,4900){BattlePass=new(Definition,false)},105660=>new(id,490705044,1,15900){BattlePass=new(Definition,true)},_=>throw new InvalidDataException()};
        public LocalNpcOffer ResolveNpc(LocalCharacter c,uint n,uint s,uint t)=>throw new InvalidDataException();
        public uint SalePrice(uint t)=>throw new InvalidDataException();
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint t,Random? r=null)=>throw new InvalidDataException();
        public void RequireNpc(LocalCharacter c,uint n)=>throw new InvalidDataException();
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Battle Pass native claim capture and info reward word boundaries",Wire);
        yield return("Battle Pass account purchase dependency and complete SQLite rollback reconnect",Purchase);
        yield return("Battle Pass purchased mall codes survive reconnect without resetting unrelated products",PurchaseVisibility);
        yield return("Battle Pass reward account claim atomicity duplicate forged plan and reconnect",Claim);
        yield return("Battle Pass owner route publishes committed claim and retries state after send failure",Route);
        yield return("Battle Pass rejected claims show native text without changing rewards or disguising success",ClaimFailureFeedback);
        yield return("Battle Pass approved maximum bonus consumes one threshold atomically and keeps remainder",MaximumBonus);
        yield return("Battle Pass EV2520 padded Lv1 basic claim capture keeps native reply order",Ev2520ClaimCapture);
        yield return("Battle Pass 0304 weekly mission 23 native success, duplicate and unmet claims",WeeklyClaimCapture);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual100 Battle Pass SKU prices PVF level rewards and native template ownership",Actual);}
    private static async Task MaximumBonus()
    {
        var f=await QuestCinematicTests.Fixture.Create("battlepass-max-bonus");
        var definition=Definition with {MaximumBonus=new(10000,10,1,1964,1965)};
        var state=LocalBattlePassState.Empty with {Season=definition.ResourceHash,Level=100,Experience=25000};
        var json=System.Text.Json.JsonSerializer.Serialize(state);
        f.Sql("INSERT INTO local_account_battle_pass(account,state_json) VALUES('local','"+json.Replace("'","''")+"')");
        await f.Reconnect(Guid.NewGuid());var items=new Items();var request=new LocalBattlePassClaim(2,0,100);
        var plan=LocalBattlePassRules.Claim(f.Account,f.Assets,request,definition,items,DateTimeOffset.UtcNow);
        Check.Equal(15000,plan.Assets.Premium.BattlePass.Experience);
        Check.True(!plan.Assets.Premium.BattlePass.Advanced);Check.Equal(1U,plan.Assets.Items.Single().Count);
        Check.Throws<InvalidDataException>(()=>LocalBattlePassRules.ValidatePlan(f.Account,f.Assets,
            plan with {Assets=plan.Assets with {Premium=plan.Assets.Premium with {BattlePass=state with {Experience=5000}}}},items));
        string original=f.Facts();
        f.Sql("CREATE TRIGGER fail_bonus BEFORE UPDATE ON local_account_battle_pass BEGIN SELECT RAISE(ABORT,'bonus rollback'); END");
        try{using var failed=await f.Store.PrepareBattlePassClaimAsync(f.Account,f.Assets,plan,items,default);throw new InvalidOperationException("Expected rollback");}
        catch(LocalEntryPersistenceException){}
        Check.Equal(original,f.Facts());f.Sql("DROP TRIGGER fail_bonus");
        for(int i=0;i<2;i++)
        {
            plan=LocalBattlePassRules.Claim(f.Account,f.Assets,request,definition,items,DateTimeOffset.UtcNow);
            using var write=await f.Store.PrepareBattlePassClaimAsync(f.Account,f.Assets,plan,items,default);
            write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
        }
        await f.Reconnect(Guid.NewGuid());Check.Equal(5000,f.Assets.Premium.BattlePass.Experience);
        Check.Equal(2U,f.Assets.Items.Single().Count);
        Check.Throws<InvalidDataException>(()=>LocalBattlePassRules.Claim(f.Account,f.Assets,request,definition,items,DateTimeOffset.UtcNow));
    }
    private static Task Wire()
    {
        var start=new DateTimeOffset(2026,10,19,2,0,0,TimeSpan.FromHours(8));
        var schedule=new LocalBattlePassSchedule(start.ToUnixTimeSeconds(),start.AddDays(30).ToUnixTimeSeconds());
        schedule.Validate();Check.True(!schedule.Active(start.AddSeconds(-1)));Check.True(schedule.Active(start));
        Check.True(schedule.Active(start.AddDays(30).AddSeconds(-1)));Check.True(!schedule.Active(start.AddDays(30)));
        Check.Throws<InvalidDataException>(()=>new LocalBattlePassSchedule(123,123).Validate());
        Check.Throws<InvalidDataException>(()=>LocalBattlePassSchedule.Disabled.RequireActive(start));
        var eventBody=LocalFatePackets.EventVisibility108(new ushort[]{4171,2520},checked((uint)schedule.EndsAt));
        Check.Equal(83,eventBody.Length);Check.Equal((byte)1,eventBody[32]);
        Check.Bytes(new byte[]{0xD8,0x09},eventBody.AsSpan(33,2).ToArray());
        Check.Equal((uint)schedule.EndsAt,System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(eventBody.AsSpan(35,4)));
        Check.True(eventBody.AsSpan(39).ToArray().All(b=>b==0));
        Check.Throws<ProtocolException>(()=>LocalFatePackets.EventVisibility108(new ushort[]{4171},100));
        Check.Equal(((byte)0,(byte)0,1),LocalBattlePassPackets.ReadClaim(Convert.FromHexString("0000E69D00000000C8F4074501000001000000")));
        Check.Equal(((byte)1,(byte)0,1),LocalBattlePassPackets.ReadClaim(Convert.FromHexString("4031C8960000000000822C3100010001000000")));
        Check.Bytes(Convert.FromHexString("010000003200000000000000000000000000000000"),LocalBattlePassPackets.Info(true,50,0));
        Check.Throws<ProtocolException>(()=>LocalBattlePassPackets.ReadClaim(new byte[18]));
        Check.Throws<ProtocolException>(()=>LocalBattlePassPackets.ReadClaim(new byte[19]));
        var bits=new byte[28];bits[1]=128;bits[2]=1;bits[26]=8;
        var state=new LocalBattlePassState(new string('A',64),Claims:Convert.ToHexString(bits));
        Check.True(LocalBattlePassRules.Claimed(state,16,0));Check.True(LocalBattlePassRules.Claimed(state,17,0));
        Check.True(LocalBattlePassRules.Claimed(state,100,1));Check.True(!LocalBattlePassRules.Claimed(state,99,1));
        Check.Bytes(bits,LocalBattlePassPackets.Rewards(state.Claims));return Task.CompletedTask;
    }
    private static async Task<LocalCommerceOutcome> Buy(QuestCinematicTests.Fixture f,uint sku)
    {
        var executor=new LocalCommerceExecutor(f.Store,new Catalog(),new Items(),new FoundationExecutor());
        var effect=await executor.ExecuteAsync(new LocalCashBuyCommand(1,sku),f.Context(),default);
        using var prepared=effect.Prepared;var result=(LocalCommerceOutcome)(prepared?.Commit()??prepared?.Success??effect).Outcome!;
        if(result.Apply){f.Account=result.Account;f.Assets=result.Assets!;}return result;
    }
    private static async Task Purchase()
    {
        var f=await QuestCinematicTests.Fixture.Create("battlepass-purchase");
        f.Sql("UPDATE local_entry_accounts SET cera=100000");await f.Reconnect(Guid.NewGuid());
        string initial=f.Facts();long balance=f.Assets.Cera;
        f.Sql("CREATE TRIGGER fail_pass BEFORE INSERT ON local_account_battle_pass BEGIN SELECT RAISE(ABORT,'pass rollback'); END");
        Check.Equal(LocalCommerceStatus.PersistenceFailure,(await Buy(f,105659)).Result);Check.Equal(initial,f.Facts());
        Check.Equal(balance,(await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Cera);
        f.Sql("DROP TRIGGER fail_pass");
        Check.Equal(LocalCommerceStatus.CashBought,(await Buy(f,105659)).Result);Check.True(f.Account.Premium.BattlePass.Certificate);
        Check.Equal(balance-4900,f.Assets.Cera);Check.Equal(1,f.Account.Premium.BattlePass.Level);Check.True(f.Assets.Items.IsEmpty);
        Check.Equal(LocalCommerceStatus.Rejected,(await Buy(f,105659)).Result);
        await f.Reconnect(Guid.NewGuid());Check.True(f.Account.Premium.BattlePass.Advanced);
        Check.Equal(LocalCommerceStatus.CashBought,(await Buy(f,105660)).Result);Check.Equal(50,f.Account.Premium.BattlePass.Level);
        Check.Equal(balance-20800,f.Assets.Cera);Check.Equal(LocalCommerceStatus.Rejected,(await Buy(f,105660)).Result);
        Check.Equal(LocalCommerceStatus.Rejected,(await Buy(f,105659)).Result);
        var direct=LocalBattlePassRules.Buy(LocalAccountPremium.Empty,new Catalog().ResolveCash(f.Account.Selected!,105660));
        Check.True(direct.BattlePass.Deluxe&&!direct.BattlePass.Certificate);Check.Equal(50,direct.BattlePass.Level);
        Check.Throws<InvalidDataException>(()=>LocalBattlePassRules.Buy(direct,new Catalog().ResolveCash(f.Account.Selected!,105659)));
    }
    private sealed class VisibilityInner:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>ValueTask.FromResult(new RouteResult("VisibilityFixture"));
    }
    private static async Task PurchaseVisibility()
    {
        Check.Bytes(Convert.FromHexString("0002009112010092120100"),LocalBattlePassPackets.PurchasedCodes([70289,70290]));
        Check.Throws<ProtocolException>(()=>LocalBattlePassPackets.PurchasedCodes([70289,70289]));
        Check.Throws<ProtocolException>(()=>LocalBattlePassPackets.PurchasedCodes([0]));
        var f=await QuestCinematicTests.Fixture.Create("battlepass-purchase-visibility");
        f.Sql("UPDATE local_entry_accounts SET cera=100000");
        await using var session=new GameSession(8,new SetExecutor());
        await f.Reconnect(session.Id);await session.SubmitAsync(new SetState(f.Account,f.Assets));
        var key=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,120);
        var handler=LocalBattlePassModule.Routes([new(key,new VisibilityInner())],()=>Definition).Single(r=>r.Key==key).Value;
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,120,1,[]),TransportKind.Game,PacketDirection.ClientToServer);
        var frames=new List<WirePacket>();bool fail=false;
        ValueTask Send(byte[] bytes,CancellationToken token)
        {
            var frame=PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient);
            if(fail&&frame.Opcode==68)throw new IOException("Visibility send failure");
            frames.Add(frame);return ValueTask.CompletedTask;
        }
        var context=new RouteContext(session,Send,(_,_)=>ValueTask.CompletedTask);
        await handler.HandleAsync(packet,context,default);Check.True(frames.All(p=>p.Opcode!=68));frames.Clear();
        Check.Equal(LocalCommerceStatus.CashBought,(await Buy(f,105659)).Result);
        await session.SubmitAsync(new SetState(f.Account,f.Assets));
        await handler.HandleAsync(packet,context,default);
        Check.Bytes(Convert.FromHexString("00010092120100"),frames.Single(p=>p.Opcode==68).Body);frames.Clear();
        await handler.HandleAsync(packet,context,default);Check.True(frames.All(p=>p.Opcode!=68));
        Check.Equal(LocalCommerceStatus.CashBought,(await Buy(f,105660)).Result);
        await session.SubmitAsync(new SetState(f.Account,f.Assets));frames.Clear();
        await handler.HandleAsync(packet,context,default);
        // Upgrade appends only the newly exhausted deluxe code.
        Check.Bytes(Convert.FromHexString("00010091120100"),frames.Single(p=>p.Opcode==68).Body);
        await using var reconnected=new GameSession(8,new SetExecutor());
        await f.Reconnect(reconnected.Id);await reconnected.SubmitAsync(new SetState(f.Account,f.Assets));
        var nextContext=new RouteContext(reconnected,Send,(_,_)=>ValueTask.CompletedTask);
        string facts=f.Facts();frames.Clear();fail=true;
        await Check.ThrowsAsync<IOException>(async()=>await handler.HandleAsync(packet,nextContext,default));
        fail=false;await handler.HandleAsync(packet,nextContext,default);
        Check.Bytes(Convert.FromHexString("0002009112010092120100"),frames.Single(p=>p.Opcode==68).Body);
        Check.Equal(facts,f.Facts());frames.Clear();
        await handler.HandleAsync(packet,nextContext,default);Check.True(frames.All(p=>p.Opcode!=68));
        Check.Equal(LocalCommerceStatus.Rejected,(await Buy(f,105660)).Result);Check.Equal(facts,f.Facts());
    }
    private static async Task Claim()
    {
        var f=await QuestCinematicTests.Fixture.Create("battlepass-claim");var items=new Items();
        // One remaining stack unit admits a single reward, but not two levels.
        // The rejected batch must not change the original items or claim bits.
        var premium=f.Assets.Premium with {BattlePass=LocalBattlePassState.Empty with {Season=Definition.ResourceHash,Level=2}};
        var template=items.Get(10)!;
        var slots=LocalItemQuickSlots.AcquisitionSlots(template,f.Assets).ToArray();
        var almostFull=f.Assets with {Premium=premium,Items=slots.Select(slot=>
            new LocalItemAsset(Guid.NewGuid(),template,slot==65?999U:1000U,0,checked((ushort)slot),new(0,0),new byte[119].ToImmutableArray(),[])).ToImmutableArray()};
        var capacityAccount=f.Account with {Premium=premium};
        try{LocalBattlePassRules.Claim(capacityAccount,almostFull,new(1,0,2),Definition,items,DateTimeOffset.UtcNow);throw new InvalidOperationException("Expected batch capacity rejection");}
        catch(InvalidDataException ex){Check.Equal("Asset destination category is full",ex.Message);}
        Check.Equal(999U,almostFull.Items.Single(i=>i.Slot==65).Count);Check.True(!LocalBattlePassRules.Claimed(almostFull.Premium.BattlePass,1,0));
        var single=LocalBattlePassRules.Claim(capacityAccount,almostFull,new(0,0,1),Definition,items,DateTimeOffset.UtcNow);
        Check.Equal(1000U,single.Assets.Items.Single(i=>i.Slot==65).Count);
        var plan=LocalBattlePassRules.Claim(f.Account,f.Assets,new(0,0,1),Definition,items,DateTimeOffset.UtcNow);
        Check.Throws<InvalidDataException>(()=>LocalBattlePassRules.Claim(f.Account,f.Assets,new(0,1,1),Definition,items,DateTimeOffset.UtcNow));
        Check.Throws<InvalidDataException>(()=>LocalBattlePassRules.Claim(f.Account,f.Assets,new(0,0,2),Definition,items,DateTimeOffset.UtcNow));
        Check.Throws<InvalidDataException>(()=>LocalBattlePassRules.ValidatePlan(f.Account,f.Assets,plan with {Assets=plan.Assets with {Cera=plan.Assets.Cera+1}},items));
        string initial=f.Facts();f.Sql("CREATE TRIGGER fail_pass_claim BEFORE INSERT ON local_account_battle_pass BEGIN SELECT RAISE(ABORT,'claim rollback'); END");
        try{using var rejected=await f.Store.PrepareBattlePassClaimAsync(f.Account,f.Assets,plan,items,default);throw new InvalidOperationException("Expected rollback");}
        catch(LocalEntryPersistenceException){ }
        Check.Equal(initial,f.Facts());f.Sql("DROP TRIGGER fail_pass_claim");
        using(var write=await f.Store.PrepareBattlePassClaimAsync(f.Account,f.Assets,plan,items,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.Equal(1U,f.Assets.Items.Single().Count);Check.True(LocalBattlePassRules.Claimed(f.Account.Premium.BattlePass,1,0));
        var uid=f.Assets.Items.Single().InstanceId;await f.Reconnect(Guid.NewGuid());Check.Equal(uid,f.Assets.Items.Single().InstanceId);
        Check.Throws<InvalidDataException>(()=>LocalBattlePassRules.Claim(f.Account,f.Assets,new(1,0,1),Definition,items,DateTimeOffset.UtcNow));
        f.Sql("UPDATE local_entry_accounts SET cera=100000");await f.Reconnect(Guid.NewGuid());
        Check.Equal(LocalCommerceStatus.CashBought,(await Buy(f,105660)).Result);
        Check.Throws<InvalidDataException>(()=>LocalBattlePassRules.Claim(f.Account,f.Assets,new(2,1,50),Definition,items,DateTimeOffset.UtcNow));
        Check.Throws<InvalidDataException>(()=>LocalBattlePassRules.Claim(f.Account,f.Assets,new(1,1,49),Definition,items,DateTimeOffset.UtcNow));
        Check.Throws<InvalidDataException>(()=>LocalBattlePassRules.Claim(f.Account,f.Assets,new(1,0,50),Definition,items,DateTimeOffset.UtcNow));
        var all=LocalBattlePassRules.Claim(f.Account,f.Assets,new(1,1,50),Definition,items,DateTimeOffset.UtcNow);
        using(var write=await f.Store.PrepareBattlePassClaimAsync(f.Account,f.Assets,all,items,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.Equal(150U,f.Assets.Items.Single().Count);
        Check.True(Enumerable.Range(1,50).All(level=>LocalBattlePassRules.Claimed(f.Account.Premium.BattlePass,level,0)
            &&LocalBattlePassRules.Claimed(f.Account.Premium.BattlePass,level,1)));
        await f.Reconnect(Guid.NewGuid());
        Check.Throws<InvalidDataException>(()=>LocalBattlePassRules.Claim(f.Account,f.Assets,new(1,1,50),Definition,items,DateTimeOffset.UtcNow));
    }
    private static async Task Ev2520ClaimCapture()
    {
        // Frozen native capture (EV2520 Lv.1 basic tier): 19-byte application body padded to 32 bytes.
        var wireBody=Convert.FromHexString("00008C6100000000B8E809450100000100000000000000000000000000000000");
        var claim=wireBody[..19];
        Check.Equal(32,wireBody.Length);
        Check.Throws<ProtocolException>(()=>LocalBattlePassPackets.ReadClaim(wireBody));
        Check.Equal(((byte)0,(byte)0,1),LocalBattlePassPackets.ReadClaim(claim));
        Check.True(claim.Length==19&&claim[13]==0&&claim[14]==0);

        bool previous=NativeGameCodec.Enabled;
        NativeGameCodec.Enabled=true;
        try
        {
            _=LocalBattlePassModule.Routes([],()=>null).ToList();
            var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,1768,35,wireBody);
            WirePacket? selected=null;
            foreach(var cut in NativeGameCodec.LengthCandidates(raw))
            {
                var trial=PacketCodec.Decode(cut,TransportKind.Game,PacketDirection.ClientToServer);
                if(BodyProbes.For(1768)?.Accepts(trial)==true){selected=trial;break;}
            }
            Check.True(selected is not null);
            Check.Bytes(claim,selected!.Body);
            Check.Equal(((byte)0,(byte)0,1),LocalBattlePassPackets.ReadClaim(selected.Body));

            var f=await QuestCinematicTests.Fixture.Create("battlepass-ev2520-capture");
            var now=DateTimeOffset.UtcNow;
            var missions=new LocalBattlePassMissionState
            {
                DailyPeriod=LocalBattlePassMissionRules.DailyPeriod(now),WeeklyPeriod=LocalBattlePassMissionRules.WeeklyPeriod(now),
                Daily=Enumerable.Range(1,6).Select(id=>new LocalBattlePassMissionProgress(id)).ToImmutableArray(),
                Weekly=Enumerable.Range(23,6).Select(id=>new LocalBattlePassMissionProgress(id)).ToImmutableArray(),
                Season=Enumerable.Range(42,30).Select(id=>new LocalBattlePassMissionProgress(id)).ToImmutableArray()
            };
            var definition=Definition with
            {
                Missions=Enumerable.Range(1,84).ToImmutableDictionary(id=>id,id=>new LocalBattlePassMissionDefinition(id,10,200,3,"fixture",-1))
            };
            var saved=new LocalBattlePassState(definition.ResourceHash){MissionState=missions};
            f.Sql("INSERT INTO local_account_battle_pass(account,state_json) VALUES('"+f.Account.Account+"','"
                +System.Text.Json.JsonSerializer.Serialize(saved).Replace("'","''")+"')");
            await using var session=new GameSession(8,new LocalBattlePassExecutor(f.Store,definition,new Items(),new SetExecutor()));
            await f.Reconnect(session.Id);
            long before=LocalItemRules.All(f.Assets).Where(row=>row.Template.TemplateId==10).Sum(row=>(long)row.Count);
            await session.SubmitAsync(new SetState(f.Account,f.Assets));
            Check.True(LocalEntryRules.Owns(session.Snapshot.Get<LocalAccountSnapshot>()!,session.Id));
            // Keep the production acquisition projection in the route to catch duplicate wallet rows.
            var handler=LocalInventoryAcquisitionModule.Routes(LocalBattlePassModule.Routes([],()=>definition))
                .Single(r=>r.Key.Opcode==1768).Value;
            var frames=new List<WirePacket>();
            var context=new RouteContext(session,(bytes,_)=>
            {
                frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask);
            var result=await handler.HandleAsync(selected!,context,default);
            Check.Equal("LocalBattlePassClaimed",result.Outcome);
            // Captured order: ACK1768, bag increment N14, then state projections N1850/N1851/N1852/N1863.
            Check.True(frames.Select(frame=>frame.Opcode).SequenceEqual(new ushort[]{1768,14,1850,1851,1852,1863}));
            Check.Bytes(new byte[]{1},frames[0].Body);
            var delta=frames[1].Body;
            int rows=System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(delta.AsSpan(1));
            // 0304: one ordinary reward, no unchanged wallet rows (156 logical bytes).
            Check.Equal(1,rows);Check.Equal((byte)0,delta[0]);Check.Equal(3+ItemCore.Native,delta.Length);
            Check.Equal(10u,System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(delta.AsSpan(5)));
            Check.Bytes(LocalBattlePassPackets.Info(false,1,0),frames[2].Body);
            Check.Equal(505,frames[3].Body.Length);
            Check.Bytes(Convert.FromHexString("01"+new string('0',54)),frames[4].Body);
            Check.Bytes(new byte[8],frames[5].Body);
            var current=session.Snapshot.Get<LocalAccountSnapshot>()!;
            var after=session.Snapshot.Get<LocalAssetsSnapshot>()!;
            Check.Equal(f.Assets.Gold,after.Gold);Check.Equal(f.Assets.Coin,after.Coin);
            Check.True(LocalBattlePassRules.Claimed(current.Premium.BattlePass,1,0));
            Check.True(!LocalBattlePassRules.Claimed(current.Premium.BattlePass,1,1));
            Check.Equal(before+1,LocalItemRules.All(after).Where(row=>row.Template.TemplateId==10).Sum(row=>(long)row.Count));
        }
        finally{NativeGameCodec.Enabled=previous;}
    }
    private static async Task WeeklyClaimCapture()
    {
        var f=await QuestCinematicTests.Fixture.Create("battlepass-0304");
        var basis=BattlePassMissionTests.Definition();
        var definition=basis with
        {
            Schedule=Definition.Schedule,Rewards=Definition.Rewards,
            SeasonMissionIds=Enumerable.Range(45,30).ToImmutableArray(),
            Missions=basis.Missions.SetItem(23,new(23,3,4500,30,"weekly",-1))
                .SetItem(73,new(73,9,4000,36,"season",1)).SetItem(74,new(74,24,6000,36,"season",1))
        };
        var state=LocalBattlePassMissionRules.Refresh(LocalBattlePassState.Empty,definition,DateTimeOffset.UtcNow,new Random(1));
        state=state with {MissionState=state.MissionState with {Weekly=state.MissionState.Weekly.SetItem(0,new(23,3))}};
        f.Sql("INSERT INTO local_account_battle_pass(account,state_json) VALUES('"+f.Account.Account+"','"
            +System.Text.Json.JsonSerializer.Serialize(state).Replace("'","''")+"')");
        await using var session=new GameSession(8,new LocalBattlePassExecutor(f.Store,definition,new Items(),new SetExecutor()));
        await f.Reconnect(session.Id);await session.SubmitAsync(new SetState(f.Account,f.Assets));
        var frames=new List<WirePacket>();
        var context=new RouteContext(session,(bytes,_)=>
        {frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            var routes=LocalBattlePassModule.Routes([],()=>definition).ToDictionary(r=>r.Key.Opcode,r=>r.Value);
            async Task Send(ushort opcode,byte[] body)
            {
                frames.Clear();
                var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,1,body),
                    TransportKind.Game,PacketDirection.ClientToServer);
                await routes[opcode].HandleAsync(packet,context,default);
            }
            var mission=new byte[29];mission[13]=1;mission[14]=23;mission[16]=1;
            var reward=new byte[19];reward[15]=2;
            await Send(1768,reward);Check.Bytes(new byte[]{0,1,0},frames[0].Body);
            await Send(1767,mission);
            Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{1767,1850,1851,1852,1863}));
            var ack=new byte[17];ack[0]=1;Check.Bytes(ack,frames[0].Body);
            Check.Bytes(LocalBattlePassPackets.Info(false,5,500),frames[1].Body);
            Check.Equal(505,frames[2].Body.Length);Check.Equal((byte)1,frames[2].Body[6*12+9]);
            foreach(int index in new[]{40,41})Check.Equal(1,System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(frames[2].Body.AsSpan(index*12+4)));
            Check.Bytes(new byte[28],frames[3].Body);Check.Bytes(new byte[8],frames[4].Body);
            var after=f.Facts();
            await Send(1767,mission);Check.Bytes(new byte[]{0,1,0},frames[0].Body);
            Check.True(frames.All(p=>p.Opcode!=1863));Check.Equal(after,f.Facts());
            mission[14]=24;
            await Send(1767,mission);Check.Bytes(new byte[]{0,1,0},frames[0].Body);Check.Equal(after,f.Facts());
        }
        finally{NativeGameCodec.Enabled=previous;}
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalCommerceCatalog(resources);bool previous=ResourcePins.Strict;
        // 和 Host 的资源装配使用同一配置。其他用例仍保留进入本测试前的校验策略。
        try
        {
            ResourcePins.Strict=!string.Equals(config.Settings["Resources:StrictContentPins"],"false",StringComparison.OrdinalIgnoreCase);
            catalog.Prepare();
        }
        finally{ResourcePins.Strict=previous;}
        var pass=catalog.BattlePass!;
        Check.True(pass is not null);Check.Equal(100,pass!.Experience.Length);Check.Equal(1000,pass.Experience[0]);Check.Equal(100,pass.Rewards.Count);
        Check.Equal(84,pass.Missions.Count);Check.Equal(121,pass.DailyMissionRows.Length);
        Check.Equal(18,pass.WeeklyMissionRows.Length);Check.Equal(30,pass.SeasonMissionIds.Length);
        Check.Equal(1,pass.WeeklyMissionRows.Count(row=>row.Distinct().Count()!=6));
        Check.True(pass.DailyMissionRows.All(row=>row.Contains(1)));
        Check.True(pass.Missions[1] is {EventType:0,Parameter:-1,Target:2});
        Check.True(pass.Missions[14] is {EventType:9,Parameter:-1,Target:150});
        Check.True(pass.Missions[19] is {EventType:10,Parameter:8,Target:1});
        var c=new LocalCharacter(1,0,"pass",0,1,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"");
        Check.Equal(4900U,catalog.ResolveCash(c,105659).Cera);Check.Equal(15900U,catalog.ResolveCash(c,105660).Cera);
        Check.True(!catalog.TemplateIds.Contains(pass.Certificate)&&!catalog.TemplateIds.Contains(pass.Package));
        Check.True(catalog.BattlePassRewardTemplates.Any(t=>t.TemplateId==490709465));
        Check.True(pass.Rewards.Values.SelectMany(r=>r).Select(r=>r.Template).Append(pass.MaximumBonus!.Template).Distinct().Order()
            .SequenceEqual(catalog.BattlePassRewardTemplates.Select(t=>t.TemplateId).Order()));
        var index=resources.ReadIndex("stackable",1024*1024);
        foreach(uint id in new uint[]{490709500,490709501,490709502,490709516,490709517,490709518,490709549})
        {
            var reward=catalog.BattlePassRewardTemplates.Single(t=>t.TemplateId==id);
            Check.Equal(LocalItemKind.Stackable,reward.Kind);Check.Equal((ushort)65,reward.FirstBagSlot);
            // 分开核实原始活动日期和本服 LocalItemTemplate 的固定期限策略。
            var source=new GiftResourceScript(resources.ReadText(index.Entries[id],1024*1024));
            Check.Equal("`2022-01-13 06:00:00`",source.Section("expiration date"));
            Check.Equal((long)int.MaxValue,reward.ResourceExpiration!.Value);
        }
        foreach(uint id in new uint[]{490709500,490709516})
        {
            string path=index.Entries[id],text=resources.ReadText(path,1024*1024),hash=resources.Probe(path).Sha256;
            if(id==490709500)
            {
                // 强化券已支持普通获取。符文随机盒仍须验证来源。
                var ticket=LocalPvfGiftItemTemplates.Parse(id,false,text,hash);
                Check.Equal((id,hash,LocalItemKind.Stackable),(ticket.TemplateId,ticket.ResourceHash,ticket.Kind));
            }

        }
        return Task.CompletedTask;
    }
    private sealed record SetState(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):SessionCommand;
    private sealed record StateOutcome(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {
        public string Status=>"fixture";
        public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];
    }
    private sealed class SetExecutor:ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            var set=(SetState)command;
            return ValueTask.FromResult(new CommandEffect("fixture",new StateOutcome(set.Account,set.Assets)));
        }
    }
    private static async Task Route()
    {
        var f=await QuestCinematicTests.Fixture.Create("battlepass-route");
        await using var session=new GameSession(8,new LocalBattlePassExecutor(f.Store,Definition,new Items(),new SetExecutor()));
        await f.Reconnect(session.Id);await session.SubmitAsync(new SetState(f.Account,f.Assets));
        var handler=LocalBattlePassModule.Routes([],()=>Definition).Single(r=>r.Key.Opcode==1768).Value;
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,1768,1,
            Convert.FromHexString("0000E69D00000000C8F4074501000001000000")),TransportKind.Game,PacketDirection.ClientToServer);
        var frames=new List<WirePacket>();bool fail=true;
        ValueTask Send(byte[] bytes,CancellationToken token)
        {
            if(fail)throw new IOException("Committed claim send failure");
            frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;
        }
        var context=new RouteContext(session,Send,(_,_)=>ValueTask.CompletedTask);
        try{await handler.HandleAsync(packet,context,default);throw new InvalidOperationException("Expected send failure");}
        catch(IOException){ }
        Check.True(LocalBattlePassRules.Claimed(session.Snapshot.Get<LocalAccountSnapshot>()!.Premium.BattlePass,1,0));
        fail=false;await handler.HandleAsync(packet,context,default);
        Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{1768,488,1850,1852}));
        Check.Bytes(new byte[]{0,1,0},frames[0].Body);Check.Equal((byte)1,frames[3].Body[0]);
        // The first rejected retry populated the projection cache. A subsequent
        // rejection must still restore the native claim buttons, without grants.
        frames.Clear();
        var allPacket=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,1768,2,
            Convert.FromHexString("4031C8960000000000822C3100010001000000")),TransportKind.Game,PacketDirection.ClientToServer);
        await handler.HandleAsync(allPacket,context,default);
        Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{1768,488,1850,1852}));
        Check.Bytes(new byte[]{0,0,0},frames[0].Body);Check.Equal((byte)1,frames[3].Body[0]);
        await f.Reconnect(Guid.NewGuid());Check.Equal(1U,f.Assets.Items.Single().Count);
    }

    private sealed class FeedbackExecutor:ICommandExecutor
    {
        public string Status="Rejected";
        public string? Reason;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is SetState set)return ValueTask.FromResult(new CommandEffect("fixture",new StateOutcome(set.Account,set.Assets)));
            return ValueTask.FromResult(new CommandEffect("LocalBattlePass",new LocalBattlePassOutcome(Status,
                context.Snapshot.Get<LocalAccountSnapshot>()!,context.Snapshot.Get<LocalAssetsSnapshot>(),Reason)));
        }
    }
    private static async Task ClaimFailureFeedback()
    {
        var f=await QuestCinematicTests.Fixture.Create("battlepass-feedback");var executor=new FeedbackExecutor();
        await using var session=new GameSession(8,executor);
        await f.Reconnect(session.Id);await session.SubmitAsync(new SetState(f.Account,f.Assets));
        var handler=LocalBattlePassModule.Routes([],()=>Definition).Single(r=>r.Key.Opcode==1768).Value;
        var frames=new List<WirePacket>();var context=new RouteContext(session,(bytes,_)=>
        {frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var body=Convert.FromHexString("4031C8960000000000822C3100010001000000");
        WirePacket Packet(byte[] data)=>PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,1768,3,data),TransportKind.Game,PacketDirection.ClientToServer);
        string original=f.Facts();
        foreach(var (reason,text) in new[]{
            ("Asset destination category is full","物品栏对应分类空间不足，请整理背包后再领取。"),
            ("Battle Pass reward qualification is not met","尚未达到奖励等级，或未获得对应的高级探险家资格。"),
            ("Battle Pass reward already claimed or absent","奖励已经领取，或当前没有可领取的奖励。"),
            ("Carried inventory weight would exceed the character limit","领取后会超过角色负重上限。"),
            ("Commit rolled back","保存失败，本次领取已回滚。"),
            ("Explicit server rejection","Explicit server rejection")})
        {
            executor.Reason=reason;executor.Status=reason=="Commit rolled back"?"PersistenceFailure":"Rejected";frames.Clear();
            var result=await handler.HandleAsync(Packet(body),context,default);Check.Equal(reason,result.Detail);
            Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{1768,488,1850,1852}));
            var notice=frames[1];Check.Equal((byte)0,notice.Class);Check.Equal((byte)0,notice.Body[0]);
            Check.Equal(notice.Body.Length-5,(int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(notice.Body.AsSpan(1)));
            Check.Equal("探险记领奖失败："+text,System.Text.Encoding.GetEncoding(936).GetString(notice.Body,5,notice.Body.Length-5));
            Check.Equal(original,f.Facts());Check.True(!LocalBattlePassRules.Claimed(session.Snapshot.Get<LocalAccountSnapshot>()!.Premium.BattlePass,1,0));
        }
        frames.Clear();await handler.HandleAsync(Packet([]),context,default);
        Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{1768,488}));
        executor.Status="Claimed";executor.Reason=null;frames.Clear();await handler.HandleAsync(Packet(body),context,default);
        Check.True(frames.All(p=>p.Opcode!=488));Check.Bytes(new byte[]{1},frames.Single(p=>p.Opcode==1768).Body);
        executor.Status="LeaseLost";frames.Clear();
        try{await handler.HandleAsync(Packet(body),context,default);throw new InvalidOperationException("Expected retired owner");}
        catch(ProtocolException){}
        Check.Equal(0,frames.Count);
        Check.Bytes(Convert.FromHexString("0004000000B4EDCEF3"),LocalServerNoticePackets.Announcement("错误"));
        Check.Throws<ProtocolException>(()=>LocalServerNoticePackets.Announcement("x\0y"));
        Check.Throws<ProtocolException>(()=>LocalServerNoticePackets.Announcement(new string('x',513)));
    }
}

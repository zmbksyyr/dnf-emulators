using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static partial class MedalCraftTests
{
    private sealed class GemOwner(Fixture fixture):ICommandExecutor
    {
        public QuestCinematicTests.Fixture Db=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand
                ?ValueTask.FromResult(new CommandEffect("MedalBootstrap",new LocalEquipmentCraftOutcome(Db.Account,Db.Assets,Apply:true)))
                :new LocalEquipmentCraftExecutor(Db.Store,fixture.Catalog,fixture.Templates,new FoundationExecutor()).ExecuteAsync(command,context,token);
    }

    private static async Task GemStorage()
    {
        using var f=new Fixture();
        var executor=new GemOwner(f);
        await using var owner=new GameSession(8,executor);
        var db=executor.Db=await QuestCinematicTests.Fixture.Create("medal-gem",owner.Id);
        await db.Save(db.Account.Selected! with {Level=100});
        var now=DateTimeOffset.UtcNow;
        var seeded=LocalAssetMutations.PlanChange(db.Account,db.Assets,[],
            [LocalGiftBoxRules.Grant(f.Template(100380036),1,now,123456),LocalGiftBoxRules.Grant(f.Template(90033),2,now)],new());
        using(var write=await db.Store.PrepareGameplayChangeAsync(db.Account,db.Assets,db.Account.Selected!,seeded,default))
        {write.Commit();db.Account=write.ProposedAccount;db.Assets=write.ProposedAssets;}
        var medal=LocalItemRules.All(db.Assets).Single(row=>row.Template.TemplateId==100380036);
        var wear=LocalAssetsRules.Plan(db.Account,db.Assets,new(300,38,medal.Slot,100380036,1,3,32,0,0,uint.MaxValue,0,0));
        using(var write=await db.Store.PrepareAssetsAsync(db.Account,db.Assets,wear.Next,default))
        {write.Commit();db.Account=write.ProposedAccount;db.Assets=write.ProposedAssets;}

        byte[] sockets=[0,0,0,0,0,0,34,0];
        void Verify(LocalAccountSnapshot account,LocalAssetsSnapshot assets)
        {
            var worn=account.Selected!.Worn.Single(row=>row.Slot==32);
            Check.Equal(medal.InstanceId,worn.InstanceId);
            Check.Bytes(sockets,worn.Raw119.AsSpan()[101..109].ToArray());
            var saved=LocalItemRules.All(assets).Single(row=>row.Location==3&&row.Slot==32);
            Check.Bytes(sockets,saved.Raw119.AsSpan()[101..109].ToArray());
            Check.Equal(1u,LocalItemRules.All(assets).Single(row=>row.Location==38&&row.Slot==56).Count);
        }
        var gem=new LocalEquipmentCraftCommand(301,LocalEquipmentCraftMethod.MedalGem,38,3,100380036,56){GemTemplate=90033};
        var plan=LocalEquipmentCraftRules.Plan(db.Account,db.Assets,gem,f.Catalog,f.Templates,0,77);
        // 检查未发布的提案，释放事务后再由真实 C823 会话提交。
        using(var proposal=await db.Store.PrepareEquipmentCraftAsync(db.Account,db.Assets,plan.Assets,f.Catalog,f.Templates,default))
            Verify(proposal.ProposedAccount,proposal.ProposedAssets);

        await owner.SubmitAsync(new ObserveFrameCommand("MedalBootstrap"));
        var handler=LocalEquipmentCraftModule.Routes().Single(r=>r.Key.Opcode==823).Value;
        var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(raw,_)=>
        {
            frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        bool native=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            var body=Convert.FromHexString("84ADFB053800B15F010003");
            var result=await handler.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,823,301,false,body,[]),context,default);
            Check.True(result.Outcome=="LocalMedalGemUsed",result.Detail??result.Outcome);
            Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{13,14,2,823}));
            Check.Bytes(sockets,frames[1].Body[104..112]);
            Check.Equal((byte)1,frames[2].Body[0]);
            Check.True(frames[2].Body.AsSpan().IndexOf(new byte[]{8,0,0,0,0,0,0,0,0,0,34,0})>=0);
            Check.Bytes([1],frames[3].Body);
            db.Sync(owner);
            Verify(db.Account,db.Assets);
        }
        finally{NativeGameCodec.Enabled=native;}
        Verify(db.Account,await db.Store.ReadAssetsAsync(db.Account,default));
        await db.Reconnect(Guid.NewGuid());
        Verify(db.Account,db.Assets);
    }
}

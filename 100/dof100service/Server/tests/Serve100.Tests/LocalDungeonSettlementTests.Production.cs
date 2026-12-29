using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static async Task ProductionAndAnton()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),
            Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var quests=new LocalQuestCatalog(pvf);quests.Prepare([10022,10023,10024,10025,10026,3779,12829]);
        var items=new LocalPvfItemTemplates(pvf);
        uint[] ids=[10302667,10163135,101000003,10099774,10302653,3262,10095687,10095688,10095689,10095690,
            10158124,10163199,3168,3173];
        items.Prepare(ids.Concat(LocalEpicProduction.Outputs));
        foreach(uint id in ids.Concat(LocalEpicProduction.Outputs))Check.True(items.Get(id)!=null,$"Missing epic or Anton template {id}");
        foreach(ushort id in new ushort[]{10023,10024,10025,10026,12829})
            Check.True(quests.Get(id) is {UnsupportedReason:null},$"{id} {quests.Get(id)?.UnsupportedReason}");
        var f=await StoryActor(40,0,85,10022,3779);
        var now=DateTimeOffset.UtcNow;
        var executor=new LocalQuestsExecutor(f.Store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),
            items.Get,new FoundationExecutor(),clock:()=>now,catalystWeapon:items.IsCatalystWeapon);
        uint Count(uint item)=>(uint)LocalItemRules.All(f.Assets).Where(r=>r.Template.TemplateId==item).Sum(r=>r.Count);
        ushort Slot(uint item)=>LocalItemRules.All(f.Assets).First(r=>r.Template.TemplateId==item).Slot;
        async Task Add(uint item,uint count)
        {
            var next=LocalAssetMutations.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(items.Get(item)!,count,now) with {Detail=[]});
            using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default);
            write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
        }
        async Task<LocalGameplayOutcome> Send(SessionCommand command,LocalGameplayStatus expected=LocalGameplayStatus.Progressed)
        {
            long revision=f.Assets.Revision;
            var o=(LocalGameplayOutcome)f.Apply(await executor.ExecuteAsync(command,f.Context,default)).Outcome!;
            Check.True(o.Result==expected,$"{command}: {o.Result} {o.Reason}");
            if(expected==LocalGameplayStatus.Rejected)Check.Equal(revision,f.Assets.Revision);
            return o;
        }
        async Task Claim(ushort id)
        {
            await Send(new LocalQuestCompleteCommand(id),LocalGameplayStatus.Completed);
            long revision=f.Assets.Revision;
            await Send(new LocalQuestCompleteCommand(id),LocalGameplayStatus.Completed);
            Check.Equal(revision,f.Assets.Revision);
            Check.True(f.Account.Selected!.Gameplay.Quests.Cleared.ContainsKey(id));
        }
        LocalEpicProductionCommand Produce(ushort sequence,uint target,uint item,uint count)=>
            LocalQuestsModule.ReadProduction(1412,sequence,new PacketWriter().U32(target).U16(1).U32(item).U32(Slot(item)).U32(count).Bytes());
        LocalEpicProductionCommand Process(ushort sequence,params uint[] inputs)
        {
            var writer=new PacketWriter().U16((ushort)inputs.Length);
            foreach(uint item in inputs)writer.U32(item).U32(Slot(item));
            return LocalQuestsModule.ReadProduction(1411,sequence,writer.Bytes());
        }
        await Send(new LocalQuestAcceptCommand(10024),LocalGameplayStatus.Rejected);
        await Send(new LocalQuestAcceptCommand(10023),LocalGameplayStatus.Accepted);
        await Add(10302667,800);
        await Send(Produce(1,10163130,10302667,749),LocalGameplayStatus.Rejected);
        await Send(Produce(2,10163130,10302667,751),LocalGameplayStatus.Rejected);
        var recipe=Produce(3,10163130,10302667,750);
        var result=await Send(recipe);
        Check.Equal(10,LocalQuestsModule.ProductionAck(recipe,result.Production!).Length);
        Check.Equal(50u,Count(10302667));Check.Equal(1u,Count(10163130));
        await Claim(10023);
        await Send(new LocalQuestAcceptCommand(10024),LocalGameplayStatus.Accepted);
        await Send(Process(4,10163130),LocalGameplayStatus.Rejected);
        var choose=LocalQuestsModule.ReadProduction(1409,5,new PacketWriter().U32(101000747).Bytes());
        await Send(choose with {Target=102000532},LocalGameplayStatus.Rejected);
        Check.Equal(9,LocalQuestsModule.ProductionAck(choose,(await Send(choose)).Production!).Length);
        Check.Equal(1u,(await Send(new LocalQuestTriggerCommand(10024,0,0))).Remaining);
        await Send(new LocalQuestCompleteCommand(10024),LocalGameplayStatus.Rejected);
        var process=Process(6,10163130);
        var reply=(await Send(process)).Production!;
        Check.Equal(7,LocalQuestsModule.ProductionAck(process,reply).Length);
        Check.Equal(1000,reply.State.Charge);Check.Equal(0u,Count(10163135));Check.Equal(0u,Count(10163130));
        await Claim(10024);
        Check.Equal(2u,Count(10163130));
        await Send(new LocalQuestAcceptCommand(10025),LocalGameplayStatus.Accepted);
        await Add(101000003,1);
        await Send(Produce(7,10163132,101000003,1),LocalGameplayStatus.Rejected);
        await Add(10099774,1);
        await Send(Produce(8,10163132,101000003,1));
        Check.True(Count(10163132) is 3 or 4);Check.Equal(0u,Count(101000003));Check.Equal(0u,Count(10099774));
        await Claim(10025);
        await Send(new LocalQuestAcceptCommand(10026),LocalGameplayStatus.Accepted);
        await Send(Process(9,10163130,10163131,10163132),LocalGameplayStatus.Rejected);
        await Send(new LocalQuestCompleteCommand(10026),LocalGameplayStatus.Rejected);
        await Add(10163135,8);
        var three=Process(10,10163130,10163131,10163132);
        await Send(three);
        await Send(three,LocalGameplayStatus.Rejected);
        var persisted=LocalEpicProduction.Read(f.Account.Selected!,await f.Store.ReadAssetsAsync(f.Account,default),now)!;
        Check.Equal(11000,persisted.Charge);Check.Equal(2,persisted.Used);
        byte[] info=LocalQuestsModule.ProductionInfo(f.Account.Selected!.Id,persisted);
        Check.Equal(32,info.Length);Check.Equal((byte)2,info[17]);Check.Equal(101000747,BitConverter.ToInt32(info,8));
        await Claim(10026);
        Check.Equal(1u,Count(10302653));
        await Add(10163130,7);
        for(ushort seq=11;seq<16;seq++)await Send(Process(seq,10163130));
        await Send(Process(16,10163130),LocalGameplayStatus.Rejected);
        now=now.AddDays(7);
        Check.Equal(1,(await Send(Process(17,10163130))).Production!.State.Used);
        LocalEpicProductionCommand Replace(ushort sequence,uint target,params uint[] materials)
        {
            var writer=new PacketWriter().U32(target).U16((ushort)materials.Length);
            foreach(uint item in materials)writer.U32(item).U32(Slot(item));
            return LocalQuestsModule.ReadProduction(1410,sequence,writer.Bytes());
        }
        var machine=LocalEpicProduction.Read(f.Account.Selected!,f.Assets,now)!;
        await Add(10158124,30);
        await Add(10163135,99-Count(10163135));
        await Send(Replace(18,101010883,10158124,10163135),LocalGameplayStatus.Rejected);
        Check.Equal(30u,Count(10158124));Check.Equal(99u,Count(10163135));
        await Add(10163135,1);
        Check.Throws<ProtocolException>(()=>Replace(19,101010883,10158124,10158124));
        Check.Throws<ProtocolException>(()=>Replace(19,101010883,10158124,10163135,10158124));
        await Send(Replace(19,101010883,10158124),LocalGameplayStatus.Rejected);
        await Send(Replace(20,101000747,10158124,10163135),LocalGameplayStatus.Rejected);
        await Send(Replace(21,102000532,10158124,10163135),LocalGameplayStatus.Rejected);
        var swap=Replace(22,101010883,10163135,10158124);
        var swapped=(await Send(swap)).Production!;
        Check.True(swapped.State==machine with {Target=101010883});
        Check.True(LocalQuestsModule.ProductionAck(swap,swapped).SequenceEqual(new PacketWriter().U8(1).U32(101010883).Bytes()));
        Check.Equal(0u,Count(10163135));Check.Equal(0u,Count(10158124));
        await Send(swap,LocalGameplayStatus.Rejected);
        await Add(10163199,1);
        var restored=(await Send(Replace(23,101000747,10163199))).Production!;
        Check.True(restored.State==machine);Check.Equal(0u,Count(10163199));
        await Add(101000747,1);
        var weapon=LocalItemRules.All(f.Assets).Single(r=>r.Template.TemplateId==101000747);
        LocalEpicProductionCommand Edit(ushort sequence,byte group,byte choice,ushort? slot=null)=>
            LocalQuestsModule.ReadProduction(1413,sequence,new PacketWriter().U16(slot??weapon.Slot).U8(group).U8(choice).Bytes());
        Check.Throws<ProtocolException>(()=>LocalQuestsModule.ReadProduction(1413,24,[9,0,1]));
        Check.Throws<ProtocolException>(()=>LocalQuestsModule.ReadProduction(1413,24,[9,0,1,11,0]));
        await Add(3168,50);await Add(3173,100);await Add(10163135,150);await Add(10099774,19);
        await Send(Edit(25,0,1),LocalGameplayStatus.Rejected);
        Check.Equal(150u,Count(10163135));Check.Equal(50u,Count(3168));
        await Add(10099774,51);
        await Send(Edit(26,1,1),LocalGameplayStatus.Rejected);
        await Send(Edit(27,2,11),LocalGameplayStatus.Rejected);
        await Send(Edit(28,0,1,Slot(3168)),LocalGameplayStatus.Rejected);
        var first=Edit(29,0,1);
        var unedited=f.Assets;
        var originalAccount=f.Account;
        Check.True(LocalQuestsModule.ProductionAck(first,(await Send(first)).Production!).SequenceEqual(new byte[]{1}));
        var receipt=f.Assets.Receipts.Values.Single(x=>x.Key.StartsWith("epic-ability:v1:",StringComparison.Ordinal));
        var unpaid=LocalItemRules.WithItems(unedited,LocalItemRules.All(unedited).Select(row=>row.InstanceId==weapon.InstanceId
            ?row with {Raw119=row.Raw119.SetItem(114,1)}:row)) with
            {Receipts=unedited.Receipts.Add(receipt.Key,receipt with {Revision=0})};
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.ValidateGameplayPlan(originalAccount,unedited,originalAccount.Selected!,unpaid));
        Check.Equal(100u,Count(10163135));Check.Equal(50u,Count(10099774));Check.Equal(0u,Count(3168));
        await Send(first,LocalGameplayStatus.Rejected);
        await Send(Edit(30,0,1),LocalGameplayStatus.Rejected);
        await Send(Edit(31,1,22));
        Check.Equal(0u,Count(10163135));Check.Equal(0u,Count(10099774));Check.Equal(0u,Count(3173));
        var afterEdit=await f.Store.ReadAssetsAsync(f.Account,default);
        var changed=LocalItemRules.All(afterEdit).Single(r=>r.InstanceId==weapon.InstanceId);
        Check.True(LocalItemRules.Same(weapon with {Raw119=weapon.Raw119.SetItem(114,1).SetItem(115,22)},changed));
        Check.True(LocalEpicProduction.Read(f.Account.Selected!,afterEdit,now)==machine);
        await Send(new LocalQuestAcceptCommand(12829),LocalGameplayStatus.Accepted);
        await Add(3262,99);
        await Send(new LocalQuestCompleteCommand(12829),LocalGameplayStatus.Rejected);
        await Add(3262,1);
        await Claim(12829);
        Check.Equal(0u,Count(3262));Check.Equal(1u,Count(10095687));
        foreach(uint id in new uint[]{10095688,10095689,10095690})Check.Equal(3u,Count(id));
    }
}

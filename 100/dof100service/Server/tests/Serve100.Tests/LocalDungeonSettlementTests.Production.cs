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
        uint[] ids=[10302667,10163135,101000003,10099774,10302653,3262,10095687,10095688,10095689,10095690];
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
        await Send(new LocalQuestAcceptCommand(12829),LocalGameplayStatus.Accepted);
        await Add(3262,99);
        await Send(new LocalQuestCompleteCommand(12829),LocalGameplayStatus.Rejected);
        await Add(3262,1);
        await Claim(12829);
        Check.Equal(0u,Count(3262));Check.Equal(1u,Count(10095687));
        foreach(uint id in new uint[]{10095688,10095689,10095690})Check.Equal(3u,Count(id));
    }
}

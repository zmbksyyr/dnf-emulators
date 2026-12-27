using System.Buffers.Binary;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static partial class LocalGmHostTests
{
    private static async Task WebQuestOffline()
    {
        var catalog=new LocalGameplayRulesTests.QuestCatalog(LocalQuestCatalog.Parse(100,LocalGameplayRulesTests.MeetNpc),
            LocalQuestCatalog.Parse(101,LocalGameplayRulesTests.MeetNpc) with {Required=[[100]]});
        var executor=new DelegatingExecutor();
        await using var owner=new GameSession(8,executor){Account="local"};
        var f=executor.Fixture=await LocalGmGameTests.New("web-offline-quest");
        var original=f.Account.Selected!;
        executor.Inner=f.Executor(catalog);
        using var service=new LocalGmOperatorService(Program.Work,new LocalGmPolicy([]),
            NullLogger<LocalGmOperatorService>.Instance,webExecutor:()=>f.Executor(catalog));
        Check.True(service.CanEditQuests("local",original.Id));
        async Task Edit(LocalGmWebQuestAction action,ushort[] ids,int expected=1,Guid? request=null)
        {
            var reply=await service.EditOfflineQuestsAsync("local",original.Id,action,ids,request??Guid.NewGuid(),default);
            Check.Equal(expected,reply.Success);
            Check.Equal(expected<ids.Length,reply.Error!=null);
        }
        // 未被网页注册的真实登录也必须阻止离线写入。
        await Edit(LocalGmWebQuestAction.Complete,[100],0);
        await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        await Edit(LocalGmWebQuestAction.Ready,[101],0);
        var request=Guid.NewGuid();
        await Edit(LocalGmWebQuestAction.Accept,[101,999],1,request);
        await Edit(LocalGmWebQuestAction.Abandon,[101]);
        await Edit(LocalGmWebQuestAction.Accept,[101,999],1,request);
        await Edit(LocalGmWebQuestAction.Ready,[101],0);
        await Edit(LocalGmWebQuestAction.Complete,GmWebService.PrerequisiteClosure(catalog,[101]),2);
        await Edit(LocalGmWebQuestAction.Uncomplete,GmWebService.DependentClosure(catalog,[100]),2);
        await Edit(LocalGmWebQuestAction.Accept,[101]);
        await Edit(LocalGmWebQuestAction.Ready,[101]);
        using(var login=await f.Store.PrepareLoginAsync(owner.Id,default)){login.Commit();f.Account=login.Proposed;}
        var saved=f.Account.Characters.Single();
        Check.True(saved.Gameplay.Quests.Active[101].GmReady);
        Check.Equal((byte)1,saved.Gameplay.Quests.Cleared[100]);
        Check.Equal(original.Gameplay.Progression,saved.Gameplay.Progression);
        using(var list=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.CharacterList},false,default))
        {list.Commit();f.Account=list.Proposed;}
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)!;
        using(var create=await f.Store.PrepareCreateAsync(f.Account,"GmOther",
            template with {Stats=original.Stats,Gameplay=original.Gameplay},2,default))
        {create.Commit();f.Account=create.Proposed;}
        var other=f.Account.Characters.Single(c=>c.Id!=original.Id);
        using(var select=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.TownReady,Selected=other},false,default))
        {select.Commit();f.Account=select.Proposed;}
        f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
        await owner.SubmitAsync(new BootstrapSeed());
        service.Register(owner);
        await Edit(LocalGmWebQuestAction.Complete,[101]);
        var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;
        Check.Equal(other.Id,account.Selected!.Id);
        Check.True(account.Selected.Gameplay.Quests.Cleared.IsEmpty);
        Check.Equal((byte)1,account.Characters.Single(c=>c.Id==original.Id).Gameplay.Quests.Cleared[101]);
        var assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.True(assets.Current(account)&&assets.CharacterId==other.Id&&assets.Receipts.Count==f.Assets.Receipts.Count);
    }

    private static async Task WebQuestBatch()
    {
        var catalog=new LocalGameplayRulesTests.QuestCatalog(LocalQuestCatalog.Parse(100,LocalGameplayRulesTests.MeetNpc),
            LocalQuestCatalog.Parse(101,LocalGameplayRulesTests.MeetNpc));
        var policy=new LocalGmPolicy(["local"]);
        await using var h=await Harness.New("web-quest",policy,catalog);
        using var socket=await h.Connect();
        using var service=new LocalGmOperatorService(Program.Work,policy,NullLogger<LocalGmOperatorService>.Instance,route:h.Server.GameRoute);
        service.Register(h.Owner);
        var id=h.Fixture.Account.Selected!.Id;
        (ushort,Guid)[] changes=[(100,Guid.NewGuid()),(999,Guid.NewGuid()),(101,Guid.NewGuid())];
        var reply=await service.EditWebQuestsAsync("local",id,LocalGmWebQuestAction.Complete,changes,catalog,default);
        Check.Equal(2,reply.Success);Check.True(reply.Notified&&reply.Error is not null);
        Check.Bytes([0,0,0,0],(await LocalEntryTests.ReadExpected(socket,0,561,0)).Body);
        await LocalEntryTests.ReadExpected(socket,0,21,0);
        var clear=await LocalEntryTests.ReadExpected(socket,0,356,0);Check.True(clear.Compressed);
        var flags=Compression.Expand(clear.Body);
        Check.Equal((byte)1,flags[4+100]);Check.Equal((byte)1,flags[4+101]);Check.Equal((byte)0,flags[4+999]);
        var rejected=await service.EditWebQuestsAsync("local",id,LocalGmWebQuestAction.Accept,[changes[1]],catalog,default);
        Check.True(rejected.Success==0&&!rejected.Notified);await NoReply(socket);
        Check.Equal(2,h.Store.PreparedWrites);
    }

    private static async Task WebQuestNative()
    {
        var catalog=new LocalGameplayRulesTests.QuestCatalog(LocalQuestCatalog.Parse(100,LocalGameplayRulesTests.MeetNpc),
            LocalQuestCatalog.Parse(649,LocalGameplayRulesTests.MeetNpc),LocalQuestCatalog.Parse(650,LocalGameplayRulesTests.MeetNpc),
            LocalQuestCatalog.Parse(2636,LocalGameplayRulesTests.MeetNpc));
        var policy=new LocalGmPolicy(["local"]);
        var executor=new DelegatingExecutor();
        await using var owner=new GameSession(8,executor){Account="player01"};
        using(LocalAccountContext.Use(owner.Account))
            executor.Fixture=await LocalGmGameTests.New("web-native-quest",owner.Id);
        var fixture=executor.Fixture;
        var store=new ObservedStore(fixture.Store);
        executor.Inner=new LocalGmExecutor(store,catalog,_=>null,policy,new LocalQuestsExecutor(store,catalog,
            new LocalGameplayRulesTests.ProgressionCatalog(),_=>null,new FoundationExecutor()));
        await owner.SubmitAsync(new BootstrapSeed());
        var id=fixture.Account.Selected!.Id;
        var chat=await owner.SubmitAsync(new LocalGmCommand("//quest 100",Guid.NewGuid().ToString("N")));
        Check.True(chat.Outcome is LocalGmOutcome {Result:LocalGmStatus.Forbidden});
        var stale=new LocalGmSelection(owner.Id,owner.Account,id,fixture.Account.Epoch,1);
        var result=await owner.SubmitAsync(new LocalGmWebQuestCommand(stale,LocalGmWebQuestAction.Accept,100,Guid.NewGuid()));
        Check.True(result.Outcome is LocalGmOutcome {Result:LocalGmStatus.LeaseLost});Check.Equal(0,store.PreparedWrites);
        var frames=new List<WirePacket>();
        bool fail=false,leaveCharacter=false;
        var context=new RouteContext(owner,async (bytes,ct)=>
        {
            if(fail)throw new IOException("Synthetic post-commit send failure");
            frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));
            if(leaveCharacter)
            {
                fixture.Account=owner.Snapshot.Get<LocalAccountSnapshot>()! with {Phase=LocalEntryPhase.CharacterList,Selected=null};
                await owner.SubmitAsync(new BootstrapSeed(),ct);
            }
        },(_,_)=>ValueTask.CompletedTask);
        using var service=new LocalGmOperatorService(Program.Work,policy,NullLogger<LocalGmOperatorService>.Instance,route:_=>context);
        service.Register(owner);
        var prior=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            async Task Edit(LocalGmWebQuestAction action,Guid operation)
            {
                frames.Clear();
                var reply=await service.EditWebQuestsAsync(owner.Account,id,action,[(100,operation)],catalog,default);
                Check.Equal(1,reply.Success);Check.Equal(!fail,reply.Notified);
                if(fail){Check.Equal(0,frames.Count);return;}
                Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{561,21,342}));
                Check.True(frames.All(p=>p.Sequence==0&&!p.Compressed));
                Check.Equal(action==LocalGmWebQuestAction.Accept?1u:0u,BinaryPrimitives.ReadUInt32LittleEndian(frames[0].Body));
                if(action==LocalGmWebQuestAction.Complete)Check.Equal((byte)1,frames[2].Body[4+100]);
                else Check.Bytes([0,0,0,0],frames[2].Body);
            }
            await Edit(LocalGmWebQuestAction.Accept,Guid.NewGuid());
            await Edit(LocalGmWebQuestAction.Abandon,Guid.NewGuid());
            var complete=Guid.NewGuid();
            fail=true;await Edit(LocalGmWebQuestAction.Complete,complete);
            Check.Equal(3,store.PreparedWrites);
            Check.Equal((byte)1,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Quests.Cleared[100]);
            fail=false;await Edit(LocalGmWebQuestAction.Complete,complete);
            Check.Equal(3,store.PreparedWrites);
            await Edit(LocalGmWebQuestAction.Uncomplete,Guid.NewGuid());Check.Equal(4,store.PreparedWrites);
            foreach(var action in new[]{LocalGmWebQuestAction.Complete,LocalGmWebQuestAction.Uncomplete})
            {
                frames.Clear();
                var slots=await service.EditWebQuestsAsync(owner.Account,id,action,
                    [(649,Guid.NewGuid()),(650,Guid.NewGuid()),(2636,Guid.NewGuid())],catalog,default);
                Check.True(slots.Success==3&&slots.Notified);
                Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{561,21,342,2}));
                Check.Equal((byte)1,frames[3].Body[0]);
                // Native mode 1 has 40 bytes before 89 stat bytes, followed by the equipment mask.
                Check.Equal((byte)(action==LocalGmWebQuestAction.Complete?0x13:0),frames[3].Body[129]);
            }
            frames.Clear();leaveCharacter=true;
            var switched=await service.EditWebQuestsAsync(owner.Account,id,LocalGmWebQuestAction.Accept,[(100,Guid.NewGuid())],catalog,default);
            Check.True(switched.Success==1&&!switched.Notified);Check.Equal(11,store.PreparedWrites);
            Check.Equal((ushort)561,frames.Single().Opcode);
        }
        finally{NativeGameCodec.Enabled=prior;}
    }
}

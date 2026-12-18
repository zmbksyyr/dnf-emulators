using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static partial class LocalGmHostTests
{
    private static async Task WebSkills()
    {
        var executor=new DelegatingExecutor();
        await using var owner=new GameSession(8,executor);
        var f=executor.Fixture=await LocalGmGameTests.New("web-skills",owner.Id);
        var store=new ObservedStore(f.Store);
        var policy=new LocalGmPolicy(["local"]);
        var skills=new LocalGameplayRulesTests.SkillsCatalog();
        var growth=new LocalGameplayRulesTests.ProgressionCatalog();
        executor.Inner=new LocalGmExecutor(store,new LocalGameplayRulesTests.QuestCatalog(),_=>null,policy,
            new LocalSkillsExecutor(store,skills,growth,new FoundationExecutor()),progression:growth,skills:skills);
        await owner.SubmitAsync(new BootstrapSeed());
        LocalCharacter Current()=>owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
        var id=Current().Id;
        var packets=new List<WirePacket>();
        bool fail=false;
        var context=new RouteContext(owner,(bytes,_)=>
        {
            if(fail)throw new IOException("Synthetic post-commit send failure");
            packets.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        using var service=new LocalGmOperatorService(Program.Work,policy,NullLogger<LocalGmOperatorService>.Instance,route:_=>context);
        service.Register(owner);
        void ExpectSkills(bool levelChanged=false)
        {
            Check.True(packets.Select(p=>p.Opcode).SequenceEqual(levelChanged?new ushort[]{2,2,19}:[19]));
            Check.True(packets.All(p=>p.Sequence==0&&p.Class==0));
            if(levelChanged){Check.Equal((byte)0,packets[0].Body[0]);Check.Equal((byte)1,packets[1].Body[0]);}
            Check.Bytes(LocalSkillsModule.SkillsBody(Current()),packets[^1].Body);
            packets.Clear();
        }
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            var learned=await owner.SubmitAsync(new LocalSkillTrainCommand(new(0,0,[new(10,1,false)])));
            Check.True(learned.Outcome is LocalGameplayOutcome {Result:LocalGameplayStatus.Learned});
            var original=Current().Gameplay.Skills;
            var sp=Guid.NewGuid();
            Check.True((await service.GrantSpAsync("local",id,40,sp,"points",default)).ReadBack);
            ExpectSkills();
            Check.True(original.SequenceEqual(Current().Gameplay.Skills));
            Check.Equal("Replay",(await service.GrantSpAsync("local",id,40,sp,"points",default)).Status);
            Check.Equal("Unchanged",(await service.GrantSpAsync("local",id,40,Guid.NewGuid(),"points",default)).Status);
            Check.Equal("Rejected",(await service.ResetSkillsAsync("local",id,Current().Revision-1,default)).Status);
            Check.Equal(0,packets.Count);
            Check.Equal("SkillsReset",(await service.ResetSkillsAsync("local",id,Current().Revision,default)).Status);
            ExpectSkills();
            Check.True(Current().Gameplay.Skills.SequenceEqual(f.Account.Selected!.Gameplay.Skills));
            var level=new LocalGmLevelGrantCommand("local",id,5,Guid.NewGuid(),"level");
            Check.True((await service.GrantWebLevelAsync(level,default)).ReadBack);
            ExpectSkills(true);
            Check.True((await service.GrantExperienceAsync("local",id,450,Guid.NewGuid(),"xp",default)).ReadBack);
            Check.Equal(0,packets.Count);
            Check.True((await service.GrantExperienceAsync("local",id,500,Guid.NewGuid(),"xp",default)).ReadBack);
            ExpectSkills(true);
            fail=true;
            Check.True((await service.GrantTpAsync("local",id,12,Guid.NewGuid(),"points",default)).ReadBack);
            Check.Equal(0,packets.Count);
            Check.Equal((ushort)12,Current().Gameplay.Progression.Tp);
            var committed=await f.Store.ReadLocalEntryAsync(owner.Id,f.Account.Epoch,default);
            Check.Equal((ushort)12,committed.Selected!.Gameplay.Progression.Tp);
        }
        finally{NativeGameCodec.Enabled=previous;}
    }
}

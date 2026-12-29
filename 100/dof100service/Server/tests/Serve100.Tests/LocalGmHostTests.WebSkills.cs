using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static partial class LocalGmHostTests
{
    private static async Task DungeonWebValues()
    {
        var executor=new DelegatingExecutor();
        await using var owner=new GameSession(8,executor);
        var f=executor.Fixture=await LocalGmGameTests.New("web-dungeon-values",owner.Id);
        Check.Equal(LocalGmStatus.Granted,(await f.Gm(new("//item 120",Guid.NewGuid().ToString("N")))).Result);
        var id=f.Account.Selected!.Id;
        f.Run=new LocalDungeonState(owner.Id,f.Account.Epoch,id,LocalDungeonPhase.Ready,2,[3u]){RunId=Guid.NewGuid()};
        executor.Inner=f.Executor();
        await owner.SubmitAsync(new BootstrapSeed());
        var packets=new List<WirePacket>();
        var context=new RouteContext(owner,(bytes,_)=>
        {
            packets.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        using var service=new LocalGmOperatorService(Program.Work,new([]),NullLogger<LocalGmOperatorService>.Instance,route:_=>context);
        service.Register(owner);
        var request=Guid.NewGuid().ToByteArray();
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(request,id);
        request[2]=0x57;request[3]=0x31;
        var wallet=new LocalGmWalletGrantCommand("local",id,27,83,new Guid(request),"Dungeon wallet");
        Check.True((await service.ChangeWalletAsync(wallet,default)).ReadBack);
        Check.True(packets.Select(p=>p.Opcode).SequenceEqual(new ushort[]{14,53}));
        Check.Equal("Replay",(await service.ChangeWalletAsync(wallet,default)).Status);
        Check.Equal(2,packets.Count);
        packets.Clear();
        Check.True((await service.ChangeProgressionAsync(new LocalGmResetFatigueCommand("local",id,Guid.NewGuid(),"fatigue"),default)).ReadBack);
        Check.True((await service.ChangeProgressionAsync(new LocalGmExperienceGrantCommand("local",id,450,Guid.NewGuid(),"exp"),default)).ReadBack);
        Check.True(packets.Select(p=>p.Opcode).SequenceEqual(new ushort[]{36,37,19}));
        packets.Clear();
        var before=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        var weapon=LocalItemRules.FromWeapon(before.Weapons.Single());
        var edit=new LocalGmItemCommand("local",id,Guid.NewGuid(),before.Revision,LocalGmItemAction.Upgrade,
            [new(weapon.Location,weapon.Slot,weapon.Template.TemplateId,weapon.InstanceId)],12,8);
        var (first,read)=await service.RunWebValueAsync(edit,default);
        Check.Equal(LocalGmStatus.Granted,first.Result);
        Check.Equal(LocalGmStatus.Replay,read!.Result);
        Check.True(await service.ProjectItemsAsync(edit,false));
        Check.Bytes(LocalAssetsModule.BagPacket(read.Assets!),packets.First(p=>p.Opcode==13).Body);
        Check.Equal(f.Run.RunId,owner.Snapshot.Get<LocalDungeonState>()!.RunId);
        var live=owner.Snapshot.Get<LocalAccountSnapshot>()!;
        var saved=await f.Store.ReadAssetsAsync(live,default);
        Check.True(LocalItemRules.SameAssets(saved,read.Assets!));
        Check.Equal(f.Assets.Gold+83,saved.Gold);
        Check.Equal(f.Assets.Cera+27,saved.Cera);
        Check.Equal((byte)12,LocalItemRules.FromWeapon(saved.Weapons.Single()).Attributes.Reinforcement);
    }

    private static async Task WebSkills()
    {
        var executor=new DelegatingExecutor();
        await using var owner=new GameSession(8,executor);
        var f=executor.Fixture=await LocalGmGameTests.New("web-skills",owner.Id);
        var store=new ObservedStore(f.Store);
        var policy=new LocalGmPolicy([]);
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
            Check.True(packets.Select(p=>p.Opcode).SequenceEqual(levelChanged?new ushort[]{37,2,2,19}:[19]));
            Check.True(packets.All(p=>p.Sequence==0&&p.Class==0));
            if(levelChanged)
            {
                Check.Bytes(LocalActorProjection.Experience(context,Current()),packets[0].Body);
                Check.Equal((byte)0,packets[1].Body[0]);Check.Equal((byte)1,packets[2].Body[0]);
            }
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
            Check.True((await service.ChangeProgressionAsync(new LocalGmSetSpCommand("local",id,40,sp,"points"),default)).ReadBack);
            ExpectSkills();
            Check.True(original.SequenceEqual(Current().Gameplay.Skills));
            Check.Equal("Replay",(await service.ChangeProgressionAsync(new LocalGmSetSpCommand("local",id,40,sp,"points"),default)).Status);
            Check.Equal("Unchanged",(await service.ChangeProgressionAsync(new LocalGmSetSpCommand("local",id,40,Guid.NewGuid(),"points"),default)).Status);
            Check.Equal("Rejected",(await service.ResetSkillsAsync("local",id,Current().Revision-1,default)).Status);
            Check.Equal(0,packets.Count);
            Check.Equal("SkillsReset",(await service.ResetSkillsAsync("local",id,Current().Revision,default)).Status);
            ExpectSkills();
            Check.True(Current().Gameplay.Skills.SequenceEqual(f.Account.Selected!.Gameplay.Skills));
            var level=new LocalGmLevelGrantCommand("local",id,5,Guid.NewGuid(),"level");
            Check.True((await service.ChangeProgressionAsync(level,default)).ReadBack);
            ExpectSkills(true);
            Check.True((await service.ChangeProgressionAsync(new LocalGmExperienceGrantCommand("local",id,450,Guid.NewGuid(),"xp"),default)).ReadBack);
            ExpectSkills(true);
            Check.True((await service.ChangeProgressionAsync(new LocalGmExperienceGrantCommand("local",id,500,Guid.NewGuid(),"xp"),default)).ReadBack);
            ExpectSkills(true);
            fail=true;
            Check.True((await service.ChangeProgressionAsync(new LocalGmSetTpCommand("local",id,12,Guid.NewGuid(),"points"),default)).ReadBack);
            Check.Equal(0,packets.Count);
            Check.Equal((ushort)12,Current().Gameplay.Progression.Tp);
            var committed=await f.Store.ReadLocalEntryAsync(owner.Id,f.Account.Epoch,default);
            Check.Equal((ushort)12,committed.Selected!.Gameplay.Progression.Tp);
        }
        finally{NativeGameCodec.Enabled=previous;}
    }
}

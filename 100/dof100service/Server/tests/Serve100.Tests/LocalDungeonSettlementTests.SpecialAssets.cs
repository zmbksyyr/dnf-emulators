using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static async Task DungeonWeaponAvatar()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var owner=new GameSession(8,new FoundationExecutor());
        var f=await Seed("native-weapon-avatar",owner:owner.Id,token:deadline.Token);
        var weapon=new LocalEquippedWeapon(Guid.NewGuid(),27098,123,44,45,1,1,new string('A',64));
        var assets=f.Assets with {Weapons=[new(weapon,3,12,new byte[119].ToImmutableArray(),new(123,44,31))]};
        var avatar=new LocalSpecialAsset(Guid.NewGuid(),SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar,10,401600048),
            3,10,new(123,0),new byte[153].ToImmutableArray(),Avatar:new(Guid.NewGuid(),[],[],0));
        var hero=f.Account.Selected! with {Weapon=weapon,Worn=assets.Worn,
            Gameplay=f.Account.Selected.Gameplay with {SpecialAssets=new([avatar])}};
        var account=f.Account with {Selected=hero,Characters=[hero]};
        var entry=new LocalDungeonOutcome(LocalDungeonStatus.EntryStarted,account,f.Run with {Phase=LocalDungeonPhase.Loading},true){Assets=assets};
        var request=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,16,95,false,[],[]);
        var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(raw,_)=>{
            frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask){NativePartyNotices=true,NativeChannelInformation=true};
        bool previous=NativeGameCodec.Enabled;
        try
        {
            var item=LocalSpecialAssetsModule.ItemView(avatar);
            NativeGameCodec.Enabled=false;
            var legacy=LocalSpecialAssetsPackets.AvatarWorn([item]);
            Check.Bytes([3,12,0],legacy[..3]);
            Check.Bytes(legacy,LocalSpecialAssetsPackets.AvatarWorn([item],preserveActorAura:true));
            Check.Bytes([10,0,0x30,0xee,0xef,0x17],legacy.AsSpan(3+10*119,6).ToArray());
            NativeGameCodec.Enabled=true;
            var aura=item with {Slot=9,TemplateId=401590137,Avatar=new(new byte[30],new byte[4],0)};
            var skin=item with {Slot=11,TemplateId=401590138};
            var worn=LocalSpecialAssetsPackets.AvatarWorn([aura,item,skin]);
            Check.Bytes([3,11,0],worn[..3]);
            Check.Bytes(worn,LocalSpecialAssetsPackets.AvatarWorn([aura,skin]));
            int last=3+10*153+12+30+4;
            Check.Equal(last+153+12,worn.Length);
            Check.Bytes(LocalSpecialAssetsPackets.Core(skin),worn[last..(last+153)]);
            // 实机 C19 将绿色光标换到槽 9，幻化栏已解锁但为空。后续 N14 不能再清空 11 或覆盖 9。
            var cursor=avatar with {InstanceId=Guid.NewGuid(),Slot=9,
                Template=SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar,9,101590023),
                Avatar=new(Guid.NewGuid(),new byte[30].ToImmutableArray(),[],0)};
            var costume=cursor with {InstanceId=Guid.NewGuid(),Slot=11,
                Template=SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar,9,401590137),
                Avatar=new(Guid.NewGuid(),[],[],0)};
            foreach(bool hasSkin in new[]{false,true})
            {
                var dressed=hero with {Gameplay=hero.Gameplay with {AuraSkinUnlocked=true,
                    SpecialAssets=new(hasSkin?[cursor,avatar,costume]:[cursor,avatar])}};
                var view=LocalEntryModule.View(dressed);
                var mode0=LocalEntryPackets.Mode0(view);var mode1=LocalEntryPackets.Mode1(view);
                Check.Bytes([9,7,0x24,0x0e,6],mode1[131..136]);
                int first=157+BinaryPrimitives.ReadInt32LittleEndian(mode0.AsSpan(147));
                Check.Bytes([9,7,0x24,0x0e,6],mode0[first..(first+5)]);
                if(hasSkin)
                {
                    // 主光环引用 11 的外观。即使没有徽章，也要在主光环后写出空块的长度。
                    Check.Bytes([0x79,0xc7,0xef,0x17,0,0,0,0,0,0,0,0],mode0[(first+12)..(first+24)]);
                    Check.Bytes([0x79,0xc7,0xef,0x17,0,0,0,0,0,0,0,0],mode1[145..157]);
                    Check.Bytes([11,0x79,0xc7,0xef,0x17],mode0[(first+54)..(first+59)]);
                    Check.Bytes([11,0x79,0xc7,0xef,0x17],mode1[387..392]);
                }
                var refresh=LocalSpecialAssetsModule.BuildProjection(dressed,assets).Last().Body;
                Check.Bytes([3,9,0],refresh[..3]);Check.Equal(3+9*153,refresh.Length);
                for(ushort i=0;i<9;i++)Check.Equal(i,BinaryPrimitives.ReadUInt16LittleEndian(refresh.AsSpan(3+i*153)));
            }
            await LocalDungeonFlow.SendAsync(request,entry,context,deadline.Token);
            Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{16,5,2,2,28,29,36,120,14}));
            var look=frames[2].Body;var actor=frames[3].Body;
            int start=157+BinaryPrimitives.ReadInt32LittleEndian(look.AsSpan(147));
            Check.Equal((byte)0,look[0]);Check.Equal((byte)2,look[start-1]);
            Check.Equal((byte)1,actor[0]);Check.Equal((byte)2,actor[130]);
            Check.Bytes([10,0x30,0xee,0xef,0x17],look[start..(start+5)]);
            Check.Bytes([12,0xda,0x69,0,0],look[(start+25)..(start+30)]);
            Check.Bytes([10,0x30,0xee,0xef,0x17],actor[131..136]);
            Check.Bytes([12,0xda,0x69,0,0,123,0,0,0,31,44,0],actor[242..254]);
            Check.Equal(156,frames[^1].Body.Length);
            Check.Bytes([3,1,0,12,0,0xda,0x69,0,0,123,0,0,0,31,44,0],frames[^1].Body[..16]);
            frames.Clear();
            await LocalDungeonFlow.SendAsync(request,entry with {Result=LocalDungeonStatus.EntryReplay,Apply=false},context,deadline.Token);
            Check.True(frames.Single() is {Class:1,Opcode:16});
        }
        finally{NativeGameCodec.Enabled=previous;}
    }

    private static async Task DungeonSpecialMoves()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var bootstrap=new SyntheticBootstrapExecutor();
        await using var owner=new GameSession(8,bootstrap);
        var f=await Seed("special-moves",owner:owner.Id,token:deadline.Token);
        Check.True(!f.Run.DungeonCleared && !LocalDungeonCombatRules.RoomCleared(f.Run,f.Run.Room!));
        const uint weapon=401600048,aura=401590137,pet=100330838;
        var core=new byte[153].ToImmutableArray();
        LocalSpecialAssetGrant Avatar(ushort slot,uint id)=>new(SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar,slot,id),
            new(123,37),core,Avatar:new(Guid.Empty,[],[],0));
        LocalSpecialAssetGrant Pet(uint id)=>new(SpecialAssetsTests.Template(LocalSpecialItemKind.Pet,id:id),
            new(0,0),core,Pet:new(Guid.Empty,0,"PET",1,0,100,0,0,0,0,0));
        var character=f.Account.Selected!;
        var profile=LocalAssetMutations.PlanSpecialGrant(character.Gameplay,Avatar(10,weapon),Avatar(9,aura),Pet(pet),Pet(201),
            new(SpecialAssetsTests.Template(LocalSpecialItemKind.PetArtifact,id:300),new(456,31),core,Artifact:new(Guid.Empty,27)));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,character with {Gameplay=profile},f.Assets,deadline.Token))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        bootstrap.Fixture=f;
        bootstrap.Inner=new LocalSpecialAssetsExecutor(f.Store,new LocalAssetsExecutor(f.Store,new FoundationExecutor()));
        await owner.SubmitAsync(new SyntheticBootstrapCommand(),deadline.Token);
        IFrameHandler handler;
        var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(raw,_)=>
        {
            frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask){NativeChannelInformation=true};
        LocalCharacter Current()=>owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
        var initial=Current().Gameplay.SpecialAssets;
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            handler=NativeFinishedModule.Routes(LocalSpecialAssetsModule.Routes(LocalAssetsModule.Routes([]))).Single(r=>r.Key.Opcode==19).Value;
            var ready=f.Run;
            foreach(var invalid in new[]{ready with {Phase=LocalDungeonPhase.Loading},ready with {InCinematicLayer=true},
                ready with {Death=new(0,0,0,1,"test")},ready with {InitializedRooms=[]}})
            {
                f.Run=invalid;
                await owner.SubmitAsync(new SyntheticBootstrapCommand(),deadline.Token);
                await Move(0,1,0,weapon,3,10,0,null,"Rejected");
            }
            f.Run=ready;
            await owner.SubmitAsync(new SyntheticBootstrapCommand(),deadline.Token);
            await Move(1,1,0,weapon,1,2,0,null,"Rejected");
            await Move(2,7,160,300,3,28,0,null,"Rejected");
            await Move(3,1,1,aura,3,9,0,aura);
            // Native unequip can put the empty bag cell first and the worn item second.
            await Move(4,1,1,0,3,9,aura,uint.MaxValue);
            await Move(5,1,0,weapon,17,10,0,weapon);
            await Move(5,1,0,weapon,17,10,0,weapon,"Replayed");
            await Move(6,3,10,weapon,1,0,0,uint.MaxValue);
            await Move(7,7,0,pet,3,26,0,pet);
            await Move(8,7,1,201,3,26,0,pet,"Rejected");
            await Move(9,7,2,0,3,26,pet,uint.MaxValue);
            await Move(10,7,160,300,3,27,0,300);
            await Move(11,3,27,300,7,160,0,uint.MaxValue);
        }
        finally{NativeGameCodec.Enabled=previous;}
        var expected=initial with {Items=initial.Items.Select(x=>x.Template.TemplateId==pet?x with {Slot=2}:x).ToImmutableArray()};
        var saved=await new SqliteStateStore(f.Path).ReadLocalEntryAsync(owner.Id,f.Account.Epoch,deadline.Token);
        Check.True(LocalSpecialAssetsRules.SameState(expected,Current().Gameplay.SpecialAssets));
        Check.True(LocalSpecialAssetsRules.SameState(expected,saved.Selected!.Gameplay.SpecialAssets));

        async Task Move(ushort sequence,byte from,ushort source,uint item,byte to,ushort destination,uint target,
            uint? worn,string status="Moved")
        {
            frames.Clear();
            long revision=Current().Revision;
            var body=new PacketWriter(28).U8(from).U16(source).U32(item).U32(1).U8(to).U16(destination)
                .U32(target).U32(0).U32(uint.MaxValue).U8(0).U8(0).Bytes();
            var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,19,sequence,body);
            var packet=NativeGameCodec.LengthCandidates(raw)
                .Select(data=>PacketCodec.Decode(data,TransportKind.Game,PacketDirection.ClientToServer))
                .First(BodyProbes.For(19)!.Accepts);
            Check.Bytes(body,packet.Body);
            var result=await handler.HandleAsync(packet,context,deadline.Token);
            Check.True(result.Outcome=="LocalSpecialAssets"+status,$"C19 {sequence}: {result.Outcome} {result.Detail}");
            Check.Equal(revision+(status=="Moved"?1:0),Current().Revision);
            Check.Equal(f.Run,owner.Snapshot.Get<LocalDungeonState>());
            Check.True(frames[0].Class==1 && frames.Skip(1).All(p=>p.Class==0) && frames.All(p=>p.Sequence==sequence));
            Check.Bytes(status=="Rejected"?[0,4,0,from,to,0,0,0,0]:[1,..body[..3],..body[7..14]],frames[0].Body);
            ushort slot=from is 3 or 17?source:destination;
            ushort[] opcodes=worn is null||slot is 9 or 10 or 11?[19]:slot==26?[19,13,105,14]:[19,13,14];
            Check.True(frames.Select(p=>p.Opcode).SequenceEqual(opcodes));
            if(worn is null)return;
            var equipped=Current().Gameplay.SpecialAssets.Items.SingleOrDefault(row=>row.Location==3&&row.Slot==slot);
            Check.Equal(worn.Value,equipped?.Template.TemplateId??uint.MaxValue);
            if(slot is 9 or 10 or 11)return;
            Check.Equal(slot<=11?(byte)1:(byte)7,frames[1].Body[0]);
            var update=frames[^1].Body;
            Check.Equal((byte)3,update[0]);
            int offset=3+(slot<=11?slot*153:0);
            Check.Equal(slot,BinaryPrimitives.ReadUInt16LittleEndian(update.AsSpan(offset)));
            Check.Equal(worn.Value,BinaryPrimitives.ReadUInt32LittleEndian(update.AsSpan(offset+2)));
        }
    }
}

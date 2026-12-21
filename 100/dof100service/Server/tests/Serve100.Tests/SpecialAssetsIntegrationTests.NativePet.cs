using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static partial class SpecialAssetsIntegrationTests
{
    private static async Task NativePetMove()
    {
        string path=Path.Combine(Program.Work,"special-native-pet.db");
        var seed=await Seed(path);
        var store=new SqliteStateStore(path);
        LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with
            {Selected=account.Characters.Single(),Phase=LocalEntryPhase.TownReady},false,default))
        {select.Commit();account=select.Proposed;}
        var before=await store.ReadAssetsAsync(account,default);
        var template=new CommerceIntegrationTests.Items().Get(20)! with {WeaponQualification=LocalWeaponQualification.None};
        var grant=new LocalAssetGrant(template,1,new(73,45));
        using(var save=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,
            LocalAssetsRules.PlanGrant(account,before,grant),default))
        {save.Commit();account=save.ProposedAccount;}
        await store.ReleaseOwnerAsync(account.OwnerGuid,default);
        await using var owner=Owner(store);
        await Enter(owner);
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            var handler=NativeFinishedModule.Routes(LocalSpecialAssetsModule.Routes(LocalAssetsModule.Routes([])))
                .Single(r=>r.Key.Opcode==19).Value;
            var frames=new List<WirePacket>();
            var context=new RouteContext(owner,(raw,_)=>
            {
                frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask){NativeChannelInformation=true};
            async Task Send(ushort seq,byte list,ushort slot,uint source,ushort destination,uint target,string outcome)
            {
                frames.Clear();
                var body=new PacketWriter().U8(list).U16(slot).U32(source).U32(1).U8(3).U16(destination)
                    .U32(target).U32(0).U32(uint.MaxValue).U8(0).U8(0).Bytes();
                var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,19,seq,body);
                var packet=NativeGameCodec.LengthCandidates(raw)
                    .Select(data=>PacketCodec.Decode(data,TransportKind.Game,PacketDirection.ClientToServer))
                    .First(BodyProbes.For(19)!.Accepts);
                Check.Bytes(body,packet.Body);
                var result=await handler.HandleAsync(packet,context,default);
                Check.Equal(outcome,result.Outcome);
                Check.True(frames.All(frame=>frame.Sequence==seq)&&frames[0].Class==1&&frames.Skip(1).All(frame=>frame.Class==0));
                Check.Bytes(LocalAssetsPackets.MoveAccepted(list,slot,1,3,destination),frames[0].Body);
            }
            await Send(70,0,9,20,12,0,"LocalAssetsMoved");
            var weapon=Account(owner).Selected!.Weapon??throw new InvalidDataException("Missing native weapon");
            void Verify(bool equipped)
            {
                Check.True(frames.Select(frame=>frame.Opcode).SequenceEqual(new ushort[]{19,13,105,14,2,2,1330}));
                var bag=frames[1].Body;Check.Equal((byte)7,bag[0]);
                Check.Equal(3+153*(equipped?1:2),bag.Length); // one independent pet artifact
                Check.Bytes(Convert.FromHexString("010100000050015A0000000203050300000050455401"),frames[2].Body);
                var worn=frames[3].Body;Check.Equal(156,worn.Length);
                Check.Bytes([3,1,0,26,0],worn[..5]);
                Check.Equal(equipped?200u:uint.MaxValue,BinaryPrimitives.ReadUInt32LittleEndian(worn.AsSpan(5)));
                var pet=equipped?worn:bag;
                Check.Equal(equipped?(ushort)26:(ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(pet.AsSpan(3)));
                Check.Equal(200u,BinaryPrimitives.ReadUInt32LittleEndian(pet.AsSpan(5)));
                Check.Equal(1u,BinaryPrimitives.ReadUInt32LittleEndian(pet.AsSpan(9)));
                Check.Equal(0,BinaryPrimitives.ReadInt32LittleEndian(pet.AsSpan(25)));
                var town=frames[4].Body;var actor=frames[5].Body;
                Check.Equal((byte)0,town[0]);Check.Equal((byte)1,actor[0]);
                if(equipped)Check.Bytes(Convert.FromHexString("C80000000300000050455401"),town[^95..^83]);
                else Check.Bytes(new byte[9],town[^92..^83]);
                Check.Equal(equipped?(byte)2:(byte)1,actor[130]);
                Check.Bytes(Convert.FromHexString("0C1400000049000000002D00"),actor[131..143]);
                if(equipped)Check.Bytes(Convert.FromHexString("1AC800000001000000"),actor[234..243]);
                Check.Bytes([1,1,..new byte[14]],frames[6].Body);
                var current=Account(owner).Selected!;
                Check.Equal(weapon,current.Weapon);
                var original=seed.Items.Single(x=>x.Pet is not null);
                var expected=equipped?original with {Location=3,Slot=26}:original with {Slot=1};
                Check.True(LocalSpecialAssetsRules.Same(expected,current.Gameplay.SpecialAssets.Items.Single(r=>r.Pet is not null)));
            }
            await Send(71,7,0,200,26,0,"LocalSpecialAssetsMoved");Verify(true);
            await Send(71,7,0,200,26,0,"LocalSpecialAssetsReplayed");Verify(true);
            // Native 145343 #1623 selects an empty bag cell as source, then the occupied worn slot.
            await Send(72,7,1,0,26,200,"LocalSpecialAssetsMoved");Verify(false);
        }
        finally{NativeGameCodec.Enabled=previous;}
    }
}

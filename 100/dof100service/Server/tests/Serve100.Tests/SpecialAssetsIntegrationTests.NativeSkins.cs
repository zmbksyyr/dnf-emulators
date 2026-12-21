using System.Buffers.Binary;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static partial class SpecialAssetsIntegrationTests
{
    private static async Task NativeAuraAndPetSkins()
    {
        const uint green=101590023,alternate=401590137,petId=100330838,petSkinId=400990622;
        string path=Path.Combine(Program.Work,"native-avatar-pet-skins.db");
        var seed=await Seed(path);
        var original=seed.Items.Single(x=>x.Avatar is not null);
        var aura=original with {Location=3,Slot=9,Template=original.Template with {TemplateId=green,WornSlot=9}};
        byte[] sockets=Convert.FromHexString("EFFFB7252600EFFFBA252600"+new string('0',36));
        var skin=aura with {Location=1,Slot=11,InstanceId=Guid.NewGuid(),Template=aura.Template with {TemplateId=alternate},
            Avatar=aura.Avatar! with {DetailId=Guid.NewGuid(),Sockets=[..sockets]}};
        var basePet=seed.Items.Single(x=>x.Pet is not null);
        var pet=basePet with {Location=3,Slot=26,Template=basePet.Template with {TemplateId=petId}};
        var petSkin=pet with {Location=7,Slot=1,InstanceId=Guid.NewGuid(),Template=pet.Template with {TemplateId=petSkinId},
            Pet=pet.Pet! with {DetailId=Guid.NewGuid(),NativeSerial=2}};
        using(var db=Open(path))
        {
            using var read=db.CreateCommand();read.CommandText="SELECT gameplay_json FROM local_entry_characters";
            var profile=JsonSerializer.Deserialize<LocalGameplayProfile>((string)read.ExecuteScalar()!)!;
            using var write=db.CreateCommand();write.CommandText="UPDATE local_entry_characters SET gameplay_json=$profile; UPDATE local_asset_sequences SET next=3 WHERE name='pet_serial'";
            write.Parameters.AddWithValue("$profile",JsonSerializer.Serialize(profile with {AuraSkinUnlocked=true,PetSkinUnlocked=true,
                SpecialAssets=seed with {Items=[aura,skin,pet,petSkin]}}));write.ExecuteNonQuery();
        }
        await using var owner=Owner(new SqliteStateStore(path));await Enter(owner);
        bool prior=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            var handler=NativeFinishedModule.Routes(LocalSpecialAssetsModule.Routes(LocalAssetsModule.Routes([]))).Single(r=>r.Key.Opcode==19).Value;
            var replies=new List<WirePacket>();
            var context=new RouteContext(owner,(raw,_)=>{
                replies.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask){NativeChannelInformation=true};
            async Task Swap(ushort sequence,byte bag,ushort slot,uint item,ushort worn,uint existing,bool stale=false)
            {
                replies.Clear();
                var body=new PacketWriter().U8(bag).U16(slot).U32(item).U32(1).U8(3).U16(worn)
                    .U32(existing).U32(0).U32(uint.MaxValue).U8(0).U8(0).Bytes();
                var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,19,sequence,body);
                var request=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ClientToServer);
                var before=Account(owner).Selected!.Revision;
                Check.Equal(stale?"LocalSpecialAssetsRejected":"LocalSpecialAssetsMoved",(await handler.HandleAsync(request,context,default)).Outcome);
                Check.Equal((ushort)19,replies[0].Opcode);
                if(stale)
                {
                    Check.Bytes(LocalAssetsPackets.MoveRejected(bag,3),replies[0].Body);
                    Check.Equal(before,Account(owner).Selected!.Revision);
                }
            }
            void Look(uint main,uint? appearance,bool petSkinned)
            {
                var actor=replies.Single(x=>x.Opcode==2&&x.Body[0]==1).Body;
                var town=replies.Single(x=>x.Opcode==2&&x.Body[0]==0).Body;
                static bool Has(byte[] body,byte slot,uint id)=>body.AsSpan().IndexOf(new PacketWriter().U8(slot).U32(id).Bytes())>=0;
                foreach(var frame in new[]{actor,town})
                {
                    Check.True(Has(frame,9,main));
                    Check.True(Has(frame,11,green)==(appearance==green));
                    Check.True(Has(frame,11,alternate)==(appearance==alternate));
                }
                var mainKey=new PacketWriter().U8(9).U32(main).Bytes();
                int fullRow=actor.AsSpan().IndexOf(mainKey),lookRow=town.AsSpan().IndexOf(mainKey);
                Check.Equal(appearance??0,BinaryPrimitives.ReadUInt32LittleEndian(actor.AsSpan(fullRow+14)));
                int linked=lookRow+12+BinaryPrimitives.ReadInt32LittleEndian(town.AsSpan(lookRow+5));
                Check.Equal(appearance??0,BinaryPrimitives.ReadUInt32LittleEndian(town.AsSpan(linked)));
                if(appearance is not null)
                {
                    var raw=appearance==alternate?sockets:original.Avatar!.Sockets.ToArray();
                    var block=new PacketWriter().Block(raw).Bytes();
                    Check.Bytes(block,actor.AsSpan(fullRow+22,block.Length).ToArray());
                    Check.Bytes(block,town.AsSpan(linked+8,block.Length).ToArray());
                    Check.Bytes(main==green?original.Avatar!.Sockets.ToArray():sockets,
                        LocalEntryModule.View(Account(owner).Selected!).Worn.Single(x=>x.Slot==9).AvatarSockets);
                }
                Check.True(Has(actor,26,petId)&&Has(actor,33,petSkinId)==petSkinned);
                Check.True(town.AsSpan().IndexOf(new PacketWriter().U32(petSkinned?petSkinId:petId).U32(3).Raw("PET"u8).U8(1).Bytes())>=0);
            }
            await Swap(80,7,1,petSkinId,33,0);Look(green,null,true);
            await Swap(81,1,11,alternate,11,0);Look(green,alternate,true);
            await Swap(82,3,11,alternate,9,green);Look(alternate,green,true);
            await Swap(83,7,1,0,33,petSkinId);Look(alternate,green,false);
            var cleared=replies.Single(x=>x.Opcode==14).Body;
            Check.Equal((ushort)33,BinaryPrimitives.ReadUInt16LittleEndian(cleared.AsSpan(3+153)));
            Check.Equal(uint.MaxValue,BinaryPrimitives.ReadUInt32LittleEndian(cleared.AsSpan(5+153)));
            await Swap(85,7,1,petSkinId,33,petSkinId,true);Look(alternate,green,false);
            Check.Bytes(cleared,replies.Single(x=>x.Opcode==14).Body);
            await Swap(84,1,11,0,11,green);Look(alternate,null,false);
            await Swap(86,1,11,green,11,green,true);Look(alternate,null,false);
            await Swap(87,3,11,green,9,alternate,true);Look(alternate,null,false);
        }
        finally{NativeGameCodec.Enabled=prior;}
    }
}

using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net.Sockets;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class SpecialAssetsIntegrationTests
{
    private static async Task PetSkinTcp()
    {
        string folder=Path.Combine(Program.Work,"pet-skin-tcp");Directory.CreateDirectory(folder);string path=Path.Combine(folder,"special.db");
        var seed=await Seed(path);var active=seed.Items.Single(x=>x.Pet is not null) with {Location=3,Slot=26};
        LocalSpecialAsset Pet(uint id,ushort slot,uint serial)=>active with {InstanceId=Guid.NewGuid(),Location=7,Slot=slot,
            Template=active.Template with {TemplateId=id},Pet=active.Pet! with {DetailId=Guid.NewGuid(),NativeSerial=serial,Name="SKIN"+serial}};
        var first=Pet(201,1,2);var second=Pet(202,2,3);
        // Isolated offline fixture only. Live state always uses the session/prepared transaction.
        using(var db=Open(path))
        {
            using var read=db.CreateCommand();read.CommandText="SELECT gameplay_json FROM local_entry_characters";
            var profile=JsonSerializer.Deserialize<LocalGameplayProfile>((string)read.ExecuteScalar()!)!;
            using var update=db.CreateCommand();update.CommandText="UPDATE local_entry_characters SET gameplay_json=$next; UPDATE local_asset_sequences SET next=4 WHERE name='pet_serial'";
            update.Parameters.AddWithValue("$next",JsonSerializer.Serialize(profile with {PetSkinUnlocked=true,
                SpecialAssets=seed with {Items=seed.Items.Where(x=>x.Pet is null).Append(active).Append(first).Append(second).ToImmutableArray()}}));update.ExecuteNonQuery();
        }
        static byte[] Request(byte from,ushort slot,uint template,byte to,ushort destination,uint target=0)=>new PacketWriter()
            .U8(from).U16(slot).U32(template).U32(1).U8(to).U16(destination).U32(target).U32(0).U32(uint.MaxValue).U8(0).U8(0).Bytes();
        static void Worn(WirePacket packet,uint template,uint serial)
        {
            Check.Equal(241,packet.Body.Length);Check.Bytes([3,2,0,26,0],packet.Body[..5]);
            Check.Equal(200u,BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(5)));
            Check.Equal(1u,BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(9)));
            Check.Equal((ushort)33,BinaryPrimitives.ReadUInt16LittleEndian(packet.Body.AsSpan(122)));
            Check.Equal(template,BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(124)));
            Check.Equal(serial,BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(128)));
        }
        static void Actor(WirePacket packet,uint template,uint serial)
        {
            byte[] expected=new byte[60];expected[0]=33;BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(1),template);
            BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(5),serial);BinaryPrimitives.WriteInt32LittleEndian(expected.AsSpan(24),-1);
            if(template!=uint.MaxValue)Check.True(packet.Body.AsSpan().IndexOf(expected)>=0);
            Check.Equal((byte)(template==uint.MaxValue?1:2),packet.Body[packet.Body[0]==1?128:120]);
        }
        static async Task Updated(Socket socket,ushort seq,uint template,uint serial)
        {
            await Expected(socket,1,19,seq);await Expected(socket,0,13,seq);Actor(await Expected(socket,0,2,seq),template,serial);
            await Expected(socket,0,13,seq);await Expected(socket,0,14,seq);Worn(await Expected(socket,0,14,seq),template,serial);
            await Expected(socket,0,105,seq);await Expected(socket,0,2,seq);
        }
        await using(var fixture=await Fixture.Create(folder))
        {
            using var socket=await fixture.Open();var entry=await Enter(socket);Worn(entry.Single(x=>x.Opcode==14&&x.Body.Length==241),uint.MaxValue,0);
            var before=fixture.Account.Selected!;
            Sql(path,"CREATE TRIGGER reject_pet_skin BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'pet skin rollback'); END");
            await Send(socket,19,Request(7,1,201,3,33),90);Check.Bytes(LocalAssetsPackets.MoveRejected(7,3),(await Expected(socket,1,19,90)).Body);
            Check.Equal(before.Revision,fixture.Account.Selected!.Revision);Check.True(LocalSpecialAssetsRules.SameState(before.Gameplay.SpecialAssets,fixture.Account.Selected.Gameplay.SpecialAssets));
            Sql(path,"DROP TRIGGER reject_pet_skin");
            await Send(socket,19,Request(7,1,201,3,33),91);await Updated(socket,91,201,2);
            long revision=fixture.Account.Selected!.Revision;
            await Send(socket,19,Request(7,1,201,3,33),91);await Updated(socket,91,201,2);Check.Equal(revision,fixture.Account.Selected.Revision);
            await Send(socket,19,Request(7,2,202,3,33),92);Check.Bytes(LocalAssetsPackets.MoveRejected(7,3),(await Expected(socket,1,19,92)).Body);Check.Equal(revision,fixture.Account.Selected.Revision);
            Actor(await Expected(socket,0,2,92),201,2);await Expected(socket,0,13,92);Worn(await Expected(socket,0,14,92),201,2);
            await Expected(socket,0,105,92);await Expected(socket,0,2,92);
            await Send(socket,19,Request(7,2,202,3,33,201),93);await Updated(socket,93,202,3);
            var view=LocalEntryModule.View(fixture.Account.Selected!);Check.Equal(200u,view.Pet!.TemplateId);Check.Equal(202u,view.PetSkin!.TemplateId);
            // Mode0 displays the skin template with the actual pet's name/alive state.
            Check.True(LocalEntryPackets.Mode0(view).AsSpan().IndexOf(Convert.FromHexString("CA0000000300000050455401"))>=0);
            var rows=fixture.Account.Selected.Gameplay.SpecialAssets.Items;
            Check.True(LocalSpecialAssetsRules.Same(active,rows.Single(x=>x.InstanceId==active.InstanceId)));
            Check.True(LocalSpecialAssetsRules.Same(first with {Slot=2},rows.Single(x=>x.InstanceId==first.InstanceId)));
            Check.True(LocalSpecialAssetsRules.Same(second with {Location=3,Slot=33},rows.Single(x=>x.InstanceId==second.InstanceId)));
        }
        await using(var fixture=await Fixture.Create(folder))
        {
            using var socket=await fixture.Open();var entry=await Enter(socket);Worn(entry.Single(x=>x.Opcode==14&&x.Body.Length==241),202,3);
            Actor(entry.Single(x=>x.Opcode==2&&x.Sequence==12&&x.Body[0]==1),202,3);
            await Send(socket,19,Request(3,33,202,7,ushort.MaxValue),94);await Updated(socket,94,uint.MaxValue,0);
            var character=fixture.Account.Selected!;Check.True(LocalEntryModule.View(character).PetSkin is null);
            Check.True(LocalSpecialAssetsRules.Same(second with {Slot=0},character.Gameplay.SpecialAssets.Items.Single(x=>x.InstanceId==second.InstanceId)));
            Check.True(LocalSpecialAssetsRules.Same(active,character.Gameplay.SpecialAssets.Items.Single(x=>x.InstanceId==active.InstanceId)));
        }
        await using(var fixture=await Fixture.Create(folder))
        {using var socket=await fixture.Open();var entry=await Enter(socket);Worn(entry.Single(x=>x.Opcode==14&&x.Body.Length==241),uint.MaxValue,0);}
    }
}

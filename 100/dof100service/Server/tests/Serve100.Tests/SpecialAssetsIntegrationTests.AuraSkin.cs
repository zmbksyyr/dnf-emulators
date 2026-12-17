using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net.Sockets;
using System.Text.Json;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class SpecialAssetsIntegrationTests
{
    private static async Task AuraSkinTcp()
    {
        string folder=Path.Combine(Program.Work,"aura-skin-tcp");Directory.CreateDirectory(folder);string path=Path.Combine(folder,"special.db");
        var state=await Seed(path);var original=state.Items.Single(x=>x.Avatar is not null);
        var aura=original with {Slot=8,Template=original.Template with {TemplateId=401590070,WornSlot=9}};
        var active=aura with {InstanceId=Guid.NewGuid(),Location=3,Slot=9,Avatar=aura.Avatar! with {DetailId=Guid.NewGuid()}};
        var second=aura with {InstanceId=Guid.NewGuid(),Slot=9,Template=aura.Template with {TemplateId=401590071},Avatar=aura.Avatar! with {DetailId=Guid.NewGuid()}};
        using(var db=Open(path))
        {
            using var read=db.CreateCommand();read.CommandText="SELECT gameplay_json FROM local_entry_characters";
            var profile=JsonSerializer.Deserialize<LocalGameplayProfile>((string)read.ExecuteScalar()!)!;
            using var update=db.CreateCommand();update.CommandText="UPDATE local_entry_characters SET gameplay_json=$next";
            update.Parameters.AddWithValue("$next",JsonSerializer.Serialize(profile with {AuraSkinUnlocked=true,
                SpecialAssets=state with {Items=state.Items.Where(x=>x.Avatar is null).Append(aura).Append(active).Append(second).ToImmutableArray()}}));update.ExecuteNonQuery();
        }
        static byte[] Request(byte list,ushort slot,uint id,byte to,ushort dest,uint other=0)=>new PacketWriter()
            .U8(list).U16(slot).U32(id).U32(1).U8(to).U16(dest).U32(other).U32(0).U32(uint.MaxValue).U8(0).U8(0).Bytes();
        static void Worn(WirePacket packet,uint id,uint activeId=401590070)
        {
            Check.Bytes([3,12,0],packet.Body[..3]);
            // slots0..8 empty; slot9 has a complete119B core and17B avatar suffix.
            int offset=3+11*119+17;
            Check.Equal((ushort)11,BinaryPrimitives.ReadUInt16LittleEndian(packet.Body.AsSpan(offset)));
            Check.Equal(id,BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(offset+2)));
            Check.Equal(activeId,BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(3+9*119+2)));
        }
        static async Task Updated(Socket socket,ushort seq,uint id,uint activeId=401590070)
        {
            await Expected(socket,1,19,seq);await Expected(socket,0,13,seq);var actor=await Expected(socket,0,2,seq);
            if(id!=uint.MaxValue){byte[] row=new byte[5];row[0]=11;BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(1),id);Check.True(actor.Body.AsSpan().IndexOf(row)>=0);}
            await Expected(socket,0,13,seq);Worn(await Expected(socket,0,14,seq),id,activeId);
            var look=await Expected(socket,0,2,seq);Check.Equal((byte)0,look.Body[0]);
            foreach(var (slot,template) in new[]{((byte)9,activeId),((byte)11,id)})
            {
                byte[] key=new byte[5];key[0]=slot;BinaryPrimitives.WriteUInt32LittleEndian(key.AsSpan(1),template);
                Check.True(look.Body.AsSpan().IndexOf(key)>=0);
            }
        }
        await using(var fixture=await Fixture.Create(folder))
        {
            using var socket=await fixture.Open();await Enter(socket);var before=fixture.Account.Selected!;
            Sql(path,"CREATE TRIGGER reject_aura_move BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'aura rollback'); END");
            await Send(socket,19,Request(1,8,401590070,3,11),90);Check.Bytes(LocalAssetsPackets.MoveRejected(1,3),(await Expected(socket,1,19,90)).Body);
            Check.True(LocalSpecialAssetsRules.SameState(before.Gameplay.SpecialAssets,fixture.Account.Selected!.Gameplay.SpecialAssets));
            Sql(path,"DROP TRIGGER reject_aura_move");
            await Send(socket,19,Request(1,8,401590070,3,11),91);await Updated(socket,91,401590070);long revision=fixture.Account.Selected.Revision;
            await Send(socket,19,Request(1,8,401590070,3,11),91);await Updated(socket,91,401590070);Check.Equal(revision,fixture.Account.Selected.Revision);
            await Send(socket,19,Request(1,9,401590071,3,11,401590070),92);await Updated(socket,92,401590071);
            var rows=fixture.Account.Selected.Gameplay.SpecialAssets.Items;
            Check.True(LocalSpecialAssetsRules.Same(active,rows.Single(x=>x.InstanceId==active.InstanceId)));
            Check.True(LocalSpecialAssetsRules.Same(aura with {Slot=9},rows.Single(x=>x.InstanceId==aura.InstanceId)));
            Check.True(LocalSpecialAssetsRules.Same(second with {Location=3,Slot=11},rows.Single(x=>x.InstanceId==second.InstanceId)));
            var swap=Request(17,9,401590070,3,11,401590071);
            await Send(socket,19,swap,93);await Updated(socket,93,401590070,401590071);
            revision=fixture.Account.Selected.Revision;
            await Send(socket,19,swap,93);await Updated(socket,93,401590070,401590071);
            Check.Equal(revision,fixture.Account.Selected.Revision);
        }
        await using(var fixture=await Fixture.Create(folder))
        {
            using var socket=await fixture.Open();var entry=await Enter(socket);
            Worn(entry.Single(x=>x.Opcode==14&&x.Body[0]==3&&BinaryPrimitives.ReadUInt16LittleEndian(x.Body.AsSpan(1))==12),401590070,401590071);
            await Send(socket,19,Request(3,11,401590070,17,9,401590071),94);await Updated(socket,94,401590071);
            await Send(socket,19,Request(3,11,401590071,1,ushort.MaxValue),95);await Updated(socket,95,uint.MaxValue);
            Check.True(LocalSpecialAssetsRules.Same(second with {Slot=0},fixture.Account.Selected!.Gameplay.SpecialAssets.Items.Single(x=>x.InstanceId==second.InstanceId)));
        }
    }
}

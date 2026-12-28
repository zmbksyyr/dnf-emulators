using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    // Legacy TCP rows are 119 bytes; the native path widens the same absolute rows to 153 bytes.
    private static void AssertDelta(byte[] body,uint? gold,params (ushort Slot,uint Template,uint Count)[] items)
    {
        Check.Equal((byte)0,body[0]);
        int wallet=gold is null?0:1;
        Check.Equal((ushort)(items.Length+wallet),BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(1)));
        Check.Equal(3+119*(items.Length+wallet),body.Length);
        int offset=3;
        if(gold is {} amount)
        {
            var row=body.AsSpan(offset,119);offset+=119;
            Check.Equal((ushort)0,BinaryPrimitives.ReadUInt16LittleEndian(row));
            Check.Equal(0u,BinaryPrimitives.ReadUInt32LittleEndian(row[2..]));
            Check.Equal(amount,BinaryPrimitives.ReadUInt32LittleEndian(row[6..]));
        }
        foreach(var item in items)
        {
            var row=body.AsSpan(offset,119);offset+=119;
            Check.Equal(item.Slot,BinaryPrimitives.ReadUInt16LittleEndian(row));
            Check.Equal(item.Template,BinaryPrimitives.ReadUInt32LittleEndian(row[2..]));
            Check.Equal(item.Count,BinaryPrimitives.ReadUInt32LittleEndian(row[6..]));
        }
    }

    private static void ReadMailList(byte[] body,IReadOnlyList<LocalMail> expected)
    {
        var r=new PacketReader(body);
        Check.Equal((byte)expected.Count,r.U8());Check.Equal((byte)0,r.U8());
        foreach(var mail in expected)
        {
            var attachment=mail.Attachments.First(a=>!a.Claimed);
            Check.Equal(attachment.ClaimId,r.I64());Check.Equal(0,r.I32());r.Block(30);Check.Equal(mail.Gold,r.U32());
            Check.Equal(attachment.Asset.Template.TemplateId,r.U32());Check.Equal((byte)1,r.U8());
            Check.Equal(attachment.Asset.Count,r.U32());Check.Equal(attachment.Asset.Attributes.Durability,r.U16());
            Check.Equal((byte)0,r.U8());Check.Equal(0u,r.U32());Check.Equal((byte)0,r.U8());Check.Equal((byte)0,r.U8());Check.Equal((ushort)0,r.U16());
            var preview=r.Raw(153);
            Check.Equal(attachment.Asset.Template.TemplateId,BinaryPrimitives.ReadUInt32LittleEndian(preview[2..]));
            Check.Equal(attachment.Asset.Count,BinaryPrimitives.ReadUInt32LittleEndian(preview[6..]));
            Check.Equal(0u,r.U32());Check.Equal(mail.MailId,r.I64());Check.Equal((byte)0,r.U8());
        }
        Check.Equal((ushort)0,r.U16());Check.Equal((ushort)expected.Count,r.U16());
        foreach(var mail in expected)
        {
            Check.Equal(mail.MailId,r.I64());Check.Equal(0,r.I32());r.Block(30);r.Block(512);
            Check.Equal(mail.Created,r.U32());Check.Equal((ushort)1,r.U16());Check.Equal((byte)0,r.U8());
        }
        r.End();
    }

    private static async Task MailScopeTcp()
    {
        string folder=Path.Combine(Program.Work,"mail-scope-tcp");Directory.CreateDirectory(folder);
        await Seed(Path.Combine(folder,"commerce.db"));
        await using var fixture=await Fixture.Create(folder);
        using var socket=await fixture.Open();await Enter(socket);
        var owner=fixture.Sessions.Last();
        var attachment=Draft().Attachments[0] with {Count=1};
        for(int index=0;index<97;index++)
        {
            var delivered=await Run(owner,new LocalSystemMailCommand("scope-"+index,Draft() with {Attachments=[attachment]},(uint)(index+1)));
            Check.Equal(LocalCommerceStatus.MailDelivered,delivered.Result);
        }
        LocalMail[] Ordered()=>fixture.Account.Selected!.Gameplay.Mailbox.Mails.Where(mail=>!mail.Deleted)
            .OrderBy(mail=>mail.Created).ThenBy(mail=>mail.MailId).ToArray();
        Check.Equal(97,Ordered().Length);
        ushort sequence=200;
        async Task Reopen(int count)
        {
            await Send(socket,96,[],++sequence);Check.Bytes([1,0,0],(await Expected(socket,1,96,sequence)).Body);
            var page=await Expected(socket,0,97,sequence);var expected=Ordered();
            Check.Equal(count,expected.Length);ReadMailList(page.Body,expected);
        }
        async Task Claim(long mailId,uint gold,params (ushort Slot,uint Template,uint Count)[] rows)
        {
            var mail=fixture.Account.Selected!.Gameplay.Mailbox.Mails.Single(m=>m.MailId==mailId);
            long claim=mail.Attachments.First(a=>!a.Claimed).ClaimId;ushort current=++sequence;
            await Send(socket,95,new PacketWriter().U32(1).I64(claim).Bytes(),current);
            AssertDelta((await Expected(socket,0,14,current)).Body,gold,rows);
            var ack=await Expected(socket,1,95,current);Check.Equal(25,ack.Body.Length);Check.Equal((byte)1,ack.Body[0]);
            Check.Equal(mailId,BinaryPrimitives.ReadInt64LittleEndian(ack.Body.AsSpan(5)));
            Check.Equal(claim,BinaryPrimitives.ReadInt64LittleEndian(ack.Body.AsSpan(13)));
            var removed=await Expected(socket,0,98,current);
            Check.Equal(16,removed.Body.Length);Check.Equal(1u,BinaryPrimitives.ReadUInt32LittleEndian(removed.Body.AsSpan(0)));
            Check.Equal(mailId,BinaryPrimitives.ReadInt64LittleEndian(removed.Body.AsSpan(4)));
        }
        async Task Delete(long mailId)
        {
            await Send(socket,134,new PacketWriter().U32(1).I64(mailId).U16(0).Bytes(),++sequence);
            Check.Equal(15,(await Expected(socket,1,134,sequence)).Body.Length);
        }
        // Opening returns all 97 active letters, oldest first, with no overflow count.
        await Reopen(97);
        var initial=Ordered();long id21=initial[20].MailId,id56=initial[55].MailId,id97=initial[96].MailId;
        // Letters 21, 56 and 97 were all beyond the former twenty-letter page.
        await Claim(id21,623,(65,10,1));await Delete(id21);await Reopen(96);
        await Claim(id56,746,(65,10,2));await Delete(id56);await Reopen(95);
        await Claim(id97,869,(65,10,3));await Delete(id97);await Reopen(94);
        // A repeated claim of an already claimed attachment only receives the native error 4.
        var claimed97=initial[96].Attachments[0].ClaimId;
        await Send(socket,95,new PacketWriter().U32(1).I64(claimed97).Bytes(),++sequence);
        Check.Bytes([0,0,0],(await Expected(socket,1,95,sequence)).Body);await Expected(socket,0,Serve100.Protocol.LocalServerNoticePackets.Opcode,sequence);
        await Reopen(94);
        // A two-attachment letter stays listed after its first claim; its second claim completes it.
        var row=Draft().Attachments[0];
        var multiDelivered=await Run(owner,new LocalSystemMailCommand("scope-multi",Draft() with {Gold=50,Attachments=[row with {Count=2},row with {Count=3}]},200));
        Check.Equal(LocalCommerceStatus.MailDelivered,multiDelivered.Result);long multi=multiDelivered.MailId;
        var multiMail=fixture.Account.Selected!.Gameplay.Mailbox.Mails.Single(m=>m.MailId==multi);
        Check.Equal(2,multiMail.Attachments.Length);
        long first=multiMail.Attachments[0].ClaimId,second=multiMail.Attachments[1].ClaimId;
        await Send(socket,95,new PacketWriter().U32(1).I64(first).Bytes(),++sequence);
        AssertDelta((await Expected(socket,0,14,sequence)).Body,919,(65,10,5));
        await Expected(socket,1,95,sequence);
        var first98=await Expected(socket,0,98,sequence);
        Check.Equal(multi,BinaryPrimitives.ReadInt64LittleEndian(first98.Body.AsSpan(4)));
        var partial=fixture.Account.Selected.Gameplay.Mailbox.Mails.Single(m=>m.MailId==multi);
        Check.True(!partial.FullyClaimed && !partial.Deleted && partial.Attachments[0].Claimed && !partial.Attachments[1].Claimed);
        await Send(socket,95,new PacketWriter().U32(1).I64(second).Bytes(),++sequence);
        // Gold belongs to the first claimed attachment of the letter; the second claim adds no wallet gold.
        AssertDelta((await Expected(socket,0,14,sequence)).Body,919,(66,10,3));
        await Expected(socket,1,95,sequence);
        var second98=await Expected(socket,0,98,sequence);
        Check.Equal(multi,BinaryPrimitives.ReadInt64LittleEndian(second98.Body.AsSpan(4)));
        var complete=fixture.Account.Selected.Gameplay.Mailbox.Mails.Single(m=>m.MailId==multi);
        Check.True(complete.FullyClaimed && !complete.Deleted);
        await Delete(multi);await Reopen(94);
        var assets=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        Check.Equal(919L,assets.Gold);Check.Equal(8L,LocalItemRules.All(assets).Sum(row=>row.Count));

        // 历史大礼包已落库，仍按原信、原领取号分批展示。首批未领完前不能通过请求领隐藏的第十一件。
        var legacy=await Run(owner,new LocalSystemMailCommand("scope-legacy",Draft() with
            {Gold=17,Attachments=[..Enumerable.Repeat(attachment,11)]},300));
        Check.Equal(LocalCommerceStatus.MailDelivered,legacy.Result);
        var large=Ordered().Single(m=>m.MailId==legacy.MailId);
        await Send(socket,96,[],++sequence);await Expected(socket,1,96,sequence);
        Check.Equal((byte)104,(await Expected(socket,0,97,sequence)).Body[0]);
        Check.Throws<InvalidDataException>(()=>LocalMailboxRules.Claim(fixture.Account.Selected!.Gameplay.Mailbox,[large.Attachments[10].ClaimId]));
        var batch=new PacketWriter().U32(10);
        foreach(var item in large.Attachments.Take(10))batch.I64(item.ClaimId);
        await Send(socket,95,batch.Bytes(),++sequence);
        await Expected(socket,0,14,sequence);
        Check.Equal(10u,BinaryPrimitives.ReadUInt32LittleEndian((await Expected(socket,1,95,sequence)).Body.AsSpan(1)));
        Check.Equal((byte)95,(await Expected(socket,0,97,sequence)).Body[0]);
        Check.Equal(large.Attachments[10].ClaimId,Ordered().Single(m=>m.MailId==large.MailId).Attachments.Single(a=>!a.Claimed).ClaimId);
        await Claim(large.MailId,936,(68,10,4));await Delete(large.MailId);
        var after=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        Check.Equal(936L,after.Gold);Check.Equal(19L,LocalItemRules.All(after).Sum(item=>item.Count));
    }
}

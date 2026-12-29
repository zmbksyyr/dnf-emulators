using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private sealed class TcpMailPolicy : ILocalPlayerMailPolicy
    {
        public long GoldCarryLimit(byte level)=>10000000;
        public long ItemWeight(uint templateId)=>0;
        public LocalPlayerMailAttachmentPolicy? Attachment(uint id)=>id is 10 or 20?new(id,Hash,LocalMailAttachmentRule.Free):null;
    }
    private static async Task SeedPlayerMail(string path,TcpMailPolicy policy)
    {
        var store=new SqliteStateStore(path,policy);await store.InitializeLocalEntryAsync(default);LocalAccountSnapshot account;
        using(var write=await store.PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){write.Commit();account=write.Proposed;}
        foreach(string name in new[]{"MailSender","MailReceiver"})
            using(var write=await store.PrepareCreateAsync(account,name,new Characters().Get(0)!,1,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Selected=account.Characters[0],Phase=LocalEntryPhase.TownReady},false,default)){write.Commit();account=write.Proposed;}
        var before=await store.ReadAssetsAsync(account,default);
        var next=LocalAssetsRules.PlanChange(account,before,[],[new(new Items().Get(10)!,8,new(0,0))],new(Gold:10000));
        using(var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected! with {Level=5},next,default)){write.Commit();account=write.ProposedAccount;}
        using(var write=await store.PrepareSaveAsync(account,account with {Selected=null,OwnerGuid=Guid.Empty,Phase=LocalEntryPhase.Exited},true,default))write.Commit();
        Sql(path,"UPDATE local_entry_characters SET town=38,area=0,revision=revision+1");
    }
    private static async Task PlayerMailTcp()
    {
        string folder=Path.Combine(Program.Work,"player-mail-tcp");Directory.CreateDirectory(folder);var policy=new TcpMailPolicy();
        await SeedPlayerMail(Path.Combine(folder,"commerce.db"),policy);
        long goldMail,multiMail,firstClaim,secondClaim;Guid firstUid,secondUid;
        await using(var fixture=await Fixture.Create(folder,mailPolicy:policy))
        {
            using var socket=await fixture.Open();await Enter(socket);
            byte[] query=Convert.FromHexString("0C0000004D61696C526563656976657200");
            await Send(socket,324,query,70);
            Check.Bytes(Convert.FromHexString("010C0000004D61696C52656365697665720001000000000000"),(await Expected(socket,1,324,70)).Body);
            await Send(socket,324,Convert.FromHexString("0A0000004D61696C53656E64657200"),71);Check.Bytes([0,7,0],(await Expected(socket,1,324,71)).Body);
            await Send(socket,324,query.Concat(new byte[1]).ToArray(),72);Check.Bytes([0,2,0],(await Expected(socket,1,324,72)).Body);
            // Independent native-field request literals, without transport/plaintext alignment padding.
            query[^1]=7;
            await Send(socket,324,query,73);
            Check.Bytes(Convert.FromHexString("010C0000004D61696C52656365697665720701000000000000"),(await Expected(socket,1,324,73)).Body);
            byte[] single=Convert.FromHexString("0C0000004D61696C52656365697665726400000000000000000000000000000500000068656C6C6F0000000007");
            await Send(socket,94,single,74);Check.Bytes([1],(await Expected(socket,1,94,74)).Body);AssertBag((await Expected(socket,0,13,74)).Body,9795,8);
            var receiver=fixture.Account.Characters.Single(c=>c.Name=="MailReceiver");goldMail=receiver.Gameplay.Mailbox.Mails.Single().MailId;
            long senderRevision=fixture.Account.Selected!.Revision,recipientRevision=receiver.Revision;
            await Send(socket,94,single,74);Check.Bytes([1],(await Expected(socket,1,94,74)).Body);AssertBag((await Expected(socket,0,13,74)).Body,9795,8);
            Check.Equal(senderRevision,fixture.Account.Selected!.Revision);Check.Equal(recipientRevision,fixture.Account.Characters.Single(c=>c.Name=="MailReceiver").Revision);
            byte[] multi=Convert.FromHexString("0C0000004D61696C526563656976657200000000020003000A000000010000000004000A000000010000000300000074776F0000000007");
            await Send(socket,315,multi,75);Check.Bytes([1],(await Expected(socket,1,315,75)).Body);AssertBag((await Expected(socket,0,13,75)).Body,7795,6);
            var escrow=fixture.Account.Characters.Single(c=>c.Name=="MailReceiver").Gameplay.Mailbox.Mails.Single(m=>m.Attachments.Length==2);
            multiMail=escrow.MailId;
            firstClaim=escrow.Attachments[0].ClaimId;secondClaim=escrow.Attachments[1].ClaimId;
            firstUid=escrow.Attachments[0].Asset.InstanceId;secondUid=escrow.Attachments[1].Asset.InstanceId;
            Check.True(goldMail>uint.MaxValue && firstClaim>uint.MaxValue && secondClaim>uint.MaxValue);
            Check.True(firstUid!=Guid.Empty && secondUid!=Guid.Empty && firstUid!=secondUid);
        }
        await using(var receiver=await Fixture.Create(folder,mailPolicy:policy,townMail:true))
        {
            using var socket=await receiver.Open();await Enter(socket,index:1,townMail:true);Check.Equal("MailReceiver",receiver.Account.Selected!.Name);
            await Send(socket,96,[],75);Check.Bytes([1,0,0],(await Expected(socket,1,96,75)).Body);
            var mail=await Expected(socket,0,97,75);Check.Equal((byte)3,mail.Body[0]);Check.Equal((byte)0,mail.Body[1]);
            Check.True(new[]{goldMail,firstClaim,secondClaim}.Contains(BinaryPrimitives.ReadInt64LittleEndian(mail.Body.AsSpan(2))));
            await Send(socket,95,new Serve100.Protocol.PacketWriter().U32(2).I64(goldMail).I64(firstClaim).Bytes(),76);
            // Claiming the gold-only letter and one attachment sends the absolute gold row and the
            // newly occupied stack before ACK95, followed by N98 naming both claimed letters in order.
            AssertDelta((await Expected(socket,0,14,76)).Body,100,(65,10,1));
            var ack=await Expected(socket,1,95,76);Check.Equal(45,ack.Body.Length);Check.Equal((byte)1,ack.Body[0]);
            var removed=await Expected(socket,0,98,76);
            Check.Equal(32,removed.Body.Length);Check.Equal(2u,BinaryPrimitives.ReadUInt32LittleEndian(removed.Body.AsSpan(0)));
            Check.Equal(goldMail,BinaryPrimitives.ReadInt64LittleEndian(removed.Body.AsSpan(4)));
            Check.Equal(multiMail,BinaryPrimitives.ReadInt64LittleEndian(removed.Body.AsSpan(12)));
            var assets=await receiver.Store.ReadAssetsAsync(receiver.Account,default);Check.Equal(firstUid,LocalItemRules.All(assets).Single().InstanceId);
            await Send(socket,95,new Serve100.Protocol.PacketWriter().U32(1).I64(secondClaim).Bytes(),77);
            AssertDelta((await Expected(socket,0,14,77)).Body,null,(65,10,2));
            await Expected(socket,1,95,77);
            var secondRemoved=await Expected(socket,0,98,77);
            Check.Equal(16,secondRemoved.Body.Length);Check.Equal(1u,BinaryPrimitives.ReadUInt32LittleEndian(secondRemoved.Body.AsSpan(0)));
            Check.Equal(multiMail,BinaryPrimitives.ReadInt64LittleEndian(secondRemoved.Body.AsSpan(4)));
            assets=await receiver.Store.ReadAssetsAsync(receiver.Account,default);Check.Equal(firstUid,LocalItemRules.All(assets).Single().InstanceId);
            Check.True(receiver.Account.Selected!.Gameplay.Mailbox.Mails.All(m=>m.FullyClaimed));
            await Send(socket,95,new Serve100.Protocol.PacketWriter().U32(1).I64(firstClaim).Bytes(),78);Check.Bytes([0,0,0],(await Expected(socket,1,95,78)).Body);await Expected(socket,0,Serve100.Protocol.LocalServerNoticePackets.Opcode,78);
        }
    }
}

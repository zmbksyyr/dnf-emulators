using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class MailboxManagementTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Mailbox oldest page keeps historical IDs saved overflow and complete unread facts",()=>Run(Page));
        yield return("Mailbox claim projection excludes text and claimed assets without rewriting identities",()=>Run(Claims));
        yield return("Mailbox shared gameplay history validates every claim and rejects identity collisions",()=>Run(SharedHistory));
        yield return("Mailbox wide page keeps 21st 56th and 97th letters visible claimable and batch-atomic",()=>Run(Wide));
        yield return("Mailbox save limit and visible actions preserve batch atomicity and historical saved letters",()=>Run(Management));
        yield return("Mailbox alarms detect smaller new hashes and advance only after successful sends for the original owner",()=>Run(Alarms));
        yield return("Mailbox removed-list body and native 16-byte base block widen claim rows to 153 bytes",()=>Run(Wire));
    }
    private static Task Run(Action test){test();return Task.CompletedTask;}
    private static LocalMail Letter(int number,bool saved=false,bool read=false,uint gold=0)
        =>new((1L<<50)+number,"history-"+number,"fingerprint-"+number,"系统","标题","正文",gold,(uint)number,[],Read:read,Saved:saved);
    private static LocalMailboxState State(params LocalMail[] mails)=>new(mails.ToImmutableArray(),ImmutableDictionary<string,LocalMailDeliveryReceipt>.Empty);

    private static void Page()
    {
        var ordinary=Enumerable.Range(1,25).Select(number=>Letter(number,read:number==1)).ToArray();
        var saved=Enumerable.Range(101,12).Select(number=>Letter(number,saved:true)).ToArray();
        var before=State([..ordinary,..saved]);string original=JsonSerializer.Serialize(before);var page=LocalMailboxRules.Project(before);
        // Every active letter is on the native list in creation order; nothing is hidden behind a
        // second page, so the same identities are visible and actionable.
        Check.Equal(37,page.Mails.Length);Check.Equal(0,page.NotLoaded);Check.Equal(36,page.Unread);
        Check.Equal(ordinary[0].MailId,page.Mails[0].MailId);Check.Equal(saved[11].MailId,page.Mails[36].MailId);
        Check.True(page.Mails.Select(mail=>mail.MailId).SequenceEqual(before.Mails.OrderBy(mail=>mail.Created).ThenBy(mail=>mail.MailId)
            .Select(mail=>mail.MailId)));
        Check.True(saved.All(mail=>page.AllowedMessages.Contains(mail.MailId)));
        Check.True(page.AllowedMessages.Contains(ordinary[24].MailId));Check.True(page.UnreadIds.Contains(ordinary[24].MailId));
        Check.Equal(original,JsonSerializer.Serialize(before));Check.Equal(0,page.ClaimToMail.Count);
        var reordered=LocalMailboxRules.Project(State(before.Mails.Reverse().ToArray()));Check.Equal(page.UnreadStamp,reordered.UnreadStamp);
        Check.True(page.Mails.Select(mail=>mail.MailId).SequenceEqual(reordered.Mails.Select(mail=>mail.MailId)));
        // A newly delivered hash can be numerically smaller than every old ID.
        var smaller=Letter(99) with {MailId=7,Created=200};
        var arrival=LocalMailboxRules.Project(State([..before.Mails,smaller]));Check.True(arrival.UnreadStamp!=page.UnreadStamp);
        Check.True(arrival.UnreadIds.Except(page.UnreadIds).SequenceEqual([7L]));
        var empty=LocalMailboxRules.Project(State());Check.Equal(0,empty.Unread);Check.Equal(string.Empty,empty.UnreadStamp);
    }

    private static void Wide()
    {
        var template=new LocalItemTemplate(3033,LocalItemKind.Stackable,121,176,ushort.MaxValue,1000,0,1,ushort.MaxValue,new string('A',64));
        LocalMailAttachment Attachment(long id,bool claimed=false)=>new(id,new(Guid.NewGuid(),template,2,0,121,new(0,0),
            ImmutableArray.CreateRange(new byte[119]),[]),claimed);
        var mails=Enumerable.Range(1,97).Select(number=>Letter(number) with {Attachments=[Attachment((1L<<52)+number)]}).ToArray();
        var before=State(mails);var page=LocalMailboxRules.Project(before);
        Check.Equal(97,page.Mails.Length);Check.Equal(0,page.NotLoaded);Check.Equal(97,page.Unread);
        Check.Equal(mails[0].MailId,page.Mails[0].MailId);Check.Equal(mails[96].MailId,page.Mails[96].MailId);
        Check.Equal(97,page.ClaimToMail.Count);
        // The newest letters beyond the former twenty-letter page are claimable as one batch,
        // including 21, 56 and 97. Nothing else in the aggregate is changed.
        var newest=new[]{20,55,96};
        var ids=newest.Select(index=>mails[index].Attachments[0].ClaimId).ToImmutableArray();
        foreach(long id in ids)Check.True(page.ClaimToMail.ContainsKey(id));
        string original=JsonSerializer.Serialize(before);
        var plan=LocalMailboxRules.Claim(before,ids);
        Check.Equal(3,plan.Claims.Length);Check.Equal(3,plan.Grants.Length);
        Check.True(plan.Claims.Select(claim=>claim.Mail).SequenceEqual(newest.Select(index=>mails[index].MailId)));
        Check.Equal(3,plan.Mailbox.Mails.Count(mail=>mail.Read));
        Check.True(newest.All(index=>plan.Mailbox.Mails[index].FullyClaimed));
        Check.True(plan.Mailbox.Mails.Where((_,index)=>!newest.Contains(index)).All(mail=>!mail.Read && !mail.FullyClaimed));
        Check.Equal(original,JsonSerializer.Serialize(before));
        // A partially claimed multi-attachment letter stays on the list and its remaining claim
        // is still offered by the next projection instead of deleting the whole letter.
        var multi=Letter(1) with {Attachments=[Attachment(1001),Attachment(1002)]};
        var multiState=State(multi);var first=LocalMailboxRules.Claim(multiState,[1001]);
        Check.Equal(multi.MailId,first.Claims.Single().Mail);Check.True(!first.Mailbox.Mails[0].FullyClaimed);
        Check.True(!first.Mailbox.Mails[0].Deleted);
        var next=LocalMailboxRules.Project(first.Mailbox);
        Check.True(next.ClaimToMail.ContainsKey(1002));Check.True(!next.ClaimToMail.ContainsKey(1001));
        var second=LocalMailboxRules.Claim(first.Mailbox,[1002]);
        Check.True(second.Mailbox.Mails[0].FullyClaimed);
        Check.Throws<InvalidDataException>(()=>LocalMailboxRules.Claim(second.Mailbox,[1002]));
    }

    private static void Claims()
    {
        var template=new LocalItemTemplate(3033,LocalItemKind.Stackable,121,176,ushort.MaxValue,1000,0,1,ushort.MaxValue,new string('A',64));
        LocalMailAttachment Attachment(long id,bool claimed=false)=>new(id,new(Guid.NewGuid(),template,2,0,121,new(0,0),
            ImmutableArray.CreateRange(new byte[119]),[]),claimed);
        var first=Attachment((1L<<51)+1,true);var second=Attachment((1L<<51)+2);var third=Attachment((1L<<51)+3);
        var text=Letter(1);var gold=Letter(2,gold:5);var mixed=Letter(3,gold:7) with {Attachments=[first,second,third]};
        var claimed=Letter(4,gold:9) with {Attachments=[Attachment((1L<<51)+4,true)],GoldClaimed=true};
        var deleted=Letter(5) with {Deleted=true};var page=LocalMailboxRules.Project(State(text,gold,mixed,claimed,deleted));
        Check.Equal(3,page.ClaimToMail.Count);Check.Equal(gold.MailId,page.ClaimToMail[gold.MailId]);
        Check.Equal(mixed.MailId,page.ClaimToMail[second.ClaimId]);Check.Equal(mixed.MailId,page.ClaimToMail[third.ClaimId]);
        Check.True(!page.ClaimToMail.ContainsKey(first.ClaimId));Check.True(!page.ClaimToMail.ContainsKey(mixed.MailId));
        Check.True(!page.ClaimToMail.ContainsKey(text.MailId));Check.True(!page.ClaimToMail.ContainsKey(claimed.MailId));
        Check.True(!page.AllowedMessages.Contains(deleted.MailId));
        Check.Equal(second.Asset.InstanceId,page.Mails.Single(mail=>mail.MailId==mixed.MailId).Attachments[1].Asset.InstanceId);
    }

    private static void SharedHistory()
    {
        var template=new LocalItemTemplate(3033,LocalItemKind.Stackable,121,176,ushort.MaxValue,1000,0,1,ushort.MaxValue,new string('A',64));
        var mails=Enumerable.Range(1,105).Select(i=>Letter(i) with
        {
            Deleted=i<=5,Sender=new string('邮',15),
            Attachments=[new((1L<<52)+i,new(Guid.NewGuid(),template,2,0,121,new(0,0),ImmutableArray.CreateRange(new byte[119]),[]),Claimed:true)]
        }).ToArray();
        var transfers=mails.SelectMany(m=>m.Attachments).ToImmutableDictionary(a=>a.ClaimId,
            a=>new LocalMailTransferReceipt(a.ClaimId,a.Asset,[new(a.Asset.InstanceId,a.Asset.Slot,a.Asset.Count)]));
        var history=State(mails) with {ClaimTransfers=transfers};
        var owner=Guid.NewGuid();var assets=new LocalAssetsSnapshot(owner,1,1,1,[]);
        void Validate(LocalMailboxState mailbox)
        {
            var actor=new LocalCharacter(1,0,"TEST",0,10,0,1,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,new string('A',64))
                {Gameplay=LocalGameplayProfile.Empty with {Mailbox=mailbox}};
            var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[actor],actor);
            LocalAssetsRules.ValidateGameplayPlan(account,assets,actor,assets);
        }
        Validate(history);
        var last=mails[^1];var claimed=last.Attachments.Single();var transfer=transfers[claimed.ClaimId];
        void Reject(LocalMail changed)=>Check.Throws<InvalidDataException>(()=>Validate(history with {Mails=history.Mails.SetItem(mails.Length-1,changed)}));
        Reject(last with {Sender=new string('邮',16)});
        Reject(last with {Attachments=[claimed with {ClaimId=mails[0].MailId}]});
        Reject(last with {Attachments=[claimed with {ClaimId=mails[0].Attachments[0].ClaimId}]});
        Reject(last with {Attachments=[claimed with {Claimed=false}]});
        Reject(last with {Attachments=[]});
        Reject(last with {Attachments=[claimed with {Asset=claimed.Asset with {Count=1}}]});
        Check.Throws<InvalidDataException>(()=>Validate(history with {DeliveryReceipts=null!}));
        var duplicate=transfer with {Targets=[new(claimed.Asset.InstanceId,121,1),new(claimed.Asset.InstanceId,121,1)]};
        Check.Throws<InvalidDataException>(()=>Validate(history with {ClaimTransfers=transfers.SetItem(claimed.ClaimId,duplicate)}));
        Validate(history);
    }

    private static void Management()
    {
        var before=State(Enumerable.Range(1,25).Select(number=>Letter(number)).ToArray());string original=JsonSerializer.Serialize(before);
        var ten=before.Mails.Take(10).Select(mail=>mail.MailId).ToImmutableArray();var saved=LocalMailboxRules.ChangeVisible(before,ten,3);
        Check.Equal(10,saved.Mails.Count(mail=>mail.Saved));Check.True(saved.Mails.Take(10).All(mail=>mail.Read));
        Check.True(LocalMailboxRules.Project(saved).AllowedMessages.Contains(before.Mails[24].MailId));
        // Saving is still capped at ten new letters; the visible set no longer hides later mail.
        Check.Throws<InvalidDataException>(()=>LocalMailboxRules.ChangeVisible(saved,[before.Mails[10].MailId],3));
        Check.True(ReferenceEquals(saved,LocalMailboxRules.ChangeVisible(saved,ten,3)));
        Check.Throws<InvalidDataException>(()=>LocalMailboxRules.ChangeVisible(before,before.Mails.Take(11).Select(mail=>mail.MailId).ToImmutableArray(),3));
        Check.Equal(original,JsonSerializer.Serialize(before));
        Check.Throws<InvalidDataException>(()=>LocalMailboxRules.ChangeVisible(before,[before.Mails[0].MailId,before.Mails[0].MailId],2));
        var oldSaved=State(Enumerable.Range(101,12).Select(number=>Letter(number,saved:true)).ToArray());
        Check.True(ReferenceEquals(oldSaved,LocalMailboxRules.ChangeVisible(oldSaved,[oldSaved.Mails[0].MailId],3)));
        var read=LocalMailboxRules.ChangeVisible(before,[before.Mails[0].MailId],2);
        Check.Equal(24,LocalMailboxRules.Project(read).Unread);Check.True(ReferenceEquals(read,LocalMailboxRules.ChangeVisible(read,[before.Mails[0].MailId],2)));
        // The 21st letter shares the visible projection and can be marked read like the first.
        var late=LocalMailboxRules.ChangeVisible(before,[before.Mails[20].MailId],2);
        Check.Equal(24,LocalMailboxRules.Project(late).Unread);Check.True(LocalMailboxRules.Project(late).Mails[20].Read);
        var deleted=LocalMailboxRules.ChangeVisible(saved,[before.Mails[0].MailId],0);
        var replacement=LocalMailboxRules.ChangeVisible(deleted,[before.Mails[10].MailId],3);Check.Equal(10,replacement.Mails.Count(mail=>!mail.Deleted && mail.Saved));
        var unclaimed=State(Letter(1,gold:1));Check.Throws<InvalidDataException>(()=>LocalMailboxRules.ChangeVisible(unclaimed,[unclaimed.Mails[0].MailId],0));
    }

    private static void Alarms()
    {
        var owner=Guid.NewGuid();var character=new LocalCharacter(1,0,"TEST",0,10,0,1,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,new string('A',64))
            {Gameplay=LocalGameplayProfile.Empty with {Mailbox=State(Letter(1))}};
        var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[character],character);
        var initial=LocalMailAlarmRules.Plan(account,null,false,false);Check.Equal(1,initial.Count);
        Check.True(LocalMailAlarmRules.CanPublish(account,null,initial));
        // A failed/unfinished send leaves the baseline null and therefore keeps the initial notification pending.
        Check.Equal(1,LocalMailAlarmRules.Plan(account,null,false,false).Count);
        var sent=initial.Next;Check.Equal<int?>(null,LocalMailAlarmRules.Plan(account,sent,false,false).Count);
        var smaller=Letter(2) with {MailId=7};var nextCharacter=character with {Revision=2,Gameplay=character.Gameplay with {Mailbox=State(Letter(1),smaller)}};
        var nextAccount=account with {Characters=[nextCharacter],Selected=nextCharacter};
        var newMail=LocalMailAlarmRules.Plan(nextAccount,sent,false,false);Check.Equal(2,newMail.Count);
        Check.True(!LocalMailAlarmRules.CanPublish(nextAccount,null,newMail));Check.True(!LocalMailAlarmRules.CanPublish(nextAccount,sent,initial));
        Check.True(!LocalMailAlarmRules.CanPublish(nextAccount with {OwnerGuid=Guid.NewGuid()},sent,newMail));
        Check.True(!LocalMailAlarmRules.CanPublish(nextAccount with {Epoch=2},sent,newMail));
        var fewerCharacter=nextCharacter with {Revision=3,Gameplay=nextCharacter.Gameplay with {Mailbox=State(Letter(1,read:true),smaller)}};
        var fewer=nextAccount with {Characters=[fewerCharacter],Selected=fewerCharacter};
        var reduction=LocalMailAlarmRules.Plan(fewer,newMail.Next,false,false);Check.Equal<int?>(null,reduction.Count);
        var readCharacter=fewerCharacter with {Revision=4,Gameplay=fewerCharacter.Gameplay with {Mailbox=State(Letter(1,read:true),smaller with {Read=true})}};
        var read=fewer with {Characters=[readCharacter],Selected=readCharacter};
        var clear=LocalMailAlarmRules.Plan(read,reduction.Next,false,false);Check.Equal(0,clear.Count);
        Check.Equal<int?>(null,LocalMailAlarmRules.Plan(read,clear.Next,false,false).Count);
        // 在线时收到外部 N99。C96 合并托管信件，只发列表。C134 全部已读后清零一次。
        var emptyCharacter=character with {Gameplay=character.Gameplay with {Mailbox=State()}};
        var empty=LocalMailAlarmRules.Plan(account with {Characters=[emptyCharacter],Selected=emptyCharacter},null,false,true);
        Check.Equal(0,empty.Count);
        var opened=LocalMailAlarmRules.Plan(nextAccount,empty.Next,true,false);
        Check.Equal<int?>(null,opened.Count);Check.True(opened.Next.Positive);
        var reopened=LocalMailAlarmRules.Plan(nextAccount,opened.Next,true,false);
        Check.Equal<int?>(null,reopened.Count);
        var afterRead=LocalMailAlarmRules.Plan(read,reopened.Next,false,false);
        Check.Equal(0,afterRead.Count);
        Check.Equal<int?>(null,LocalMailAlarmRules.Plan(read,afterRead.Next,true,false).Count);
        Check.Equal<int?>(null,LocalMailAlarmRules.Plan(nextAccount,sent,true,false).Count);
        Check.Equal(2,LocalMailAlarmRules.Plan(nextAccount,newMail.Next,false,true).Count);
        var other=nextCharacter with {Id=2};Check.Equal(2,LocalMailAlarmRules.Plan(nextAccount with {Characters=[other],Selected=other},newMail.Next,false,false).Count);
    }

    private static void Wire()
    {
        // NOTI98 is U32 count + I64 mail identities, zero-padded to the 16-byte captured shape:
        // 1/2/8/22 identities produce 16/32/80/192 bytes, matching the real server bodies.
        byte[] removed=LocalMailPackets.Removed([0x1122334455667788,0x0102030405060708]);
        Check.Bytes(Convert.FromHexString("0200000088776655443322110807060504030201000000000000000000000000"),removed);
        Check.Equal(16,LocalMailPackets.Removed([7]).Length);
        Check.Equal(80,LocalMailPackets.Removed([1,2,3,4,5,6,7,8]).Length);
        Check.Equal(192,LocalMailPackets.Removed(Enumerable.Range(1,22).Select(id=>(long)id).ToArray()).Length);
        Check.Throws<ProtocolException>(()=>LocalMailPackets.Removed([]));
        Check.Throws<ProtocolException>(()=>LocalMailPackets.Removed([7,7]));
        Check.Throws<ProtocolException>(()=>LocalMailPackets.Removed([0]));
        bool previous=Serve100.Protocol.Native.NativeGameCodec.Enabled;
        try
        {
            Serve100.Protocol.Native.NativeGameCodec.Enabled=true;
            byte[] delta=LocalAssetsPackets.OrdinaryBagUpdate(623,[new(65,10,3,0,new byte[119])]);
            Check.Equal(3+2*153,delta.Length);Check.Equal((ushort)2,BinaryPrimitives.ReadUInt16LittleEndian(delta.AsSpan(1)));
            var wallet=delta.AsSpan(3,153);Check.Equal(623u,BinaryPrimitives.ReadUInt32LittleEndian(wallet[6..]));
            var item=delta.AsSpan(156,153);Check.Equal((ushort)65,BinaryPrimitives.ReadUInt16LittleEndian(item));
            Check.Equal(10u,BinaryPrimitives.ReadUInt32LittleEndian(item[2..]));Check.Equal(3u,BinaryPrimitives.ReadUInt32LittleEndian(item[6..]));
        }
        finally{Serve100.Protocol.Native.NativeGameCodec.Enabled=previous;}
    }
}

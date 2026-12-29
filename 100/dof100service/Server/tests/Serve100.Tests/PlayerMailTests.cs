using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class PlayerMailTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Player mail fee quota CP936 attachment permissions and pure plan boundaries",Rules);
        yield return("Player mail shared SQLite sender recipient gold full UID split UID quota and cold claim",SharedTransaction);
        yield return("Cross account mail survives cold login, rolls back atomically and rejects account items",()=>CrossAccount(false));
        yield return("Cross account mail on native players saves preserves frozen attachments under the receiving account",()=>CrossAccount(true));
        yield return("Player mail recipient SQL failure trigger mutation disposal stale owner and writer rollback",Failures);
        yield return("Player mail escrow stack merge target UID residual UID complete receipt and rollback",Merging);
        yield return("Mail committed payload delivery receipts and claimed read deleted states cannot be reversed",MailboxHistory);
        yield return("Player mail bounded immediate retransmission independent send and unknown COMMIT recovery",Executor);
        yield return("Player mail schema7 empty v6 upgrade is idempotent with the actual capacity default",Migration);
        yield return("Player mail resource policy reads complete gold limits and does not broaden templates",Resources);
    }
    private static LocalItemTemplate Stack=>new(110,LocalItemKind.Stackable,121,176,ushort.MaxValue,10,0,1,ushort.MaxValue,new string('A',64));
    private static LocalItemTemplate Weapon=>new(120,LocalItemKind.Weapon,9,64,12,1,45,1,ushort.MaxValue,new string('A',64));
    private sealed class Policy : ILocalPlayerMailPolicy
    {
        public LocalMailAttachmentRule Rule {get;set;}=LocalMailAttachmentRule.Free;
        public bool Timed {get;set;}
        public long GoldCarryLimit(byte level)=>10000000;
        public long ItemWeight(uint templateId)=>1;
        public LocalPlayerMailAttachmentPolicy? Attachment(uint id)=>id is 110 or 120?new(id,new string('A',64),Rule,Timed):null;
    }
    private sealed class Inner : ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)=>ValueTask.FromResult(new CommandEffect("Observed"));}
    private sealed class Initial(LocalAccountSnapshot account,LocalAssetsSnapshot assets,ICommandExecutor next) : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is Boot?ValueTask.FromResult(new CommandEffect("Boot",new LocalPlayerMailOutcome(LocalPlayerMailStatus.Sent,account,assets,Apply:true))):next.ExecuteAsync(command,context,token);
    }
    private sealed record Boot : SessionCommand;
    private static async Task<(SqliteStateStore Store,string Path,LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,Policy Policy)> New(string name,Guid? owner=null,bool native=false)
    {
        string root=Path.Combine(Program.Work,"player-mail-"+name+"-"+Guid.NewGuid().ToString("N"));
        string path=native?Path.Combine(root,"players.sqlite3"):root+".db";var policy=new Policy();
        var store=native?SqliteStateStore.OpenPlayers(path,root,policy):new SqliteStateStore(path,policy);
        await store.InitializeLocalEntryAsync(default);LocalAccountSnapshot account;
        using(var write=await store.PrepareLoginAsync(owner??Guid.NewGuid(),default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){write.Commit();account=write.Proposed;}
        for(int index=0;index<2;index++)
            using(var write=await store.PrepareCreateAsync(account,index==0?"MailSender":"MailReceiver",
                new(0,new(ImmutableDictionary<string,long>.Empty.Add("inventory_limit",10000)),new string('A',64)),1,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters[0]},false,default)){write.Commit();account=write.Proposed;}
        var assets=await store.ReadAssetsAsync(account,default);
        using(var write=await store.PrepareGameplayChangeAsync(account,assets,account.Selected! with {Level=5},
            LocalAssetsRules.PlanChange(account,assets,[],[new(Stack,10,new(0,0)),new(Weapon,1,new(77,45))],new(Gold:1000000)),default))
        {write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;}
        return(store,path,account,assets,policy);
    }
    private static LocalPlayerMailSendCommand Send(LocalAssetsSnapshot assets,uint count=4,uint gold=500,ushort sequence=1)
        =>new(sequence,"MailReceiver",gold,[new(0,121,Stack.TemplateId,count)],"A player mail");
    private static async Task<(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,LocalPlayerMailPlan Plan)> SendCommit(SqliteStateStore store,
        LocalAccountSnapshot account,LocalAssetsSnapshot assets,Policy policy,LocalPlayerMailSendCommand? request=null,long now=1770000000)
    {
        var plan=LocalPlayerMailRules.Plan(account,assets,request??Send(assets),policy,now,Guid.NewGuid());
        using var write=await store.PreparePlayerMailAsync(account,assets,plan,default);var proposed=write.ProposedAccount;var next=write.ProposedAssets;
        write.Commit();return(proposed,next,plan);
    }
    private static void Sql(string path,string text)
    {
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false,ForeignKeys=true}.ToString());db.Open();
        using var command=db.CreateCommand();command.CommandText=text;command.ExecuteNonQuery();
    }
    private static async Task<LocalAccountSnapshot> Select(SqliteStateStore store,LocalAccountSnapshot account,int index)
    {
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters[index]},false,default)){write.Commit();return write.Proposed;}
    }
    private static async Task Rules()
    {
        var f=await New("rules");var before=f.Assets;var account=f.Account;
        Check.Equal((ushort)0,before.BagExpansion);Check.Equal((ushort)152,LocalItemRules.BagLastSlot(Stack,before));
        Check.Equal(100u,LocalPlayerMailRules.Fee(0,0));Check.Equal(11000u,LocalPlayerMailRules.Fee(200000,1));
        Check.Equal(2000u,LocalPlayerMailRules.Fee(0,2));
        Check.Equal(20251231,LocalPlayerMailRules.DayId(new DateTimeOffset(2026,1,1,5,59,59,TimeSpan.FromHours(8)).ToUnixTimeSeconds()));
        Check.Equal(20260102,LocalPlayerMailRules.DayId(new DateTimeOffset(2026,1,2,6,0,0,TimeSpan.FromHours(8)).ToUnixTimeSeconds()));
        Check.Equal(f.Account.Characters[1].Id,LocalPlayerMailRules.Recipient(account,"mailreceiver",0).Id);
        Check.Equal(f.Account.Characters[1].Id,LocalPlayerMailRules.Recipient(account,"mailreceiver",249).Id);
        Check.Throws<LocalPlayerMailRejectedException>(()=>LocalPlayerMailRules.Recipient(account,"mailreceiver",250));
        Check.Throws<LocalPlayerMailRejectedException>(()=>LocalPlayerMailRules.Plan(account,before,Send(before) with {Region=255},f.Policy,1770000000,Guid.NewGuid()));
        Check.Throws<LocalPlayerMailRejectedException>(()=>LocalPlayerMailRules.Plan(account,before,Send(before) with {Region=7,SpecialRecipient=1},f.Policy,1770000000,Guid.NewGuid()));
        Check.Throws<LocalPlayerMailRejectedException>(()=>LocalPlayerMailRules.Recipient(account,"MailSender",0));
        Check.Throws<LocalPlayerMailRejectedException>(()=>LocalPlayerMailRules.Recipient(account,"missing",0));
        Check.Throws<LocalPlayerMailRejectedException>(()=>LocalPlayerMailRules.Plan(account,before,Send(before) with {Attachments=default},f.Policy,1770000000,Guid.NewGuid()));
        foreach(var input in new[]{new LocalPlayerMailAttachmentInput(2,121,110,1),new(0,122,110,1),new(0,121,999,1),new(0,121,110,0),new(0,121,110,11)})
            Check.Throws<LocalPlayerMailRejectedException>(()=>LocalPlayerMailRules.Plan(account,before,Send(before) with {Attachments=[input]},f.Policy,1770000000,Guid.NewGuid()));
        Check.Throws<LocalPlayerMailRejectedException>(()=>LocalPlayerMailRules.Plan(account,before,Send(before) with {Attachments=[new(0,121,110,1),new(0,121,110,1)]},f.Policy,1770000000,Guid.NewGuid()));
        Check.Throws<LocalPlayerMailRejectedException>(()=>LocalPlayerMailRules.Plan(account,before,Send(before) with {Gold=int.MaxValue},f.Policy,1770000000,Guid.NewGuid()));
        f.Policy.Rule=LocalMailAttachmentRule.Sealed;
        Check.Throws<LocalPlayerMailRejectedException>(()=>LocalPlayerMailRules.Plan(account,before,Send(before),f.Policy,1770000000,Guid.NewGuid()));
        f.Policy.Rule=LocalMailAttachmentRule.Free;f.Policy.Timed=true;
        Check.Throws<LocalPlayerMailRejectedException>(()=>LocalPlayerMailRules.Plan(account,before,Send(before),f.Policy,1770000000,Guid.NewGuid()));
        Check.Equal(10u,f.Assets.Items.Single().Count);Check.Equal(1000000L,f.Assets.Gold);
    }
    private static async Task SharedTransaction()
    {
        var f=await New("shared");var source=f.Assets.Items.Single();var weapon=f.Assets.Weapons.Single().Weapon.InstanceId;
        var result=await SendCommit(f.Store,f.Account,f.Assets,f.Policy,Send(f.Assets) with {Attachments=[new(0,121,110,4),new(0,9,120,1)]});
        var sender=result.Account.Selected!;var receiver=result.Account.Characters[1];var mail=receiver.Gameplay.Mailbox.Mails.Single();
        Check.Equal(f.Assets.Gold-500-2025,result.Assets.Gold);Check.Equal(6u,result.Assets.Items.Single().Count);
        Check.Equal(source.InstanceId,result.Assets.Items.Single().InstanceId);Check.Equal(weapon,mail.Attachments[1].Asset.InstanceId);
        Check.True(mail.Attachments[0].Asset.InstanceId!=Guid.Empty && mail.Attachments[0].Asset.InstanceId!=source.InstanceId);
        Check.Equal(f.Account.Selected!.Revision+1,sender.Revision);Check.Equal(f.Account.Characters[1].Revision+1,receiver.Revision);
        Check.Equal(500L,sender.Gameplay.MailSendQuota.SentGold);Check.Equal(f.Account.AssetRevision,result.Account.AssetRevision);
        var cold=new SqliteStateStore(f.Path,f.Policy);var loaded=await cold.ReadLocalEntryAsync(result.Account.OwnerGuid,result.Account.Epoch,default);
        Check.True(LocalAssetsRules.SameAccountFacts(result.Account with {LastSceneTransition=loaded.LastSceneTransition},loaded));
        var selected=await Select(cold,loaded,1);var inventory=await cold.ReadAssetsAsync(selected,default);
        var claimed=LocalMailboxRules.ClaimIntoInventory(selected,inventory,mail.Attachments.Select(a=>a.ClaimId).ToImmutableArray());
        using(var write=await cold.PrepareGameplayChangeAsync(selected,inventory,selected.Selected! with {Gameplay=selected.Selected.Gameplay with {Mailbox=claimed.Claim.Mailbox}},claimed.Assets,default))
        {write.Commit();Check.Equal(500L,write.ProposedAssets.Gold);Check.Equal(mail.Attachments[0].Asset.InstanceId,write.ProposedAssets.Items.Single().InstanceId);Check.Equal(weapon,write.ProposedAssets.Weapons.Single().Weapon.InstanceId);}
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>await f.Store.ReadAssetsAsync(f.Account,default));
    }
    private static async Task CrossAccount(bool native)
    {
        await using var session=new GameSession(8,new Dispatch());
        var f=await New("other-account",session.Id,native);
        LocalAccountSnapshot receiver;
        using(LocalAccountContext.Use("other_account"))
        {
            using(var w=await f.Store.PrepareLoginAsync(Guid.NewGuid(),default)){w.Commit();receiver=w.Proposed;}
            using(var w=await f.Store.PrepareSaveAsync(receiver,receiver with {Phase=LocalEntryPhase.CharacterList},false,default))
            {w.Commit();receiver=w.Proposed;}
            using(var w=await f.Store.PrepareCreateAsync(receiver,"OtherHero",
                new(0,new(ImmutableDictionary<string,long>.Empty.Add("inventory_limit",10000)),new string('A',64)),1,default))
            {w.Commit();receiver=w.Proposed;}
            receiver=await Select(f.Store,receiver,0);
        }
        Dispatch.Current=new Initial(f.Account,f.Assets,new LocalPlayerMailExecutor(f.Store,f.Policy,new Inner()));
        await session.SubmitAsync(new Boot());
        var lookup=(LocalPlayerMailOutcome)(await session.SubmitAsync(new LocalPlayerMailRecipientCommand(1,"otherhero",7))).Outcome!;
        Check.Equal(receiver.Selected!.Id,lookup.Recipient!.Id);
        var handler=LocalPlayerMailModule.Routes().Single(x=>x.Key.Opcode==136).Value;
        async Task<string> GiftQuery(string name,byte region)
        {
            var replies=new List<WirePacket>();
            var context=new RouteContext(session,(raw,_)=>
            {
                replies.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask);
            var body=new PacketWriter().Block(System.Text.Encoding.ASCII.GetBytes(name)).U8(region).Bytes();
            await handler.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,136,18,false,body,[]),context,default);
            var reply=replies.Single();
            Check.Equal((ushort)136,reply.Opcode);
            return Convert.ToHexString(reply.Body);
        }
        Check.Equal("01090000004F746865724865726F0100000001000000",await GiftQuery("otherhero",6));
        Check.Equal("000700",await GiftQuery("MailSender",0));
        Check.Equal("001500",await GiftQuery("NotFound",6));
        Check.Equal("001500",await GiftQuery("otherhero",7));
        var send=Send(f.Assets) with {Recipient="OtherHero",Region=7};
        Check.Equal(LocalPlayerMailError.RecipientMissing,((LocalPlayerMailOutcome)(await session.SubmitAsync(send with {Region=6})).Outcome!).Error);
        Check.Equal(LocalPlayerMailError.RecipientMissing,((LocalPlayerMailOutcome)(await session.SubmitAsync(send with {Recipient="MailReceiver"})).Outcome!).Error);
        await session.SubmitAsync(new LocalPlayerMailRecipientCommand(2,"Missing",7));
        Check.Equal(LocalPlayerMailError.RecipientMissing,((LocalPlayerMailOutcome)(await session.SubmitAsync(send)).Outcome!).Error);
        await session.SubmitAsync(new LocalPlayerMailRecipientCommand(3,"otherhero",7));
        f.Policy.Rule=LocalMailAttachmentRule.Account;
        Check.Equal(LocalPlayerMailError.AccountBound,((LocalPlayerMailOutcome)(await session.SubmitAsync(send)).Outcome!).Error);
        f.Policy.Rule=LocalMailAttachmentRule.Free;
        var plan=LocalPlayerMailRules.Plan(f.Account,f.Assets,send,f.Policy,1770000000,Guid.NewGuid(),lookup.Recipient);
        using(var rollback=await f.Store.PreparePlayerMailAsync(f.Account,f.Assets,plan,default)){}
        Check.Equal(0,(await f.Store.FindMailRecipientAsync("OtherHero",default))!.Gameplay.Mailbox.Mails.Length);
        var sent=(LocalPlayerMailOutcome)(await session.SubmitAsync(send)).Outcome!;
        Check.True(sent.Result==LocalPlayerMailStatus.Sent,sent.Reason??sent.Status);
        Check.Equal(f.Assets.Gold-1525,sent.Assets!.Gold);
        Check.Equal(6u,sent.Assets.Items.Single().Count);
        Check.Equal(2,sent.Account.Characters.Length);
        Check.Equal(LocalPlayerMailStatus.Replayed,((LocalPlayerMailOutcome)(await session.SubmitAsync(send)).Outcome!).Result);
        using var scope=LocalAccountContext.Use("other_account");
        var cold=native?SqliteStateStore.OpenPlayers(f.Path,Path.GetDirectoryName(f.Path)!,f.Policy):new SqliteStateStore(f.Path,f.Policy);
        await cold.InitializeLocalEntryAsync(default);
        Check.True((await cold.ReadOwnedItemTemplateIdsAsync(default)).Contains(Stack.TemplateId));
        using(var rollback=await cold.PrepareInboxAsync(receiver,default))Check.True(rollback is not null);
        LocalAssetsSnapshot bags;
        using(var w=(await cold.PrepareInboxAsync(receiver,default))!)
        {w.Commit();receiver=w.ProposedAccount;bags=w.ProposedAssets;}
        Check.True(await cold.PrepareInboxAsync(receiver,default) is null);
        var mail=receiver.Selected!.Gameplay.Mailbox.Mails.Single();
        Check.Equal(sent.MailId,mail.MailId);
        var attachment=mail.Attachments.Single();
        Check.True(attachment.Asset.InstanceId!=Guid.Empty&&attachment.Asset.InstanceId!=f.Assets.Items.Single().InstanceId);
        var claim=LocalMailboxRules.ClaimIntoInventory(receiver,bags,[attachment.ClaimId]);
        using(var w=await cold.PrepareGameplayChangeAsync(receiver,bags,receiver.Selected with
              {Gameplay=receiver.Selected.Gameplay with {Mailbox=claim.Claim.Mailbox}},claim.Assets,default))
        {w.Commit();Check.Equal(500L,w.ProposedAssets.Gold);Check.Equal(4u,w.ProposedAssets.Items.Single().Count);}
    }
    private static async Task Failures()
    {
        var f=await New("failure");var plan=LocalPlayerMailRules.Plan(f.Account,f.Assets,Send(f.Assets),f.Policy,1770000000,Guid.NewGuid());
        using(var abandoned=await f.Store.PreparePlayerMailAsync(f.Account,f.Assets,plan,default))Check.True(abandoned.ProposedAccount.Characters[1].Gameplay.ReservedAssets().Single().InstanceId!=Guid.Empty);
        Check.True(LocalItemRules.SameAssets(f.Assets,await f.Store.ReadAssetsAsync(f.Account,default)));
        Sql(f.Path,"CREATE TRIGGER reject_receiver BEFORE UPDATE OF gameplay_json ON local_entry_characters WHEN NEW.id<>1 BEGIN SELECT RAISE(ABORT,'mail recipient failure'); END");
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var write=await f.Store.PreparePlayerMailAsync(f.Account,f.Assets,plan,default);});
        Sql(f.Path,"DROP TRIGGER reject_receiver");
        var unchanged=await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal(0,unchanged.Characters[1].Gameplay.Mailbox.Mails.Length);Check.Equal(0L,unchanged.Selected!.Gameplay.MailSendQuota.SentGold);
        Check.True(LocalItemRules.SameAssets(f.Assets,await f.Store.ReadAssetsAsync(f.Account,default)));
        Sql(f.Path,"CREATE TRIGGER mutate_unrelated AFTER UPDATE OF gameplay_json ON local_entry_characters WHEN NEW.id<>1 BEGIN UPDATE local_entry_characters SET x=x+1 WHERE id=1; END");
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.Store.PreparePlayerMailAsync(f.Account,f.Assets,plan,default);});
        Sql(f.Path,"DROP TRIGGER mutate_unrelated");
        Check.Equal(f.Account.Selected!.X,(await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Selected!.X);
        using(var writer=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=f.Path,Pooling=false,ForeignKeys=true}.ToString()))
        {
            writer.Open();using var held=writer.BeginTransaction();
            Check.Equal(f.Account.Selected.Revision,(await f.Store.ReadPlayerMailContextAsync(f.Account,default)).Assets.Revision);
            await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var write=await f.Store.PreparePlayerMailAsync(f.Account,f.Assets,plan,default);});
            held.Rollback();
        }
        Check.True(LocalItemRules.SameAssets(f.Assets,await f.Store.ReadAssetsAsync(f.Account,default)));
        Sql(f.Path,"UPDATE local_entry_characters SET revision=revision+1 WHERE id=2");
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var write=await f.Store.PreparePlayerMailAsync(f.Account,f.Assets,plan,default);});
        Sql(f.Path,"UPDATE local_entry_characters SET revision=revision-1 WHERE id=2");
        var unrelated=plan with {Recipient=plan.Recipient with {Gameplay=plan.Recipient.Gameplay with {Initialized=true}}};
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.Store.PreparePlayerMailAsync(f.Account,f.Assets,unrelated,default);});
        using(var login=await f.Store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();}
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var write=await f.Store.PreparePlayerMailAsync(f.Account,f.Assets,plan,default);});
    }
    private static async Task Merging()
    {
        var f=await New("merge");var send=await SendCommit(f.Store,f.Account,f.Assets,f.Policy,Send(f.Assets,10,0));
        var account=await Select(f.Store,send.Account,1);var before=await f.Store.ReadAssetsAsync(account,default);
        using(var write=await f.Store.PrepareGameplayChangeAsync(account,before,account.Selected!,LocalAssetsRules.PlanGrant(account,before,new LocalAssetGrant(Stack,6,new(0,0))),default))
        {write.Commit();account=write.ProposedAccount;before=write.ProposedAssets;}
        var target=before.Items.Single();var source=account.Selected!.Gameplay.Mailbox.Mails.Single().Attachments.Single();
        var transfer=LocalMailboxRules.ClaimIntoInventory(account,before,[source.ClaimId]);
        Check.Equal(10u,transfer.Assets.Items.Single(a=>a.InstanceId==target.InstanceId).Count);
        Check.Equal(6u,transfer.Assets.Items.Single(a=>a.InstanceId==source.Asset.InstanceId).Count);
        Check.Equal(2,transfer.Claim.Mailbox.ClaimTransfers[source.ClaimId].Targets.Length);
        Sql(f.Path,"CREATE TRIGGER reject_claim BEFORE INSERT ON local_item_assets BEGIN SELECT RAISE(ABORT,'merge claim fault'); END");
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var write=await f.Store.PrepareGameplayChangeAsync(account,before,account.Selected with {Gameplay=account.Selected.Gameplay with {Mailbox=transfer.Claim.Mailbox}},transfer.Assets,default);});
        Sql(f.Path,"DROP TRIGGER reject_claim");
        Check.Equal(6u,(await f.Store.ReadAssetsAsync(account,default)).Items.Single().Count);
        using(var write=await f.Store.PrepareGameplayChangeAsync(account,before,account.Selected with {Gameplay=account.Selected.Gameplay with {Mailbox=transfer.Claim.Mailbox}},transfer.Assets,default))
        {write.Commit();account=write.ProposedAccount;before=write.ProposedAssets;}
        Check.Equal(16L,before.Items.Sum(a=>(long)a.Count));Check.Equal(1,account.Selected!.Gameplay.Mailbox.ClaimTransfers.Count);
        Check.Throws<InvalidDataException>(()=>LocalMailboxRules.ClaimIntoInventory(account,before,[source.ClaimId]));
        var forged=account.Selected with {Gameplay=account.Selected.Gameplay with {Mailbox=account.Selected.Gameplay.Mailbox with {ClaimTransfers=ImmutableDictionary<long,LocalMailTransferReceipt>.Empty}}};
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.Store.PrepareGameplayChangeAsync(account,before,forged,before,default);});
        var second=await New("merge-all");var delivered=await SendCommit(second.Store,second.Account,second.Assets,second.Policy,Send(second.Assets,4,0));
        var selected=await Select(second.Store,delivered.Account,1);var inventory=await second.Store.ReadAssetsAsync(selected,default);
        using(var write=await second.Store.PrepareGameplayChangeAsync(selected,inventory,selected.Selected!,LocalAssetsRules.PlanGrant(selected,inventory,new LocalAssetGrant(Stack,6,new(0,0))),default))
        {write.Commit();selected=write.ProposedAccount;inventory=write.ProposedAssets;}
        var escrow=selected.Selected!.Gameplay.Mailbox.Mails.Single().Attachments.Single();var merged=LocalMailboxRules.ClaimIntoInventory(selected,inventory,[escrow.ClaimId]);
        using(var write=await second.Store.PrepareGameplayChangeAsync(selected,inventory,selected.Selected with {Gameplay=selected.Selected.Gameplay with {Mailbox=merged.Claim.Mailbox}},merged.Assets,default))
        {write.Commit();selected=write.ProposedAccount;inventory=write.ProposedAssets;}
        Check.Equal(1,inventory.Items.Length);Check.Equal(10u,inventory.Items.Single().Count);
        Check.True(inventory.Items.Single().InstanceId!=escrow.Asset.InstanceId);
        var restored=await new SqliteStateStore(second.Path,second.Policy).ReadLocalEntryAsync(selected.OwnerGuid,selected.Epoch,default);
        Check.Equal(escrow.Asset.InstanceId,restored.Selected!.Gameplay.Mailbox.ClaimTransfers[escrow.ClaimId].Source.InstanceId);
        var resurrected=LocalItemRules.WithItems(inventory,inventory.Items.Append(escrow.Asset with {Slot=122,Count=1}));
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await second.Store.PrepareGameplayChangeAsync(selected,inventory,selected.Selected!,resurrected,default);});
        // A later claim in the same batch may merge into the first claim's newly retained source UID.
        var batch=await New("merge-batch");var draft=new LocalSystemMailDraft("System","","batch",0,
            [new(Stack,5,new(0,0)),new(Stack,5,new(0,0))]);
        var delivery=LocalMailboxRules.Deliver(batch.Account.Selected!.Id,batch.Account.Selected.Gameplay.Mailbox,"batch",draft,1);
        var batchCharacter=batch.Account.Selected with {Gameplay=batch.Account.Selected.Gameplay with {Mailbox=delivery.Next}};
        LocalAccountSnapshot batchAccount;LocalAssetsSnapshot batchAssets;
        using(var write=await batch.Store.PrepareGameplayChangeAsync(batch.Account,batch.Assets,batchCharacter,batch.Assets,default))
        {write.Commit();batchAccount=write.ProposedAccount;batchAssets=write.ProposedAssets;}
        var batchMail=batchAccount.Selected!.Gameplay.Mailbox.Mails.Single();var retainedUid=batchMail.Attachments[0].Asset.InstanceId;
        var consumedUid=batchMail.Attachments[1].Asset.InstanceId;
        var batchTransfer=LocalMailboxRules.ClaimIntoInventory(batchAccount,batchAssets,batchMail.Attachments.Select(a=>a.ClaimId).ToImmutableArray());
        Check.Equal(10u,batchTransfer.Assets.Items.Single(a=>a.InstanceId==retainedUid).Count);
        Check.Equal(retainedUid,batchTransfer.Claim.Mailbox.ClaimTransfers[batchMail.Attachments[1].ClaimId].Targets.Single().InstanceId);
        using(var write=await batch.Store.PrepareGameplayChangeAsync(batchAccount,batchAssets,
            batchAccount.Selected with {Gameplay=batchAccount.Selected.Gameplay with {Mailbox=batchTransfer.Claim.Mailbox}},batchTransfer.Assets,default))
        {write.Commit();batchAccount=write.ProposedAccount;batchAssets=write.ProposedAssets;}
        Check.Equal(20L,batchAssets.Items.Sum(a=>(long)a.Count));Check.True(batchAssets.Items.All(a=>a.InstanceId!=consumedUid));
        var batchCold=await new SqliteStateStore(batch.Path,batch.Policy).ReadLocalEntryAsync(batchAccount.OwnerGuid,batchAccount.Epoch,default);
        Check.Equal(2,batchCold.Selected!.Gameplay.Mailbox.ClaimTransfers.Count);
    }
    private static async Task MailboxHistory()
    {
        var f=await New("history");var delivery=LocalMailboxRules.Deliver(f.Account.Selected!.Id,f.Account.Selected.Gameplay.Mailbox,
            "history",new("System","title","body",123,[new(Stack,1,new(0,0))]),1);
        LocalAccountSnapshot account;LocalAssetsSnapshot assets;
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,
            f.Account.Selected with {Gameplay=f.Account.Selected.Gameplay with {Mailbox=delivery.Next}},f.Assets,default))
        {write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;}
        var claim=LocalMailboxRules.ClaimIntoInventory(account,assets,[account.Selected!.Gameplay.Mailbox.Mails.Single().Attachments.Single().ClaimId]);
        using(var write=await f.Store.PrepareGameplayChangeAsync(account,assets,
            account.Selected with {Gameplay=account.Selected.Gameplay with {Mailbox=claim.Claim.Mailbox}},claim.Assets,default))
        {write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;}
        Check.Equal(f.Assets.Gold+123,assets.Gold);
        var mailbox=LocalMailboxRules.Change(account.Selected!.Gameplay.Mailbox,[delivery.MailId],0);
        using(var write=await f.Store.PrepareGameplayChangeAsync(account,assets,
            account.Selected with {Gameplay=account.Selected.Gameplay with {Mailbox=mailbox}},assets,default))
        {write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;}
        var mail=mailbox.Mails.Single();
        var mutations=new[]
        {
            mailbox with {Mails=[]},
            mailbox with {Mails=[mail with {Body="forged"}]},
            mailbox with {Mails=[mail with {Gold=999}]},
            mailbox with {Mails=[mail with {Read=false}]},
            mailbox with {Mails=[mail with {Deleted=false}]},
            mailbox with {Mails=[mail with {GoldClaimed=false,Deleted=false}]},
            mailbox with {Mails=[mail with {Attachments=[mail.Attachments[0] with {Claimed=false}],Deleted=false}]},
            mailbox with {Mails=[mail with {Attachments=[mail.Attachments[0] with {Asset=mail.Attachments[0].Asset with {Count=2}}]}]},
            mailbox with {DeliveryReceipts=ImmutableDictionary<string,LocalMailDeliveryReceipt>.Empty},
            mailbox with {DeliveryReceipts=mailbox.DeliveryReceipts.SetItem("history",new("forged",delivery.MailId))}
        };
        foreach(var mutation in mutations)
            await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.Store.PrepareGameplayChangeAsync(account,assets,
                account.Selected! with {Gameplay=account.Selected!.Gameplay with {Mailbox=mutation}},assets,default);});
        var cold=new SqliteStateStore(f.Path,f.Policy);var loaded=await cold.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        Check.Equal(assets.Gold,(await cold.ReadAssetsAsync(loaded,default)).Gold);
        Check.True(LocalItemRules.SameProfile(account.Selected!.Gameplay,loaded.Selected!.Gameplay));
        var historical=loaded.Selected.Gameplay.Mailbox.Mails.Single();
        Check.True(historical.GoldClaimed && historical.Attachments.Single().Claimed && historical.Read && historical.Deleted);
    }
    private static async Task Executor()
    {
        LocalAccountSnapshot? account=null;LocalAssetsSnapshot? assets=null;ILocalPlayerMailStore? real=null;var policy=new Policy();
        await using var owner=new GameSession(8,new Dispatch());
        var f=await New("executor",owner.Id);account=f.Account;assets=f.Assets;real=f.Store;
        var executor=new Initial(account,assets,new LocalPlayerMailExecutor(real,policy,new Inner()));Dispatch.Current=executor;
        await owner.SubmitAsync(new Boot());var request=Send(assets,1,0);
        var first=(LocalPlayerMailOutcome)(await owner.SubmitAsync(request)).Outcome!;Check.Equal(LocalPlayerMailStatus.Sent,first.Result);
        var repeated=(LocalPlayerMailOutcome)(await owner.SubmitAsync(request)).Outcome!;Check.Equal(LocalPlayerMailStatus.Replayed,repeated.Result);Check.Equal(first.Assets!.Gold,repeated.Assets!.Gold);
        var another=(LocalPlayerMailOutcome)(await owner.SubmitAsync(request with {Seq=2})).Outcome!;Check.Equal(LocalPlayerMailStatus.Sent,another.Result);
        Check.Equal(2,another.Account.Characters[1].Gameplay.Mailbox.Mails.Length);
        var old=another.Account;var fault=new IOException("mail commit response was lost");
        Dispatch.Current=new LocalPlayerMailExecutor(new Unknown(f.Store,fault),policy,new Inner());
        Exception? observed=null;try{await owner.SubmitAsync(request with {Seq=3});}catch(Exception ex){observed=ex;}
        Check.True(ReferenceEquals(fault,observed));Check.True(!owner.Snapshot.Active);Check.True(ReferenceEquals(fault,owner.UncertainCommit!.Cause));
        Check.Equal(old.Selected!.Revision,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
        var recovered=await f.Store.ReadLocalEntryAsync(old.OwnerGuid,old.Epoch,default);Check.Equal(3,recovered.Characters[1].Gameplay.Mailbox.Mails.Length);
        await using var beforeOwner=new GameSession(8,new Dispatch());var notCommitted=await New("unknown-before",beforeOwner.Id);
        Dispatch.Current=new Initial(notCommitted.Account,notCommitted.Assets,new LocalPlayerMailExecutor(
            new Unknown(notCommitted.Store,fault,false),notCommitted.Policy,new Inner()));
        await beforeOwner.SubmitAsync(new Boot());observed=null;
        try{await beforeOwner.SubmitAsync(Send(notCommitted.Assets,1,0));}catch(Exception ex){observed=ex;}
        Check.True(ReferenceEquals(fault,observed));Check.True(!beforeOwner.Snapshot.Active);
        var uncommitted=await notCommitted.Store.ReadLocalEntryAsync(notCommitted.Account.OwnerGuid,notCommitted.Account.Epoch,default);
        Check.Equal(0,uncommitted.Characters[1].Gameplay.Mailbox.Mails.Length);
        Check.True(LocalItemRules.SameAssets(notCommitted.Assets,await notCommitted.Store.ReadAssetsAsync(uncommitted,default)));
    }
    private sealed class Dispatch : ICommandExecutor
    {
        public static ICommandExecutor? Current;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)=>Current!.ExecuteAsync(command,context,token);
    }
    private sealed class Unknown(ILocalPlayerMailStore inner,Exception fault,bool committed=true) : ILocalPlayerMailStore
    {
        public Task<LocalPlayerMailContext> ReadPlayerMailContextAsync(LocalAccountSnapshot expected,CancellationToken token)=>inner.ReadPlayerMailContextAsync(expected,token);
        public async ValueTask<IPreparedLocalAssetsWrite> PreparePlayerMailAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalPlayerMailPlan plan,CancellationToken token)
            =>new UnknownWrite(await inner.PreparePlayerMailAsync(expected,before,plan,token),fault,committed);
    }
    private sealed class UnknownWrite(IPreparedLocalAssetsWrite inner,Exception fault,bool committed) : IPreparedLocalAssetsWrite
    {
        public LocalAccountSnapshot ProposedAccount=>inner.ProposedAccount;public LocalAssetsSnapshot ProposedAssets=>inner.ProposedAssets;
        public void Commit(){if(committed)inner.Commit();else inner.Dispose();throw fault;}public void Dispose()=>inner.Dispose();
    }
    private static async Task Migration()
    {
        string path=Path.Combine(Program.Work,"player-mail-v6-"+Guid.NewGuid().ToString("N")+".db");
        var store=new SqliteStateStore(path);await store.InitializeAsync(default);
        // Build exactly the published v6 chain, independent of later tables.
        using(var fixture=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString()))
        {
            fixture.Open();using var transaction=fixture.BeginTransaction();
            foreach(var step in SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).Where(step=>step.Version<=6))
                await step.Apply(fixture,transaction,default);
            using var marker=fixture.CreateCommand();marker.Transaction=transaction;
            marker.CommandText="INSERT INTO next_schema_modules(module,version) VALUES('local-entry',6)";
            marker.ExecuteNonQuery();transaction.Commit();
        }
        await store.InitializeLocalEntryAsync(default);await store.InitializeLocalEntryAsync(default);
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString());db.Open();using var read=db.CreateCommand();
        read.CommandText="SELECT version FROM next_schema_modules WHERE module='local-entry'";Check.Equal((long)SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).Count,Convert.ToInt64(read.ExecuteScalar()));
        read.CommandText="SELECT COUNT(*) FROM pragma_table_info('local_entry_characters') WHERE name='bag_expansion' AND dflt_value='24'";Check.Equal(1L,Convert.ToInt64(read.ExecuteScalar()));
    }
    private static Task Resources()
    {
        string gold="[gold limit from level]\n"+string.Join("\n",Enumerable.Range(0,101).Select(level=>$"{level} {level*1000}"))+"\n[/gold limit from level]";
        Check.Equal(5000L,LocalPlayerMailPolicy.ParseGold(gold)[5]);Check.Equal(12L,LocalPlayerMailPolicy.ParseWeight("[weight]\n12\n[attach type]\n`[free]`"));
        Check.Throws<InvalidDataException>(()=>LocalPlayerMailPolicy.ParseGold(gold.Replace("5 5000","4 5000",StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>LocalPlayerMailPolicy.ParseWeight("[weight]\n-1"));
        Check.Equal(0L,LocalPlayerMailPolicy.ParseWeight("[weight]\n0.1\n"));
        Check.Equal(0L,LocalPlayerMailPolicy.ParseWeight("[weight]\n1\n[weight]\n0\n"));
        Check.Equal(12L,LocalPlayerMailPolicy.ParseWeight("[weight]\n12\n[explain]\n`Text\n[weight]\n0\n`\n"));
        foreach(string invalid in new[]{"-1","2147483648","1 2",""})
            Check.Throws<InvalidDataException>(()=>LocalPlayerMailPolicy.ParseWeight("[weight]\n"+invalid+"\n[weight]\n0\n"));
        string ordinary="[weight]\n12\n[attach type]\n`[free]`\n",unsupported="[weight]\n15\n[attach type]\n`[free]`\n[creature]\n1\n";
        string hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(ordinary)));
        var texts=new Dictionary<string,string>{{"etc/goldlimitbylevel.etc",gold},{"stackable/ordinary.stk",ordinary},{"stackable/unsupported.stk",unsupported}};
        var indices=new Dictionary<string,IReadOnlyDictionary<long,string>>{{"equipment",ImmutableDictionary<long,string>.Empty},{"stackable",new Dictionary<long,string>{{110,"stackable/ordinary.stk"},{111,"stackable/unsupported.stk"}}}};
        var policy=LocalPlayerMailPolicy.Parse(texts,indices,new Templates(Stack with {ResourceHash=hash}));policy.Prepare([110,111]);
        Check.Equal(12L,policy.ItemWeight(110));Check.Equal(15L,policy.ItemWeight(111));Check.Equal(LocalMailAttachmentRule.Free,policy.Attachment(110)!.Rule);
        Check.True(policy.Attachment(111) is null);Check.Throws<InvalidDataException>(()=>policy.ItemWeight(999));
        // A post-startup gift reward can be weighed from its single frozen row.
        var lazy=LocalPlayerMailPolicy.Parse(texts,indices,new Templates(Stack with {ResourceHash=hash}));
        Check.Equal(12L,lazy.ItemWeight(110));Check.Equal(15L,lazy.ItemWeight(111));Check.True(lazy.Attachment(110) is null);
        lazy.Prepare([]);
        Check.Equal(LocalMailAttachmentRule.Free,lazy.Attachment(110)!.Rule);
        Check.True(lazy.Attachment(111) is null&&lazy.Attachment(999) is null);
        var mismatched=LocalPlayerMailPolicy.Parse(texts,indices,new Templates(Stack));mismatched.Prepare([]);
        Check.True(mismatched.Attachment(110) is null&&mismatched.Mismatched.Contains(110));
        foreach(var (tail,rule) in new[]{("[trade limit max]\n1\n",LocalMailAttachmentRule.TradeLimit),
            ("[trade limit]\n1 `[account]`\n",LocalMailAttachmentRule.TradeLimit),
            ("[explain]\n`Localized prose\n[trade limit max]\n1\n`\n",LocalMailAttachmentRule.Free)})
        {
            string definition=ordinary+tail;texts["stackable/ordinary.stk"]=definition;
            string fullHash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(definition)));
            var limited=LocalPlayerMailPolicy.Parse(texts,indices,new Templates(Stack with {ResourceHash=fullHash}));limited.Prepare([]);
            Check.Equal(rule,limited.Attachment(110)!.Rule);Check.Equal(fullHash,limited.Attachment(110)!.ResourceHash);
        }
        // Full acquisition catalogs exceed the original 8192 entries. Keep the larger bound enforced.
        texts["stackable/ordinary.stk"]=ordinary;
        indices["stackable"]=Enumerable.Range(1,262145).ToDictionary(id=>(long)id,_=>"stackable/ordinary.stk");
        var expanded=LocalPlayerMailPolicy.Parse(texts,indices,new Templates(Stack with {ResourceHash=hash}));
        Check.Equal(8193,expanded.Prepare(Enumerable.Range(1,8193).Select(id=>(uint)id)));
        Check.Equal(262144,expanded.Prepare(Enumerable.Range(8194,262144-8193).Select(id=>(uint)id)));
        Check.Equal(262144,expanded.Prepare([110,262144]));
        Check.Equal(12L,expanded.ItemWeight(262144));Check.True(expanded.Attachment(262144) is null);
        Check.Equal(LocalMailAttachmentRule.Free,expanded.Attachment(110)!.Rule);
        // 目录外按需读取不受数量限制，否则表满后新物品的邮件都领不了。
        Check.Equal(12L,expanded.ItemWeight(262145));Check.Throws<InvalidDataException>(()=>expanded.ItemWeight(262146));
        Check.Equal(262145,expanded.Prepare([]));
        return Task.CompletedTask;
    }
    private sealed class Templates(LocalItemTemplate template) : ILocalItemTemplates
    {public LocalItemTemplate? Get(uint id)=>id==template.TemplateId?template:null;}
}

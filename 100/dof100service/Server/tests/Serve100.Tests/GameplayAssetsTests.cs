using System.Buffers.Binary;
using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

// Test databases only. The archived selector case also reads the configured PVF.
internal static partial class GameplayAssetsTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Gameplay complete profile and asset equality preserves rejection semantics without mutable JSON trees",CompleteEquality);
        yield return("Gameplay item JSON rereads equal-length edits and rejects stale inventory before consumption",ItemJsonReader);
        yield return("Gameplay unknown root JSON survives bag cargo save rollback and cold reconnect",GameplayUnknownRoot);
        yield return("Gameplay unknown root JSON never restores removed known dictionary entries or omitted nullable state",GameplayKnownReplacement);
        yield return("Gameplay JSON memo rechecks durable text after rollback same-length edits and oversized opaque roots",GameplayJsonMemoProof);
        yield return("Gameplay receipt pending batch validates every source and audit",PendingReceiptBatch);
        yield return("Gameplay receipt JSON rows preserve legacy Unicode rollback and rejects changed durable content",ReceiptJsonIntegrity);
        yield return("Gameplay receipt JSON appends only new rows above 32 MiB",ReceiptJsonBudget);
        yield return("Gameplay long dungeon history stays compressed in memory and is saved without reparsing",LongHistory);
        yield return("Valley view keeps the weekly roster, unpaid mail and empty characters",ValleyRoster);
        yield return("Gameplay receipt JSON independent appends preserve durable history and detect same-length edits",ReceiptJsonAppendBoundaries);
        yield return("Gameplay receipt schema32 preserves byte-exact history IDs leases balances and restart",ReceiptMigration);
        yield return("Gameplay receipt schema32 SQL failure cancellation and unknown legacy observer preserve schema31",ReceiptMigrationRollback);
        yield return("Gameplay assets atomic profile wallet reward UID and exact permanent receipt restart",GrantAndReceipt);
        yield return("Gameplay receipt and wallet keep inventory identity and reject invalid weapons and balances",ReceiptOnlyInventory);
        yield return("Gameplay assets SQL fault disposal and zero-change read preserve every fact",RollbackAndNoChange);
        yield return("Gameplay daily inventory expiry is atomic audited and stable across restart",DailyExpiry);
        yield return("Gameplay bag expiry retires locked sorted missing and changed templates at their saved deadline",BagExpiry);
        yield return("Gameplay archived exchange selector survives expiry and grants each choice from current PVF",ArchivedSelector);
        yield return("Gameplay account cargo has one account owner across two characters and rejects stale owner",SharedCargo);
        yield return("Gameplay mailbox allocates attachment identity once and claims that exact instance",MailboxIdentity);
        yield return("Gameplay unknown stored asset fields survive moves and new opaque creation is rejected",OpaqueAndSplit);
        yield return("Gameplay cargo native source-slot hint merges compatible stacks and preserves exact quantities",CargoHint);
        yield return("Gameplay cargo explicit empty drag merges across all three containers with bounded spill and no same-container collapse",CargoDragRules);
        yield return("Gameplay cargo explicit empty drag SQL partial identity rollback and restart",CargoDragPersistence);
        yield return("Gameplay cargo occupied native drag selects compatible or free slot without swapping",CargoOccupiedDrag);
        yield return("Gameplay complete inventory119 projects wallet stack equipment and saved known attributes",Wire);
    }
    private static LocalItemTemplate Stack=>new(110,LocalItemKind.Stackable,57,104,ushort.MaxValue,100,0,1,1,new string('A',64));
    private static LocalItemTemplate Weapon=>new(120,LocalItemKind.Weapon,9,64,12,1,45,1,1,new string('A',64)){WeaponQualification=LocalWeaponQualification.None};
    private static void Assert(bool condition,string reason){if(!condition)throw new InvalidDataException(reason);}
    private static async Task Throws<T>(Func<Task> run) where T:Exception
    {try{await run();}catch(T){return;}throw new InvalidDataException("Expected "+typeof(T).Name);}
    private static SqliteConnection Open(string path)
    {var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false,ForeignKeys=true}.ToString());db.Open();return db;}
    private static async Task<(SqliteStateStore Store,string Path,LocalAccountSnapshot Account)> New(string name,int count=1)
    {
        string path=Path.Combine(Program.Work,"gameplay-assets-"+name+"-"+Guid.NewGuid().ToString("N")+".db");
        var store=new SqliteStateStore(path);await store.InitializeLocalEntryAsync(default);
        LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        using(var list=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){list.Commit();account=list.Proposed;}
        for(int i=0;i<count;i++)
            using(var create=await store.PrepareCreateAsync(account,"Asset"+(char)('A'+i),new(0,new(ImmutableDictionary<string,long>.Empty),new string('A',64)),1,default))
            {create.Commit();account=create.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters[0]},false,default))
        {select.Commit();account=select.Proposed;}
        return(store,path,account);
    }
    private static async Task<(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets)> Write(SqliteStateStore store,
        LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAssetsSnapshot next,LocalGameplayProfile? profile=null)
    {
        using var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected! with {Gameplay=profile??account.Selected.Gameplay},next,default);
        var proposed=write.ProposedAccount;var assets=write.ProposedAssets;write.Commit();return(proposed,assets);
    }
    private static async Task GrantAndReceipt()
    {
        var (store,_,account)=await New("reward");var before=await store.ReadAssetsAsync(account,default);
        var receipt=new LocalRewardReceipt("quest:7:completion","{\"quest\":7,\"choice\":0}","{\"gold\":100,\"template\":110,\"count\":12}");
        var next=LocalAssetsRules.PlanChange(account,before,[],[new(Stack,12,new(0,0)),new(Weapon,1,new(78,45))],new(100,1,3),receipt);
        Assert(LocalItemRules.All(next).All(x=>x.InstanceId==Guid.Empty),"Planner allocated durable identities");
        var profile=account.Selected!.Gameplay with {Initialized=true,Progression=account.Selected.Gameplay.Progression with {Hp=90,Mp=40}};
        var result=await Write(store,account,before,next,profile);account=result.Account;
        var restored=await store.ReadAssetsAsync(account,default);
        Assert(LocalItemRules.SameAssets(result.Assets,restored)&&LocalItemRules.All(restored).All(x=>x.InstanceId!=Guid.Empty),"Committed reward did not restore exactly");
        var saved=restored.Receipts[receipt.Key];Assert(saved.Input==receipt.Input&&saved.Result==receipt.Result&&saved.Revision==1&&saved.Grants.Length==2,"Complete receipt missing materialized results");
        Assert(saved.Grants.All(g=>LocalItemRules.All(restored).Any(x=>x.InstanceId==g.InstanceId&&x.Template.TemplateId==g.TemplateId)),"Receipt uses a temporary identity");
        var replay=LocalAssetsRules.PlanChange(account,restored,[],[new(Stack,12,new(0,0))],new(100),receipt);
        Assert(ReferenceEquals(replay,restored),"Permanent receipt replay grants twice");
        await Throws<InvalidDataException>(()=>Task.Run(()=>LocalAssetsRules.PlanChange(account,restored,[],[],new(),receipt with {Result="different"})));
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters[0]},false,default)){select.Commit();account=select.Proposed;}
        Assert(account.Selected!.Gameplay.Progression.Hp==90&&LocalItemRules.SameAssets(restored,await store.ReadAssetsAsync(account,default)),"Replacement owner did not restore the aggregate");
    }
    private static async Task ReceiptOnlyInventory()
    {
        var (store,_,account)=await New("receipt-inventory");var empty=await store.ReadAssetsAsync(account,default);
        var first=await Write(store,account,empty,LocalAssetsRules.PlanGrant(account,empty,new(Stack,2,new(0,0)),new(Weapon,1,new(78,45))));
        account=first.Account;var before=first.Assets;var row=before.Items.Single();
        var moved=before with {LastMove=new(Move(row,0,58),new(row.Location,row.Slot,1,0,58),before.Revision)};
        var receipt=new LocalRewardReceipt("reward:inventory","source","result");
        var planned=LocalAssetsRules.PlanChange(account,moved,[],[],new(17),receipt);
        Check.True(planned.LastMove is null&&planned.Items==before.Items&&planned.Weapons==before.Weapons);
        var saved=await Write(store,account,before,planned);
        Check.True(saved.Assets.Items==before.Items&&saved.Assets.Weapons==before.Weapons);
        var durable=await store.ReadAssetsAsync(saved.Account,default);
        Check.Equal(17L,durable.Gold);Check.Equal(before.Revision+1,durable.Receipts[receipt.Key].Revision);
        Check.True(durable.Receipts[receipt.Key].Grants.IsEmpty&&LocalItemRules.SameAssets(saved.Assets,durable));
        var invalid=durable with {Weapons=[durable.Weapons.Single() with {FrozenTemplate=Weapon with {TemplateId=121}}]};
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.PlanChange(saved.Account,invalid,[],[],new()));
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.PlanChange(saved.Account,durable,[],[],new(-18)));
    }
    private static async Task RollbackAndNoChange()
    {
        var (store,path,account)=await New("rollback");var before=await store.ReadAssetsAsync(account,default);
        var next=LocalAssetsRules.PlanChange(account,before,[],[new(Stack,8,new(0,0))],new(50),new("reward:a","source:a","frozen:a"));
        using(var abandoned=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,default))
            Assert(abandoned.ProposedAssets.Items.Single().InstanceId!=Guid.Empty,"Prepare omitted actual identity");
        Assert(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)),"Dispose leaked a partial grant");
        using(var db=Open(path))using(var command=db.CreateCommand())
        {command.CommandText="CREATE TRIGGER reject_item BEFORE INSERT ON local_item_assets BEGIN SELECT RAISE(ABORT,'asset fault'); END";command.ExecuteNonQuery();}
        await Throws<LocalEntryPersistenceException>(async()=>{using var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,default);});
        Assert(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)),"SQL failure changed receipt or wallet");
        Assert((await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default)).Selected!.Revision==0,"SQL failure changed profile revision");
        using var writer=Open(path);using var held=writer.BeginTransaction();
        using(var unchanged=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,before,default))
        {Assert(unchanged.ProposedAssets.Revision==before.Revision,"No-change increased revision");unchanged.Commit();}
        held.Rollback();
    }
    private static LocalAssetMove Move(LocalItemAsset source,byte list,ushort slot,uint count=0,uint destination=0,uint destinationCount=0)
        =>new(1,source.Location,source.Slot,source.Template.TemplateId,count,list,slot,destination,destinationCount,uint.MaxValue,0,0);
    private static async Task SharedCargo()
    {
        var (store,path,account)=await New("cargo",2);
        using(var db=Open(path))using(var command=db.CreateCommand())
        {command.CommandText="UPDATE local_entry_accounts SET cargo_capacity=2";command.ExecuteNonQuery();}
        var before=await store.ReadAssetsAsync(account,default);
        var first=await Write(store,account,before,LocalAssetsRules.PlanGrant(account,before,new LocalAssetGrant(Stack,9,new(0,0))));
        account=first.Account;before=first.Assets;var source=before.Items.Single();
        var planned=LocalAssetsRules.Plan(account,before,Move(source,12,0)).Next;
        using(var move=await store.PrepareAssetsAsync(account,before,planned,default)){move.Commit();account=move.ProposedAccount;before=move.ProposedAssets;}
        Assert(account.AssetRevision==1&&before.Items.Single().InstanceId==source.InstanceId,"Shared cargo failed account CAS or identity preservation");
        using(var db=Open(path))using(var command=db.CreateCommand())
        {command.CommandText="SELECT COUNT(*) FROM local_item_assets WHERE account='local' AND character_id IS NULL AND location=12";Assert(Convert.ToInt32(command.ExecuteScalar())==1,"Account cargo is owned by a character");}
        var stale=account;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters[1]},false,default)){select.Commit();account=select.Proposed;}
        var second=await store.ReadAssetsAsync(account,default);Assert(second.Items.Single().InstanceId==source.InstanceId,"Second character did not see the shared identity");
        await Throws<LocalEntryLeaseException>(async()=>await store.ReadAssetsAsync(stale,default));
        using(var move=await store.PrepareAssetsAsync(account,second,LocalAssetsRules.Plan(account,second,Move(second.Items.Single(),0,57)).Next,default))
        {move.Commit();Assert(move.ProposedAssets.Items.Single().InstanceId==source.InstanceId,"Cargo withdrawal replaced the instance");}
        using(var db=Open(path))using(var command=db.CreateCommand())
        {command.CommandText="SELECT character_id FROM local_item_assets WHERE location=0";Assert(Convert.ToInt32(command.ExecuteScalar())==account.Selected!.Id,"Withdrawal did not transfer owner to selected character");}
    }
    private static async Task MailboxIdentity()
    {
        var (store,_,account)=await New("mail");var before=await store.ReadAssetsAsync(account,default);
        var delivery=LocalMailboxRules.Deliver(account.Selected!.Id,LocalMailboxState.Empty,"system:7",new("SYSTEM","Reward","Body",8,[new(Weapon,1,new(73,45),ImmutableArray.CreateRange(new byte[119]),[])]),10);
        var profile=account.Selected.Gameplay with {Mailbox=delivery.Next};
        var sent=await Write(store,account,before,before,profile);account=sent.Account;before=sent.Assets;
        var attachment=account.Selected!.Gameplay.ReservedAssets().Single();Assert(attachment.InstanceId!=Guid.Empty,"Delivery did not allocate a reserved identity");
        var mailbox=account.Selected.Gameplay.Mailbox;
        var claim=LocalMailboxRules.Claim(mailbox,[mailbox.Mails.Single().Attachments.Single().ClaimId]);
        var next=LocalAssetsRules.PlanChange(account,before,[],claim.Grants,new(claim.Gold),new("mail:claim:7","claim:7","frozen:claim:7"));
        var claimed=await Write(store,account,before,next,account.Selected.Gameplay with {Mailbox=claim.Mailbox});
        Assert(claimed.Assets.Weapons.Single().Weapon.InstanceId==attachment.InstanceId&&claimed.Assets.Gold==8
            &&claimed.Account.Selected!.Gameplay.ReservedAssets().IsEmpty,"Claim changed identity or separated wallet from mail state");
        var restored=await store.ReadLocalEntryAsync(claimed.Account.OwnerGuid,claimed.Account.Epoch,default);
        Assert(restored.Selected!.Gameplay.Mailbox.Mails.Single().FullyClaimed,"Mailbox claimed state did not persist");
    }
    private static async Task OpaqueAndSplit()
    {
        var (store,path,account)=await New("opaque");var before=await store.ReadAssetsAsync(account,default);
        var created=await Write(store,account,before,LocalAssetsRules.PlanGrant(account,before,new LocalAssetGrant(Stack,10,new(0,0))));account=created.Account;
        using(var db=Open(path))using(var command=db.CreateCommand())
        {var raw=new byte[119];raw[50]=0xB7;command.CommandText="UPDATE local_item_assets SET raw119=$raw,detail=X'ABCDEF'";command.Parameters.AddWithValue("$raw",raw);command.ExecuteNonQuery();}
        before=await store.ReadAssetsAsync(account,default);var source=before.Items.Single();
        var forged=LocalItemRules.WithItems(before,LocalItemRules.All(before).Append(source with {InstanceId=Guid.Empty,Slot=58,Count=1}));
        await Throws<InvalidDataException>(async()=>{using var rejected=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,forged,default);});
        var split=LocalAssetsRules.Plan(account,before,Move(source,0,58,4)).Next;
        using(var move=await store.PrepareAssetsAsync(account,before,split,default))
        {move.Commit();Assert(move.ProposedAssets.Items.Sum(x=>(long)x.Count)==10&&move.ProposedAssets.Items.All(x=>x.Raw119[50]==0xB7&&x.Detail.SequenceEqual(new byte[]{0xAB,0xCD,0xEF})),"Stack split discarded opaque source bytes");}
        await Throws<InvalidDataException>(()=>Task.Run(()=>LocalAssetsRules.PlanGrant(account,before,new LocalAssetGrant(Stack,1,new(0,0),source.Raw119,source.Detail))));
    }
    private static Task Wire()
    {
        var raw=new byte[119];raw[50]=0xA7;
        byte[] body=LocalAssetsPackets.OrdinaryBag(700,2,[new(9,120,78,40,raw,true,7,3,2,31,1),new(57,110,12,0,new byte[119])]);
        Assert(body.Length==5+4*119&&BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(3))==4,"Mixed inventory omitted wallet or item row");
        Assert(BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(11))==700&&BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(130))==2,"Wallet row fields shifted");
        var equipment=body.AsSpan(5+2*119,119);Assert(equipment[10]==7&&equipment[13]==1&&equipment[19]==2&&equipment[0x57]==3
            &&equipment[50]==0xA7&&raw[10]==0,"Saved known attributes or opaque bytes projection changed");
        Assert(BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(5+3*119+6))==12,"Stack projected quality instead of quantity");
        Assert(LocalAssetsPackets.Cargo(2,152,[]).SequenceEqual(new byte[]{2,152,0,0,0,0})
            &&LocalAssetsPackets.Cargo(12,2,[]).SequenceEqual(new byte[]{12,2,0,0,0,0,0,0,0}),"Independent cargo header/trailer grammar shifted");
        Assert(BinaryPrimitives.ReadUInt32LittleEndian(LocalAssetsPackets.OrdinaryBag(uint.MaxValue,0,[]).AsSpan(11))==int.MaxValue,
            "Native signed gold checkout received a negative wallet view");
        return Task.CompletedTask;
    }
}

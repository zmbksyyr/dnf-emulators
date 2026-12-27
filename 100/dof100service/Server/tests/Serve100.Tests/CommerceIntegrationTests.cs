using System.Buffers.Binary;
using System.Collections.Immutable;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Diagnostics;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private static readonly string Hash=new('A',64);
    internal sealed class Items : ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>id switch {10=>new(10,LocalItemKind.Stackable,65,120,ushort.MaxValue,5,0,1,ushort.MaxValue,Hash),
            3166=>LocalPvfItemTemplates.Parse(id,false,DisassemblyMaterialTests.Definition,Hash),
            490708126 or 490708133 or 490708134=>LocalPvfItemTemplates.Parse(id,false,CashDisguiseResourceTests.Definitions()[id],Hash),
            490704427=>LocalPvfItemTemplates.Parse(id,false,CashMaterialResourceTests.Definition,Hash),
            20=>new(20,LocalItemKind.Weapon,9,64,12,1,45,1,ushort.MaxValue,Hash),
            490709749=>CommerceTests.FixtureCatalog(cashServices:true).ResolvePackage(490709749).Template,
            490709585=>CommerceTests.FixtureCatalog(cashServices:true,saintPackage:true).ResolvePackage(490709585).Template,
            490709586 or >=490709620 and <=490709628=>LocalPvfItemTemplates.Parse(id,false,CommerceTests.SaintPackageRewardDefinition(id),Hash),
            490709750 or 490709751 or 490709752=>LocalPvfItemTemplates.Parse(id,false,CommerceTests.CashPackageRewardDefinition(id),Hash),_=>null};
    }
    internal sealed class Characters : ILocalCharacterTemplates
    {
        public LocalCharacterTemplate? Get(byte job)=>job==0?new(0,new(new[]{"hp_max","mp_max","strength","vitality","intelligence","spirit","fire_resistance","water_resistance","dark_resistance","light_resistance","inventory_limit","hp_regen_speed","mp_regen_speed","move_speed","attack_speed","cast_speed","hit_recovery","jump_power","weight"}
            .ToImmutableDictionary(k=>k,k=>k=="hp_max"?100L:k=="mp_max"?80L:1L)),Hash):null;
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Shared cube warehouse sale captured slot368 TCP partial batch rollback replay and cold restore",SharedCubeSaleTcp);
        yield return("Inventory sort real TCP atomic rollback compact projection repeat rejection and reconnect",InventorySortTcp);
        yield return("Inventory sort orders real TCP exact categories rollback replay metadata refusal stale owner and reconnect",InventorySortOrdersTcp);
        yield return("Personal cargo native slot2 hint and sort20 TCP rollback scoped ACK no-op and cold restore",PersonalCargoSortTcp);
        foreach(var test in MagicSealCases())yield return test;
        foreach(var test in GoldExpansionCases())yield return test;
        yield return("Commerce real file SQLite gold/CERA grant rollback and bounded immediate replay",Storage);
        yield return("Mail real SQLite delivery/claim UID gold receipt rollback deletion and restart",Mail);
        yield return("Commerce real TCP17B NPC purchase171B ACK wallet full bag and reconnect",Tcp);
        yield return("Town commerce real TCP regional buy single batch sale wrong shop replay and reconnect",TownShopTcp);
        yield return("Commerce blue pins real TCP C22 replays only surviving material locks after N13",SaleBluePinsTcp);
        yield return("Mail real TCP open153 summary claim95 state134 and committed wallet inventory",MailTcp);
        yield return("Mailbox scope real TCP 97 letters ascending newest claim delta ACK N98 delete and retry",MailScopeTcp);
        yield return("Player mail real TCP94/315/324 cross-character debit escrow reconnect and full64bit claim",PlayerMailTcp);
        yield return("Quests real TCP town and completion clearflags retain marker16 and independent native plaintext",QuestProjectionTcp);
        yield return("Mail pure capacity identity content conflicts and forbidden asset deletion",Rules);
        yield return("Commerce ordinary equipment disassembly preserves full batch on reward SQL failure",()=>Disassembly());
        yield return("Commerce reinforced sealed equipment disassembly retains atomic rewards and exact replay",()=>Disassembly(2));
        yield return("Commerce amplified +12 equipment disassembly retains atomic rewards and exact replay",()=>Disassembly(12));
        foreach(var test in ShortcutCases())yield return test;
        foreach(var test in CashCartCases())yield return test;
        foreach(var test in AvatarBoxCases())yield return test;
        foreach(var test in CashAvatarCases())yield return test;
        foreach(var test in CashProductCases())yield return test;
        foreach(var test in CashPackageUseCases())yield return test;
        foreach(var test in GiftBoxCases())yield return test;
    }
    private static SqliteConnection Open(string database)
    {
        string path=Path.GetFullPath(database);if(OperatingSystem.IsWindows() && !path.StartsWith(@"\\?\",StringComparison.Ordinal))path=path.StartsWith(@"\\",StringComparison.Ordinal)?@"\\?\UNC\"+path[2..]:@"\\?\"+path;
        var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,ForeignKeys=true,Pooling=false}.ToString());db.Open();return db;
    }
    private static void Sql(string database,string sql){using var db=Open(database);using var c=db.CreateCommand();c.CommandText=sql;c.ExecuteNonQuery();}
    internal static async Task Seed(string database)
    {
        var store=new SqliteStateStore(database);await store.InitializeLocalEntryAsync(default);LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        using(var list=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){list.Commit();account=list.Proposed;}
        using(var create=await store.PrepareCreateAsync(account,"COMMERCE",new Characters().Get(0)!,1,default)){create.Commit();account=create.Proposed;}
        var selected=account.Characters.Single();
        using(var select=await store.PrepareSaveAsync(account,account with {Selected=selected,Characters=[selected],Phase=LocalEntryPhase.TownReady},false,default)){select.Commit();account=select.Proposed;}
        // Commerce scenarios seed their own wallet, independently of new-character gifts.
        var before=await store.ReadAssetsAsync(account,default);var next=LocalAssetMutations.PlanChange(account,before,[],[],new(Gold:500,Coin:-before.Coin,Cera:50));
        using(var change=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,default)){change.Commit();account=change.ProposedAccount;}
        using(var exit=await store.PrepareSaveAsync(account,account with {Selected=null,OwnerGuid=Guid.Empty,Phase=LocalEntryPhase.Exited},true,default))exit.Commit();
        // Offline synthetic fixture placement; no running owner or player database is modified.
        Sql(database,"UPDATE local_entry_characters SET town=38,area=0,revision=revision+1");
    }
    private static GameSession Owner(SqliteStateStore store,bool equipment=false)=>new(8,new LocalCommerceExecutor(store,CommerceTests.FixtureCatalog(equipment:equipment),new Items(),new LocalEntryExecutor(store,new Characters())));
    private static async Task Enter(GameSession owner)
    {await owner.SubmitAsync(new LocalLoginCommand());await owner.SubmitAsync(new LocalListCommand());await owner.SubmitAsync(new LocalSelectCommand(0));await owner.SubmitAsync(new LocalTownSyncCommand());await owner.SubmitAsync(new LocalTownSyncCommand());}
    private static LocalAccountSnapshot Account(GameSession owner)=>owner.Snapshot.Get<LocalAccountSnapshot>()!;
    private static async Task<LocalCommerceOutcome> Run(GameSession owner,LocalCommerceCommand command)=>(LocalCommerceOutcome)(await owner.SubmitAsync(command)).Outcome!;
    private static async Task Storage()
    {
        string path=Path.Combine(Program.Work,"commerce-storage.db");await Seed(path);var store=new SqliteStateStore(path);await using var owner=Owner(store);await Enter(owner);
        var purchase=await Run(owner,new LocalNpcBuyCommand(30,10,8,1,2));Check.Equal(LocalCommerceStatus.Bought,purchase.Result);
        Check.Equal(460L,purchase.Assets!.Gold);Check.Equal(50L,purchase.Assets.Cera);Check.Equal(8L,LocalItemRules.All(purchase.Assets).Sum(i=>(long)i.Count));
        Check.Equal(2,purchase.Grants.Length);Check.True(purchase.Grants.All(g=>g.InstanceId!=Guid.Empty));long revision=purchase.Assets.Revision;
        var replay=await Run(owner,new LocalNpcBuyCommand(30,10,8,1,2));Check.Equal(LocalCommerceStatus.Replayed,replay.Result);Check.Equal(revision,Account(owner).Selected!.Revision);
        Sql(path,"CREATE TRIGGER reject_commerce_grant BEFORE INSERT ON local_item_assets BEGIN SELECT RAISE(ABORT,'commerce rollback'); END");
        var before=await store.ReadAssetsAsync(Account(owner),default);var rejected=await Run(owner,new LocalCashBuyCommand(31,99));
        Check.Equal(LocalCommerceStatus.PersistenceFailure,rejected.Result);Check.Equal(revision,Account(owner).Selected!.Revision);
        var restored=await store.ReadAssetsAsync(Account(owner),default);Check.True(LocalItemRules.SameAssets(before,restored));
        Sql(path,"DROP TRIGGER reject_commerce_grant");var cash=await Run(owner,new LocalCashBuyCommand(31,99));
        Check.Equal(LocalCommerceStatus.CashBought,cash.Result);Check.Equal(43L,cash.Assets!.Cera);Check.Equal(460L,cash.Assets.Gold);
        Check.Equal(11L,LocalItemRules.All(cash.Assets).Sum(i=>(long)i.Count));
        var saved=await store.ReadAssetsAsync(Account(owner),default);Check.True(LocalItemRules.SameAssets(cash.Assets,saved));
        var sold=await Run(owner,new LocalSellCommand(32,1,2,[new(0,3,2)]));Check.Equal(LocalCommerceStatus.Sold,sold.Result);Check.Equal(464L,sold.Assets!.Gold);
        Check.Equal(9L,LocalItemRules.All(sold.Assets).Sum(i=>(long)i.Count));
        var insufficient=await Run(owner,new LocalNpcBuyCommand(33,10,65535,1,2));Check.Equal(LocalCommerceStatus.Rejected,insufficient.Result);
        Check.Equal(LocalCommerceStatus.Rejected,(await Run(owner,new LocalSellCommand(34,1,2,default))).Result);
        Check.Equal(LocalCommerceStatus.Rejected,(await Run(owner,new LocalMailClaimCommand(35,default))).Result);
        Check.Equal(sold.Assets.Revision,Account(owner).Selected!.Revision);
    }
    private static LocalSystemMailDraft Draft()
    {
        byte[] raw=new byte[119];BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2),10);BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(6),3);
        return new("系统","补发","邮件测试",123,[new(new Items().Get(10)!,3,new(0,0),raw.ToImmutableArray())]);
    }
    private static async Task Disassembly(byte reinforcement=0)
    {
        string path=Path.Combine(Program.Work,"commerce-disassembly-"+reinforcement+".db");await Seed(path);var store=new SqliteStateStore(path);
        var catalog=CommerceTests.FixtureCatalog(equipment:true,change:(texts,indices)=>
        {
            texts["etc/disjoint.etc"]=texts["etc/disjoint.etc"].Replace("[additional result]\n0 0 0 0 0 0 0 0","[additional result]\n1 3166 0 0 0 0 0 0 0")
                .Replace("[additional result const]\n0 0 0 0 0 0 0 0","[additional result const]\n50 50 8 10 0 0 0 0 0 0 0");
            texts["stackable/crystal.stk"]=DisassemblyMaterialTests.Definition;
            ((Dictionary<long,string>)indices["stackable"])[3166]="stackable/crystal.stk";
        });
        if(reinforcement!=0)
        {
            await using(var seedOwner=new GameSession(8,new LocalCommerceExecutor(store,catalog,new Items(),new LocalEntryExecutor(store,new Characters()))))
            {await Enter(seedOwner);Check.Equal(LocalCommerceStatus.Bought,(await Run(seedOwner,new LocalNpcBuyCommand(60,20,0,1,2))).Result);}
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString());db.Open();
            using var read=db.CreateCommand();read.CommandText="SELECT raw119,attributes_json FROM local_weapon_assets";
            byte[] raw;string attributes;using(var rows=read.ExecuteReader()){Check.True(rows.Read());raw=(byte[])rows.GetValue(0);attributes=rows.GetString(1);}
            raw[10]=reinforcement;raw[0x57]=8;var json=System.Text.Json.Nodes.JsonNode.Parse(attributes)!;json["Reinforcement"]=reinforcement;json["Forge"]=8;
            if(reinforcement==12)
            {
                raw[19]=1;raw[20]=126;json["AmplificationType"]=1;json["AmplificationValue"]=126;
            }
            using var update=db.CreateCommand();update.CommandText="UPDATE local_weapon_assets SET raw119=$raw,attributes_json=$attributes";
            update.Parameters.AddWithValue("$raw",raw);update.Parameters.AddWithValue("$attributes",json.ToJsonString());update.ExecuteNonQuery();
        }
        await using var owner=new GameSession(8,new LocalCommerceExecutor(store,catalog,new Items(),new LocalEntryExecutor(store,new Characters())));await Enter(owner);
        var bought=reinforcement==0?await Run(owner,new LocalNpcBuyCommand(60,20,0,1,2)):
            new LocalCommerceOutcome(LocalCommerceStatus.Bought,Account(owner),await store.ReadAssetsAsync(Account(owner),default));Check.Equal(LocalCommerceStatus.Bought,bought.Result);var input=bought.Assets!.Weapons.Single();Check.Equal((ushort)9,input.Slot);Check.Equal(400L,bought.Assets.Gold);
        Sql(path,"CREATE TRIGGER reject_disassembly_reward BEFORE INSERT ON local_item_assets BEGIN SELECT RAISE(ABORT,'disassembly rollback'); END");
        var rejected=await Run(owner,new LocalDisassembleCommand(61,0,ushort.MaxValue,1,[9]));Check.Equal(LocalCommerceStatus.PersistenceFailure,rejected.Result);
        var restored=await store.ReadAssetsAsync(Account(owner),default);Check.Equal(input.Weapon.InstanceId,restored.Weapons.Single().Weapon.InstanceId);Check.Equal(0,restored.Items.Length);Check.Equal(400L,restored.Gold);
        Sql(path,"DROP TRIGGER reject_disassembly_reward");var result=await Run(owner,new LocalDisassembleCommand(61,0,ushort.MaxValue,1,[9]));Check.Equal(LocalCommerceStatus.Disassembled,result.Result);
        Check.Equal(0,result.Assets!.Weapons.Length);Check.Equal(1u,result.Assets.Items.Single(x=>x.Template.TemplateId==10).Count);Check.Equal(400L,result.Assets.Gold);
        var crystal=result.Assets.Items.Single(x=>x.Template.TemplateId==3166);Check.Equal(1u,crystal.Count);Check.Equal((ushort)121,crystal.Slot);
        Check.True(LocalItemRules.SameAssets(result.Assets,await store.ReadAssetsAsync(Account(owner),default)));
        Check.Equal(LocalCommerceStatus.Replayed,(await Run(owner,new LocalDisassembleCommand(61,0,ushort.MaxValue,1,[9]))).Result);
        Check.Equal(LocalCommerceStatus.Rejected,(await Run(owner,new LocalDisassembleCommand(62,0,ushort.MaxValue,1,[9]))).Result);
    }
    private static async Task Mail()
    {
        string path=Path.Combine(Program.Work,"commerce-mail.db");await Seed(path);var store=new SqliteStateStore(path);long mailId,claimId;Guid uid;long revision;
        await using(var owner=Owner(store))
        {
            await Enter(owner);var delivered=await Run(owner,new LocalSystemMailCommand("compensation-1",Draft(),1));Check.Equal(LocalCommerceStatus.MailDelivered,delivered.Result);
            var mail=Account(owner).Selected!.Gameplay.Mailbox.Mails.Single();mailId=mail.MailId;claimId=mail.Attachments.Single().ClaimId;uid=mail.Attachments.Single().Asset.InstanceId;
            Check.True(uid!=Guid.Empty);Check.Equal(0,LocalItemRules.All(delivered.Assets!).Length);
            var delete=await Run(owner,new LocalMailChangeCommand(40,[mailId],0));Check.Equal(LocalCommerceStatus.Rejected,delete.Result);
            revision=Account(owner).Selected!.Revision;
            Sql(path,"CREATE TRIGGER reject_mail_claim BEFORE INSERT ON local_item_assets BEGIN SELECT RAISE(ABORT,'mail rollback'); END");
            var failure=await Run(owner,new LocalMailClaimCommand(41,[claimId]));Check.Equal(LocalCommerceStatus.PersistenceFailure,failure.Result);
            Check.Equal(revision,Account(owner).Selected!.Revision);Check.True(!Account(owner).Selected!.Gameplay.Mailbox.Mails.Single().GoldClaimed);
            Check.Equal(500L,(await store.ReadAssetsAsync(Account(owner),default)).Gold);Check.Equal(0,LocalItemRules.All((await store.ReadAssetsAsync(Account(owner),default))).Length);
            Sql(path,"DROP TRIGGER reject_mail_claim");var claimed=await Run(owner,new LocalMailClaimCommand(41,[claimId]));Check.Equal(LocalCommerceStatus.MailClaimed,claimed.Result);
            Check.Equal(623L,claimed.Assets!.Gold);var item=LocalItemRules.All(claimed.Assets).Single();Check.Equal(uid,item.InstanceId);Check.Bytes(Draft().Attachments[0].Raw119.ToArray(),item.Raw119.ToArray());
            Check.True(Account(owner).Selected!.Gameplay.Mailbox.Mails.Single().FullyClaimed);
            var duplicate=await Run(owner,new LocalMailClaimCommand(42,[claimId]));Check.Equal(LocalCommerceStatus.Rejected,duplicate.Result);
            await Run(owner,new LocalMailChangeCommand(43,[mailId],0));revision=Account(owner).Selected!.Revision;
            var redelivery=await Run(owner,new LocalSystemMailCommand("compensation-1",Draft(),999));Check.Equal(mailId,redelivery.MailId);
            Check.Equal(revision,Account(owner).Selected!.Revision);Check.True(Account(owner).Selected!.Gameplay.Mailbox.Mails.Single().Deleted);
            var conflict=await Run(owner,new LocalSystemMailCommand("compensation-1",Draft() with {Gold=124},1000));Check.Equal(LocalCommerceStatus.Rejected,conflict.Result);
            await owner.SubmitAsync(new LocalExitCommand(0));
        }
        var restartedStore=new SqliteStateStore(path);await restartedStore.InitializeLocalEntryAsync(default);await using(var restarted=Owner(restartedStore))
        {
            await Enter(restarted);var assets=await restartedStore.ReadAssetsAsync(Account(restarted),default);Check.Equal(623L,assets.Gold);Check.Equal(uid,LocalItemRules.All(assets).Single().InstanceId);
            Check.True(Account(restarted).Selected!.Gameplay.Mailbox.Mails.Single().Deleted);revision=Account(restarted).Selected!.Revision;
            var retry=await Run(restarted,new LocalSystemMailCommand("compensation-1",Draft(),1001));Check.Equal(mailId,retry.MailId);Check.Equal(revision,Account(restarted).Selected!.Revision);
            Check.Equal(LocalCommerceStatus.Rejected,(await Run(restarted,new LocalMailClaimCommand(44,[claimId]))).Result);
        }
    }
    private static Task Rules()
    {
        var draft=Draft();var delivered=LocalMailboxRules.Deliver(1,LocalMailboxState.Empty,"k",draft,1);Check.True(delivered.Created);
        Check.Throws<InvalidDataException>(()=>LocalMailboxRules.Change(delivered.Next,[delivered.MailId],0));
        Check.Throws<InvalidDataException>(()=>LocalMailboxRules.Deliver(1,delivered.Next,"k",draft with {Gold=124},2));
        var duplicate=LocalMailboxRules.Deliver(1,delivered.Next,"k",draft,2);Check.True(ReferenceEquals(delivered.Next,duplicate.Next));
        var bad=draft with {Attachments=[draft.Attachments[0] with {Count=6}]};Check.Throws<InvalidDataException>(()=>LocalMailboxRules.Deliver(1,LocalMailboxState.Empty,"bad",bad,1));
        var special=draft with {Attachments=[draft.Attachments[0] with {Detail=[1]}]};Check.Throws<InvalidDataException>(()=>LocalMailboxRules.Deliver(1,LocalMailboxState.Empty,"special",special,1));
        byte[] opaque=draft.Attachments[0].Raw119.ToArray();opaque[40]=1;
        var opaqueDraft=draft with {Attachments=[draft.Attachments[0] with {Raw119=opaque.ToImmutableArray()}]};
        Check.Throws<InvalidDataException>(()=>LocalMailboxRules.Deliver(1,LocalMailboxState.Empty,"opaque",opaqueDraft,1));
        var defaultDraft=draft with {Attachments=[draft.Attachments[0] with {Raw119=default,Detail=default}]};
        var defaults=LocalMailboxRules.Deliver(1,LocalMailboxState.Empty,"defaults",defaultDraft,1);
        var normalized=defaultDraft with {Attachments=[defaultDraft.Attachments[0] with {Raw119=new byte[119].ToImmutableArray(),Detail=[]}]};
        Check.True(!LocalMailboxRules.Deliver(1,defaults.Next,"defaults",normalized,2).Created);
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplatesProxy());return Task.CompletedTask;
    }
    private static void LocalPvfItemTemplatesProxy()=>Serve100.Infrastructure.Resources.LocalPvfItemTemplates.Parse(10,true,"[equipment type]\n`[hat avatar]`\n[usable job]\n`[all]`\n",Hash);
    private static async Task Tcp()
    {
        string folder=Path.Combine(Program.Work,"commerce-tcp");Directory.CreateDirectory(folder);string path=Path.Combine(folder,"commerce.db");await Seed(path);
        await using(var fixture=await Fixture.Create(folder))
        {
            using var socket=await fixture.Open();await Enter(socket);
            byte[] request=Convert.FromHexString("0A00000008000000020000000100000000");Check.Equal(17,request.Length);await Send(socket,21,request,30);
            var ack=await Expected(socket,1,21,30);Check.Equal(171,ack.Body.Length);Check.Equal((byte)1,ack.Body[0]);Check.Equal(460u,BinaryPrimitives.ReadUInt32LittleEndian(ack.Body.AsSpan(1)));
            Check.Equal(10u,BinaryPrimitives.ReadUInt32LittleEndian(ack.Body.AsSpan(19)));Check.Equal(5u,BinaryPrimitives.ReadUInt32LittleEndian(ack.Body.AsSpan(23)));
            Check.Equal((byte)0,ack.Body[170]);var extra=await Expected(socket,0,14,30);Check.Equal(3u,BinaryPrimitives.ReadUInt32LittleEndian(extra.Body.AsSpan(9)));
            var bag=await Expected(socket,0,13,30);AssertBag(bag.Body,460,8);long revision=fixture.Account.Selected!.Revision;
            await Send(socket,21,request,30);Check.Bytes(ack.Body,(await Expected(socket,1,21,30)).Body);await Expected(socket,0,14,30);AssertBag((await Expected(socket,0,13,30)).Body,460,8);
            Check.Equal(revision,fixture.Account.Selected!.Revision);
            await Send(socket,64,Convert.FromHexString("0000010000FF00630000000000000000000000"),31);Check.Equal(24,(await Expected(socket,1,64,31)).Body.Length);
            var wallet=await Expected(socket,0,53,31);Check.Equal(43u,BinaryPrimitives.ReadUInt32LittleEndian(wallet.Body.AsSpan(1)));AssertBag((await Expected(socket,0,13,31)).Body,460,11);
            await Send(socket,21,request[..16],32);Check.Bytes([0,4,0],(await Expected(socket,1,21,32)).Body);
        }
        await using(var restarted=await Fixture.Create(folder))
        {using var socket=await restarted.Open();var bag=await Enter(socket);AssertBag(bag.Body,460,11);var saved=await restarted.Store.ReadAssetsAsync(restarted.Account,default);Check.Equal(43L,saved.Cera);}
    }
    private static async Task MailTcp()
    {
        string folder=Path.Combine(Program.Work,"mail-tcp");Directory.CreateDirectory(folder);await Seed(Path.Combine(folder,"commerce.db"));
        await using var fixture=await Fixture.Create(folder);using var socket=await fixture.Open();await Enter(socket);
        await Run(fixture.Sessions.Last(),new LocalSystemMailCommand("tcp-mail",Draft(),10));
        var mail=fixture.Account.Selected!.Gameplay.Mailbox.Mails.Single();long claimId=mail.Attachments[0].ClaimId;Guid uid=mail.Attachments[0].Asset.InstanceId;
        await Send(socket,96,[],50);Check.Bytes([1,0,0],(await Expected(socket,1,96,50)).Body);
        var list=await Expected(socket,0,97,50);ReadMailSummary(list.Body,mail.MailId,claimId);
        await Send(socket,95,new PacketWriter().U32(1).I64(claimId).Bytes(),51);
        // Native claim order: changed bag rows (N14), claim ACK, then the claimed-mail list (N98).
        AssertDelta((await Expected(socket,0,14,51)).Body,623,(65,10,3));
        var claim=await Expected(socket,1,95,51);Check.Equal(25,claim.Body.Length);Check.Equal(mail.MailId,BinaryPrimitives.ReadInt64LittleEndian(claim.Body.AsSpan(5)));
        Check.Equal(claimId,BinaryPrimitives.ReadInt64LittleEndian(claim.Body.AsSpan(13)));
        var removed=await Expected(socket,0,98,51);
        // U32 count + one I64 identity, explicitly zero-padded to the 16-byte captured shape.
        Check.Equal(16,removed.Body.Length);Check.Equal(1u,BinaryPrimitives.ReadUInt32LittleEndian(removed.Body.AsSpan(0)));
        Check.Equal(mail.MailId,BinaryPrimitives.ReadInt64LittleEndian(removed.Body.AsSpan(4)));
        Check.Equal(uid,LocalItemRules.All((await fixture.Store.ReadAssetsAsync(fixture.Account,default))).Single().InstanceId);
        await Send(socket,134,new PacketWriter().U32(1).I64(mail.MailId).U16(0).Bytes(),52);
        Check.Equal(15,(await Expected(socket,1,134,52)).Body.Length);
        // ACK134 is the whole reply to the automatic delete; the next frame is the answer to a new open.
        await Send(socket,96,[],53);Check.Bytes([1,0,0],(await Expected(socket,1,96,53)).Body);
        Check.Bytes(new byte[6],(await Expected(socket,0,97,53)).Body);
        await Send(socket,95,new PacketWriter().U32(1).I64(claimId).Bytes(),54);Check.Bytes([0,0,0],(await Expected(socket,1,95,54)).Body);await Expected(socket,0,LocalServerNoticePackets.Opcode,54);
    }
    private static async Task QuestProjectionTcp()
    {
        string folder=Path.Combine(Program.Work,"quest-projection-tcp");Directory.CreateDirectory(folder);await Seed(Path.Combine(folder,"commerce.db"));
        const string text="[grade]\n`[normal]`\n[type]\n`[meet npc]`\n[sub type]\n-1\n[int data]\n100\n[/int data]\n[level]\n1 90\n[difficulty]\n`10`\n";
        var quests=new LocalGameplayRulesTests.QuestCatalog(LocalQuestCatalog.Parse(3145,text));
        await using var fixture=await Fixture.Create(folder,quests);using var socket=await fixture.Open();await Enter(socket,quests:true);
        await Send(socket,31,Convert.FromHexString("1F00490C"),60);Check.Bytes(Convert.FromHexString("01490C0100000000"),(await Expected(socket,1,31,60)).Body);
        await ReadQuestProjection(socket,60,null);
        await Send(socket,33,Convert.FromHexString("2100490C0000"),61);Check.Bytes(Convert.FromHexString("01490C00000000"),(await Expected(socket,1,33,61)).Body);
        await ReadQuestProjection(socket,61,null);
        await Send(socket,34,Convert.FromHexString("2200490CFFFF0100FFFF"),62);Check.Bytes(Convert.FromHexString("01490C00FA000000000000"),(await Expected(socket,1,34,62)).Body);
        await ReadQuestProjection(socket,62,3145);
        await Expected(socket,0,19,62);await Expected(socket,0,2,62);
        AssertBag((await Expected(socket,0,13,62)).Body,500,0);await Expected(socket,0,14,62);await Expected(socket,0,53,62);await Expected(socket,0,13,62);
        var saved=await fixture.Store.ReadLocalEntryAsync(fixture.Account.OwnerGuid,fixture.Account.Epoch,default);
        Check.Equal((byte)1,saved.Selected!.Gameplay.Quests.Cleared[3145]);Check.Equal(0,saved.Selected.Gameplay.Quests.Active.Count);
    }
    private static async Task ReadQuestProjection(Socket socket,ushort sequence,ushort? cleared)
    {
        var active=await Expected(socket,0,561,sequence);Check.True(!active.Compressed);
        var available=await Expected(socket,0,21,sequence);Check.True(!available.Compressed);
        var packet=await Read(socket);Check.Equal((byte)0,packet.Class);Check.Equal((ushort)356,packet.Opcode);
        // SourceDerived native marker16: class0/op356, marker1, fixed header fields
        // and a zlib member whose plaintext is U32(30000) plus one flag per quest ID.
        Check.True(packet.Compressed,"Quest clearflags must set the on-wire marker16 compression flag");
        Check.Equal((ushort)0,packet.Sequence);
        Check.Equal((byte)1,packet.Raw[15]);Check.Equal(1u,BinaryPrimitives.ReadUInt32LittleEndian(packet.Raw.AsSpan(7)));
        Check.Equal(0u,BinaryPrimitives.ReadUInt32LittleEndian(packet.Raw.AsSpan(11)));
        using var input=new MemoryStream(packet.Body);using var zlib=new ZLibStream(input,CompressionMode.Decompress);
        byte[] plain=new byte[30004];zlib.ReadExactly(plain);Check.Equal(-1,zlib.ReadByte());
        byte[] expected=new byte[30004];expected[0]=0x30;expected[1]=0x75;if(cleared is {} id)expected[4+id]=1;
        Check.Bytes(expected,plain);
    }
    private static void ReadMailSummary(byte[] body,long mail,long claim)
    {
        var r=new PacketReader(body);Check.Equal((byte)1,r.U8());Check.Equal((byte)0,r.U8());Check.Equal(claim,r.I64());Check.Equal(0u,r.U32());
        Check.Equal(4,r.Block(30).Length);Check.Equal(123u,r.U32());Check.Equal(10u,r.U32());Check.Equal((byte)1,r.U8());Check.Equal(3u,r.U32());
        Check.Equal((ushort)0,r.U16());Check.Equal((byte)0,r.U8());Check.Equal(0u,r.U32());Check.Equal((byte)0,r.U8());Check.Equal((byte)0,r.U8());Check.Equal((ushort)0,r.U16());
        var raw=r.Raw(153);Check.Equal(10u,BinaryPrimitives.ReadUInt32LittleEndian(raw[2..]));Check.Equal(3u,BinaryPrimitives.ReadUInt32LittleEndian(raw[6..]));Check.True(raw[119..].IndexOfAnyExcept((byte)0)<0);
        Check.Equal(0u,r.U32());Check.Equal(mail,r.I64());Check.Equal((byte)0,r.U8());Check.Equal((ushort)0,r.U16());Check.Equal((ushort)1,r.U16());
        Check.Equal(mail,r.I64());Check.Equal(0u,r.U32());r.Block(30);r.Block(512);Check.Equal(10u,r.U32());Check.Equal((ushort)1,r.U16());Check.Equal((byte)0,r.U8());r.End();
    }
    private static void AssertBag(byte[] body,uint gold,uint count)
    {
        Check.Equal((byte)0,body[0]);int rows=BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(3));Check.Equal(5+119*rows,body.Length);
        uint total=0;bool wallet=false;for(int i=0;i<rows;i++){var row=body.AsSpan(5+119*i,119);ushort slot=BinaryPrimitives.ReadUInt16LittleEndian(row);uint template=BinaryPrimitives.ReadUInt32LittleEndian(row[2..]),amount=BinaryPrimitives.ReadUInt32LittleEndian(row[6..]);
            if(slot==0){Check.Equal(0u,template);Check.Equal(gold,amount);wallet=true;}else if(template==10)total=checked(total+amount);}
        Check.True(wallet);Check.Equal(count,total);
    }
    private static async Task Send(Socket socket,ushort opcode,byte[] body,ushort sequence)
    {byte[] frame=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,sequence,body);int at=0;while(at<frame.Length)at+=await socket.SendAsync(frame.AsMemory(at),SocketFlags.None);}
    private static async Task<WirePacket> Read(Socket socket)
    {
        async Task Exact(Memory<byte> bytes){using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));int at=0;while(at<bytes.Length){int n=await socket.ReceiveAsync(bytes[at..],SocketFlags.None,timeout.Token);if(n==0)throw new EndOfStreamException();at+=n;}}
        byte[] prefix=new byte[16];await Exact(prefix);int length=BinaryPrimitives.ReadInt32LittleEndian(prefix.AsSpan(3));if(length is <16 or >1048576)throw new IOException("Commerce reply frame length invalid");
        byte[] frame=new byte[length];prefix.CopyTo(frame,0);await Exact(frame.AsMemory(16));return PacketCodec.Decode(frame,TransportKind.Game,PacketDirection.ServerToClient);
    }
    private static async Task<WirePacket> Expected(Socket socket,byte cls,ushort op,ushort sequence)
    {var p=await Read(socket);while(p.Class==0&&p.Opcode==LocalServerNoticePackets.Opcode&&op!=LocalServerNoticePackets.Opcode)p=await Read(socket);Check.Equal(cls,p.Class);Check.Equal(op,p.Opcode);Check.Equal(sequence,p.Sequence);return p;}
    private static async Task<WirePacket> Until(Socket socket,byte cls,ushort op)
    {for(int i=0;i<40;i++){var p=await Read(socket);if(p.Class==cls && p.Opcode==op)return p;}throw new IOException("Commerce expected projection is absent");}
    private static async Task<WirePacket> Enter(Socket socket,bool quests=false,byte index=0,bool townMail=false,bool cashLimits=false,bool commonInventory=false)
    {
        await Send(socket,8,[255,255,2],1);await Expected(socket,0,2,1);await Send(socket,4,[index,0],10);await Until(socket,0,1378);
        await Send(socket,143,Convert.FromHexString("002400000001"),11);var bag=await Until(socket,0,13);
        Check.Equal((byte)0,bag.Body[0]);
        var worn=await Expected(socket,0,14,11);Check.Equal((byte)3,worn.Body[0]);
        var wallet=await Expected(socket,0,53,11);Check.Equal(13,wallet.Body.Length);
        if(cashLimits)AssertCashLimitSnapshot((await Expected(socket,0,851,11)).Body);
        var cargo=await Expected(socket,0,13,11);Check.Equal((byte)2,cargo.Body[0]);
        if(commonInventory)Check.Equal((byte)45,(await Expected(socket,0,13,11)).Body[0]);
        if(quests)
        {
            await ReadQuestProjection(socket,11,null);
            // Initial skill projection includes the native 512-byte command-lock
            // configuration before NOTI19; assert it instead of skipping a frame.
            var locks=new byte[516];locks[1]=2;locks.AsSpan(4).Fill(255);locks[190]=locks[191]=0;
            Check.Bytes(locks,(await Expected(socket,0,376,11)).Body);
            await Expected(socket,0,19,11);
        }
        if(townMail)
        {
            foreach(ushort opcode in new ushort[]{13,13,105,14,14,14})await Expected(socket,0,opcode,11);
            Check.Equal((byte)3,(await Expected(socket,0,97,11)).Body[0]);
            Check.Bytes([2,0],(await Expected(socket,0,99,11)).Body);
        }
        await Send(socket,120,[],12);await Expected(socket,1,120,12);await Expected(socket,0,2,12);return bag;
    }
    private sealed class Fixture : IAsyncDisposable
    {
        public required SqliteStateStore Store {get;init;}public required TcpServer Server {get;init;}public required LocalEntryModule Entry {get;init;}public required JsonLinesDiagnosticSink Sink {get;init;}
        public List<GameSession> Sessions {get;}=[];public LocalAccountSnapshot Account=>Sessions.Last(s=>s.Snapshot.Get<LocalAccountSnapshot>() is not null).Snapshot.Get<LocalAccountSnapshot>()!;
        public static async Task<Fixture> Create(string folder,ILocalQuestCatalog? quests=null,ILocalPlayerMailPolicy? mailPolicy=null,bool townMail=false,ILocalCommerceCatalog? commerce=null,ILocalCashAvatarCatalog? avatars=null,ILocalItemTemplates? items=null,ILocalPotionCatalog? potions=null,ILocalFateCatalog? fate=null,ILocalEquipmentCraftCatalog? craft=null,ILocalExperienceItemCatalog? experienceCatalog=null,bool cashPolicies=false,bool acquisitionProjection=false,LevelTicketTests.Catalog? levelTickets=null,ILocalInventorySortCatalog? sorting=null,Action<IEnumerable<LocalInventorySortSource>>? prepareSort=null,SqliteStateStore? nativeStore=null,LocalGmOperatorService? announcements=null)
        {
            var store=nativeStore??new SqliteStateStore(Path.Combine(folder,"commerce.db"),mailPolicy);await store.InitializeLocalEntryAsync(default);var sink=new JsonLinesDiagnosticSink(Path.Combine(folder,"frames.jsonl"));TcpServer? server=null;Fixture? fixture=null;
            var entry=new LocalEntryModule(store,Encoding.UTF8.GetBytes("[server]\n0\n19 `#ch.19` 22 `synthetic-only`\n[/server]\n"),()=>server!.GamePort);
            var routes=LocalAssetsModule.Routes(entry.Routes(),prepareSort);
            if(townMail)routes=LocalSpecialAssetsModule.Routes(routes);
            if(quests is not null)routes=LocalSkillsModule.Routes(new LocalQuestsModule(quests,LocalAssetsModule.ProjectGameplayAsync).Routes(routes));
            routes=routes.Concat(LocalCommerceModule.Routes(announcements)).Concat(potions is null&&experienceCatalog is null?[]:LocalPotionModule.Routes()).Concat(LocalPlayerMailModule.Routes());
            if(experienceCatalog is not null)routes=new LocalExperienceItemModule(experienceCatalog,quests??new LocalGameplayRulesTests.QuestCatalog()).Routes(routes);
            if(levelTickets is not null)routes=routes.Concat(new LocalLevelTicketModule(quests??new LocalGameplayRulesTests.QuestCatalog()).Routes());
            if(craft is not null)routes=routes.Concat(LocalEquipmentCraftModule.Routes(announcements));
            if(fate is not null)routes=LocalFateModule.Routes(routes,fate);
            routes=LocalFateBoxModule.Routes(routes);
            if(commerce is not null)routes=routes.Concat(LocalFateExchangeModule.Routes());
            if(cashPolicies)routes=LocalCommerceModule.WithCatalog(routes,commerce??CommerceTests.FixtureCatalog());
            if(acquisitionProjection)routes=LocalInventoryAcquisitionModule.Routes(routes);
            server=new(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(routes,false),sink,NullLogger.Instance,
                ()=>
                {
                    ICommandExecutor executor=new LocalAssetsExecutor(store,new LocalEntryExecutor(store,new Characters()),sortCatalog:sorting);
                    if(townMail)executor=new LocalSpecialAssetsExecutor(store,executor);
                    if(quests is not null)
                    {
                        executor=new LocalSkillsExecutor(store,new LocalGameplayRulesTests.SkillsCatalog(),new LocalGameplayRulesTests.ProgressionCatalog(),executor);
                        executor=new LocalQuestsExecutor(store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Items().Get,executor);
                    }
                    executor=new LocalCommerceExecutor(store,commerce??CommerceTests.FixtureCatalog(),items??new Items(),executor,avatars);
                    if(craft is not null)executor=new LocalEquipmentCraftExecutor(store,craft,items??new Items(),executor);
                    if(potions is not null||experienceCatalog is not null)executor=new LocalPotionExecutor(store,potions??new LocalPvfPotionCatalog(),executor,()=>1_000_000);
                    if(experienceCatalog is not null)executor=new LocalExperienceItemExecutor(store,experienceCatalog,
                        new ExperienceItemProtocolTests.Progression(),new ExperienceItemProtocolTests.Skills(),
                        new ExperienceItemProtocolTests.Towns(),executor,()=>1_000_000);
                    if(levelTickets is not null)executor=new LocalLevelTicketExecutor(store,levelTickets,levelTickets,
                        new ExperienceItemProtocolTests.Progression(),new ExperienceItemProtocolTests.Skills(),
                        new ExperienceItemProtocolTests.Towns(),executor,()=>1_000_000);
                    if(mailPolicy is not null)executor=new LocalPlayerMailExecutor(store,mailPolicy,executor);
                    var owner=new GameSession(8,new ChannelEntryExecutor(new LocalMailboxPresentationExecutor(executor)));
                    announcements?.Register(owner);
                    fixture!.Sessions.Add(owner);return owner;
                },entry);
            fixture=new(){Store=store,Server=server,Entry=entry,Sink=sink};await server.StartAsync();return fixture;
        }
        public async Task<Socket> Open(){var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};await socket.ConnectAsync(IPAddress.Loopback,Server.GamePort);await Expected(socket,1,1,0);return socket;}
        public async ValueTask DisposeAsync(){await Server.DisposeAsync();Entry.Dispose();await Sink.DisposeAsync();}
    }
}

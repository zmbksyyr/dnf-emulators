using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;

namespace Serve100.Tests;

internal static class GmWebMailDeleteTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("GM web mail deletion preserves 63-bit IDs and requires complete claim flags",Input);
        yield return("GM web mail deletion uses the town owner, discards unclaimed attachments in one batch, rejects saved mail and commits only once",Online);
        yield return("GM web mail records resolve player senders to character ID and CID and keep system senders unlabelled",Parties);
        yield return("GM web mail item and gold queries preserve native IDs and live mailbox balances",QueryBalances);
    }

    private static Task QueryBalances()
    {
        using var db=new SqliteConnection("Data Source=:memory:");db.Open();
        using var setup=db.CreateCommand();
        setup.CommandText="""
            CREATE TABLE account(id INTEGER,name TEXT);
            CREATE TABLE character(id INTEGER,account_id INTEGER,name TEXT,creation_id TEXT,job INTEGER);
            CREATE TABLE s9a1_accounts(local_key TEXT,native_id INTEGER);
            CREATE TABLE s9a1_local_entry_accounts(account TEXT);
            CREATE TABLE s9a1_roster(local_id INTEGER,native_id INTEGER,creation_id TEXT);
            CREATE TABLE s9a1_local_entry_characters(id INTEGER,account TEXT,name TEXT,level INTEGER,job INTEGER,gameplay_json TEXT,gold INTEGER);
            CREATE TABLE native_mail(id INTEGER,character_id INTEGER,account_id INTEGER,template INTEGER,data INTEGER,gold INTEGER,
                expires_utc TEXT,claimed_utc TEXT,deleted_utc TEXT);
            CREATE TABLE native_item(character_id INTEGER,template INTEGER,list INTEGER,slot INTEGER,data INTEGER);
            CREATE TABLE native_account_common_item(account_id INTEGER,template INTEGER,slot INTEGER,amount INTEGER);
            CREATE TABLE native_account_vault_item(account_id INTEGER,template INTEGER,slot INTEGER,data INTEGER);
            CREATE TABLE native_account_vault(account_id INTEGER,money INTEGER);
            CREATE TABLE native_inventory(character_id INTEGER,gold INTEGER);
            INSERT INTO account VALUES(9007199254740993,'Player');
            INSERT INTO s9a1_accounts VALUES('player',9007199254740993);
            INSERT INTO s9a1_local_entry_accounts VALUES('player');
            INSERT INTO character VALUES(9007199254740995,9007199254740993,'Alice','new',1),(7,9007199254740993,'Bob','other',1);
            INSERT INTO s9a1_roster VALUES(7,9007199254740995,'new'),(8,7,'old');
            INSERT INTO s9a1_local_entry_characters VALUES(7,'player','Alice',100,1,
                '{"Mailbox":{"Mails":[{"MailId":9223372036854775807,"Gold":12,"GoldClaimed":false,"Deleted":false,"Attachments":[
                    {"Claimed":false,"Asset":{"Count":5,"Template":{"TemplateId":110}}},
                    {"Claimed":false,"Asset":{"Count":2,"Template":{"TemplateId":110}}},
                    {"Claimed":true,"Asset":{"Count":6,"Template":{"TemplateId":110}}},
                    {"Claimed":false,"Asset":{"Count":9,"Template":{"TemplateId":110},"Attributes":{"ExpiresAt":1}}}]},
                    {"Gold":20,"GoldClaimed":true,"Deleted":false},{"Gold":30,"GoldClaimed":false,"Deleted":true}]}}',100),
                (8,'player','Stale',1,1,'{}',888);
            INSERT INTO native_item VALUES(9007199254740995,110,0,121,3),(7,110,2,0,4);
            INSERT INTO native_account_vault VALUES(9007199254740993,10);
            INSERT INTO native_inventory VALUES(7,5);
            """;
        setup.ExecuteNonQuery();
        static bool Online(string account,ushort id)=>account=="player"&&id==7;
        static JsonElement Data(IResult result)=>JsonSerializer.SerializeToElement(((IValueHttpResult)result).Value);
        var items=Data(GmWebService.QueryItemHolders(db,Online,"110",new(110,"stackable","material","","Item"),[]));
        var mail=items.GetProperty("mails").EnumerateArray().Single();
        Check.Equal("9223372036854775807",mail.GetProperty("mailId").GetString());
        Check.Equal(7,mail.GetProperty("count").GetInt32());
        Check.Equal(14,items.GetProperty("summary").GetProperty("total").GetInt32());
        using(var seed=db.CreateCommand())
        {
            seed.CommandText="""
                INSERT INTO native_item VALUES(7,220,3,1,99999),(7,220,0,1,60000);
                INSERT INTO native_account_vault_item VALUES(9007199254740993,220,0,10000);
                INSERT INTO native_account_common_item VALUES(9007199254740993,330,1,20);
                """;
            seed.ExecuteNonQuery();
        }
        var ranked=GmWebService.RankItems(db,new Dictionary<long,Serve100.Infrastructure.Resources.GmCatalogItem>{
            [110]=new(110,"stackable","material","","Item"),[220]=new(220,"equipment","weapon","","Sword"),
            [330]=new(330,"stackable","material","","Common")
        });
        Check.Equal(3,ranked.Length);
        Check.Equal(330L,ranked[0].Id);
        Check.Equal(20L,ranked[0].AccountVault);
        Check.Equal(14L,ranked[1].Total);
        Check.Equal(7L,ranked[1].Mail);
        Check.Equal(2,ranked[1].Characters);
        Check.Equal(3L,ranked[2].Total);
        Check.Equal(1,ranked[2].Characters);
        var gold=Data(GmWebService.QueryGoldHolders(db,Online));
        Check.Equal(127,gold.GetProperty("totals").GetProperty("total").GetInt32());
        foreach(var data in new[]{items,gold})
        {
            var rows=data.GetProperty("characters").EnumerateArray().ToArray();
            var current=rows.Single(r=>r.GetProperty("online").GetBoolean());
            Check.Equal(7,current.GetProperty("characterId").GetInt32());
            Check.Equal("9007199254740995",current.GetProperty("cid").GetString());
            Check.Equal("9007199254740993",current.GetProperty("uid").GetString());
            Check.Equal(JsonValueKind.Null,rows.Single(r=>r.GetProperty("cid").GetString()=="7").GetProperty("characterId").ValueKind);
        }
        return Task.CompletedTask;
    }

    private static Task Input()
    {
        var requestId=Guid.NewGuid();
        var input=new {requestId,mailIds=new[]{"9223372036854775807","5"},revision="17"};
        Check.True(GmWebService.ParseMailDelete(JsonSerializer.SerializeToElement(input),out var ids,out long revision));
        Check.True(ids.SequenceEqual([long.MaxValue,5L]));
        Check.Equal(17L,revision);
        foreach(var bad in new object[]{input with {requestId=Guid.Empty},input with {mailIds=["0"]},input with {mailIds=[]},input with {mailIds=["5","5"]},
            input with {mailIds=Enumerable.Range(1,101).Select(n=>n.ToString()).ToArray()},input with {revision="-1"},
            new {requestId,mailIds=new[]{long.MaxValue},revision="17"},new {requestId,mailId="1",revision="17"},
            new {requestId,mailIds=new[]{"1"},revision="17",extra=true}})
            Check.True(!GmWebService.ParseMailDelete(JsonSerializer.SerializeToElement(bad),out _,out _));
        Check.True(!GmWebService.KnownMailState(JsonSerializer.SerializeToElement(
            new {Gold=0,GoldClaimed=true,Deleted=false,Attachments=Array.Empty<int>()})));
        Check.True(!GmWebService.KnownMailState(JsonSerializer.SerializeToElement(
            new {Gold=0,GoldClaimed=true,Deleted=false,Saved=false,Attachments=new[]{new {Asset=new {}}}})));
        return Task.CompletedTask;
    }

    private static Task Parties()
    {
        GmWebService.MailCharacterRef[] characters=[new(2,"1111","牛逼","2"),new(3,"2222","TestChar","7")];
        var byName=characters.ToLookup(item=>LocalEntryRules.NameKey(item.Name),StringComparer.Ordinal);
        var player=GmWebService.ResolveMailSender("牛逼","player:abc",byName);
        Check.True(!player.System);Check.Equal(2L,player.CharacterId);Check.Equal("2",player.Cid);
        var mixedCase=GmWebService.ResolveMailSender("testchar","player:xyz",byName);
        Check.True(!mixedCase.System);Check.Equal(3L,mixedCase.CharacterId);Check.Equal("7",mixedCase.Cid);
        var renamed=GmWebService.ResolveMailSender("已改名","player:def",byName);
        Check.True(!renamed.System);Check.True(renamed.CharacterId is null);Check.True(renamed.Cid is null);
        foreach(var (sender,key) in new[]{("S7 GM","gm-mail:abc"),("拍卖行","auction:1"),("素喃大会","tournament:2")})
        {
            var system=GmWebService.ResolveMailSender(sender,key,byName);
            Check.True(system.System);Check.True(system.CharacterId is null);Check.True(system.Cid is null);
        }
        return Task.CompletedTask;
    }

    private sealed record Seed(LocalGmGameTests.Fixture Fixture):SessionCommand;
    private sealed class Bootstrap:ICommandExecutor
    {
        private ICommandExecutor? inner;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is not Seed seed)return inner!.ExecuteAsync(command,context,token);
            var f=seed.Fixture;
            inner=new LocalMailboxPresentationExecutor(new LocalGmExecutor(f.Store,new LocalGameplayRulesTests.QuestCatalog(),
                _=>null,new([]),new LocalCommerceExecutor(f.Store,CommerceTests.FixtureCatalog(),
                    new CommerceIntegrationTests.Items(),new FoundationExecutor())));
            return ValueTask.FromResult(new CommandEffect("Seed",new LocalGmOutcome(LocalGmStatus.Granted,f.Account,f.Assets,Apply:true)));
        }
    }

    private static async Task Online()
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token=timeout.Token;
        await using var owner=new GameSession(8,new Bootstrap());
        var f=await LocalGmGameTests.New("web-delete-mail",owner.Id);
        await owner.SubmitAsync(new Seed(f),token);
        using var service=new LocalGmOperatorService(Program.Work,new([]),NullLogger<LocalGmOperatorService>.Instance);
        service.Register(owner);
        LocalCharacter Current()=>owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
        async Task<LocalCommerceOutcome> Run(SessionCommand intent,LocalCommerceStatus expected)
        {
            var outcome=(LocalCommerceOutcome)(await owner.SubmitAsync(intent,token)).Outcome!;
            Check.True(outcome.Result==expected,$"Expected {expected}, received {outcome.Status} {outcome.Reason}");
            return outcome;
        }
        var stack=new CommerceIntegrationTests.Items().Get(10)!;
        var sent=await Run(new LocalSystemMailCommand("web-delete-mail",new("GM","Test","Test",25,
            [new(stack,1,new(0,0))]),1234),LocalCommerceStatus.MailDelivered);
        var mail=Current().Gameplay.Mailbox.Mails.Single();
        Check.Equal(sent.MailId,mail.MailId);
        Check.True(GmWebService.KnownMailState(JsonSerializer.SerializeToElement(mail)));
        LocalGmDeleteMailCommand Edit()=>new("local",Current().Id,Current().Revision,[mail.MailId]);
        var pending=Edit();
        // 客户端自己的删除请求仍然不能丢掉没领的附件。
        Check.True(((LocalCommerceOutcome)(await owner.SubmitAsync(new LocalMailChangeCommand(9,[mail.MailId],0),token)).Outcome!).Result!=LocalCommerceStatus.MailChanged);
        Check.Equal(pending.Revision,Current().Revision);
        await Run(new LocalMailClaimCommand(1,[mail.Attachments.Single().ClaimId]),LocalCommerceStatus.MailClaimed);
        var claimed=Current().Gameplay.Mailbox.Mails.Single();
        var page=LocalMailboxRules.Project(Current().Gameplay.Mailbox);
        Check.True(LocalGmDeleteMailRules.Refusal(claimed,page)==null);
        Check.True(LocalGmDeleteMailRules.Refusal(claimed with {Attachments=mail.Attachments},page)==null);
        Check.True(LocalGmDeleteMailRules.Refusal(claimed with {Saved=true},page)!=null);
        var edit=Edit();
        foreach(var bad in new[]{pending,edit with {Character=2},edit with {Account="other"},edit with {MailIds=[0]},edit with {MailIds=[mail.MailId,1]}})
            Check.True(!(await service.DeleteWebMailAsync(bad,token)).Deleted);
        Check.Equal(edit.Revision,Current().Revision);
        var before=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        var result=await service.DeleteWebMailAsync(edit,token);
        Check.True(result.Deleted&&!result.Pushed);
        Check.True(!(await service.DeleteWebMailAsync(edit,token)).Deleted);
        Check.True(!(await service.DeleteWebMailAsync(Edit(),token)).Deleted);
        var cold=await f.Store.ReadLocalEntryAsync(owner.Id,f.Account.Epoch,token);
        Check.Equal(edit.Revision+1,cold.Selected!.Revision);
        Check.True(cold.Selected.Gameplay.Mailbox.Mails.Single() is {Deleted:true,FullyClaimed:true});
        Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(cold,token)));

        // 两封没领的信一起删：附件和金币作废，背包和金币不变。
        var batch=new List<long>();
        foreach(string key in new[]{"web-discard-a","web-discard-b"})
            batch.Add((await Run(new LocalSystemMailCommand(key,new("GM","Test","Test",25,
                [new(stack,3,new(0,0))]),1234),LocalCommerceStatus.MailDelivered)).MailId);
        before=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.True((await service.DeleteWebMailAsync(new("local",Current().Id,Current().Revision,[..batch]),token)).Deleted);
        cold=await f.Store.ReadLocalEntryAsync(owner.Id,f.Account.Epoch,token);
        Check.True(cold.Selected!.Gameplay.Mailbox.Mails.All(m=>m.Deleted&&m.FullyClaimed)&&cold.Selected.Gameplay.ReservedAssets().Length==0);
        var after=await f.Store.ReadAssetsAsync(cold,token);
        Check.Equal(before.Gold,after.Gold);
        Check.True(LocalItemRules.All(before).Select(i=>(i.InstanceId,i.Count)).Order().SequenceEqual(LocalItemRules.All(after).Select(i=>(i.InstanceId,i.Count)).Order()));
    }
}

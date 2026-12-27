using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using FreshRoot;

static void Check(bool ok, string label)
{
    if (!ok) throw new Exception(label);
}

var root = Directory.CreateTempSubdirectory("trade-");
try
{
    var cfg = new AppConfig();
    cfg.Database.Port = 0; // force isolated file storage
    var log = new FileLog(root.FullName);
    var json = JsonSerializer.Serialize(new {
        gold = 1000,
        inventory = new int[][] { [9, 14400, 1], [65, 3037, 2] },
        skills = new int[][] { [1234, 1, 0] }
    });
    var row = new CharRow(1, "test", 0, "test", 50, 0, json);
    string path = Directory.CreateDirectory(Path.Combine(root.FullName, "state")).FullName;
    File.WriteAllText(Path.Combine(path, "store.json"), JsonSerializer.Serialize(new { Characters = new[] { row } }));
    var store = new CharStore(cfg, log, root.FullName);
    Check(!store.PostgresUp, "test requires file storage");
    var server = new GameServer(cfg, store, log);
    var s = new GameSession { Authed = true, Account = "test", Selected = row, Phase = "Town" };
    const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
    var players = (ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online", flags)!.GetValue(server)!;
    players[1] = s;
    long expiry = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 3600;
    var listing = new { Id=10, SellerCharId=2, SellerAccount="seller", ItemId=3037,
        Count=2, UnitPrice=250, TotalPrice=500, ExpiresAt=expiry };
    File.WriteAllText(Path.Combine(path,"auction.json"), JsonSerializer.Serialize(new {
        NextId=100, Listings=new[]{listing,listing with { Id=11 }}
    }));
    var mails = new object[] {
        new { Id=1, ToCharId=1, ToAccount="other", Gold=90, ExpiresAt=expiry },
        new { Id=2, ToCharId=1, ToAccount="test", Gold=100, Cera=50, ExpiresAt=expiry },
        new { Id=3, ToCharId=1, Gold=10, ExpiresAt=expiry },
        new { Id=4, ToCharId=1, Gold=50, ExpiresAt=1 },
        new { Id=6, ToCharId=1, ExpiresAt=expiry, Items=new[]{
            new {ItemId=3037L, Count=1}, new {ItemId=MiangCatalog.Current.Data.OddDefinitions.Keys.First(), Count=2} } },
        new { Id=5, ToCharId=1, Gold=15, ExpiresAt=expiry, Items=new[]{
            new {ItemId=3037, Count=1, Claimed=true}, new {ItemId=3037, Count=2, Claimed=false} } }
    };
    var inbox = Path.Combine(path,"mails.json");
    File.WriteAllText(inbox, JsonSerializer.Serialize(mails));
    async Task Send(string name, byte[] body)
    {
        using var output = new MemoryStream();
        await (Task)typeof(GameServer).GetMethod(name,flags)!.Invoke(server,[output,s,body])!;
    }
    Task Extract(ulong id) => Send("HandleMailboxExtractAsync",[1,0,0,0,..BitConverter.GetBytes(id)]);
    Task Bid(uint price) => Send("HandleAuctionBidAsync",[0,..BitConverter.GetBytes(price),
        ..BitConverter.GetBytes(10UL),..BitConverter.GetBytes(3037)]);
    int Gold() => CharStore.GetGold(store.FindCharacter(1)!);
    await Extract(1);
    await Extract(4);
    Check(Gold()==1000,"recipient and expiry");
    await Extract(3);
    await Extract(3);
    Check(Gold()==1010,"legacy recipient, no replay");
    s.Selected=store.SetGold("test",1,int.MaxValue-1);
    await Extract(2);
    Check(Gold()==int.MaxValue-1 && store.GetCera(s.Selected)==0,"full wallet keeps both currencies pending");
    s.Selected=store.SetGold("test",1,1000);
    await Extract(2);
    await Extract(2);
    Check(Gold()==1100 && store.GetCera(s.Selected)==50,"mixed wallet exactly once");
    await Extract(5002);
    Check(Gold()==1115,"first remaining attachment includes wallet");
    long Cubes() => CharStore.GetInventory(store.FindCharacter(1)!).Where(x=>x.ItemId==3037).Sum(x=>x.Count);
    long cubes=Cubes();
    await Extract(6);
    var partial=JsonSerializer.Deserialize<JsonElement[]>(File.ReadAllText(inbox))!
        .Single(m=>m.GetProperty("Id").GetInt32()==6).GetProperty("Items");
    Check(partial[0].GetProperty("Claimed").GetBoolean() && !partial[1].GetProperty("Claimed").GetBoolean(),
        "partial progress saved before retry");
    await Extract(6);
    Check(Cubes()==cubes+1,"no duplicated partial grant");
    await Bid(150);
    Check(Gold()==965,"initial escrow");
    await Bid(175);
    Check(Gold()==965,"underbid rejected");
    await Bid(300);
    Check(Gold()==815,"own raise charges difference");
    await Bid(500);
    await Bid(500);
    Check(Gold()==615,"buyout deducts escrow and rejects replay");
    var saved = JsonSerializer.Deserialize<JsonElement[]>(File.ReadAllText(inbox))!;
    Check(saved.Count(m=>m.GetProperty("ToCharId").GetInt32()==2 && m.GetProperty("Gold").GetInt64()==475)==1,
        "one seller payout after fee");

    Task Buy(uint quote) => Send("HandleAuctionBuyAsync",[..BitConverter.GetBytes(quote),
        ..BitConverter.GetBytes(1),..BitConverter.GetBytes(11UL),..BitConverter.GetBytes(3037)]);
    await Buy(200);
    Check(Gold()==615,"stale quote");
    await Buy(250);
    Check(Gold()==365,"partial purchase at listed price");

    CharRow? Switch(ushort skill,int target,int list,int slot) =>
        store.ApplySkillSwitch(store.FindCharacter(1)!,skill,target,list,slot,out _);
    Check(Switch(65534,38,49,65535)==null,"unlearned skill");
    Check(Switch(1234,38,49,65535)!=null,"select learned skill");
    Check(Switch(1234,26,7,99)==null,"missing pet");
    Check(Switch(1234,12,0,9)==null,"wrong equipment slot");
    Check(Switch(1234,15,0,65)==null,"stack is not equipment");
    Check(Switch(1234,15,0,9)!=null,"shoulder");
    Check(CharStore.ProjectSkillSwitch(store.FindCharacter(1)).Rows.Count==1,"one binding");
    Check(Switch(1234,15,49,65535)!=null,"remove");
    Check(CharStore.ProjectSkillSwitch(Switch(0,38,49,65535)).Skill==0,"clear selection");
    Console.WriteLine("PASS auction settlement, mailbox and skill switch");
}
finally
{
    root.Delete(true);
}

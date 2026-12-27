using FreshRoot;
using Npgsql;
using System.Text.Json;
using System.Collections.Concurrent;
using System.Reflection;
using static System.BitConverter;

static void Check(bool ok,string label){if(!ok)throw new Exception(label);}
var temp=Directory.CreateTempSubdirectory("epic-");
var config=new AppConfig();
bool pg=args.Length==1;
config.Database.Port=pg?55429:0;
config.Database.Username=Environment.UserName;
config.Database.Host=pg?args[0]:"localhost";
config.Database.Database="postgres";
var schema="epic_"+Guid.NewGuid().ToString("N");
string Json(object obj)=>JsonSerializer.Serialize(obj);
string account="shared";
const int equipment=100050882;
var week=CharStore.DungeonCountsWeek(DateTimeOffset.UtcNow);
CharRow Hero(int id,object state,string owner="shared")
{
    var root=System.Text.Json.Nodes.JsonNode.Parse(Json(state))!;
    root["job"]=0;root["level"]=100;
    return new(id,owner,id-1,"hero"+id,100,0,root.ToJsonString());
}
var souls=new int[][]{[373,10099775,18],[374,10158124,18]};
var chars=new[]{
    Hero(1,new{inventory=new int[][]{[65,10316041,20]}}),
    Hero(2,new{inventory=souls}),Hero(3,new{inventory=souls}),
    Hero(4,new{inventory=new int[][]{[9,equipment,1],[10,equipment,1],[65,490022661,2]},
        equipment_craft=new Dictionary<int,CharStore.CraftState>{{9,new(equipment,Upgrade:11,Forge:4,EnchantCard:198)}},
        change_ability=new Dictionary<int,int[]>{{9,[equipment,1234]}},
        durability=new Dictionary<int,int>{{9,17}},sort_lock=new Dictionary<int,int>{{10,1}}}),
    Hero(5,new{inventory=new int[][]{[9,equipment,1]}},"solo"),
    Hero(6,new{inventory=new int[][]{[121,10163135,2],[122,10163130,2]},
        production_weapon=101000747,production_points=1379000,production_count=6,production_week=week}),
    Hero(7,new{inventory=new int[][]{[121,10163135,9],[122,10163130,8],[123,3137,50]}}),
    Hero(8,new{inventory=Enumerable.Range(9,56).Select(i=>new[]{i,14400,1}).Concat(souls).ToArray()}),
    Hero(10,new{gold=500,inventory=new int[][]{[9,equipment,1]}},"buyer"),
    Hero(11,new{gold=100,expert_job_type=3,expert_job_durability=10},"vendor"),
    Hero(12,new{inventory=new int[][]{[121,10163135,1],[122,10163130,1]},
        production_weapon=101000747,production_count=7,production_week="20200102"}),
    Hero(9,new{inventory=new int[][]{[9,equipment,1],[65,490022661,1]}}),
};
var cargo=new{Capacity=1,Items=Array.Empty<int[]>(),Gold=0};
var dir=Directory.CreateDirectory(Path.Combine(temp.FullName,"state"));
using var admin=pg?new NpgsqlConnection(config.ConnectionString):null;
try
{
    if(pg)
    {
        admin.Open();
        using var create=new NpgsqlCommand($"CREATE SCHEMA {schema}; SET search_path TO {schema};"+CharStore.SchemaSql,admin);
        create.ExecuteNonQuery();
        config.Database.Database+=";Search Path="+schema;
        foreach(var c in chars)
        {
            using var cmd=new NpgsqlCommand("INSERT INTO accounts(id,created) VALUES(@a,0) ON CONFLICT DO NOTHING; INSERT INTO characters(id,account_id,slot,name,state_json) VALUES(@id,@a,@s,@n,@j)",admin);
            cmd.Parameters.AddWithValue("id",c.Id);cmd.Parameters.AddWithValue("a",c.AccountId);
            cmd.Parameters.AddWithValue("s",c.Slot);cmd.Parameters.AddWithValue("n",c.Name);
            cmd.Parameters.AddWithValue("j",c.StateJson);cmd.ExecuteNonQuery();
        }
        using var box=new NpgsqlCommand("INSERT INTO settings VALUES('shared',10002,@b)",admin);
        box.Parameters.AddWithValue("b",JsonSerializer.SerializeToUtf8Bytes(cargo));box.ExecuteNonQuery();
    }
    else File.WriteAllText(Path.Combine(dir.FullName,"store.json"),Json(new{Characters=chars,
        AccountCargoCapacity=new{shared=1},AccountCargoItems=new{shared=Json(cargo)}}));
    var log=new FileLog(temp.FullName);
    CharStore Open()=>new(config,log,temp.FullName);
    var db=Open();
    Check(db.PostgresUp==pg,"storage mode");
    var server=new GameServer(config,db,log);
    const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
    var online=(ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",flags)!.GetValue(server)!;
    GameSession Player(int id)
    {
        var c=db.FindCharacter(id);
        return online[id]=new GameSession{Account=c.AccountId,Authed=true,Selected=c,Phase="Town",Town=38,Area=1,Stream=new MemoryStream()};
    }
    async Task Op(GameSession p,ushort op,byte[] body)=>await (Task)typeof(GameServer).GetMethod("DispatchAsync",flags)!
        .Invoke(server,[p.Stream,p,"test",op,body])!;
    long Qty(int id,int item)=>CharStore.GetInventory(db.FindCharacter(id)).Where(i=>i.ItemId==item).Sum(i=>i.Count);
    var a=Player(1);var peer=Player(2);var stranger=Player(5);
    await Op(a,160,[65,0,1,0,0,0,0,0,..GetBytes(10313064),0,0]);
    Check(Qty(1,10316041)==20,"invalid choice");
    var sequence=typeof(GameSession).GetField("EpicSequence",flags)!;
    sequence.SetValue(a,(ushort)41);
    for(int i=0;i<2;i++)await Op(a,160,[65,0,10,0,0,0,0,0,..GetBytes(10313231),0,0]);
    Check(Qty(1,10316041)==10,"replayed batch");
    sequence.SetValue(a,(ushort)42);
    await Op(a,160,[65,0,10,0,0,0,0,0,..GetBytes(10313231),0,0]);
    Check(db.EpicPieces(account).GetValueOrDefault(10313231u)==1000 && Qty(1,10313231)==0 && Qty(1,10316041)==0,"box credits");
    Check(peer.Stream.Length>0 && stranger.Stream.Length==0,"account-only sync");
    Check(db.MakeCatalogEpic(db.FindCharacter(8),101040587)==null && Qty(8,10099775)==18,"full bag");
    var results=await Task.WhenAll(new[]{2,3}.Select(id=>Task.Run(()=>db.MakeCatalogEpic(db.FindCharacter(id),101040587))));
    Check(results.Count(r=>r!=null)==1 && Qty(2,101040587)+Qty(3,101040587)==1 &&
        Qty(2,10099775)+Qty(3,10099775)==18 && Qty(2,10158124)+Qty(3,10158124)==18,"concurrent catalog");
    var old=db.FindCharacter(5);
    Check(db.CommitDisassembly(old,[9],[]).Row!=null && db.CommitDisassembly(old,[9],[]).Row==null,"duplicate disassembly");
    Check(db.EpicPieces("solo")[10313064] is >=90 and <=110 && db.EpicPieces(account).Count==0,"pieces isolation");
    var buyer=db.FindCharacter(10);
    var owner=db.FindCharacter(11);
    if(pg)
    {
        // Fail the last write after both character updates and verify transaction rollback.
        new NpgsqlCommand("ALTER TABLE settings ADD CONSTRAINT fail_piece_save CHECK(account_id <> 'buyer')",admin).ExecuteNonQuery();
        Check(db.CommitDisassembly(buyer,[9],[],true,owner,30).Row==null,"forced rollback");
        Check(db.FindCharacter(10)==buyer && db.FindCharacter(11)==owner && db.EpicPieces("buyer").Count==0,"rollback both characters");
        new NpgsqlCommand("ALTER TABLE settings DROP CONSTRAINT fail_piece_save",admin).ExecuteNonQuery();
    }
    Check(db.CommitDisassembly(buyer,[9],[],true,owner,30).Row!=null,"paid disassembly");
    Check(CharStore.GetGold(db.FindCharacter(10))==470 && CharStore.GetGold(db.FindCharacter(11))==130 &&
        db.EpicPieces("buyer")[10313064] is >=90 and <=110 && db.EpicPieces("vendor").Count==0,"shop isolation");
    Console.WriteLine("PASS customer fragments and shop fee");
    Console.WriteLine("PASS catalog, shared shards, isolated accounts, conflicting crafts and stale disassembly");
    var t=Player(4);
    await Op(t,549,[65,0,10,0,0,0,0,0,0]);
    Check(Qty(4,490022661)==2,"locked");
    await Op(t,549,[65,0,9,0,0,0,0,0,0]);
    Check(Qty(4,490022661)==1 && Qty(4,equipment)==1,"transport");
    Check(db.TransportEpic(db.FindCharacter(9),65,9).Row==null && Qty(9,490022661)==1,"full cargo");
    var restored=db.MoveAccountCargo(db.FindCharacter(9),false,0,10,1,equipment).Row;
    Check(restored!=null && CharStore.GetCraftState(restored)[10].Upgrade==11 &&
        CharStore.GetChangeAbility(restored)[10].Packed==1234 && CharStore.GetCraftState(restored)[10].EnchantCard==198 && CharStore.GetDurability(restored)[10]==17,"transfer attributes");
    Console.WriteLine("PASS stone, locks, full vault and cross-character gear");
    byte[] advance=[1,0,..GetBytes(10163130),..GetBytes(122)];
    var reset=Player(12);
    await Op(reset,1411,advance);
    Check(Qty(12,10163135)==0 && Qty(12,10163130)==0,"weekly reset");
    var m=Player(6);
    await Op(m,1411,advance);
    Check(Qty(6,101000747)==1 && Qty(6,10163135)==1,"legacy completion");
    var u=Player(7);
    await Op(u,1409,GetBytes(101000747));
    await Op(u,1412,[..GetBytes(10163131),1,0,..GetBytes(3137),..GetBytes(123),..GetBytes(50)]);
    Check(Qty(7,10163131)==1 && Qty(7,3137)==0,"catalyst");
    sequence.SetValue(u,(ushort)456);
    await Op(u,1411,advance);
    sequence.SetValue(u,(ushort)456);
    await Op(u,1411,advance);
    Check(Qty(7,10163135)==8,"duplicate processing sequence");
    sequence.SetValue(u,null);
    for(int i=0;i<7;i++)await Op(u,1411,advance);
    Check(Qty(7,10163135)==2 && Qty(7,10163130)==1,"weekly cap");
    Check(Open().EpicPieces("solo")[10313064] is >=90 and <=110 && Open().FindCharacter(7).StateJson==u.Selected.StateJson,"reload");
    Console.WriteLine($"PASS { (pg?"PostgreSQL":"file") } machine, weekly cap, completion and reload");
}
finally
{
    if(admin?.State==System.Data.ConnectionState.Open)
        new NpgsqlCommand($"DROP SCHEMA IF EXISTS {schema} CASCADE",admin).ExecuteNonQuery();
    temp.Delete(true);
}

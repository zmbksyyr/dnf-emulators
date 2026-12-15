using FreshRoot;
using System.Reflection;
using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;

var root = Directory.CreateTempSubdirectory("freshroot-check-").FullName;
Directory.CreateDirectory(root+"/state");
var cfg = new AppConfig();
cfg.Database.Port=1;
var log = new FileLog(root);
CharRow Row(int id,int cash)
{
    var j=JsonNode.Parse(CharStore.NewState(0,55))!.AsObject();
    j["cera"]=cash;
    return new CharRow(id,"mock",id-1,"test"+id,55,0,j.ToJsonString());
}
void Check(bool ok,string key){if(!ok)throw new Exception(key);}
var path=root+"/state/store.json";
File.WriteAllText(path,JsonSerializer.Serialize(new{Characters=new[]{Row(1,1000),Row(2,600)}}));
var store=new CharStore(cfg,log,root);
Check(!store.PostgresUp,"isolated file mode");
Check(store.AlignAccountCera()>0 && store.AlignAccountCera()==0,"one migration");
Check(Directory.GetFiles(root+"/state","*.bak").Length==1,"backup");
var wallet=store.GetAccountCera("mock");
Check(wallet==1000,"max");
var after=store.SetCera("mock",1,975,wallet);
Check(wallet-store.GetCera(after)==25 && store.GetCera(store.FindCharacter(2))==975,"spent and shared");
Check(store.SetCera("other",1,1)==null && store.SetCera("mock",1,0,wallet)==null,"ownership and stale balance");
after=store.BuySewingBasket(after,new uint[]{1999001});
Check(after!=null && store.GetCera(after)==675,"sewing");
store=new CharStore(cfg,log,root);
Check(store.AlignAccountCera()==0 && store.GetCera(store.FindCharacter(2))==675,"restart");
var server=new GameServer(cfg,store,log);
var s=new GameSession{Selected=after,Account="mock",Authed=true,Phase="Town"};
var flags=BindingFlags.Instance|BindingFlags.NonPublic;
((ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",flags)!.GetValue(server)!)[1]=s;
foreach(var id in new long[]{490710140,490016725,490021624})
{
    var add=store.AddInventoryItem("mock",1,id,2);
    s.Selected=add.Row;
    var b=new byte[19];
    BitConverter.GetBytes((ushort)add.Slot).CopyTo(b,0);
    b[7]=193;
    var completed=CharStore.GetCompletedQuests(s.Selected).Count;
    int seq=s.Seq;
    for(int i=0;i<(id==490021624?1:2);i++)
        await (Task)typeof(GameServer).GetMethod("HandleUseTicketAsync",flags)!.Invoke(server,new object[]{new MemoryStream(),s,b})!;
    var r=store.FindCharacter(1);
    Check(CharStore.GetInventory(r).Single(x=>x.ItemId==id).Count==1,"consume once");
    if(id==490021624)Check(CharStore.GetCompletedQuests(r).Count>completed,"quest");
    else Check(r.Level==(id==490710140?95:100) && s.Seq-seq>=8,"level and projection");
}
Console.WriteLine("PASS wallet, backup, restart, capsule, duplicate, projection, ticket");

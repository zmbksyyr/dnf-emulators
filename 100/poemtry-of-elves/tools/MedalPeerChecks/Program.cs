using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using FreshRoot;

static void Check(bool ok,string label)
{
    if (!ok) throw new InvalidOperationException(label);
}

static CharRow Player(int id, bool duplicate=false)
{
    var bag = new List<CharStore.MedalItem> {
        new(0,100344397,1,"0200000000000000"), new(1,100344398,1),
        new(56,90001,id+2), new(57,90002,1)
    };
    if (duplicate) bag.Add(new(56,90003,1));
    return new(id,$"account{id}",0,$"player{id}",100,0,
        JsonSerializer.Serialize(new { medal_inventory=bag }));
}

var temp = Directory.CreateTempSubdirectory("medal-peer-");
try
{
    var cfg=new AppConfig();
    cfg.Database.Port=0;
    var log=new FileLog(temp.FullName);
    var path=Directory.CreateDirectory(Path.Combine(temp.FullName,"state")).FullName;
    var a=Player(1);
    var b=Player(2);
    var invalid=Player(3,true);
    File.WriteAllText(Path.Combine(path,"store.json"),JsonSerializer.Serialize(new { Characters=new[]{a,b,invalid} }));
    var store=new CharStore(cfg,log,temp.FullName);
    Check(!store.PostgresUp,"isolated file store");
    var server=new GameServer(cfg,store,log);
    const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
    var online=(ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",flags)!.GetValue(server)!;
    GameSession Session(CharRow row) => new() { Selected=row, Account=row.AccountId, Authed=true, Phase="Town" };
    var first=online[1]=Session(a);
    var second=online[2]=Session(b);
    var move=typeof(GameServer).GetMethod("MoveMedalItemspace",flags)!;
    void Move(GameSession s,ushort from,ushort to) =>
        move.Invoke(server,[s,(byte)38,from,(byte)38,to,1u]);
    foreach(ushort slot in new ushort[]{0,56})
        Check(store.MoveMedal(a,38,slot,38,slot)==null,"same cell must not write");
    Check(store.MoveMedal(invalid,38,56,38,58)==null,"ambiguous bag");
    Check(store.FindCharacter(3)==invalid,"legacy records preserved");
    Check(store.MoveMedal(a,38,0,38,56)==null,"separate medal and gem ranges");
    Move(Session(a),0,1);
    first.Account=b.AccountId;
    Move(first,0,1);
    first.Account=a.AccountId;
    Check(store.FindCharacter(1)==a,"stale session or wrong account");
    await Task.WhenAll(Task.Run(()=>Move(first,0,1)),Task.Run(()=>Move(second,56,57)));
    Check(store.MoveMedal(a,38,0,38,2)==null,"stale snapshot");
    var current=store.FindCharacter(1)!;
    var attempts=await Task.WhenAll(
        Task.Run(()=>store.MoveMedal(current,38,1,38,2)),
        Task.Run(()=>store.MoveMedal(current,38,1,38,3)));
    Check(attempts.Count(r=>r!=null)==1,"one concurrent update per snapshot");
    var loaded=new CharStore(cfg,log,temp.FullName);
    foreach(var original in new[]{a,b})
    {
        var bag=CharStore.GetMedals(loaded.FindCharacter(original.Id)!);
        Check(bag.Count==4 && bag.Select(x=>x.Slot).Distinct().Count()==4,"unique slots");
        var medal=bag.Single(x=>x.Item==100344397);
        var gem=bag.Single(x=>x.Item==90001);
        Check(medal.Gems=="0200000000000000" && gem.Count==original.Id+2,"socket and stack preserved");
        Check(original.Id==1 ? medal.Slot is 2 or 3 && gem.Slot==56 :
            medal.Slot==0 && gem.Slot==57,"independent accounts after reload");
    }
    Console.WriteLine("PASS same cell, legacy duplicates, sessions, concurrent moves and reload");
}
finally { temp.Delete(true); }

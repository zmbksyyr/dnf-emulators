using FreshRoot;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;

static void Check(bool ok,string reason) { if(!ok) throw new Exception(reason); }
var temp=Directory.CreateTempSubdirectory("skin-test-");
try
{
    var cfg=new AppConfig();
    cfg.Database.Port=0;
    var log=new FileLog(temp.FullName);
    var catalog=SkinStorageCatalog.Current;
    var weapon=Enumerable.Range(27000,30000).First(id => catalog.IsWeaponCandidate((uint)id) && CharStore.WornSlotForEquipment(id)==11);
    Check(catalog.TryGetWeaponRecipe(1,out _,out var material,out var cost),"recipe");
    var data=JsonSerializer.Serialize(new {
        inventory=new long[][] { [9,weapon,1], [65,material,cost], [66,10158026,2] },
        equipment_craft=new Dictionary<int,CharStore.CraftState>{
            [9]=new(weapon,Upgrade:10,EnchantCard:55), [10]=new(weapon,Upgrade:5)
        }
    });
    var row=new CharRow(1,"skin",0,"hero",100,0,data);
    var dir=Directory.CreateDirectory(Path.Combine(temp.FullName,"state"));
    File.WriteAllText(Path.Combine(dir.FullName,"store.json"),JsonSerializer.Serialize(new{Characters=new[]{row}}));
    var db=new CharStore(cfg,log,temp.FullName);
    Check(!db.PostgresUp,"isolated storage");
    var server=new GameServer(cfg,db,log);
    var session=new GameSession{Authed=true,Account=row.AccountId,Selected=row,Phase="Town",Stream=new MemoryStream()};
    const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
    var players=(ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",flags)!.GetValue(server)!;
    players[1]=session;
    var original=db.GetAccountSkinState("skin");
    async Task Make(byte slot) => await (Task)typeof(GameServer).GetMethod("DispatchAsync",flags)!
        .Invoke(server,[session.Stream,session,"test",(ushort)1591,new byte[]{4,1,0,0,0,0,slot,0}])!;
    await Make(10);
    Check(db.FindCharacter(1).StateJson==data,"invalid slot");
    await Make(9);
    var saved=db.FindCharacter(1);
    Check(!CharStore.GetInventory(saved).Any(i=>i.ItemId==weapon || i.ItemId==material),"consume recipe");
    var craft=CharStore.GetCraftState(saved);
    Check(!craft.ContainsKey(9) && craft[10].Upgrade==5,"clear only consumed gear");
    await Make(9);
    Check(db.FindCharacter(1).StateJson==saved.StateJson,"replay");
    Check(!db.SaveAccountSkinState("skin",original),"stale account write");
    Check(db.CommitSkinChange(saved,data,"skin",original)==null,"stale account rollback");
    Check(db.CommitSkinChange(saved,data,"other",db.GetAccountSkinState("other"))==null,"account mismatch");
    var reload=new CharStore(cfg,log,temp.FullName);
    Check(reload.FindCharacter(1).StateJson==saved.StateJson,"character reload");
    Check(reload.GetAccountSkinState("skin").Owned.Single().SkinId==weapon &&
          reload.GetAccountSkinState("other").Owned.Count==0,"account isolation");
    byte[] voucher=new byte[19];
    voucher[0]=66;
    voucher[7]=200;
    for(int i=0;i<2;i++)
        await (Task)typeof(GameServer).GetMethod("DispatchAsync",flags)!
            .Invoke(server,[session.Stream,session,"test",(ushort)507,voucher])!;
    Check(CharStore.GetInventory(db.FindCharacter(1)).Single(i=>i.Slot==66).Count==1 &&
          db.GetAccountSkinState("skin").Owned.Any(i=>i.SkinId==30002),"voucher and duplicate");
    Console.WriteLine("PASS weapon skin recipe, metadata, replay, account conflicts, isolation and reload");
}
finally { temp.Delete(true); }

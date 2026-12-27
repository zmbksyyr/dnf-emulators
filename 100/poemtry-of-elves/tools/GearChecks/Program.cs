using FreshRoot;
using Npgsql;
using System.Text.Json;
using System.Collections.Concurrent;
using System.Reflection;
using static System.BitConverter;

static void Check(bool ok,string label){if(!ok)throw new Exception(label);}
var temp=Directory.CreateTempSubdirectory("gear-");
var config=new AppConfig();
bool pg=args.Length==1;
config.Database.Port=pg?55429:0;
config.Database.Username=Environment.UserName;
config.Database.Host=pg?args[0]:"localhost";
config.Database.Database="postgres";
var schema="gear_"+Guid.NewGuid().ToString("N");
string Json(object obj)=>JsonSerializer.Serialize(obj);
string account="shared";
CharRow Hero(int id,object state,string owner="shared")
{
    var root=System.Text.Json.Nodes.JsonNode.Parse(Json(state))!;
    root["job"]=0;root["level"]=100;
    return new(id,owner,id-1,"hero"+id,100,0,root.ToJsonString());
}
const int weapon=104010639, armor=100050927, old=100050817, product=100050952;
var chars=new[]{
    Hero(1,new{inventory=new int[][]{[9,weapon,1],[10,weapon,1],[65,490014785,2]},
        equipment_craft=new Dictionary<int,CharStore.CraftState>{{9,new(weapon,Upgrade:11,Forge:4,EnchantCard:198)},{10,new(weapon,Quality:77)}}}),
    Hero(2,new{inventory=new int[][]{[9,old,1],[10,armor,1],[121,10312876,50],[122,10313617,1]},
        equipment_craft=new Dictionary<int,CharStore.CraftState>{{9,new(old,Upgrade:11)}}}),
    Hero(3,new{inventory=new int[][]{[9,weapon,1],[121,10316033,1],[122,10312876,50],[123,10309021,10]}}),
    Hero(4,new{gold=5000000,skill_switch=new{skill=22,slots=new Dictionary<int,object>{
        {13,new{list=0,slot=9,item=product}}}},inventory=new int[][]{[9,product,1],[121,10313659,20],[65,10305815,1],[122,10319636,327]}}),
    Hero(5,new{gold=5000000,inventory=new int[][]{[9,weapon,1],[121,10319635,15],[122,3037,10],[123,10319615,330]},
        change_ability=new Dictionary<int,int[]>{{9,[weapon,1]}}},"other"),
    Hero(6,new{gold=9000000,inventory=new int[][]{[9,weapon,1],[121,3037,100],[122,3326,500]}}),
    Hero(7,new{gold=9000000,inventory=new int[][]{[9,weapon,1],[121,3242,10]},
        equipment_craft=new Dictionary<int,CharStore.CraftState>{{9,new(weapon,Type:1)}}}),
    Hero(8,new{gold=9000000,inventory=new int[][]{[9,weapon,1],[121,3037,100],[122,3326,500]},
        sort_lock=new Dictionary<int,int>{{121,1},{122,1}}}),
    Hero(9,new{inventory=new int[][]{[9,100150773,1],[10,400150171,1],[121,10312876,50],[122,10309021,10]},
        equipment_craft=new Dictionary<int,CharStore.CraftState>{{10,new(400150171,Quality:91)}},
        durability=new Dictionary<int,int>{{10,12}}}),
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
    object Call(string name,params object[] args)
    {
        var res=typeof(CharStore).GetMethod(name,flags)!.Invoke(db,args);
        if(res==null)Console.WriteLine(name+" rejected "+args.LastOrDefault());
        return res;
    }
    CharRow Read(int id)=>db.FindCharacter(id);
    CharStore.CraftState Gear(int id,int slot=9)=>CharStore.GetCraftState(Read(id)).GetValueOrDefault(slot);
    var a=Player(1);
    byte[] request=[9,0,..GetBytes(weapon),10,0,..GetBytes(weapon),..GetBytes(490014785)];
    await Op(a,1722,request);
    await Op(a,1722,request);
    Check(Gear(1).Upgrade==0 && Gear(1,10) is {Inherited:true,Upgrade:11,Quality:77,Forge:4,EnchantCard:198}
        && Qty(1,490014785)==1,"same-ID inheritance and retry");
    Check(Call("CarveEquipment",Read(2),false,(ushort)9,(uint)old,(ushort)10,(uint)armor,false,false,null)!=null &&
        Gear(2,10) is {Upgrade:10,Inherited:true} && Gear(2).Upgrade==0 && Qty(2,10313617)==0,"engraving");
    Check(Call("CombineEquipment",Read(3),(ushort)9,(uint)weapon,(ushort)121,10316033u,false,null)!=null &&
        Qty(3,10316033)==0 && Gear(3).Fusion.Item==10316033,"fusion");
    var fusionUser=Player(3);
    var packet=(byte[])typeof(GameServer).GetMethod("ProjectCraftPacket",BindingFlags.Static|BindingFlags.NonPublic)!
        .Invoke(null,[fusionUser,(byte)0,(ushort)14,Packets.UpdateItem14(9,weapon,1,null,null)])!;
    Check((packet[126]&4)!=0 && ToUInt32(packet,127)==10316033,"fusion packet");
    var worn=db.CommitEquipmentMove(Read(3),[(11,weapon)],[],9,11);
    Check(worn!=null && Gear(3,65547)?.Fusion?.Item==10316033,"wear fusion");
    Check(db.CommitEquipmentMove(worn,[],[(9,weapon,1)],9,11)!=null && Gear(3)?.Fusion?.Item==10316033,"remove fusion");
    Check(db.CommitDisassembly(Read(3),[9],[]).Row==null,"fused disassembly");
    Check(Call("SplitEquipment",Read(3),(ushort)9,(uint)weapon,false,null)!=null && Qty(3,10316033)==1 &&
        Gear(3).Fusion==null && Qty(3,10312876)==0 && Qty(3,10309021)==0,"split");
    Check(db.UseReinforceTicket(Read(4),0,9,product,65)==null,"remodel ticket isolation");
    Check(Call("RemodelProduct",Read(4),(byte)0,(ushort)9,(uint)product,(ushort)121,null)!=null &&
        Qty(4,10313659)==15 && CharStore.GetGold(Read(4))<5000000,"remodel price");
    Check(Call("ChangeProductLight",Read(4),(byte)0,(ushort)9,(uint)product,100051087u,Gear(4).Upgrade,null)!=null &&
        Qty(4,10319636)==10 && Gear(4).Item==100051087,"light upgrade");
    Check(CharStore.ProjectSkillSwitch(Read(4)).Rows.Single().Item==100051087,"registered gear follows upgrade");
    Check(Call("ChangeProductLight",Read(4),(byte)0,(ushort)9,100051087u,100051087u,null,null)!=null &&
        Qty(4,10319636)==0 && CharStore.GetChangeAbility(Read(4))[9].Item==100051087,"light reroll");
    Check(Call("CombineEquipment",Read(9),(ushort)9,100150773u,(ushort)10,400150171u,true,null)!=null &&
        Gear(9).Fusion.Source.Quality==91,"Ozma fusion");
    Check(Call("SplitEquipment",Read(9),(ushort)9,100150773u,true,null)!=null &&
        Gear(9,10).Quality==91 && CharStore.GetDurability(Read(9))[10]==12,"Ozma restore");
    var peer=Player(5);
    await Op(peer,1923,[0,9,0,122,0,5]);
    Check(Qty(5,3037)==10 && CharStore.GetGold(Read(5))==5000000,"invalid material");
    await Op(peer,1923,[0,9,0,121,0,5]);
    Check(Qty(5,10319635)==13 && CharStore.GetGold(Read(5))==4900000 &&
        CharStore.GetChangeAbility(Read(5))[9].Packed==5,"selected option");
    var sequence=typeof(GameSession).GetField("EpicSequence",flags)!;
    for(int i=0;i<2;i++){
        sequence.SetValue(peer,(ushort)42);
        await Op(peer,1854,[0,9,0,..GetBytes(weapon),0,0,0,0]);
    }
    Check(Qty(5,10319615)==165 && CharStore.GetGold(Read(5))==4880000,"preview replay");
    await Op(a,1855,[9,0,..GetBytes(weapon)]);
    Check(CharStore.GetChangeAbility(Read(1)).Count==0,"session isolation");
    var pending=typeof(GameSession).GetField("PendingChangeAbility",flags)!;
    Check(pending.GetValue(peer)!=null,"pending retained by owner");
    await Op(peer,1855,[9,0,..GetBytes(weapon)]);
    Check(pending.GetValue(peer)==null,"confirmation consumed");
    Check(CharStore.GetChangeAbility(Read(5))[9].Packed>0,"preview confirmation");
    var initial=Read(6);
    var attempts=await Task.WhenAll(Enumerable.Range(0,6).Select(_=>Task.Run(()=>
        db.AmplifyEquipment(initial,0,0,9,weapon,121))));
    Check(attempts.Count(x=>x!=null)==1 && Qty(6,3037)==90,"single winner reinforcement");
    Check(db.ForgeWeapon(Read(6),0,9,weapon,122)!=null && Qty(6,3326)<500,"forge");
    Check(db.AmplifyEquipment(Read(7),1,0,9,weapon,121)!=null && Qty(7,3242)==9,"amplify");
    Check(db.AmplifyEquipment(Read(8),0,0,9,weapon,-1)==null && db.ForgeWeapon(Read(8),0,9,weapon,-1)==null &&
        Qty(8,3037)==100 && Qty(8,3326)==500,"locked automatic costs");
    Check(Open().FindCharacter(1).StateJson==Read(1).StateJson,"reload");
    Console.WriteLine($"PASS {(pg?"PostgreSQL":"file")} gear, replay, session isolation and concurrent settlement");
}
finally
{
    if(admin?.State==System.Data.ConnectionState.Open)
        new NpgsqlCommand($"DROP SCHEMA IF EXISTS {schema} CASCADE",admin).ExecuteNonQuery();
    temp.Delete(true);
}

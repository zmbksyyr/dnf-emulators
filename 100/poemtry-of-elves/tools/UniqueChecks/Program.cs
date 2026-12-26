using FreshRoot;
using System.Text.Json;
static void Check(bool v,string label){if(!v)throw new Exception(label);}
CharRow? female=null,angel=null;var parts=UniqueAvatars.Parts;
Check(parts.Count==344,"catalog");
int[] jobs=[0,11,7,1,2,5,8,3,4,14,6,12,13,15,9,10];
foreach(var season in new[]{1,2})
for(byte category=0;category<16;category++)
{
    var job=jobs[category];
    int box=season==1?490708162:490708161;
    var row=new CharRow(1,"fixture",0,"hero",100,job,JsonSerializer.Serialize(new { inventory=season==1 ? new[]{new[]{65,box,1},new[]{367,490707211,14}} : new[]{new[]{65,box,1}} }));
    var ids=parts.Where(p=>p.Value.Season==season && AvatarOptionRules.CanWear(row,p.Key,AvatarOptionRules.Default(p.Key))).Select(p=>p.Key).ToArray();
    Check(ids.Length==8 && ids.Select(GiftCatalog.AvatarSlot).Distinct().Count()==8,$"parts {job}");
    byte[] body=new byte[42];body[0]=65;body[2]=1;body[6]=category;
    for(int i=0;i<8;i++)BitConverter.GetBytes((uint)ids[i]).CopyTo(body,8+4*i);
    var plan=GiftCatalog.Build(row,body,160,123456);
    // The exchange already charged the vouchers. Opening a purchased box must not charge them twice.
    if(season==1)Check(plan.Inventory.Single().ItemId==490707211 && plan.Inventory.Single().Count==14,"exchange vouchers preserved");
    Check(plan.Avatars.Count==8 && plan.Inventory.Count==(season==1?1:0) && !plan.Inventory.Any(i=>i.ItemId==box),"open");
    var worn=plan.Avatars.Select(a=>new long[]{GiftCatalog.AvatarSlot(a.ItemId),a.ItemId,3,123456,a.Ability}).ToArray();
    var equipped=row with {StateJson=JsonSerializer.Serialize(new {worn_avatars=worn})};
    Check(UniqueAvatars.Equipped(equipped)==(8,parts[ids[0]].Effect),"set effect");
    if(job==11&&season==1)female=equipped; if(job==11&&season==2)angel=equipped;
    var session=new GameSession{Selected=equipped,Phase="Town"};
    byte[] request=new byte[20],summary=S100LogBytes.TownUserInfo637.ToArray();
    foreach(byte action in new byte[]{1,2,3,2,1,3}){
        request[16]=action;
        Check(UniqueAvatars.RequestBeast(session,request),"season gate");
        UniqueAvatars.FillBeast(summary,session);
        Check(summary[136]==action&&summary[137]==(season-1)*14+(category switch {14=>0,15=>7,_=>category}),"beast profile");
    }
    if(job==11 && season==2){
        session.Selected=female;UniqueAvatars.FillBeast(summary,session);
        Check(summary[136]==1&&summary[137]==1,"switch resets transform");
        session.Selected=equipped;
    }
    session.Phase="Dungeon";Check(!UniqueAvatars.RequestBeast(session,request),"town only");
    session.Phase="Town";request[16]=4;
    Check(!UniqueAvatars.RequestBeast(session,request)&&!UniqueAvatars.RequestBeast(session,request[..19]),"invalid action");
    session.Selected=row;UniqueAvatars.FillBeast(summary,session);
    Check(summary[136]==0&&summary[137]==255&&session.BeastAction==0,"unequip reset");
    foreach(var a in plan.Avatars){
        Check(AvatarOptionRules.CanWear(row,a.ItemId,a.Ability),"option");
        Check(!AvatarOptionRules.CanWear(row,a.ItemId,255),"invalid ability");
        Check(!AvatarOptionRules.CanWear(row with{Job=job==0||job==9?1:0},a.ItemId,a.Ability),"job");
        Check(parts[parts[a.ItemId].Other].Other==a.ItemId,"pair");
    }
}
Console.WriteLine("PASS 32 full sets, jobs, options, exchange pairs");
var root=Path.Combine(Path.GetTempPath(),"unique-"+Guid.NewGuid());
Directory.CreateDirectory(Path.Combine(root,"state"));
var hero=new CharRow(1,"local",0,"fixture",100,0,"""{"inventory":[[65,490710395,1]],"avatar_inventory":[[2,401550200,3,123456,1,4]]}""");
File.WriteAllText(Path.Combine(root,"state/store.json"),JsonSerializer.Serialize(new{Characters=new[]{hero}}));
var cfg=new AppConfig();cfg.Database.Host="127.0.0.1";cfg.Database.Port=1;
var store=new CharStore(cfg,new FileLog(root),root);
var result=store.ExchangeUniqueAvatar(hero,2,401550200)!;
Check(CharStore.GetAvatarInventory(result).Single()==(2,401550235L,3,123456L,1L,4),"converted");
Check(!CharStore.GetInventory(result).Any(i=>i.ItemId==490710395),"ticket");
Check(store.ExchangeUniqueAvatar(result,2,401550235)==null && store.ExchangeUniqueAvatar(hero,2,401550200)==null,"duplicate");
Console.WriteLine("PASS ticket, conversion, stale state, duplicate");

System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
var game=new GameServer(cfg,store,new FileLog(root));
var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
var state=System.Text.Json.Nodes.JsonNode.Parse(female!.StateJson)!.AsObject();
state["expert_job_type"]=3;
state["expert_job_exp"]=47;
state["worn_avatars"]!.AsArray().Add(new System.Text.Json.Nodes.JsonArray(9,401590162,3,123456,0));
var actor=female with {StateJson=state.ToJsonString(),Name="test"};
using var stream=new MemoryStream();
var live=new GameSession{Selected=actor,Account=actor.AccountId,Authed=true,Phase="Town",Stream=stream};
var online=(System.Collections.Concurrent.ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",flags)!.GetValue(game)!;
online[actor.Id]=live;
foreach(byte step in new byte[]{2,3,2,1}){
    var body=new byte[20];body[16]=step;stream.SetLength(0);
    await (Task)typeof(GameServer).GetMethod("HandleBeastAsync",flags)!.Invoke(game,[stream,live,body])!;
    var info=(byte[])typeof(GameServer).GetMethod("UserInfo637For",flags)!.Invoke(game,[live,(byte)2,false])!;
    Check(stream.Length>info.Length && info.Length==641 && info[136]==step && info[137]==1 && info[581]==3 && BitConverter.ToInt32(info,582)==47,"female action plus aura and disjointer");
}
Console.WriteLine("PASS 1786 summon/ride/dismount/dismiss + female aura + profession");
live.Selected=angel! with {Name="test"};
foreach(byte step in new byte[]{2,3,2,1}){
    var body=new byte[20];body[16]=step;stream.SetLength(0);
    await (Task)typeof(GameServer).GetMethod("HandleBeastAsync",flags)!.Invoke(game,[stream,live,body])!;
    var info=(byte[])typeof(GameServer).GetMethod("UserInfo637For",flags)!.Invoke(game,[live,(byte)2,false])!;
    Check(stream.Length>info.Length && info[136]==step && info[137]==15,"female season 2 transform");
}
Console.WriteLine("PASS female second set 1786 summon/transform/revert/dismiss");

{
    long[] gale=[412550318,412560226,412570182,412500277,412510243,412540248,412520229,412530208];
    var model=new CharRow(9,"isolated",0,"test",80,11,"{}");
    var wear=gale.Select((item,slot)=>new long[]{slot,item,3,123456,AvatarOptionRules.Default(item)}).ToArray();
    foreach(var a in wear){
        Check(parts[a[1]].Season==3 && parts[a[1]].Other==0 && GiftCatalog.AvatarSlot(a[1])==a[0],"gale slot");
        Check(AvatarOptionRules.CanWear(model,a[1],(int)a[4])&&!AvatarOptionRules.CanWear(model with{Job=0},a[1],(int)a[4]),"gale job");
    }
    CharRow Worn()=>model with{StateJson=JsonSerializer.Serialize(new{worn_avatars=wear})};
    Check(UniqueAvatars.Equipped(Worn())==(8,1040),"gale eight pieces");
    var testSession=new GameSession{Selected=Worn(),Phase="Town"};
    var request3=new byte[20];request3[16]=2;
    foreach(byte action in new byte[]{2,3,1}){
        request3[16]=action;
        Check(UniqueAvatars.RequestBeast(testSession,request3),"Gale action");
        var summary=new byte[140];UniqueAvatars.FillBeast(summary,testSession);
        Check(summary[136]==action && summary[137]==29 && testSession.BeastSet==1040,"Gale wire");
    }
    testSession.Phase="Dungeon";
    var galeDungeon=(byte[])typeof(GameServer).GetMethod("DungeonUserInfo637For",flags)!.Invoke(game,[testSession,false])!;
    Check(galeDungeon[136]==1 && galeDungeon[137]==29,"Gale dungeon");
    Check(!UniqueAvatars.RequestBeast(testSession,request3),"town action limited to town");
    testSession.Phase="Town";
    foreach(long coat in new long[]{412500150,412500151,412500183}){
        wear[3][1]=coat;Check(UniqueAvatars.Equipped(Worn()).Effect==0,"no mixed set");
        testSession.Selected=Worn();Check(!UniqueAvatars.RequestBeast(testSession,request3),"no mixed riding");
    }
    Check(parts[412500151].Season==0 && parts[412500150].Other==412500183,"clone and original exchange");
    long[] clones=[412550192,412560118,412570084,412500151,412510125,412540126,412520110,412530102];
    foreach(int offset in new[]{0,-1}){
        wear=clones.Select((id,slot)=>new long[]{slot,id+offset,3,123456,AvatarOptionRules.Default(id+offset)}).ToArray();
        int effect=offset==0?0:1009;
        Check(UniqueAvatars.Equipped(Worn())==(8,effect),"female clone/original");
        testSession=new GameSession{Selected=Worn(),Phase="Town"};
        foreach(byte action in new byte[]{2,3,2,1}){
            request3[16]=action;
            Check(UniqueAvatars.RequestBeast(testSession,request3)==(offset!=0),"clone/original action");
            var data=new byte[140];UniqueAvatars.FillBeast(data,testSession);
            Check(offset==0 ? data[136]==0 && data[137]==255 : data[136]==action && data[137]==1,"clone/original type");
        }
        testSession.Phase="Dungeon";
        var dungeon=(byte[])typeof(GameServer).GetMethod("DungeonUserInfo637For",flags)!.Invoke(game,[testSession,false])!;
        Check(dungeon[137]!=29,"first and clone dungeon isolation");
        wear[0][1]=clones[0]-1-offset;
        Check(UniqueAvatars.Equipped(Worn()).Effect==0,"no mixed clone/original");
    }
    Console.WriteLine("PASS female clone and first original town + dungeon");
    Console.WriteLine("PASS Gale set 1040, job, slot, isolation from clones and both original sets");
}

{
    foreach(long target in new long[]{412510125,412510243}){
    var dir=Directory.CreateTempSubdirectory("gale-").FullName;
    Directory.CreateDirectory(Path.Combine(dir,"state"));
    const long src=412510228;
    var sample=new CharRow(1,"local",0,"test",85,11,JsonSerializer.Serialize(new {
        job=11,level=85,equipment=new[]{new long[]{4,src},new long[]{11,CharStore.StarterWeaponForJob(11)}},
        worn_avatars=new[]{new long[]{4,src,3,111,AvatarOptionRules.Default(src)}},
        avatar_inventory=new[]{new long[]{7,target,3,222,1,AvatarOptionRules.Default(target)}}
    }));
    File.WriteAllText(Path.Combine(dir,"state/store.json"),JsonSerializer.Serialize(new {Characters=new[]{sample}}));
    CharStore Open()=>new CharStore(cfg,new FileLog(dir),dir);
    var db=Open();var server=new GameServer(cfg,db,new FileLog(dir));
    var user=new GameSession{Selected=db.FindCharacter(1),Account="local",Phase="Town",Authed=true};
    void Move(byte from,ushort at,byte to,ushort dest){
        var moved=typeof(GameServer).GetMethod("MoveAvatarItemspace",flags)!.Invoke(server,[user,from,at,to,dest,1u]);
        Check((bool)moved!.GetType().GetProperty("Ok")!.GetValue(moved)!,moved.ToString()!);
        user.Selected=db.FindCharacter(1);
    }
    Move(1,7,3,4);
    var saved=db.SortAvatarInventory(user.Selected,0);
    user.Selected=Open().FindCharacter(1);
    Check(target==412510125 ? AvatarLooks.Resolve(user.Selected).Single()==(4,(uint)src) : !AvatarLooks.Resolve(user.Selected).Any(),"look after sort/reload");
    Check(CharStore.GetWornAvatars(user.Selected).Single()==(4,target,3,222,AvatarOptionRules.Default(target)),"original attributes");
    Check(CharStore.GetAvatarInventory(user.Selected).Single().ItemId==src,"source retained");
    bool linked=target==412510125;
    uint visual=(uint)(linked?src:target);
    var before=user.Selected.StateJson;
    var detail=(byte[])typeof(GameServer).GetMethod("DungeonUserInfo549For",flags)!.Invoke(server,[user])!;
    Check(detail[134]==4 && BitConverter.ToUInt32(detail,135)==visual &&
        BitConverter.ToUInt16(detail,144)==AvatarOptionRules.Default(target) &&
        (BitConverter.ToUInt32(detail,148)==src)==linked,"dungeon visual with original ability");
    foreach(bool town in new[]{true,false})
    foreach(bool peer in new[]{false,true}){
        var info=(byte[])typeof(GameServer).GetMethod(town?"UserInfo637For":"DungeonUserInfo637For",flags)!.Invoke(server,town?[user,(byte)2,peer]:[user,peer])!;
        int pos=157+BitConverter.ToInt32(info,147)+4*25;
        Check(BitConverter.ToUInt32(info,pos+1)==(town?target:visual) &&
              (BitConverter.ToUInt32(info,pos+12)==src)==linked,"town and dungeon clone link for self and peer");
    }
    Check(user.Selected.StateJson==before,"appearance projection preserves equipment");
    var tmp=System.Text.Json.Nodes.JsonNode.Parse(user.Selected.StateJson)!;
    tmp["avatar_inventory"]=new System.Text.Json.Nodes.JsonArray();
    Check(!AvatarLooks.Resolve(user.Selected with{StateJson=tmp.ToJsonString()}).Any(),"missing source");
    Move(3,4,1,9);Move(1,9,3,4);
    Check(!AvatarLooks.Resolve(user.Selected).Any()&&CharStore.GetWornAvatars(user.Selected).Single().ItemId==target,"clear look");
    Console.WriteLine("PASS swap, reload, actor packets and clear "+target);
    }
}

{
    // 克隆装扮识别只看 PVF 的 [item category] 是否含 clear avatar token，不按名称或固定编号。
    var staticFlags=System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic;
    var parse=typeof(EquipmentCatalog).GetMethod("ParseRow",staticFlags)!;
    object Row(string text)=>parse.Invoke(null,new object[]{123456,text})!;
    string Category(object row)=>row.GetType().GetField("Category")!.GetValue(row) as string ?? "";
    Check(Category(Row("[equipment type]\n`[coat avatar]` 0\n[item category]\n`clear avatar`\n[/item category]\n"))=="clear avatar","clone category parsed");
    Check(Category(Row("[equipment type]\n`[coat avatar]` 0\n[item category]\n`avatar`\n[/item category]\n"))=="avatar","normal category parsed");
    Check(Category(Row("[equipment type]\n`[coat avatar]` 0\n"))=="","missing category stays empty");
    Console.WriteLine("PASS clone avatar category parsing");
}

using FreshRoot;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using static System.BitConverter;
System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
var flags=BindingFlags.Instance|BindingFlags.NonPublic;
void Check(bool b,string msg){Console.WriteLine((b?"PASS ":"FAIL ")+msg);if(!b)Environment.ExitCode=1;}
var root=Directory.CreateTempSubdirectory("AvatarAudit-").FullName;
Directory.CreateDirectory(root+"/state");
var cards=new[]{490706392,490707221,490708652,490710886};
var avs=new List<CharRow>();
for(int i=1;i<=14;i++){
 int card=cards[(i-1)%4],slot=CharStore.CategoryRange(card).Start;
 var st=JsonNode.Parse(CharStore.NewState(11,100,52));
 st["inventory"]=JsonSerializer.SerializeToNode(new[]{new[]{slot,card,i==14?1:2}});
 var item=i switch{<=4=>112520005,6 or 8=>412520143,11=>412520110,_=>412520109};
 st["avatar_inventory"]=JsonSerializer.SerializeToNode(new object[]{new object[]{2,item,i==9?1:3,1760000000,1,i<=4?0:2,i<=4?"":"010000000000020000000000"}});
 if(i==3||i==10)st["avatar_locks"]=JsonNode.Parse("{\"2\":1}");
 if(i==13)st["avatar_inventory"][0].AsArray().RemoveAt(6);
 avs.Add(new CharRow(i,"sim"+i,0,"sim"+i,100,11,st.ToJsonString()));
}
File.WriteAllText(root+"/state/store.json",JsonSerializer.Serialize(new{Characters=avs}));
var cfg=new AppConfig();cfg.Database.Host="127.0.0.1";cfg.Database.Port=1;
var log=new FileLog(root);var db=new CharStore(cfg,log,root);
var game=new GameServer(cfg,db,log,table:ChannelTable.Load(Path.GetFullPath("channel_info.etc"),log));
var online=(ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",flags).GetValue(game);
foreach(var row in avs){
 int i=row.Id;var s=online[i]=new GameSession{Account=row.AccountId,Selected=db.FindCharacter(i),Authed=true,GamePort=10019,Peer=i+2,Stream=new MemoryStream(),Phase="Town",Town=14};
 async Task Op(ushort op,byte[] body)=>await (Task)typeof(GameServer).GetMethod("DispatchAsync",flags).Invoke(game,new object[]{s.Stream,s,"audit",op,body});
 var a=CharStore.GetAvatarInventory(row).Single();
 if(i<=4){
 if(i==2||i==4){
 var b=GetBytes((ushort)2).Concat(GetBytes((uint)a.ItemId)).ToArray();
 await Op(202,b);
 }else{
 var r=new List<byte>{8,1,16,2,24};uint x=(uint)a.ItemId;while(x>=128){r.Add((byte)(x|128));x>>=7;}r.Add((byte)x);r.AddRange([32,1]);var p=new List<byte>{16,1,26,(byte)r.Count};p.AddRange(r);p.AddRange([32,0]);await Op(18,GetBytes(p.Count).Concat(p).Append((byte)0).ToArray());}
 Check(CharStore.GetAvatarInventory(db.FindCharacter(i)).Count==(i==3?1:0),"chest "+i);
 continue;}
 var card=CharStore.GetInventory(row).Single();var open=new byte[15];GetBytes((ushort)card.Slot).CopyTo(open,0);GetBytes((uint)card.ItemId).CopyTo(open,7);
 await Op(44,open); Check(CharStore.GetInventory(db.FindCharacter(i)).Single().Count==card.Count,"open keeps ticket "+i);
 var b507=new byte[19];GetBytes((ushort)card.Slot).CopyTo(b507,0);b507[7]=65;b507[11]=1;b507[15]=2;
 if(i==12)b507[11]=3;
 await Op(507,b507);await Op(507,b507);
 var after=db.FindCharacter(i);var outfit=CharStore.GetAvatarInventory(after).Single();
 bool ok=i is 5 or 7 or 8 or 13 or 14;
 Check(outfit.ItemId==(ok?412520110:a.ItemId)&&outfit.Ability==a.Ability&&outfit.PurchasedAt==a.PurchasedAt&&CharStore.GetInventory(after).Sum(x=>x.Count)==(i==14?0:ok?1:2)&&JsonNode.Parse(after.StateJson)["avatar_inventory"][0].AsArray().Last().ToString()==JsonNode.Parse(row.StateJson)["avatar_inventory"][0].AsArray().Last().ToString(),$"clone {i} card={card.ItemId} slot={card.Slot} item={outfit.ItemId}");
}

var reload=new CharStore(cfg,log,root);
Check(CharStore.GetAvatarInventory(reload.FindCharacter(14)).Single().ItemId==412520110 && !CharStore.GetInventory(reload.FindCharacter(14)).Any(),"reload last ticket");
Check(CharStore.GetAvatarInventory(reload.FindCharacter(1)).Count==0 && CharStore.GetAvatarInventory(reload.FindCharacter(2)).Count==0,"reload chest removal");

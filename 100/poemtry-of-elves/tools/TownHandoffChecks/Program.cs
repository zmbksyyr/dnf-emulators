using FreshRoot;
using System.Collections.Concurrent;
using System.Reflection;
using static System.BitConverter;

System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
var root=Directory.CreateTempSubdirectory("TownHandoff-").FullName;
Directory.CreateDirectory(root+"/state");
if(args.Length>0)File.Copy(args[0],root+"/state/store.json");
var cfg=new AppConfig();cfg.Database.Host="127.0.0.1";cfg.Database.Port=1;
var log=new FileLog(root);
var store=new CharStore(cfg,log,root);
var server=new GameServer(cfg,store,log,table:ChannelTable.Load(Path.GetFullPath("channel_info_s100.etc"),log));
var flags=BindingFlags.Instance|BindingFlags.NonPublic;
var online=(ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",flags).GetValue(server);
Task Call(string method,params object[] values)=>(Task)typeof(GameServer).GetMethod(method,flags).Invoke(server,values);
Task Sync(GameSession s,ushort op,byte[] body)=>Call("SyncTownPresenceAsync",s,op,body,false);
void Check(bool ok,string error){if(!ok)throw new Exception(error);}
GameSession Player(int id){
 var c=store.FindCharacter(id) ?? new CharRow(id,"sim"+id,0,"sim"+id,100,3,CharStore.NewState(3,100,51));
 return new GameSession{Authed=true,Selected=c,Account=c.AccountId,Stream=new MemoryStream(),Phase="Town",GamePort=20012,Town=67,Area=1,X=891,Y=291,Dir=5,BackpackInitSent=true};
}
foreach(ushort op in new ushort[]{35,623,0}){
 var viewer=Player(1);var peer=Player(6);
 online[1]=viewer;online[6]=peer;
 peer.ChannelEntryAreaPending=true;
 peer.TownPeerPositionDeadline=Environment.TickCount64+10000;
 var sink=(MemoryStream)viewer.Stream;
 await Sync(peer,4,[]);
 await Sync(viewer,120,[]);
 await Sync(peer,35,new byte[6]);
 var zero=Convert.FromHexString("00000000056800");
 await Call("DispatchAsync",peer.Stream,peer,"test",(ushort)35,zero);
 await Sync(peer,35,zero);
 Check(peer.X==891 && peer.Y==291 && peer.ChannelEntryAreaPending && peer.TownPeerPositionDeadline!=0,"zero handoff");
 Check(sink.Length==0 && !viewer.KnownTownActors.ContainsKey(6),"premature appearance");
 async Task Move(ushort code,ushort x){
  byte[] data=new byte[code==35?7:13];
  GetBytes(x).CopyTo(data,0);GetBytes((ushort)276).CopyTo(data,2);data[4]=3;
  await Call("DispatchAsync",peer.Stream,peer,"test",code,data);
  await Sync(peer,code,data);
 }
 if(op==0){peer.TownPeerPositionDeadline=Environment.TickCount64-1;await Sync(peer,0,[]);}
 else {await Move(op,512);Check(peer.X==512 && peer.Y==276 && !peer.ChannelEntryAreaPending,"position");}
 var snapshot=Wire.EncodeServer(0,24,2,GameServer.TownAreaUsers(viewer,[peer]));
 Check(viewer.Seq==3 && sink.ToArray().AsSpan().EndsWith(snapshot),"expected two actor frames and one landing snapshot");
 await Move(35,519);
 Check(viewer.Seq==4 && sink.ToArray().AsSpan().EndsWith(Wire.EncodeServer(0,22,3,[6,0,7,2,20,1,3,0,0])),"normal movement");
 peer.GamePort=20013;
 await Sync(peer,0,[]);
 Check(!viewer.KnownTownActors.ContainsKey(6) && viewer.Seq==6,"leave");
 Console.WriteLine($"PASS entry={op}, landing once, normal movement and channel departure");
}

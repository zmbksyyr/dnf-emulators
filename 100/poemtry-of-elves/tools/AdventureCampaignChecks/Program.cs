using FreshRoot;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using static System.BitConverter;
System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
var root=Directory.CreateTempSubdirectory("Campaign-").FullName;
Directory.CreateDirectory(root+"/state");
var path=root+"/state/store.json";
var rows=new[]{new CharRow(1,"a",0,"test",100,3,CharStore.NewState(3,100,51)),
              new CharRow(6,"b",0,"other",100,3,CharStore.NewState(3,100,51))};
File.WriteAllText(path,JsonSerializer.Serialize(new{Characters=rows,AdventureGroups=new{a="first",b="second"},
    AdventureLedgers=new{a="""{"Hires":[{"Id":1,"Grade":1,"Job":3,"Grow":3}]}"""}}));
var cfg=new AppConfig();cfg.Database.Host="127.0.0.1";cfg.Database.Port=1;
var log=new FileLog(root);var db=new CharStore(cfg,log,root);
var table=ChannelTable.Load(Path.GetFullPath("channel_info.etc"),log);
var server=new GameServer(cfg,db,log,table:table);
var flags=BindingFlags.NonPublic|BindingFlags.Instance;
var online=(ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",flags).GetValue(server);
foreach(var c in rows)online[c.Id]=new GameSession{Stream=new MemoryStream(),Selected=db.FindCharacter(c.Id),Phase="Town",Account=c.AccountId,GamePort=20012,Authed=true};
var a=online[1]; var b=online[6];
void Check(bool ok,string what){if(!ok)throw new Exception(what);}
byte[] Start(int stage,int character=1,int difficulty=0){
 var body=new byte[68];GetBytes(1+(stage-1)/50).CopyTo(body,0);
 GetBytes(stage+difficulty*10000).CopyTo(body,4);GetBytes(difficulty).CopyTo(body,12);
 if(character>0){GetBytes(1).CopyTo(body,24);GetBytes(character).CopyTo(body,28);}
 if(character<0)GetBytes(-character).CopyTo(body,20);
 return body;
}
async Task Op(GameSession p,ushort op,byte[] body,bool ok=true){
 var stream=(MemoryStream)p.Stream;stream.SetLength(0);
 await (Task)typeof(GameServer).GetMethod("DispatchAsync",flags).Invoke(server,[stream,p,"sim",op,body]);
 if(op==1794&&ok){var bytes=stream.ToArray();int pos=0;
  while(pos<bytes.Length&&bytes[pos]==0)pos+=ToInt32(bytes,pos+3);
  Check(bytes.Length==pos+35&&ToUInt16(bytes,pos+1)==1794&&bytes[pos+16]==1,"result");return;}
 byte[] end=Wire.EncodeServer(1,op,(ushort)(p.Seq-1),ok?[1]:[0,3,0]);
 Check(stream.ToArray().AsSpan().EndsWith(end),"reply "+op+" "+ok);
}
JsonNode Read(string key="a")=>JsonNode.Parse(JsonNode.Parse(File.ReadAllText(path))["AdventureLedgers"][key].GetValue<string>());
await Op(a,1800,[0]);await Op(a,1793,[],false);
await Op(a,1793,Start(2),false);await Op(a,1793,Start(1,1,1),false);
await Op(a,1793,Start(1,6),false);await Op(a,1793,Start(1,0),false);
var dup=Start(1);Array.Copy(dup,20,dup,32,12);await Op(a,1793,dup,false);
await Op(a,1793,Start(1,-1));await Op(a,1793,Start(1),false);
await Op(b,1794,GetBytes(1),false);await Op(a,1876,GetBytes(1));
await Op(a,1794,GetBytes(0));await Op(a,1793,Start(1));await Op(a,1794,GetBytes(2));
Check(Read()["Campaign"]==null,"loss or quit advanced");
Console.WriteLine("PASS gate, team, duplicate start, failed run, quit, cross-account");
for(int i=1;i<=400;i++){
 await Op(a,1793,Start(i));await Op(a,1794,GetBytes(1));
 if(i==1){
  await Op(a,1794,GetBytes(1),false);
  await Op(a,1793,Start(i));await Op(a,1794,GetBytes(1));
  Check(Read()["Points"][3].GetValue<int>()==1,"repeat reward");
 }
 if(i%50==0){
  Check(Read()["Campaign"]["Normal"].GetValue<int>()==i,"region "+i);
  if(i<400)await Op(a,1793,Start(1,1,1),false);
 }
}
await Op(a,1793,Start(1,1,1));await Op(a,1794,GetBytes(1));
Check(Read()["Points"][3].GetValue<int>()==401,"points");
await Op(b,1793,Start(2,6),false);await Op(b,1793,Start(1,6));await Op(b,1794,GetBytes(1));
Check(Read("b")["Campaign"]["Normal"].GetValue<int>()==1,"isolation");
Console.WriteLine("PASS 400 stages, hard gate, duplicate settlement, independent ledgers");
var reload=new CharStore(cfg,log,root);
var data=typeof(CharStore).GetMethod("AdventureSnapshot",flags).Invoke(reload,["a"]);
var campaign=data.GetType().GetProperty("Campaign").GetValue(data);
var packet=(byte[])typeof(GameServer).GetMethod("RegionSnapshot",BindingFlags.NonPublic|BindingFlags.Static).Invoke(null,[123,campaign]);
Check(packet.Length==140&&ToInt32(packet,8)==8&&ToInt32(packet,12)==1&&ToInt32(packet,16)==8,"shape");
for(int i=0;i<8;i++)Check(ToInt32(packet,24+i*15)==50&&ToInt32(packet,28+i*15)==(i==0?1:0),"loaded row "+i);
Console.WriteLine("PASS store reload and N1881");
foreach(var (normal,open) in new[]{(0,1),(199,4),(200,5)}){
 campaign.GetType().GetProperty("Hard").SetValue(campaign,0);
 campaign.GetType().GetProperty("Normal").SetValue(campaign,normal);
 var info=(byte[])typeof(GameServer).GetMethod("RegionSnapshot",BindingFlags.NonPublic|BindingFlags.Static).Invoke(null,[123,campaign]);
 Check(ToInt32(info,8)==open&&ToInt32(info,12)==0,"world unlock");
}
foreach(long id in new long[]{10316036,10308560,10306760,490021188})
 Check(CharStore.CategoryRange(id)==(121,176),"material "+id);
Check(Packets.DungeonFirstRoom(100002576)==100003453&&Packets.RoomAt(100002576,1,0).MapId==100003512,"rift route");
var entry=Packets.StartMap(100003453,1);var boss=Packets.StartMap(100003512,1);
Check(entry[0]==0&&entry[1]==0&&ToUInt32(entry,14)==100003453&&entry[18]==0,"rift entry");
Check(boss[0]==1&&boss[1]==0&&boss[18]==18&&Packets.IsBossRoom(100003512),"rift boss");
Check(Packets.StartMap(100002576,1)[0]==6,"Blade map");
Console.WriteLine("PASS world selection, materials and rift");

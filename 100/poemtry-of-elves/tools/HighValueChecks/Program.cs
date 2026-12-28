using FreshRoot;
using TestSupport;
using System.Collections.Concurrent;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using static System.BitConverter;

using var storage = new StorageFixture(args.Contains("--postgres"),"high_value");
const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
void Check(bool ok,string note) { if(!ok) throw new Exception(note); }
CharRow Hero(int id,object state,string? owner=null)
{
    var obj=System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(state))!.AsObject();
    obj["level"]=100; obj["job"]=0;
    if(id==4 && args.Contains("--chat"))obj["gold"]=500000;
    return new(id,owner??"user"+id,id-1,"hero"+id,100,0,obj.ToJsonString());
}
var worn=new CharStore.TalismanItem[]{new(34,100400002,[1,2,3])};
var socket=new CharStore.TalismanItem(320,10600191,[]){Extra=new(){{"GiftRestrictions",JsonSerializer.SerializeToElement(9)}}};
var full=Enumerable.Range(80,240).Select(i=>socket with {Slot=i}).Append(socket).ToArray();
Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
var db=storage.Seed([
    ..Enumerable.Range(4,8).Select(id=>Hero(id,new{})),
    Hero(14,new{worn_talisman=worn,talisman_inventory=new[]{socket,socket with{Slot=321},socket with{Slot=322}}}),
    Hero(15,new{talisman_inventory=new[]{socket}}),
    Hero(16,new{worn_talisman=worn,talisman_inventory=full.Skip(1).Append(socket with{Slot=321}).ToArray()}),
    Hero(17,new{inventory=new int[][]{[65,10312683,2]}}),
    Hero(20,new{worn_talisman=worn,talisman_inventory=new[]{socket with{Slot=80}},sort_lock=new Dictionary<int,int>{{327680+80,1}}}),
    Hero(1,new{worn_talisman=worn,talisman_inventory=full.Skip(1).ToArray()},"twins"),
    Hero(2,new{worn_talisman=worn,talisman_inventory=full},"twins"),
    Hero(3,new{worn_talisman=worn,talisman_inventory=new[]{socket},sort_lock=new Dictionary<int,int>{{327680+320,1}}}),
]);
var channels=ChannelTable.Load(Path.GetFullPath("channel_info.etc"),storage.Log);
GameServer server=new(storage.Cfg,db,storage.Log,table:channels);
GmApplication gm=new(db,server,storage.Log);
GameSession Player(int id)
{
    var c=db.FindCharacter(id)!;
    var p=new GameSession{Account=c.AccountId,Authed=true,Selected=c,Phase="Town",Town=38,Area=1,GamePort=channels.Endpoints.First(e=>e.Def.Type==22).Port,Stream=new MemoryStream()};
    p.Roster.Add(c);
    return ((ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",flags)!.GetValue(server)!)[id]=p;
}
async Task<byte[]> Command(GameSession p,ushort op,byte[] body)
{
    var stream=(MemoryStream)p.Stream;
    stream.SetLength(0);
    await (Task)typeof(GameServer).GetMethod("DispatchAsync",flags)!.Invoke(server,[stream,p,"local",op,body])!;
    var data=stream.ToArray();
    for(int at=0;at<data.Length;)
    {
        int size=ToInt32(data,at+3);
        Check(size>=16 && at+size<=data.Length,"bad frame");
        if(data[at]==1 && ToUInt16(data,at+1)==op)return data[(at+16)..(at+size)];
        at+=size;
    }
    throw new Exception("no ack for "+op);
}
async Task Deny(int id,ushort op,byte[] body,int error)
{
    var p=Player(id);
    var before=p.Selected;
    var reply=await Command(p,op,body);
    Check(reply.Length>=3 && reply[0]==0 && ToUInt16(reply,1)==error && before==db.FindCharacter(id),
          $"expected {error} without mutation for {id}/{op}, got {Convert.ToHexString(reply)}");
}
if(args.Contains("--chat")){
    try{
        var sender=Player(4);var peer=Player(5);var other=Player(6);
        var all=new[]{sender,peer,other};
        foreach(var p in all){p.Town=39;p.Area=0;}
        other.Area=1;
        byte[] Str(string value){var raw=Encoding.GetEncoding(54936).GetBytes(value);return [..GetBytes(raw.Length),..raw];}
        byte[] Text(byte kind,string msg="你好123",string? name=null,ushort id=0)=>
            [kind,..GetBytes(id),0,0,0,0,..Str(msg),..(name==null?Array.Empty<byte>():Str(name).Append((byte)0).ToArray())];
        byte[] Note(GameSession actor,ushort op){
            var raw=((MemoryStream)actor.Stream).ToArray();
            for(int i=0;i<raw.Length;){
                int len=ToInt32(raw,i+3);Check(len>=16 && i+len<=raw.Length,"frame");
                if(raw[i]==0 && ToUInt16(raw,i+1)==op)return raw[(i+16)..(i+len)];
                i+=len;
            }
            return [];
        }
        async Task<bool> Say(byte[] msg){
            foreach(var p in all)p.Stream.SetLength(0);
            return (await Command(sender,17,msg)) is [1];
        }
        bool Silent(GameSession p)=>p.Stream.Length==0;
        byte[] expected=[3,4,0,0,..Str("你好123"),..Str("hero4")];
        Check(await Say(Text(3)) && Note(peer,12).SequenceEqual(expected) && Note(sender,12).SequenceEqual(expected) && Silent(other),"area and echo");
        peer.GamePort++;
        Check(await Say(Text(3)) && Silent(peer),"other channel");
        peer.GamePort=sender.GamePort;
        sender.Town=peer.Town=38;sender.Area=peer.Area=1;
        Check(await Say(Text(3)) && Silent(peer),"private room");
        Check(!await Say(Text(2)) && Silent(peer),"party required");
        var hub=(PartyHub)typeof(GameServer).GetField("_parties",flags)!.GetValue(server)!;
        sender.PartyId=hub.Join(0,sender.Account,4).PartyId;
        peer.PartyId=hub.Join(sender.PartyId,peer.Account,5).PartyId;
        other.PartyId=sender.PartyId;
        Check(await Say(Text(2)) && Note(peer,12)[0]==2 && Silent(other),"party member check");
        foreach(var p in all){p.Phase="Dungeon";p.DungeonId=100000151;}
        Check(await Say(Text(3)) && Note(peer,12).SequenceEqual(expected) && Silent(other),"dungeon member check");
        foreach(var p in all)p.Phase="Town";
        sender.Anton=peer.Anton=new AntonRaid{CharacterId=5};
        Check(await Say(Text(57)) && Note(peer,12)[0]==57 && Silent(other),"raid");
        Check(!await Say(Text(58)) && Silent(peer),"non leader");
        sender.Anton.CharacterId=4;
        Check(await Say(Text(58)) && Note(peer,12)[0]==58 && Silent(other),"leader");
        byte group=(byte)channels.Endpoints.First(e=>e.Port==sender.GamePort).Def.Group;
        foreach(byte k in new byte[]{1,38,43}){
            byte[] whisper=[k==43?(byte)1:k,0,..Str("hero4"),group,..Str("你好123"),..Str(""),..(k==38?Str("hero4"):Array.Empty<byte>())];
            Check(await Say(Text(k,name:"hero5",id:65535)) && Note(peer,65).SequenceEqual(whisper) && Note(sender,65).Length==0 && Silent(other),"private "+k);
        }
        Check(!await Say(Text(1,name:"hero5",id:6)) && Silent(peer) && Silent(other),"wrong target");
        Check(!await Say(Text(1,name:"offline")) && Silent(peer),"offline");
        Check(!await Say(Text(3,"  ")) && !await Say([3,0]) && !await Say(Text(3,"X\nY")),"bad text");
        Check(await Say(Text(3,"/cdk abc")) && Silent(peer) && Silent(other) && Note(sender,12).Length==0,"command not public");
        Check(!await Say(Text(6)) && Silent(peer),"guild required");
        db.GuildAction(sender.Selected,"create",text:"聊天测试");
        sender.Selected=db.FindCharacter(4)!;
        db.GuildAction(peer.Selected,"apply",1);
        db.GuildAction(sender.Selected,"approve",1,5);
        peer.Selected=db.FindCharacter(5)!;
        Check(await Say(Text(6)) && Note(peer,65)[0]==6 && Silent(other),"guild broadcast");
        peer.Selected=db.EditContact(peer.Selected,118,sender.Selected)!;
        Check(peer.Selected!=null && !await Say(Text(1,name:"hero5")) && Silent(peer) && await Say(Text(2)) && Silent(peer),"blocked");
        Check(await Say(Text(6)) && Silent(peer),"guild block");
        Console.WriteLine("PASS chat: guild, town, isolation, party, dungeon, raid, leader, direct/reply/conversation, blocked, malformed, command");
    }catch(Exception ex){Console.Error.WriteLine(ex);Environment.ExitCode=1;}
    return;
}
var a=Player(1);
byte[] remove=GetBytes((ushort)320);
await Deny(2,1652,remove,20);
await Deny(3,1652,remove,20);
await Deny(1,1652,[1,0,0],20);
a=Player(1);
Check((await Command(a,1652,remove)) is [1,64,1],"remove socket");
var bag=CharStore.GetTalismanItems(storage.Open().FindCharacter(1));
Check(bag.Count==240 && !bag.Any(t=>t.Slot==320) && bag.Single(t=>t.Slot==80).Extra!["GiftRestrictions"].GetInt32()==9,"socket, reserved fields");
await Deny(1,1652,remove,20);
a=Player(1);
Check(await Command(a,47,[0,0,0,0,46,0,0,1,0,0,0,0]) is [0,19,0,46],"drop refusal");
byte[] Move(byte src,ushort from,uint id,byte dst,ushort to,uint target=0)=>
    [src,..GetBytes(from),..GetBytes(id),..GetBytes(1u),dst,..GetBytes(to),..GetBytes(target),..new byte[10]];
var takeOff=Move(3,34,worn[0].Item,46,ushort.MaxValue);
foreach(var id in new[]{2,3,16,20})
{
    var p=Player(id);
    var original=p.Selected;
    Check((await Command(p,19,id==20?Move(46,80,socket.Item,46,81):takeOff))[0]==0 &&
          db.FindCharacter(id)==original,"blocked return or locked move "+id);
}
var runes=Player(14);
Check((await Command(runes,19,takeOff))[0]==1,"take off all runes");
var unmounted=storage.Open().FindCharacter(14)!;
var delivered=CharStore.GetTalismanItems(unmounted);
Check(!CharStore.GetWornTalismans(unmounted).Any() && delivered.Count==4 && delivered.Single(t=>t.Slot==0).Item==worn[0].Item &&
      delivered.Count(t=>t.Slot is >=80 and <=82 && t.Item==socket.Item && t.Extra!["GiftRestrictions"].GetInt32()==9)==3,"atomic return");
Check((await Command(runes,19,takeOff))[0]==0 && db.FindCharacter(14)==unmounted,"stale take-off");
Check((await Command(runes,19,Move(46,80,socket.Item,46,99)))[0]==1 &&
      CharStore.GetTalismanItems(db.FindCharacter(14)).Single(t=>t.Slot==99).Extra!["GiftRestrictions"].GetInt32()==9,"move preserves restrictions");
Check((await Command(Player(15),1652,remove))[0]==1 &&
      CharStore.GetTalismanItems(db.FindCharacter(15)).Single().Slot==80,"old orphan can be removed");
Console.WriteLine("PASS C19/C1652 three runes, old orphan, insufficient free slots, stale or locked move and item restrictions");
using var raw=typeof(GiftCatalog).Assembly.GetManifestResourceStream("FreshRoot.gift-resources.json.gz")!;
using var zip=new GZipStream(raw,CompressionMode.Decompress);
var defs=JsonSerializer.Deserialize<Dictionary<long,string>>(zip)!;
var holder=Hero(30,new{inventory=new int[][]{[65,10312683,2]}});
byte[] Choice(byte major,byte minor,int emblem)=>[65,0,1,0,0,0,major,minor,..GetBytes(emblem),0,0];
var offered=new HashSet<int>();
int tested=0;
void VerifyChoice(byte job,byte sub,int id)
{
    var chosen=GiftCatalog.Build(holder,Choice(job,sub,id),160,0);
    Check(chosen.Rewards is [{Kind:"emblem",Count:1}] && chosen.Rewards[0].Item==id &&
        chosen.Inventory.Contains((65,10312683L,1L)),"wrong emblem "+id);
    tested++;
}
void VerifyMenu(string text,int expected)
{
    int start=tested;
    foreach(Match m in Regex.Matches(text,@"(?s)\[booster select category\]\s*(\d+)\s+(\d+)\s+\[equipment\](.*?)\[/equipment\]"))
        foreach(Match entry in Regex.Matches(m.Groups[3].Value,@"(\d+)\s+1\b"))
            VerifyChoice(byte.Parse(m.Groups[1].Value),byte.Parse(m.Groups[2].Value),int.Parse(entry.Groups[1].Value));
    Check(tested-start==expected,"check menu size");
}
VerifyMenu(defs[10312683],968);
if (Array.IndexOf(args,"--menu") is int menu && menu>=0) VerifyMenu(File.ReadAllText(args[menu+1]),1040);
foreach(Match m in Regex.Matches(defs[490025446],@"(?s)\[booster select category\]\s*(\d+)\s+(\d+)\s+\[stackable\](.*?)\[/stackable\]"))
{
    foreach(Match entry in Regex.Matches(m.Groups[3].Value,@"(\d+)\s+1\b"))
    {
        int id=int.Parse(entry.Groups[1].Value);
        byte job=byte.Parse(m.Groups[1].Value), sub=byte.Parse(m.Groups[2].Value);
        if(job is 1 or 7 && sub is 1 or 2)sub=(byte)(3-sub);
        if(job is 4 or 5 && sub is 2 or 3)sub=(byte)(5-sub);
        VerifyChoice(job,sub,id);
        offered.Add(id);
    }
}
Check(offered.Count==1040,"all emblem choices");
var multiple=Choice(1,4,10323343);multiple[2]=2;
foreach(var invalid in new[]{multiple,Choice(0,0,10323343),Choice(1,4,1)})
{
    try{GiftCatalog.Build(holder,invalid,160,0);throw new Exception("invalid choice accepted");}
    catch(InvalidDataException){}
}
Console.WriteLine($"PASS old and updated platinum choices ({tested}), invalid category, repeated consumption");
var choose=Player(17);
byte[] selectedChoice=Choice(1,4,10323343);
foreach(ushort seq in new ushort[]{171,171,172})
{
    typeof(GameSession).GetField("EpicSequence",flags)!.SetValue(choose,seq);
    bool retry=seq==171 && CharStore.GetInventory(choose.Selected).Any(x=>x.ItemId==10323343);
    var reply=await Command(choose,160,selectedChoice);
    Check(reply[0]==(retry?0:1),"platinum live route ack");
    var actual=CharStore.GetInventory(storage.Open().FindCharacter(17));
    Check(actual.Single(x=>x.ItemId==10323343).Count==(seq==171?1:2) &&
          actual.Where(x=>x.ItemId==10312683).Sum(x=>x.Count)==(seq==171?1:0),"platinum live route exactly once");
}
Console.WriteLine("PASS C160 platinum, duplicate frame and new selection");

async Task<JsonElement> Call(string op,object data)=>JsonSerializer.SerializeToElement(
    await gm.Dispatch("gm-cdk-"+op,JsonSerializer.SerializeToElement(data)),new JsonSerializerOptions(JsonSerializerDefaults.Web));
async Task<(string Id,string[] Codes)> Batch(bool unique,int limit)
{
    var plan=await Call("preview",new{unique,limit,days=2,gold=123});
    string requestId=plan.GetProperty("requestId").GetString()!;
    var codes=plan.GetProperty("codes").EnumerateArray().Select(x=>x.GetString()!).ToArray();
    Check(codes.Length==(unique?limit:1),"code count");
    await Call("activate",new{requestId,confirm=true,gold=999});
    Check((await Call("activate",new{requestId,confirm=true})).GetProperty("replayed").GetBoolean(),"activation replay");
    return (requestId,codes);
}
async Task<int> Used(string id)=>(await Call("list",new{})).GetProperty("rows").EnumerateArray()
    .Single(b=>b.GetProperty("requestId").GetString()==id).GetProperty("used").GetInt32();
async Task<string> Redeem(GameSession player,string code)=>await (Task<string>)typeof(GameServer).GetMethod("RedeemCodeAsync",flags)!.Invoke(server,[player,code])!;
var shared=await Batch(false,2);
var unique=await Batch(true,2);
var last=await Batch(false,1);
var chat=Encoding.ASCII.GetBytes("/cdk "+shared.Codes[0]);
foreach(byte mode in new byte[]{2,6,3})
{
    var p=Player(1);
    Check((await Command(p,17,[mode,0,0,0,0,0,0,..GetBytes(chat.Length),..chat])) is [1],"chat");
    Check(((MemoryStream)p.Stream).ToArray().AsSpan().IndexOf(chat)<0 && await Used(shared.Id)==(mode==3?1:0),"no broadcast");
}
await Redeem(Player(2),shared.Codes[0]);
Check(await Used(shared.Id)==1,"cross character duplicate");
await Redeem(Player(3),shared.Codes[0]);
Check(await Used(shared.Id)==2,"shared quota");
var mails=JsonSerializer.Deserialize<JsonElement[]>(File.ReadAllBytes(Path.Combine(storage.State,"mails.json")))!;
foreach(int recipient in new[]{1,3})
{
    var p=Player(recipient);
    int gold=CharStore.GetGold(p.Selected!);
    ulong mail=mails.Single(m=>m.GetProperty("ToCharId").GetInt32()==recipient).GetProperty("Id").GetUInt64();
    byte[] request=[1,0,0,0,..GetBytes(mail)];
    Check((await Command(p,95,request))[0]==1 && CharStore.GetGold(db.FindCharacter(recipient)!)==gold+123,"C95 CDK credit");
    await Command(p,95,request);
    Check(CharStore.GetGold(db.FindCharacter(recipient)!)==gold+123,"C95 no duplicate CDK credit");
    Check((await Command(p,134,[..request,0,0]))[0]==1,"C134 remove redeemed message");
    await Redeem(p,shared.Codes[0]);
    Check(await Used(shared.Id)==2,"deleting mail must preserve the receipt");
}
await Redeem(Player(1),unique.Codes[0]);
await Redeem(Player(4),unique.Codes[0]);
Check(await Used(unique.Id)==1,"unique duplicate");
await Call("revoke",new{requestId=unique.Id,confirm=true});
await Redeem(Player(4),unique.Codes[1]);
Check(await Used(unique.Id)==1,"revoked");
var winner=await Task.WhenAll(Enumerable.Range(5,4).Select(i=>Task.Run(()=>Redeem(Player(i),last.Codes[0]))));
Check(await Used(last.Id)==1 && winner.Count(x=>x.StartsWith("兑换成功"))==1,"last copy");
server=new(storage.Cfg,db,storage.Log,table:channels);
gm=new(db,server,storage.Log);
await Redeem(Player(1),last.Codes[0]);
Check(await Used(last.Id)==1,"durable receipts");
string files=File.ReadAllText(Path.Combine(storage.State,"mails.json"))+File.ReadAllText(Path.Combine(storage.State,"cdk-batches.json"));
Check(!files.Contains(shared.Codes[0]) && !files.Contains(unique.Codes[0]),"digest only");
var trial=await Batch(true,1);
string path=Path.Combine(storage.State,"mails.json");
File.Move(path,path+".saved");
Directory.CreateDirectory(path);
try
{
    try { await Redeem(Player(9),trial.Codes[0]); throw new Exception("failed write accepted"); }
    catch(InvalidDataException) {}
}
finally { Directory.Delete(path); File.Move(path+".saved",path); }
Check(await Used(trial.Id)==0,"failed write consumed quota");
await Redeem(Player(9),trial.Codes[0]);
Check(await Used(trial.Id)==1,"retry once after recovering mailbox");
var expired=await Batch(false,2);
string catalog=Path.Combine(storage.State,"cdk-batches.json");
var plans=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllBytes(catalog))!.AsArray();
plans.Single(x=>x!["Id"]!.GetValue<string>()==expired.Id)!["ExpiresAt"]=1L;
File.WriteAllText(catalog,plans.ToJsonString());
server=new(storage.Cfg,db,storage.Log,table:channels);
gm=new(db,server,storage.Log);
await Redeem(Player(10),expired.Codes[0]);
Check(await Used(expired.Id)==0,"no expired grant");
Console.WriteLine("PASS CDK preview, chat, account, unique, revoke, concurrency, restart");
// A catalog from a different backup can omit a redeemed batch, or duplicate
// its digest. Neither case may recreate that batch or consume another code.
var stock=File.ReadAllBytes(catalog);
var ledger=File.ReadAllBytes(path);
var incomplete=System.Text.Json.Nodes.JsonNode.Parse(stock)!.AsArray();
incomplete.Remove(incomplete.Single(b=>b!["Id"]!.GetValue<string>()==shared.Id));
var overlap=System.Text.Json.Nodes.JsonNode.Parse(stock)!.AsArray();
overlap[1]!["Digests"]![0]=overlap[0]!["Digests"]![0]!.DeepClone();
foreach(var broken in new[]{null,"{",incomplete.ToJsonString(),overlap.ToJsonString()})
{
    if(broken==null)File.Delete(catalog); else File.WriteAllText(catalog,broken);
    server=new(storage.Cfg,db,storage.Log,table:channels);
    gm=new(db,server,storage.Log);
    try{await Call("list",new{});throw new Exception("unverified CDK catalog accepted");}
    catch(InvalidDataException){}
    Check(File.ReadAllBytes(path).SequenceEqual(ledger),"corrupt catalog must leave receipts intact");
}
File.WriteAllBytes(catalog,stock);
server=new(storage.Cfg,db,storage.Log,table:channels);
gm=new(db,server,storage.Log);
Check(await Used(shared.Id)==2,"restored catalog retains receipts");

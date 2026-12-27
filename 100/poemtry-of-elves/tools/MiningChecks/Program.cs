using FreshRoot;
using System.Reflection;
using System.Text;
using System.Text.Json;
using static System.BitConverter;

Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
void Check(bool ok,string name){
    if(!ok)throw new Exception(name);
    Console.WriteLine("PASS "+name);
}
void Reject(Action a){
    try{a();}catch(InvalidDataException){return;}
    throw new Exception("Expected rejected request");
}
const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
int Reward(CharStore.SeasonState st,int item)=>
    ((Dictionary<int,int>)typeof(CharStore.SeasonState).GetProperty("Pending",flags)!.GetValue(st)!).GetValueOrDefault(item);

var st=new CharStore.SeasonState();
var m=st.Mines;
long t=100;
int Run(string op,int zone=0,int unit=0)=>m.Run(st,"mine-"+op,zone,unit,t);
Run("start");Run("start");
Check(m.Coal==2000 && m.Zones.Count==1 && !m.Mission(st,0).Paid,"initial wallet once");
Reject(()=>Run("unlock"));
Run("up");Run("unit");
var z=m.Zones[0];
Check(m.Coal==1400 && z.Hourly(0,t)==1871 && z.Capacity==3600,"factory and robot prices, V34 hourly float");
t+=3600;
var p=Packets.MiningPanel(st,t,120);
Check(p.Length==950 && p[24]==3 && ToInt32(p,25)==840 && ToSingle(p,19)>1871,"three ready after one hour");
Run("collect"); Run("collect");
Check(m.Coal==3271 && Reward(st,490023731)==0 && m.Mission(st,2).Progress==1,"ore only, no duplicate");
Run("special");
Check(Packets.MiningPanel(st,t)[24]==2 && Reward(st,490023731)==1,"one icon per claim");
Run("all");Reject(()=>Run("special"));
Check(Reward(st,490023731)==3 && m.Claim(st,3) && !m.Claim(st,3) && Reward(st,490023733)==20,"special mission once");
Run("up");Reject(()=>Run("up"));Reject(()=>Run("unlock"));
Check(m.Coal==2271 && z.Factory==3,"first area cap and insufficient funds");
Run("buff",0,1); Reject(()=>Run("buff",0,1));
Check(m.Coal==2246 && ToInt32(Packets.MiningPanel(st,t,120),68)==720,"buff expiry and duplicate");
Run("stop");t+=1000;Run("start");
Check(z.Stored==0,"offline gap");
m.Coal=20_000_000;
for(int i=1;i<10;i++){
    int before=m.Coal;
    Run("unlock",i-1);
    Check(before-m.Coal==new[]{0,4000,15000,37000,72000,122000,191000,282000,397000,540000}[i],"area "+(i+1));
    for(int n=0;n<2+2*i;n++)Run("up",i);
    Reject(()=>Run("up",i));
}
Reject(()=>Run("unlock",9));
for(int i=0;i<10;i++)
    for(int k=0;k<m.Zones[i].Units.Count;k++)
        while(m.Zones[i].Units[k]<9)Run("unit",i,k);
Reject(()=>Run("unit"));
t+=5400;
Run("all");Run("all");
Check(Reward(st,490023731)==55 && Reward(st,490023732)==55,"all ten areas and daily cap");
for(int i=0;i<29;i++){
    var row=m.Mission(st,i);
    if(row.Progress>=row.Goal&&!row.Paid && (!m.Claim(st,i)||m.Claim(st,i)))throw new Exception("claim "+i);
}
Check(Enumerable.Range(0,29).All(i=>m.Mission(st,i).Paid) && Reward(st,490023733)==1300,"all 29 mission payouts");
Check(m.Mission(st,28).Paid && m.Mission(st,18).Paid && !m.Claim(st,29),"factory and unit milestones");
Check(Enumerable.Range(0,100000).GroupBy(CharStore.MineState.FurnaceItem).Select(g=>g.Count())
    .SequenceEqual(new[]{20000,15000,15000,5000,10000,10000,10000,4600,10000,300,100}),"all furnace weights");
int wallet=m.Coal;
for(int i=0;i<10;i++)Run("smelt");
Reject(()=>Run("smelt"));
Check(wallet-m.Coal==10000 && ToInt32(Packets.MiningPanel(st,t),946)==10,"daily forge");
var old=new CharStore.SeasonState();
old.Mines.Zones.Add(new(){Factory=3,Units=[2,1,1,1,1,1],Stored=32,Since=100,SpecialSince=50});
old.Mines.Coal=4450;
old.Counts["d/mine/start"]=1;old.Counts["d/mine/zone/0"]=5;old.Counts["fest/upgrades"]=2;
old.Mines.Run(old,"mine-start",0,0,10000);
Check(!old.Mines.Claim(old,0)&&!old.Mines.Claim(old,19)&&old.Mines.Coal==4450&&Packets.MiningPanel(old,10000)[24]==0,"legacy payment migration");
var day=new CharStore.SeasonState();
var time=DateTimeOffset.Parse("2026-12-25T05:30:00+08:00");
day.Reset(time);
day.Mines.Run(day,"mine-start",0,0,time.ToUnixTimeSeconds());
day.Mines.Claim(day,0);
day.Reset(time.AddMinutes(31));
Check(!day.Mines.Mission(day,0).Paid && Packets.MiningPanel(day,time.AddMinutes(31).ToUnixTimeSeconds())[24]==0,"06:00 daily reset");

// Replay through the real dispatcher against a disposable account.
var root=Directory.CreateTempSubdirectory("v34-mining-").FullName;
Directory.SetCurrentDirectory(root);
Directory.CreateDirectory("state");
var cfg=new AppConfig(); cfg.Database.Host="127.0.0.1";cfg.Database.Port=1;
var log=new FileLog(root);
var hero=new CharRow(1,"test",0,"hero",100,0,JsonSerializer.Serialize(new{level=100,job=0,gold=0,inventory=Array.Empty<int[]>()}));
var second=new CharRow(2,"ready",0,"worker",100,0,hero.StateJson);
var ready=new CharStore.SeasonState{AccountId="ready"};
var now=DateTimeOffset.UtcNow;
ready.Reset(now);
ready.Mines.Run(ready,"mine-start",0,0,now.ToUnixTimeSeconds()-5500);
ready.Mines.Coal=6000;
File.WriteAllText("state/store.json",JsonSerializer.Serialize(new {Characters=new[]{hero,second},Seasons=new{ready}}));
var store=new CharStore(cfg,log,root);
var game=new GameServer(cfg,store,log);
game.Activities.Update(game.Activities.Read().Revision,true,[new ActivityControl.Entry(62008,"Mining",true)]);
var players=(System.Collections.Concurrent.ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",flags)!.GetValue(game)!;
var session=players[1]=new GameSession{Authed=true,Selected=store.FindCharacter(1),Account="test",Phase="Town",Town=54,Area=1,Stream=new MemoryStream()};
async Task Op(params int[] args){
    byte[] body=new[]{4170}.Concat(args).SelectMany(x=>GetBytes(x)).ToArray();
    await (Task)typeof(GameServer).GetMethod("DispatchAsync",flags)!.Invoke(game,[session.Stream,session,"local",(ushort)681,body])!;
}
await Op(0,123);await Op(0,123);
await Op(2,123,0,999999);await Op(3,123,0);await Op(3,123,0);await Op(3,123,0);
var saved=store.GetSeason("test").Mines;
Check(saved.Coal==500 && saved.Zones.Single().Factory==3,"C681 wallet ignores client, capped upgrade");
await Op(4,123,0,0);await Op(4,123,0,999);await Op(9,123,0);await Op(7,123,4);await Op(7,123,4);
var after=store.GetSeason("test");
Check(after.Mines.Coal==400 && after.Mines.Mission(after,4).Paid && after.Counts["fest/tiger-coins"]==50,"C681 robot, invalid index, claim and replay");

session=players[2]=new GameSession{Authed=true,Selected=store.FindCharacter(2),Account="ready",Phase="Town",Town=54,Area=1,Stream=new MemoryStream()};
int Icons()=>Packets.MiningPanel(store.GetSeason("ready"),DateTimeOffset.UtcNow.ToUnixTimeSeconds())[24];
await Op(8,123);
Check(Icons()==5,"five icons");
await Op(2,123,0,3600);
Check(Icons()==5,"C681 ore collection preserves icons");
await Op(9,123,0);
Check(Icons()==4,"C681 one icon");
await Op(10,123);await Op(10,123);
Check(Icons()==0 && store.GetSeason("ready").Counts["d/mine/zone/0"]==5,"C681 collect all once");
int balance=store.GetSeason("ready").Mines.Coal;
for(int i=0;i<6;i++)await Op(11,123,0);
var forged=store.GetSeason("ready");
Check(forged.Mines.Coal==balance-5000 && forged.Counts["d/mine/forge"]==5,"C681 first five smelts only");
await Op(1,123);
Check(!store.GetSeason("ready").Mines.Running,"C681 stop");
await Op(0,123);
var resumed=store.GetSeason("ready");
long later=DateTimeOffset.UtcNow.ToUnixTimeSeconds()+3000;
Check(ToInt32(Packets.MiningPanel(resumed,later,0,later*1000),0)!=0 && resumed.Mines.Zones[0].Stored<100,"relogin excludes offline time");

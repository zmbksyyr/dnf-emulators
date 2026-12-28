using FreshRoot;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using static System.BitConverter;
using System.Text;
Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
if(args.Contains("--blade21"))
    AppContext.SetData("FreshRoot.Blade2021Rules",Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../src/FreshRoot/blade2021.json")));
var root = Directory.CreateTempSubdirectory("SeasonChecks-").FullName;
Console.WriteLine("Sandbox " + root);
var channel = Path.GetFullPath("channel_info.etc");
Directory.SetCurrentDirectory(root);
Directory.CreateDirectory("state");
var cfg = new AppConfig(); cfg.Database.Host = "127.0.0.1"; cfg.Database.Port = 1;
var log = new FileLog(root);
string Init(int job, int level, byte grow, params uint[] quests)
{
    var n = JsonNode.Parse(CharStore.NewState(job, level, grow)).AsObject();
    if (job == 11 && grow == 53 && quests.Contains(8884u))
        n["skills"] = new JsonArray(new JsonArray(281, 1, 1), new JsonArray(297, 1, 2), new JsonArray(300, 1, 3));
    n["exp"] = CharStore.TotalExpForLevel(level);
    n["tutorial_finished"] = true;
    n["fatigue"] = 156; n["fatigue_day"] = CharStore.FatigueDay(DateTimeOffset.UtcNow);
    n["completed_quests"] = JsonSerializer.SerializeToNode(quests);
    return n.ToJsonString();
}
CharRow[] rows = [
 new(1,"elite",0,"模拟满级",100,11,Init(11,100,53,649,650,2636,8884,8885,12211,12212)),
 new(2,"elite",1,"未报名",100,11,Init(11,100,53)),
 new(3,"other",0,"其他职业",100,3,Init(3,100,51)),
 new(4,"other",1,"测试二号",100,3,Init(3,100,51)),
 new(5,"tickets",0,"任务券",100,11,Init(11,100,5)),
 new(6,"full",0,"背包满",100,11,Init(11,100,53)),
 new(8,"watcher",0,"注视者",100,11,Init(11,100,53,12196,6030,6370,7916,12143,12375,8661)),
 new(9,"tower",0,"特殊任务",100,11,Init(11,100,53,10022)),
 new(11,"practice",0,"风拳流",100,0,Init(0,100,49,2671,2675)),
 new(12,"trial",0,"试炼",100,11,Init(11,100,53,12312)),
 new(20,"towerA",0,"测塔甲",100,11,Init(11,100,53)),
 new(21,"towerB",0,"测塔乙",100,11,Init(11,100,53)),
 new(22,"towerC",0,"测塔丙",100,11,Init(11,100,53)),
 new(23,"towerD",0,"测塔丁",100,11,Init(11,100,53)),
 new(24,"towerE",0,"测塔戊",100,11,Init(11,100,53)),
 new(7,"retired",0,"历史残留",100,11,Init(11,100,53))
];
if(args.Contains("--blade21")) rows[1]=new(2,"elite",1,"剑帝重登",100,11,Init(11,100,52,6413,12313,6420,6421,6422,6423,8891));
if(args.Contains("--skill-guide"))
{
    foreach (var (index, level) in new[] { (5,21), (1,49), (4,50) })
    {
        var seed = JsonNode.Parse(Init(11,level,5));
        seed["skills"] = new JsonArray(new JsonArray(281,1,5),new JsonArray(275,1,4),new JsonArray(280,1,6));
        seed["sp_spent"] = 25;
        rows[index] = rows[index] with {Level=level,StateJson=seed.ToJsonString()};
    }
}
var historical=JsonNode.Parse(rows[^1].StateJson);
historical["accepted_quests"]=new JsonArray(8746,20501,8885);
rows[^1]=rows[^1] with{StateJson=historical.ToJsonString()};
if(rows[^3].Id!=23)throw new InvalidDataException("title fixture");
var titleFixture=JsonNode.Parse(rows[^3].StateJson).AsObject();
titleFixture["inventory"]=new JsonArray(new JsonArray(9,26596,1));
titleFixture["equipment_craft"]=JsonSerializer.SerializeToNode(new Dictionary<int,CharStore.CraftState>{{9,new(26596,EnchantCard:1234)}});
rows[^3]=rows[^3] with {StateJson=titleFixture.ToJsonString()};
File.WriteAllText("state/store.json", JsonSerializer.Serialize(new { Characters = rows, NextCharId = 25 }));
var db = new CharStore(cfg, log, root);
var server = new GameServer(cfg, db, log, table: ChannelTable.Load(channel, log));
var flags = BindingFlags.NonPublic | BindingFlags.Instance;
var online = (ConcurrentDictionary<int, GameSession>)typeof(GameServer).GetField("_online", flags).GetValue(server);
var activities = server.Activities;
var ev = activities.Read();
activities.Update(ev.Revision, true, ev.Events.Where(e => e.Id is 2107 or 4180 or 4181 or 4182 or 4188 or 4171 or 2552).Select(e => e with { Enabled = true }).ToArray());
int tests = 0;
void Check(bool ok, string message) { tests++; if (!ok) throw new Exception(message); }
void Pass(string message) => Console.WriteLine($"PASS {tests} {message}");
{
    var bell = new ActivityControl(Path.Combine(root, "bell"));
    ushort[] Visible()
    {
        var packet = bell.VisibilityPacket(rows[0]);
        int count = ToUInt16(packet, 0);
        Check(packet.Length == 3 + count * 15 + 50 && packet[2+count*15]==1 && ToUInt16(packet,3+count*15)==2519, "N108 row layout");
        return Enumerable.Range(0, count).Select(i => ToUInt16(packet, 2 + i * 15)).ToArray();
    }
    var baseline = Visible();
    var entries = new ActivityControl.Entry[] {
        new(62005,"异界",true), new(62006,"集图章",true), new(62007,"探索",true),
        new(62010,"快车道",true), new(62008,"采矿",true), new(62004,"史诗之路",true),
        new(62009,"最强大作战",true), new(62012,"刃影登录",true), new(2107,"刃影之歌",true),
        new(4171,"命运抉择",true), new(62003,"黎明之光",true)
    };
    bell.Update(0,true,entries);
    var ids = Visible(); Check(ids.Contains((ushort)2631),"neo native event");
    foreach(var (who,eligible) in new (CharRow,bool)[]{
        (null,false),(rows[0] with {Level=1},false),(rows[0] with {Level=94},false),
        (rows[0] with {Level=95},true),(rows[0],true),(rows[2],false),
        (rows[0] with {StateJson=Init(11,100,4)},false)}){
        var actual=bell.VisibilityPacket(who);
        var native=Enumerable.Range(0,ToUInt16(actual,0)).Select(i=>ToUInt16(actual,2+i*15));
        Check(native.SequenceEqual(ids.Where(x=>eligible||x!=2603)),"login popup eligibility without affecting growth");
    }
    Check(new ushort[]{368,851,4171}.All(id => ids.Count(x=>x==id)==1)
        && ids.All(id=>id<62000), "V34 native events and deduplication");
    var ordinary=bell.VisibilityPacket(rows[0],false,false);
    var ordinaryEvents=Enumerable.Range(0,ToUInt16(ordinary,0)).Select(i=>ToUInt16(ordinary,2+i*15)).ToArray();
    Check(ordinaryEvents.Count(id=>id==368)==1,"ordinary town retains the NPC event once");
    Check(!ordinaryEvents.Any(id=>id is 851 or 485),"ordinary town excludes Blade participation and guide");
    ushort[] buttons = [2500,2622,2585,143,4170,2598,374,2603];
    Check(buttons.All(id=>ids.Count(x=>x==id)==1), "All eight V34 bell entries");
    foreach(var entry in entries) Check(bell.Active(entry.Id), $"Gameplay still active {entry.Name}");
    bell.Update(1,true,[entries[0] with {Enabled=false},entries[1] with {EndUtc=DateTimeOffset.UtcNow.AddDays(-1)},
        entries[2] with {StartUtc=DateTimeOffset.UtcNow.AddDays(1)}]);
    Check(Visible().SequenceEqual(ids.Where(id=>id is not (2500 or 2631 or 2585 or 2622))) && !bell.Active(62005) && !bell.Active(62006)
        && !bell.Active(62007) && bell.Active(62010), "V34 bell schedule");
    for(int i=0;i<buttons.Length;i++)
    {
        bell.Update(bell.Read().Revision,true,entries.Select((entry,k)=>entry with {Enabled=k!=i}).ToArray());
        Check(Visible().SequenceEqual(ids.Where(id=>id!=buttons[i] && !(i==0 && id==2631))), $"Independent bell switch {entries[i].Name}");
    }
    bell.Update(bell.Read().Revision,false,entries);
    Check(Visible().SequenceEqual(baseline), "V34 bell master switch preserves permanent events");
    Pass("V34 bell visibility");
}
GameSession Player(int id)
{
    var row = db.FindCharacter(id);
    var player = new GameSession { Account = row.AccountId, Stream = new MemoryStream(), Selected = row, Phase = "Town", Town = 38, Area = 0, GamePort = 20012, Authed = true, Roster = db.ListCharacters(row.AccountId) };
    player.AcceptedQuests.AddRange(CharStore.GetAcceptedQuests(row));
    online[id] = player; return player;
}
var s = new GameSession { Account = "blade", Phase = "CharacterList", GamePort = 20012, Authed = true, Stream = new MemoryStream() };
var dispatch = typeof(GameServer).GetMethod("DispatchAsync", flags);
async Task Op(ushort op, byte[] data)
{
    ((MemoryStream)s.Stream).SetLength(0);
    await (Task)dispatch.Invoke(server, [s.Stream, s, "sim", op, data]);
}
byte[] Words(params int[] values) => values.SelectMany(v => GetBytes(v)).ToArray();
if(args.Contains("--skill-guide"))
{
    async Task Swap(byte from, byte to, int slot, bool refresh)
    {
        var spent=CharStore.GetSpSpent(s.Selected);
        await Op(28,[0,from,to,255,255,255,255,0,0,0,0,0]);
        var frames=((MemoryStream)s.Stream).ToArray();
        Check(frames.Length>=20 && frames[0]==1 && ToUInt16(frames,1)==28 && ToInt32(frames,3)==20 &&
            frames.AsSpan(16,4).SequenceEqual(new byte[]{1,0,from,to}), "C28 drag ACK first");
        var saved=db.FindCharacter(s.Selected.Id);
        Check(CharStore.GetSkills(saved)[281]==(1,slot) && CharStore.GetSpSpent(saved)==spent, "preserve skill level, slot and SP");
        if(!refresh){Check(frames.Length==20, "no redundant skill snapshot");return;}
        Check(frames.Length>36 && frames[20]==0 && ToUInt16(frames,21)==19 &&
            ToInt32(frames,23)==frames.Length-20, "one N19 following C28");
        var payload=frames.AsSpan(36).ToArray();
        // N19 entry fields 1, 2, 3 are slot, skill (281) and level respectively.
        for(byte i=0;i<14;i++)
            Check((payload.AsSpan().IndexOf(new byte[]{8,i,16,153,2,24,1})>=0) == (slot==i),"N19 tracking skill on correct shortcut only");
    }
    s=Player(6); s.Phase="Dungeon";
    await Swap(5,13,13,true);
    await Swap(4,13,4,true);
    await Swap(4,4,4,false);
    await Swap(6,13,4,false);
    await Swap(5,7,4,false);
    s.Phase="Town"; await Swap(4,5,5,false);
    s=Player(2); s.Phase="Dungeon"; await Swap(5,13,13,true);
    await Op(28,[0,13,5,0,0,0,0,0]);
    var failure=((MemoryStream)s.Stream).ToArray();
    Check(failure.AsSpan(16).SequenceEqual(Packets.Fail(20)) && CharStore.GetSkills(s.Selected)[281].Slot==13,"malformed drag rejected");
    s=Player(5); s.Phase="Dungeon"; await Swap(5,13,13,false);
    Pass("skill guide C28/N19, H to Ctrl, displacement, ordinary/empty/no-op, town and levels 21/49/50");
    return;
}
long Count(long id) => CharStore.GetInventory(s.Selected).Where(x => x.ItemId == id).Sum(x => x.Count);
void Give(long id, int count)
{
    var row = db.AddInventoryItem(s.Account, s.Selected.Id, id, count).Row;
    Check(row != null, "grant " + id); s.Selected = row;
}
if(args.Contains("--summer21")){
 var timed=activities.Read();
 activities.Update(timed.Revision,true,[..timed.Events,new(426,"希曼",true),new(802,"通行券",true)]);
 s=Player(1);s.Town=39;s.Area=0;
 await Op(681,Words(802,1,0));
 Check(db.GetSeason(s.Account).BladePass.Character==1,"bind");
 await Op(681,Words(802,1,1));
 Check(db.GetSeason(s.Account).BladePass.Character==1,"no rebind");
 var st=db.GetSeason(s.Account);var pass21=st.BladePass;
 // V34 indexes both 100-byte arrays by reward level, leaving slot 0 unused.
 void CheckPassFlags(ReadOnlySpan<byte> body,int free,int premium,string stage){
     Check(body.Length==357,"pass packet size "+stage);
     for(int slot=0;slot<100;slot++){
         Check(body[157+slot]==(slot>0&&slot<=free?1:0),"free flag "+stage+" slot "+slot);
         Check(body[257+slot]==(slot>0&&slot<=premium?1:0),"premium flag "+stage+" slot "+slot);
     }
 }
 void CheckPassReply(int free,int premium,string stage,int slot=-1,int state=-1){
     var frames=((MemoryStream)s.Stream).ToArray();
     int sent=0;
     for(int at=0;at<frames.Length;){
         int size=ToInt32(frames,at+3);
         Check(size>=16&&size<=frames.Length-at,"pass frame "+stage);
         if(frames[at]==0&&ToUInt16(frames,at+1)==2089){
             CheckPassFlags(frames.AsSpan(at+16,size-16),free,premium,stage);
             if(slot>=0)Check(ToInt32(frames,at+16+29+16*slot+8)==state,"mission status "+stage);
             sent++;
         }
         at+=size;
     }
     Check(sent==1,"one pass refresh "+stage);
 }
 CheckPassFlags(pass21.Packet(0,s.Selected),0,0,"new");
 Check(!pass21.Matches(rows[1]),"wrong char");
 Check(pass21.Level==1&&ToInt32(pass21.Packet(0,s.Selected),3)==600,"pass Lv1 baseline");
 await Op(681,Words(802,4,0,2));
 CheckPassReply(0,0,"premature",0,0);
 var probe=new BladePass2021();
 Check(probe.Designate(s.Account,s.Selected),"fixture bind");
 var thu=new DateTimeOffset(2026,12,24,6,0,0,TimeSpan.FromHours(8));
 int[] mids=[2,6,11,1,4,5,7,20];
 int[] targets=[2,1,10,5,10,150,3,3];
 for(int day=0;day<5;day++)foreach(var fact in new[]{BladePass2021.Fact.Attendance,BladePass2021.Fact.Shop}){
     probe.Record(s.Selected,thu.AddDays(day),fact,10);
     probe.Record(s.Selected,thu.AddDays(day),fact);
     Check(probe.Progress[fact==BladePass2021.Fact.Attendance?3:7]==Math.Min(day+1,fact==BladePass2021.Fact.Attendance?5:3),"distinct days");
 }
 var mon=thu.AddDays(4);
 foreach(var fact in new[]{BladePass2021.Fact.RankS,BladePass2021.Fact.GoldCard,BladePass2021.Fact.Fatigue,BladePass2021.Fact.RecommendedClear,BladePass2021.Fact.RecommendedKill})
     probe.Record(s.Selected,mon,fact,200);
 Check(probe.Experience==0&&probe.PendingMissionXp==255&&probe.Progress.SequenceEqual(targets),"all eight ready, no XP");
 int[] claimXp=[100,100,100,2000,700,700,700,700];
 var oldPass=JsonSerializer.Deserialize<BladePass2021>(JsonSerializer.Serialize(probe));
 oldPass.PendingMissionXp=0;oldPass.Experience=5100;
 Check(oldPass.ConfirmMission(s.Selected,mon,1,5)&&oldPass.Experience==5100,"legacy ready row already credited");
 var expired21=JsonSerializer.Deserialize<BladePass2021>(JsonSerializer.Serialize(probe));
 Check(!expired21.ConfirmMission(s.Selected,mon.AddDays(1),0,2)&&expired21.PendingMissionXp==248,"daily pending expired");
 Check(!expired21.ConfirmMission(s.Selected,thu.AddDays(7),1,5)&&expired21.PendingMissionXp==0&&expired21.Experience==0,"weekly pending expired");
 for(int slot=0;slot<8;slot++){
     int page=slot<3?0:1,at=29+16*slot;
     var wire=probe.Packet(0,s.Selected);
     Check(ToInt32(wire,at)==mids[slot]&&ToInt32(wire,at+4)==targets[slot]&&ToInt32(wire,at+8)==1,"task ready "+slot);
     Check(!probe.ConfirmMission(rows[1],mon,page,mids[slot])&&!probe.ConfirmMission(s.Selected,mon,1-page,mids[slot]),"invalid mission owner/page");
     for(int k=0;k<2;k++)Check(probe.ConfirmMission(s.Selected,mon,page,mids[slot])&&probe.Experience==claimXp.Take(slot+1).Sum(),"confirm once "+slot);
     Check(ToInt32(probe.Packet(0,s.Selected),at+8)==2,"task done "+slot);
 }
 Check(!probe.ConfirmMission(s.Selected,mon,0,999)&&!probe.ConfirmMission(s.Selected,mon,-1,2),"bad mission");
 Check(probe.RefreshPeriod(mon.AddDays(1).AddSeconds(-1))&&probe.ConfirmedMissions==255,"before reset");
 Check(!probe.ConfirmMission(s.Selected,mon.AddDays(1),0,2)&&probe.ConfirmedMissions==248&&probe.Progress[0]==0,"daily reset");
 Check(!probe.ConfirmMission(s.Selected,thu.AddDays(7),1,1)&&probe.ConfirmedMissions==0&&probe.Progress.Sum()==0,"weekly reset");
 probe.Experience=23399;
 Check(probe.Record(s.Selected,thu.AddDays(7),BladePass2021.Fact.Fatigue,10)==0&&probe.Experience==23399,"wait before cap");
 Check(probe.ConfirmMission(s.Selected,thu.AddDays(7),0,11)&&probe.Level==40&&ToInt32(probe.Packet(0,s.Selected),3)==24000,"XP cap");
 Check(probe.Record(s.Selected,thu.AddDays(7),BladePass2021.Fact.RankS,2)==0&&probe.ConfirmMission(s.Selected,thu.AddDays(7),0,2),"cap progress");
 Console.WriteLine("CHECK pass21 all 8 missions / distinct days / rollover / caps passed");
 var utc=DateTimeOffset.UtcNow;
 pass21.Record(s.Selected,utc,BladePass2021.Fact.RankS,2);
 pass21.Record(s.Selected,utc,BladePass2021.Fact.GoldCard,3);
 pass21.Record(s.Selected,utc,BladePass2021.Fact.Fatigue,10);
 Check(pass21.Experience==0&&pass21.PendingMissionXp==71,"daily weekly awaiting claim");
 foreach(var act in new[]{BladePass2021.Fact.RankS,BladePass2021.Fact.GoldCard,BladePass2021.Fact.Fatigue})await (Task)typeof(GameServer).GetMethod("Pass21Fact",flags).Invoke(server,[s.Stream,s,act,10,false]);
 s.Selected=db.FindCharacter(1);
 var readySave=new CharStore(cfg,log,root).GetSeason(s.Account).BladePass;
 Check(readySave.PendingMissionXp==71&&readySave.Experience==0&&readySave.Level==1,"pending tasks survive relog");
 await Op(681,Words(802,4,1,2));CheckPassReply(0,0,"wrong page",0,1);
 for(int retry=0;retry<2;retry++){
     await Op(681,Words(802,4,0,2));CheckPassReply(0,0,"rank confirmed",0,2);
     await Op(681,Words(802,4,1,7));CheckPassReply(0,0,"weekly gold confirmed",6,2);
 }
 var rankSave=new CharStore(cfg,log,root).GetSeason(s.Account).BladePass;
 Check(rankSave.ConfirmedMissions==65&&rankSave.Experience==800&&rankSave.PendingMissionXp==6&&rankSave.Level==2,"C681 confirm persisted without extra XP");
 Check(ToInt32(rankSave.Packet(0,s.Selected),37)==2&&ToInt32(rankSave.Packet(0,s.Selected),3)==1400,"reload XP + status");
 Console.WriteLine("CHECK pass21 C681 daily+weekly / repeat / N2089 / save reload passed");
 await Op(680,Words(802,0,1));Check(db.GetSeason("elite").BladePass.Outbox.Count==0&&db.GetSeason("elite").BladePass.Receipts.SetEquals(["bladepass21/free/1"]),"free mail only");
 CheckPassReply(1,0,"free claim");
 await Op(680,Words(802,0,1));Check(db.GetSeason("elite").BladePass.Receipts.Count==1,"no duplicate");
 CheckPassReply(1,0,"free repeat");
 Give(Stella21.Note,300);
 await Op(21,[..Words(490022824,1,100000390,100000827),0]);
 Check(Count(Stella21.Note)==100&&Count(490022824)==1,"shop debit");
 async Task Unpack21(int id){
 var index=CharStore.GetInventory(s.Selected).First(x=>x.ItemId==id).Slot;
 await Op(160,[..GetBytes((ushort)index),..Words(1)]);}
 await Unpack21(490022824);Check(Count(Stella21.Gold)==120&&Count(Stella21.Note)==100,"no double cost");
 Give(Stella21.Note,300);
 await Op(21,[..Words(490022824,1,100000390,100000827),0]);
 Check(Count(Stella21.Note)==400,"weekly cap");
 Give(Stella21.Box,1);await Unpack21(Stella21.Box);Check(Count(Stella21.Note)==500,"100 notes");
 await Op(21,[..Words(490022822,4,100000390,100000827),0]);
 Check(Count(Stella21.Note)==500,"daily cap");
 await Op(21,[..Words(490022822,3,100000390,100000827),0]);
 Check(Count(Stella21.Note)==470,"daily buy");
 Check(!Stella21.Eligible(rows[0] with{Level=16},100000151)&&Stella21.Eligible(rows[0],100000151),"gate");
 var next21=db.GetSeason(s.Account);next21.BladePass.Experience=24000;next21.BladePass.Premium=true;
 Check(next21.BladePass.Claim(s.Selected,0,0,next21)==39&&next21.BladePass.Claim(s.Selected,1,0,next21)==40&&next21.BladePass.Claim(s.Selected,0,0,next21)==0,"all 80");
 CheckPassFlags(next21.BladePass.Packet(0,s.Selected),40,40,"all 80");
 Check(new CharStore(cfg,log,root).GetSeason("elite").BladePass.Receipts.Count==1,"durable");
 await Op(707,Words(100000827));
 Check(db.GetSeason("elite").Counts.ContainsKey("d/stella21/buff/1"),"buff");
 Check(db.GetNpcShopPurchaseCounts(s.Selected,100000827,utc).Count==2,"shop count");
 await Op(681,Words(426,0));
 Check(db.GetSeason("elite").Counts["d/stella21/buff/1"]==1,"buff repeat");
 Give(BladePass2021.PremiumVoucher,2);
 ushort voucherSlot=(ushort)CharStore.GetInventory(s.Selected).First(x=>x.ItemId==BladePass2021.PremiumVoucher).Slot;
 await Op(44,[..GetBytes(voucherSlot),0,0,0,0,0,..Words(BladePass2021.PremiumVoucher,0)]);
 Check(db.GetSeason("elite").BladePass.Premium&&Count(BladePass2021.PremiumVoucher)==1,"premium voucher");
 CheckPassReply(1,0,"premium unlocked");
 await Op(680,Words(802,1,1));Check(db.GetSeason("elite").BladePass.Receipts.Count==2,"premium claim");
 CheckPassReply(1,1,"premium claim");
 await Op(680,Words(802,1,1));
 CheckPassReply(1,1,"premium repeat");
 var reloadedPass=new CharStore(cfg,log,root).GetSeason("elite").BladePass;
 Check(reloadedPass.Receipts.SetEquals(["bladepass21/free/1","bladepass21/premium/1"])&&reloadedPass.Outbox.Count==0,"two delivered claims after reload");
 CheckPassFlags(reloadedPass.Packet(0,s.Selected),1,1,"reload");
 Console.WriteLine("CHECK pass21 N2089 free=158 premium=258 repeats/reload/all80 passed");
 await Op(44,[..GetBytes(voucherSlot),0,0,0,0,0,..Words(BladePass2021.PremiumVoucher,0)]);
 Check(Count(BladePass2021.PremiumVoucher)==1,"no double spend");
 foreach(var (hour,duration) in new[]{(9,10),(13,10),(19,30),(21,30)}){
   var start=new DateTimeOffset(2026,12,24,hour,0,0,TimeSpan.FromHours(8));
   Check(SummerNative.Show(start.AddSeconds(-1))==0&&SummerNative.Show(start.ToUniversalTime())==hour,"show start");
   Check(SummerNative.Show(start.AddMinutes(duration).AddSeconds(-1))==hour&&SummerNative.Show(start.AddMinutes(duration))==0,"show stop");
 }
 var visibility=activities.VisibilityPacket(s.Selected);
 var shown=Enumerable.Range(0,ToUInt16(visibility,0)).Select(i=>ToUInt16(visibility,2+15*i)).ToArray();
 Check(new ushort[]{157,426,802}.All(i=>shown.Count(v=>v==i)==1),"show and shop enabled");
 void CheckPassWindow(byte[] frame,long start,long end){
     int tail=2+15*ToUInt16(frame,0);
     int pos=Enumerable.Range(0,frame[tail]).Select(i=>tail+1+50*i).Single(off=>ToUInt16(frame,off)==802);
     Check(frame.Length==tail+1+50*frame[tail]&&ToInt32(frame,pos+2)==start&&ToInt32(frame,pos+6)==end,"N108 pass window");
 }
 CheckPassWindow(visibility,0,int.MaxValue);
 var oldWindow=activities.Read();
 var begins=utc.AddDays(-2);var ends=utc.AddDays(3);
 activities.Update(oldWindow.Revision,true,oldWindow.Events.Select(e=>e.Id==802?e with{StartUtc=begins,EndUtc=ends}:e).ToArray());
 CheckPassWindow(activities.VisibilityPacket(s.Selected),begins.ToUnixTimeSeconds(),ends.ToUnixTimeSeconds());
 activities.Update(activities.Read().Revision,true,oldWindow.Events);
 Console.WriteLine("CHECK pass21 N108 unlimited and timed window passed");
 s.Phase="Dungeon";s.DungeonId=100000151;s.DungeonEnteredAt=utc;s.SettlementPublished=true;
 Check(SummerNative.Encounter(s.Selected,s.DungeonId,499)&&!SummerNative.Encounter(s.Selected,s.DungeonId,500),"encounter rate");
 async Task Encounter21(int roll)=>await (Task)typeof(GameServer).GetMethod("StellaResultAsync",flags).Invoke(server,[s.Stream,s,roll]);
 await Encounter21(10);await Op(297,[1]);
 var notes=Count(Stella21.Note);
 await Op(296,Words(SummerNative.Goods,2));Check(Count(Stella21.Note)==notes,"secret batch rejected");
 await Op(296,Words(SummerNative.Goods,1));Check(Count(Stella21.Note)==notes-10&&Count(SummerNative.Goods)==1,"secret purchase");
 await Op(21,[..Words(SummerNative.Goods,1,SummerNative.Shop,SummerNative.Npc),0]);
 Check(Count(Stella21.Note)==notes-10&&Count(SummerNative.Goods)==1,"secret duplicate");
 s.Phase="Town";s.SettlementPublished=false;s.DungeonId=0;await Unpack21(SummerNative.Goods);
 Check(Count(Stella21.Gold)==140,"20 gold");
 s.Phase="Dungeon";s.DungeonId=100000151;s.SettlementPublished=true;
 await Encounter21(0);
 s.DungeonEnteredAt=utc.AddSeconds(1);
 await Op(21,[..Words(SummerNative.Goods,1,SummerNative.Shop,SummerNative.Npc),0]);
 Check(Count(Stella21.Note)==notes-10,"stale shop rejected");
 await Encounter21(0);
 await Op(21,[..Words(SummerNative.Goods,1,SummerNative.Shop,SummerNative.Npc),0]);
 Check(Count(Stella21.Note)==notes-20&&Count(SummerNative.Goods)==1,"native npc buy");
 await Op(296,Words(SummerNative.Goods,1));
 Check(Count(Stella21.Note)==notes-20&&Count(SummerNative.Goods)==1,"no duplicate after npc buy");
 s.Phase="Town";s.SettlementPublished=false;s.DungeonId=0;
 s=Player(8);
 byte[] order21=[0,0,1,0,0,0,0,..GetBytes(SummerNative.Product),0,0,0,0,0,0,0,0];
 s.Selected=db.SetCera(s.Account,8,25000);
 await Op(64,order21);Check(db.GetCera(s.Selected)==25000,"cannot buy unbound");
 await Op(681,Words(802,1,0));Check(db.GetSeason("watcher").BladePass.Character==8,"bind test buyer");
 s.Selected=db.SetCera(s.Account,8,9899);await Op(64,order21);
 Check(!db.GetSeason(s.Account).BladePass.Premium&&db.GetCera(s.Selected)==9899,"insufficient points");
 s.Selected=db.SetCera(s.Account,8,25000);
 await Op(64,[0,0,2,0,..order21.Skip(4),..order21.Skip(4)]);
 Check(!db.GetSeason(s.Account).BladePass.Premium&&db.GetCera(s.Selected)==25000,"cannot buy two");
 await Op(64,order21);Check(db.GetSeason(s.Account).BladePass.Premium&&db.GetCera(s.Selected)==15100,"9900 once");
 await Op(64,order21);Check(db.GetCera(s.Selected)==15100,"cannot rebuy");
 var restored=new CharStore(cfg,log,root);
 Check(restored.GetCera(restored.FindCharacter(8))==15100&&restored.GetSeason(s.Account).BladePass.Premium,"reload point balance and premium");
 Pass("summer21");return;
}


async Task Enter(uint id, bool expected = true)
{
    var b = new byte[25]; GetBytes(id).CopyTo(b, 0);
    int before = CharStore.GetFatigue(s.Selected);
    await Op(16, b);
    if (id is 100002511 or 100002512 or 100000151)
    {
        if (expected) await Op(16, b);
        int remaining = expected ? Math.Max(0, before - 8) : before;
        Check(CharStore.GetFatigue(s.Selected) == remaining &&
              CharStore.GetFatigue(db.FindCharacter(s.Selected.Id)) == remaining, "guide fatigue and replay " + id);
    }
    Check(expected ? s.DungeonId == id && s.Phase == "DungeonSelect" : s.Phase == "Town", "entry " + id + " " + s.DungeonId + " " + s.Phase + " " + expected);
    if (expected) await Op(37, []);
}
async Task KillAll()
{
    var mobs = s.Season?.Monsters ?? Packets.BaseRoomMonsters(s.MapId);
    foreach (var m in mobs) await Op(39, Words(m.Item1, 0, 0, 0));
}
bool route21=args.Contains("--blade21");
byte[] PackedRoom(uint town,uint area) =>
    (byte[])typeof(GameServer).GetMethod("QuestSnapshot", flags)!.Invoke(server, [s,s.Selected,town,area])!;
byte[] RoomSnapshot(uint town, uint area)
{
    using var z = new System.IO.Compression.ZLibStream(new MemoryStream(PackedRoom(town,area)), System.IO.Compression.CompressionMode.Decompress);
    using var raw = new MemoryStream();
    z.CopyTo(raw);
    return raw.ToArray();
}
void Spawn21()
{
    s.GamePort=ChannelTable.Load(channel,log).DirectoryEndpoints.First(e=>e.Def.Type==22).Port;
    typeof(GameServer).GetMethod("SetChannelEntryTown",flags)!.Invoke(server,[s]);
    Check(s.Town==38 && s.Area==1 && s.X==450 && s.Y==234,"normal login");
}
async Task Move21(uint town,byte area)
{
    await Op(36,[..GetBytes(town),area,..GetBytes((ushort)(town==131?805:370)),..GetBytes((ushort)(town==131?190:155)),5]);
    Check(s.Town==town && s.Area==area,$"target {town}/{area} got {s.Town}/{s.Area}");
}
async Task Exit21(uint town)
{
    Spawn21();
    await Op(36,[..GetBytes(133u),0,..GetBytes((ushort)370),..GetBytes((ushort)155),5,..new byte[11]]);
    Check(s.Town==town && s.Area==0,"warp menu destination "+town);
}
async Task Leave()
{
    await Op(42, []);
    Check(s.Phase == "Town", "leave");
}
async Task Clear()
{
    Check(s.SettlementStarted, "clear " + s.MapId);
    await Op(46, new byte[12]);
    Check(s.SettlementPublished, "settle " + s.DungeonId);
    var prev = db.GetSeason(s.Account).Revision;
    await Op(46, new byte[12]);
    Check(prev == db.GetSeason(s.Account).Revision, "duplicate settlement");
    await Leave();
}
// 12459: the cinematic hides placement 7. The live client never reports its death.
async Task ConfidentialAreaBoss()
{
    var cast=Packets.BaseRoomMonsters(s.MapId);
    Check(cast.Length==8 && cast[0].Item2==109012899 && cast[7].Item2==109012897,"confidential cast");
    Check(Packets.RoomMonsterCount(s.MapId)==7 && Packets.IsStoryExtra(s.MapId,cast[7].Item1),"12459 cinematic only");
    var withoutBoss=cast.Skip(1).Select(m=>(uint)m.Item1).ToHashSet();
    Check(Packets.ClearedEnemyCount(s.MapId,withoutBoss)==6,"Judy cannot substitute for boss");
    var kills=s.Kills;
    var hp=CharStore.GetFatigue(s.Selected);
    var actual=new HashSet<uint>();
    int notifications=0;
    async Task Report(ushort op,byte[] body)
    {
        if(op==39 && ToUInt32(body)!=cast[7].Item1)actual.Add(ToUInt32(body));
        await Op(op,body);
        var wire=((MemoryStream)s.Stream).ToArray();
        for(int at=0;at<wire.Length;){
            int size=ToInt32(wire,at+3);
            Check(size>=16 && at+size<=wire.Length,"confidential packet");
            if(wire[at]==0 && ToUInt16(wire,at+1)==31)notifications++;
            at+=size;
        }
        Check(actual.Count==7 || (!s.SettlementStarted && notifications==0),"premature confidential clear");
    }
    if(args.Contains("--judy-retire")){
        await Report(39,Words(cast[7].Item1,0,0,0));
        await Report(39,Words(cast[7].Item1,0,0,0));
        Check(s.Kills==kills,"no reward for cinematic actor");
    }
    int trace=Array.IndexOf(args,"--judy-trace");
    if(trace>=0)
    {
        foreach(string line in File.ReadLines(args[trace+1])){
            var record=line.Split(' ');
            ushort op=ushort.Parse(record[0]);
            Check(op is 39 or 117 or 191,"unexpected trace packet");
            var body=Convert.FromHexString(record[1]);
            if(op==39 && ToUInt16(body,4)==4)GetBytes((ushort)s.Selected.Id).CopyTo(body,4);
            if(op==117)GetBytes((ushort)s.Selected.Id).CopyTo(body,0);
            await Report(op,body);
        }
    }
    else
    {
        // Native C39 order, with the boss check immediately before the last report.
        int[] order=args.Contains("--judy-boss-first")?[0,1,4,2,3,5,6]:[1,4,2,3,5,6,0];
        foreach(int i in order){
            if(i==0){
                var check=new byte[39];GetBytes(cast[i].Item1).CopyTo(check,2);
                await Report(117,check);
            }
            var msg=new byte[i is 0 or 4 ? 88 : 74];
            GetBytes((uint)cast[i].Item1).CopyTo(msg,0);
            GetBytes(i is 0 or 4 ? (ushort)s.Selected.Id : ushort.MaxValue).CopyTo(msg,4);
            await Report(39,msg);
        }
    }
    Console.WriteLine($"CHECK confidential sent={cast.Length} kills={s.Kills-kills} clear31={notifications} settled={s.SettlementStarted}");
    Check(s.SettlementStarted && notifications==1 && actual.Count==7,"12459 seven required kills");
    await Report(39,Words(cast[0].Item1,0,0,0));
    Check(s.Kills==kills+7 && notifications==1 && CharStore.GetFatigue(s.Selected)==hp,"12459 replay");
}
async Task BladeClear(uint id)
{
    await Enter(id);
    var layout = BladeSongDungeons.Find(id);
    var start = layout.Rooms.First(r => r.Id == layout.First);
    var seen = new HashSet<uint> { start.Id };
    var q = new Queue<BladeSongDungeons.Room[]>(); q.Enqueue([start]);
    while (q.TryDequeue(out var path))
    {
        var end = path[^1];
        if (end.Id == layout.Boss)
        {
            var route=path.ToList();
            // Visit the two friendly placements off the shortest Blood Butterfly path.
            if(id is >=400001481 and <=400001490)
                route=new uint[]{400003105,400003112,400003113,400003111,400003110,400003116,400003115}
                    .Select(map=>layout.Rooms.Single(room=>room.Id==map)).ToList();
            if(id is >=400001411 and <=400001420)
                foreach(uint map in new uint[]{100002547,100002546,100002545,100002549,100002550,100002551})
                    route.Add(layout.Rooms.Single(room=>room.Id==map));
            var visitedMaps=new HashSet<uint>();
            foreach (var r in route)
            {
                if (r.Id != start.Id) { await Op(45, [r.X, r.Y, .. new byte[62]]); await Op(37, []); }
                Check(s.MapId == r.Id, "blade move " + id);
                if(!visitedMaps.Add(r.Id))continue;
                uint expected=r.Id switch {100003181=>100003177,100003182=>100003179,100003192=>100003215,100003214=>100003216,_=>0};
                if(expected!=0){
                    var previous=Packets.BaseRoomMonsters(r.Id);
                    if(r.Id==100003214){
                        // 13767 destroys placements 9 and 8, then changes map.
                        foreach(int idx in new[]{9,8})await Op(39,Words(previous[idx].Item1,0,0,0));
                        Check(!s.SettlementStarted,"prison waits for the final layer");
                    }
                    var hp=CharStore.GetFatigue(s.Selected);
                    byte[] msg=new byte[100];msg[0]=r.X;msg[1]=r.Y;msg[10]=1;
                    await Op(45,msg);await Op(37,[]);
                    var current=Packets.BaseRoomMonsters(s.MapId);
                    Check(s.MapId==expected && hp==CharStore.GetFatigue(s.Selected) &&
                        !previous.Select(m=>m.Item1).Intersect(current.Select(m=>m.Item1)).Any(),"blade layer "+expected);
                    if(id==100002463){
                        var kills=s.Kills;
                        foreach(var old in previous)await Op(39,Words(old.Item1,0,0,0));
                        Check(s.Kills==kills && !s.SettlementStarted,"ignore retired actors");
                        await KillAll();
                        Check(s.Kills==kills+current.Length,"layer kills "+expected);
                    }else{
                        var obj=current.Single(m=>m.Item2==70216);
                        if(expected==100003216){
                            int before=s.Kills;
                            foreach(var extra in current.Where(m=>m.Item2!=70216))await Op(39,Words(extra.Item1,0,0,0));
                            Check(before==s.Kills && !s.SettlementStarted && Packets.RoomMonsterCount(expected)==1,"prison cast cannot settle");
                        }
                        await Op(39,Words(obj.Item1,0,0,0));
                        Check(s.SettlementStarted,"ending layer "+expected);
                    }
                    Console.WriteLine("CHECK layer "+expected);
                }else if(id==100002466 && r.Id==100003197){
                    await ConfidentialAreaBoss();
                }else if(id==100002463 && r.Id is 100003178 or 100003180){
                    var enemies=Packets.BaseRoomMonsters(r.Id);
                    var firstCast=Packets.BaseRoomMonsters(100003181);
                    var beforeKills=s.Kills;
                    var beforeFatigue=CharStore.GetFatigue(s.Selected);
                    var beforeDrops=s.GroundDrops.Count;
                    var beforeExp=CharStore.GetExp(s.Selected);
                    foreach(var extra in firstCast.Concat(r.Id==100003180?Packets.BaseRoomMonsters(100003182):[])){
                        var report=new byte[88];
                        GetBytes((uint)extra.Item1).CopyTo(report,0);
                        GetBytes((ushort)s.Selected.Id).CopyTo(report,4);
                        await Op(39,report);
                        var bytes=((MemoryStream)s.Stream).ToArray();
                        Check(bytes.Length==25 && ToUInt16(bytes,1)==38 && ToUInt16(bytes,16)==extra.Item1,"late cinematic acknowledgement");
                    }
                    Check(s.Kills==beforeKills && s.GroundDrops.Count==beforeDrops && CharStore.GetExp(s.Selected)==beforeExp &&
                          !s.SettlementStarted && (!s.KilledByMap.TryGetValue(r.Id,out var touched)||touched.Count==0),
                          "late scene actor changed combat "+r.Id);
                    if(r.Id==100003178){
                        // Order from the 14:21 local run, expressed as PVF placement indices.
                        int[] order=[5,2,3,0,4,2,6,1,0,2,1];
                        var unique=new HashSet<ushort>();
                        foreach(int i in order){
                            var actor=enemies[i].Item1;
                            var report=new byte[88];
                            GetBytes((uint)actor).CopyTo(report,0);
                            GetBytes((ushort)s.Selected.Id).CopyTo(report,4);
                            await Op(39,report);
                            unique.Add(actor);
                            Check(!s.SettlementStarted && s.Kills==beforeKills+unique.Count,"duplicate in snow room 2");
                        }
                        Check(enemies.Length==7 && s.KilledByMap[r.Id].Count==7,"room 2 clear");
                    }else await KillAll();
                    Check(CharStore.GetFatigue(s.Selected)==beforeFatigue,"no fatigue on kill or replay");
                    Console.WriteLine($"CHECK snowy combat {r.Id} kills={s.Kills-beforeKills} settled={s.SettlementStarted}");
                }else if(r.Id==100003211){
                    int before=s.Kills;
                    await KillAll();
                    Check(s.Kills==before && Packets.RoomMonsterCount(r.Id)==0,"prison intro retires both actors");
                }else if(r.Id is 100003202 or 100003207){
                    var dummy=Packets.BaseRoomMonsters(r.Id).Single();
                    Check(dummy.Item2==70216 && !s.SettlementStarted,"forest dummy "+r.Id);
                    await Op(39,Words(dummy.Item1,0,0,0));
                    Check(s.SettlementStarted,"forest scene "+r.Id);
                    Console.WriteLine($"CHECK forest map={r.Id} dummy={dummy.Item1} settled={s.SettlementStarted}");
                }else if(r.Id is 400003111 or 400003113 or 400003128 or 400003132){
                    var cast=Packets.BaseRoomMonsters(r.Id);
                    int n=cast.Length-1;
                    Check(Packets.RoomMonsterCount(r.Id)==n && Packets.IsExtendedFriend(r.Id,cast[n].Item1)
                       && Packets.NativeMonsterTeam(r.Id,cast[n].Item1)==0,"ally placement "+r.Id);
                    int before=s.Kills;
                    if(layout.Stage%2==0){
                        await Op(39,Words(cast[n].Item1,0,0,0));
                        Check(s.Kills==before,"no ally credit");
                    }
                    for(int i=0;i<n;i++){
                        Check(Packets.NativeMonsterTeam(r.Id,cast[i].Item1)==100,"hostile team");
                        await Op(39,Words(cast[i].Item1,0,0,0));
                        Check(Packets.ClearedEnemyCount(r.Id,s.KilledByMap[r.Id])==i+1,"ally excluded "+r.Id);
                    }
                    Check(s.Kills==before+n && !s.SettlementStarted,"ally room "+r.Id);
                    Console.WriteLine($"CHECK ally dungeon={id} map={r.Id} hostile={n} allyReport={layout.Stage%2==0}");
                }else await KillAll();
                if(args.Contains("--blade21") && BladeSongDungeons.IsActivityDungeon(id)){
                    foreach(var drop in s.GroundDrops.Values.Where(d=>!d.Picked&&d.Map==s.MapId).ToArray()){
                        // Independent V34 pot-fragment rolls can share a death packet.
                        if(drop.Item==490026290){
                            Check(drop.Count==1,"one additional pot fragment");
                            continue;
                        }
                        Check(CharStore.IsKnownEquipment(drop.Item),"activity equipment "+drop.Item);
                        if(db.GetBladeSong(s.Account).Journal.Counts.GetValueOrDefault(5)==0){
                            // Story rewards can fill the initial 24 slots. Check refusal before opening more slots in this sandbox.
                            int stage=CharStore.GetExpansionStage(s.Selected);
                            var bag=CharStore.GetInventory(s.Selected);
                            if(Enumerable.Range(9,24+stage*8).All(slot=>bag.Any(i=>i.Slot==slot))){
                                await Op(43,Words((int)drop.Key));
                                Check(!s.GroundDrops[drop.Key].Picked && CharStore.GetInventory(s.Selected).SequenceEqual(bag),"full bag keeps ground loot");
                                Check(db.GetBladeSong(s.Account).Journal.Counts.GetValueOrDefault(5)==0,"failed pickup awards no progress");
                                var expanded=db.AdvanceExpansionStage(s.Account,s.Selected.Id,stage);
                                Check(expanded.Row!=null && expanded.NewStage==stage+1,"sandbox opens eight more slots");
                                s.Selected=expanded.Row;
                            }
                            await Op(43,Words((int)drop.Key));await Op(43,Words((int)drop.Key));
                            Check(db.GetBladeSong(s.Account).Journal.Counts[5]==1,"pickup counted once");
                        }
                    }
                }
            }
            await Clear(); return;
        }
        foreach (var r in layout.Rooms.Where(r => Math.Abs(r.X - end.X) + Math.Abs(r.Y - end.Y) == 1 && seen.Add(r.Id))) q.Enqueue([.. path, r]);
    }
    throw new Exception("unreachable blade " + id);
}
List<SeasonCatalog.Room> Route(SeasonCatalog.Dungeon d)
{
    var start = d.At(d.First);
    var seen = new HashSet<uint> { start.Id };
    var q = new Queue<List<SeasonCatalog.Room>>(); q.Enqueue([start]);
    while (q.TryDequeue(out var path))
    {
        var last = path[^1];
        if (last.Id == d.Boss) return path;
        foreach (var r in d.Rooms.Where(r => d.Move(last, r.X, r.Y) != null && seen.Add(r.Id))) q.Enqueue([.. path, r]);
    }
    throw new Exception("unreachable " + d.Id);
}
List<SeasonCatalog.Room> Leg(SeasonCatalog.Dungeon d, SeasonCatalog.Room start, uint target)
{
    var seen = new HashSet<uint> { start.Id };
    var q = new Queue<List<SeasonCatalog.Room>>(); q.Enqueue([start]);
    while (q.TryDequeue(out var path))
    {
        var last = path[^1];
        if (last.Id == target) return path.Skip(1).ToList();
        foreach (var r in d.Rooms.Where(r => d.Move(last, r.X, r.Y) != null && seen.Add(r.Id))) q.Enqueue([.. path, r]);
    }
    throw new Exception("unreachable " + target + " in " + d.Id);
}
async Task Run(uint id, int? watcherCost = null)
{
    long beforeStones = Count(10312874);
    await Enter(id);
    var run = s.Season;
    if (watcherCost.HasValue)
        Check(id == 100002511 && Count(10312874) == beforeStones - watcherCost.Value, "watcher entry cost");
    if (id == 400002101 && s.Selected.Id == 1)
    {
        foreach (ushort skill in new ushort[] { 297, 300 })
            await Op(38, [0, .. GetBytes(skill), .. new byte[12]]);
        var logbook = db.GetBladeSong("elite");
        Check(logbook.Mission(13).Progress == 1 && logbook.Mission(22).Progress == 1, "awakening casts");
    }
    int endGuideStones = 0;
    var rooms = Route(run.Dungeon);
    if (id == 100002512)
    {
        // 终末的引导：主线最短路径不经过两个黄标支路房，这里绕行两间确认每只“凝结的终末之气息”独立掉落。
        var seq = new List<SeasonCatalog.Room>();
        var cur = run.Dungeon.At(run.Dungeon.First)!;
        seq.Add(cur);
        foreach (uint target in run.Dungeon.Rooms.Where(r => r.Enemies.Any(e => e[0] == 109013274)).Select(r => r.Id)
                     .Append(run.Dungeon.Boss))
        {
            foreach (var next in Leg(run.Dungeon, cur, target)) { seq.Add(next); cur = next; }
        }
        rooms = seq;
    }
    foreach (var r in rooms)
    {
        if (r.Id != run.Dungeon.First) { await Op(45, [r.X, r.Y, .. new byte[62]]); await Op(37, []); }
        Check(s.MapId == r.Id, "move " + id + " " + s.MapId + " expected " + r.Id);
        if (id == 100002512)
        {
            // 终末的引导：黄标房间的“凝结的终末之气息”(109013274) 死亡当帧立即掉 7~11 个时间引导石，重复上报不重复掉。
            foreach (var m in s.Season?.Monsters ?? Packets.BaseRoomMonsters(s.MapId))
            {
                bool alreadyDead = s.KilledByMap.TryGetValue(s.MapId, out var dead) && dead.Contains(m.Item1);
                var beforeKeys = s.GroundDrops.Values.Where(d => d.Map == s.MapId && !d.Picked).Select(d => d.Key).ToHashSet();
                await Op(39, Words(m.Item1, 0, 0, 0));
                if (m.Item2 == 109013274 && !alreadyDead)
                {
                    var added = s.GroundDrops.Values.Where(d => d.Map == s.MapId && !d.Picked && !beforeKeys.Contains(d.Key)).ToArray();
                    Check(added.Length == 1 && added[0].Item == 10312874 && added[0].Count is >= 7 and <= 11, "end guidestone drop");
                    await Op(39, Words(m.Item1, 0, 0, 0));
                    Check(s.GroundDrops.Values.Count(d => d.Map == s.MapId && !d.Picked && !beforeKeys.Contains(d.Key)) == 1, "end guidestone replay");
                    endGuideStones++;
                }
            }
            Check(s.Season.Monsters.Where(m => m.Item2 == 109013274).All(m => s.GroundDrops.Values.Any(d => d.Map == s.MapId && d.Item == 10312874 && !d.Picked && d.Count is >= 7 and <= 11)), "end guidestone per stone");
        }
        else await KillAll();
    }
    if (id == 100002512)
    {
        Check(endGuideStones == 2, "end guidestone rooms");
        // The boss now drops equipment on the ground. Exercise the actual C43 pickup before leaving.
        var gear = s.GroundDrops.Values.Where(d=>d.Map==run.Dungeon.Boss && !d.Picked && d.Item!=10312874 && d.Item>0).ToArray();
        Check(gear.Length is 1 or 2 && gear.All(d=>d.Count==1), "end guide boss ground equipment");
        foreach (var drop in gear)
        {
            await Op(43, GetBytes(drop.Key));
            Check(s.GroundDrops[drop.Key].Picked, "end guide equipment pickup");
        }
    }
    int lightBefore = id == 100002511 ? db.GetSeason(s.Account).WatcherGauge.GetValueOrDefault(s.Selected.Id) : 0;
    await Clear();
    if (id == 100002511)
        Check(db.GetSeason(s.Account).WatcherGauge[s.Selected.Id] == Math.Min(300000, lightBefore + (run.Dungeon.Maze == 3 ? 25004 : 4800)), "watcher gauge");
}
byte[] Quest(ushort op, uint id) => [.. GetBytes(op), .. GetBytes((ushort)id), 0, 0];
async Task Accept(uint id)
{
    await Op(31, Quest(31, id));
    Check(s.AcceptedQuests.Contains(id), "accept " + id + " lv=" + s.Selected.Level + " offers=" + string.Join(',', QuestCatalog.Available(s.Selected).Take(20)));
}
async Task Finish(uint id)
{
    await Op(34, Quest(34, id));
    Check(CharStore.GetCompletedQuests(s.Selected).Contains(id), "finish " + id);
}

if(args.Contains("--objectives")){await CheckObjectives();return;}
foreach (var d in SeasonCatalog.Data.Dungeons) Check(Route(d).Count > 0, "layout " + d.Id);
// 回归：所有非活动教程路由的副本都必须可进入（7115 曾因房间 53129/53130 未注册而恒被拒）。
foreach (var route in TutorialCatalog.Routes.Where(r => !r.EventOnly))
    Check(Packets.IsDungeonSupported(route.Dungeon), "tutorial dungeon " + route.Dungeon + " job " + route.Job);
foreach (var room in TutorialCatalog.Find(7115)!.Rooms)
    Check(Packets.IsMapDataReady(room.Id), "tutorial 7115 room " + room.Id);
Pass("all tutorial dungeons enterable");
foreach (var d in BladeSongDungeons.Layouts.Value)
{
    var keys=new HashSet<ushort>();
    uint[] layers=d.Id switch {100002463=>[100003177,100003179],100002465=>[100003215],100002469=>[100003216],_=>[]};
    foreach(uint map in d.Rooms.Select(x=>x.Id).Concat(layers)){
        var entries=Packets.BaseRoomMonsters(map);
        var packet=Packets.StartMap(map,7);
        Check(entries.Length==packet[18],"actor count "+map);
        for(int i=0;i<entries.Length;i++){
            var actor=ToUInt16(packet,25+22*i);
            Check(actor==entries[i].Item1 && keys.Add(actor) && ToUInt32(packet,21+22*i)==(TutorialCatalog.Map(map)?.Indexes[actor]??(uint)i),"cross-room actor "+map+"/"+actor);
        }
        if(entries.Length>1){
            var partialMap=Packets.StartMap(map,7,[entries[0].Item1]);
            Check(ToUInt16(partialMap,25)==entries[1].Item1 && ToUInt32(partialMap,21)==(TutorialCatalog.Map(map)?.Indexes[entries[1].Item1]??1u),"filtered placement "+map);
        }
    }
    foreach (var r in d.Rooms) Check(Packets.RoomAt(d.Id, r.X, r.Y).MapId == r.Id, "coord " + d.Id + " " + r.Id);
    Check((TutorialCatalog.IsTutorial(d.Id) || Packets.RoomMonsterCount(d.Boss) > 0) && Packets.BladeKillExp(d.BasisLevel, d.MinLevel, 0) > 0, "blade boss " + d.Id);
}
Pass("163 blade layouts and 53 event mazes");
var name = Encoding.GetEncoding(54936).GetBytes("刃影模拟");
db.EnsureAccount("blade");
if(args.Contains("--group-name")){
    byte[] Wrapped(string n){
        var bytes=Encoding.GetEncoding(54936).GetBytes(n);
        return [..GetBytes(bytes.Length),..bytes];
    }
    await Op(684,Wrapped("云栖"));
    Check(string.IsNullOrEmpty(db.GetAdventureGroup("blade")) && string.IsNullOrEmpty(s.AdventureGroup),"no group from C684");
    await Op(1436,Wrapped("测试团"));await Op(1430,Wrapped("不匹配"));
    Check(s.PendingAdventureName==null && string.IsNullOrEmpty(db.GetAdventureGroup("blade")),"mismatched confirmation ignored");
    await Op(1436,Wrapped("就叫冒险团吧"));await Op(1430,Wrapped("就叫冒险团吧"));
    await Op(5,[11]);
    Check(string.IsNullOrEmpty(db.GetAdventureGroup("blade")),"failed creation does not save group");
    await Op(684,Wrapped("云栖"));
    Check(s.PendingAdventureName is { Confirmed:true, Name:"就叫冒险团吧" },"C684 preserves pending group");
    await Op(5,[11,..Wrapped("云栖"),0,0,255,0,5,0,0,0]);
    Check(s.Roster.Count==1,"created first");
    var frames=((MemoryStream)s.Stream).ToArray();
    int namesSent=0;
    for(int pos=0;pos<frames.Length;){
        int size=ToInt32(frames,pos+3);
        Check(size>=16 && pos+size<=frames.Length,"valid frame");
        if(ToUInt16(frames,pos+1)==1363){
            namesSent++;
            byte[] expected=[..Wrapped("就叫冒险团吧"),1];
            Check(frames.AsSpan(pos+16,size-16).SequenceEqual(expected),"creation roster must contain confirmed group");
        }
        pos+=size;
    }
    Check(namesSent==1 && s.PendingAdventureName==null && s.AdventureGroup=="就叫冒险团吧","group active before selection");
    Check(new CharStore(cfg,log,root).GetAdventureGroup("blade")=="就叫冒险团吧","survives disconnect before C4");
    await Op(1436,Wrapped("就叫i冒险团吧"));await Op(1430,Wrapped("就叫i冒险团吧"));
    await Op(4,[0,0,0,0]);
    Check(db.GetAdventureGroup("blade")=="就叫冒险团吧","selection cannot overwrite first group");
    s=new GameSession{Account="blade",Phase="CharacterList",GamePort=20012,Authed=true,Stream=new MemoryStream(),Roster=db.ListCharacters("blade")};
    foreach(string n in new[]{"对照","关羽","云栖","abc"}){
        await Op(684,Wrapped(n));
        Check(db.GetAdventureGroup("blade")=="就叫冒险团吧" && s.AdventureGroup!=n,"existing group "+n);
    }
    await Op(684,[1,0]);await Op(684,[255,255,255,255]);
    await Op(5,[11,..Wrapped("对照"),0,0,255,0,5,0,0,0]);
    Check(s.Roster.Count==2 && db.GetAdventureGroup("blade")=="就叫冒险团吧","second creation preserves group");
    s=new GameSession{Account="other",Phase="CharacterList",GamePort=20012,Authed=true,Stream=new MemoryStream(),Roster=db.ListCharacters("other")};
    await Op(1436,Wrapped("已有角色团"));await Op(1430,Wrapped("已有角色团"));
    await Op(4,[0,0,0,0]);
    Check(db.GetAdventureGroup("other")=="已有角色团","existing unnamed account selection fallback");
    Pass("C684 / C5 / C1436 / C1430 / C4 group isolation");return;
}
await Op(5, [11, .. GetBytes(name.Length), .. name, 0, 0, 255, 0, 5, 0, 0, 0]);
Check(s.Roster.Count == 1 && s.NewBladeCandidateId == s.Roster[0].Id && s.Roster[0].Level == 1, "create");
await Op(681, Words(368, 1, s.NewBladeCandidateId, 0));
Check(db.GetBladeSong("blade").CharId == s.NewBladeCandidateId, "create acknowledgement id");
await Op(681, Words(368, 1, 0, 0));
var chosen = db.GetBladeSong("blade");
Check(chosen.CharId > 0 && chosen.InitialLevel == 1, "register");
if(route21 && args.Contains("--blade-tutorial")){
    var act21=activities.Read();
    activities.Update(act21.Revision,true,[..act21.Events.Where(e=>e.Id!=802),new(802,"通行券",true)]);
    var freshBlade=db.FindCharacter(chosen.CharId);
    Check(!CharStore.GetSkills(freshBlade).ContainsKey(1) && CharStore.GetSkills(freshBlade).ContainsKey(274),"blade creation excludes skill 1");
    Check(SkillBranches.Initial(1,1,11).Any(v=>v[0]==1),"other swordswoman retains skill");
    var fakeOld=JsonNode.Parse(freshBlade.StateJson)!.AsObject();
    fakeOld["skills"]=new JsonArray(new JsonArray(1,1,3),new JsonArray(274,1,4),new JsonArray(8,1,1));
    fakeOld["skill_tree_inactive"]=fakeOld["skills"].DeepClone();
    var oldRow=typeof(CharStore).GetMethod("CommitCharacterState",flags)!.Invoke(db,[freshBlade,fakeOld.ToJsonString(),0,null,0,0]);
    Check(oldRow!=null,"legacy skill setup");
    Spawn21();await Op(4,[0,0,0,0]);
    var fixedBlade=db.FindCharacter(chosen.CharId);
    Check(!CharStore.GetSkills(fixedBlade).ContainsKey(1) && CharStore.GetSkills(fixedBlade)[274].Slot==4 &&
        !CharStore.GetInactiveSkillTree(fixedBlade).ContainsKey(1),"legacy F fixed without shifting G");
    Check(s.Selected?.Id==chosen.CharId && !CharStore.IsTutorialFinished(s.Selected) && s.Town==38,"tutorial preserved");
    if(args.Contains("--alternate"))await Enter(7118);
    else{
        await Op(120,[]);
        Check(s.DungeonId==100002457 && s.Phase=="DungeonSelect","native tutorial start");
        await Op(37,[]);
    }
    if(args.Contains("--complete")){
        foreach(var room in TutorialCatalog.Find(s.DungeonId).Rooms.OrderBy(r=>r.X)){
            if(room.X!=0){await Op(45,[room.X,room.Y,..new byte[62]]);await Op(37,[]);}
            Check(s.MapId==room.Id,"tutorial room "+room.Id);
            await KillAll();
        }
        Check(s.Op31Sent && CharStore.IsTutorialFinished(s.Selected),"tutorial boss");
        await Op(46,new byte[12]);
    }else Check(!CharStore.IsTutorialFinished(s.Selected),"no early completion");
    Check(CharStore.GetFatigue(db.FindCharacter(chosen.CharId))==156,"free tutorial fatigue");
    await Leave();
    Check((s.Town,s.Area,s.X,s.Y)==(130u,0u,1234,316),"direct nameless town");
    await Op(120,[]);
    Check(s.Phase=="Town" && s.Town==130,"no second bootstrap");
    await Enter(100002457,false);
    Check(s.Town==130 && s.Area==0,"late tutorial request must not send back to Seria");
    var saved=new CharStore(cfg,log,root).ListCharacters("blade").Single();
    Check(CharStore.IsTutorialFinished(saved) && CharStore.GetAcceptedQuests(saved).Count(id=>id==12450u)==1 && !CharStore.GetAcceptedQuests(saved).Contains(3145u),"saved intro");
    byte[] shop21=[0,0,1,0,0,0,0,..GetBytes(SummerNative.Product),..new byte[8]];
    s.Selected=db.SetCera(s.Account,chosen.CharId,9899);
    await Op(64,shop21);
    Check(db.GetSeason(s.Account).BladePass.Character==0 && db.GetCera(s.Selected)==9899,"insufficient balance no auto bind");
    s.Selected=db.SetCera(s.Account,chosen.CharId,25000);
    await Op(64,shop21);await Op(64,shop21);
    var bought=db.GetSeason(s.Account).BladePass;
    Check(bought.Matches(s.Selected)&&bought.Premium&&db.GetCera(s.Selected)==15100,"direct Blade purchase binds once");
    await Move21(130,2);await BladeClear(100002458);
    Check(CharStore.GetFatigue(db.FindCharacter(chosen.CharId))<156,"desert fatigue preserved");
    int spent21=156-CharStore.GetFatigue(db.FindCharacter(chosen.CharId));
    int counted21=db.GetSeason(s.Account).BladePass.Progress[2];
    Check(spent21>1&&counted21==Math.Min(10,spent21),"all room fatigue credited");
    Console.WriteLine($"CHECK pass21 C16+C37 actual fatigue={spent21} credited={counted21}");
    await Finish(12450);await Move21(130,0);await Accept(12451);
    online.TryRemove(chosen.CharId,out _);
    s=new GameSession{Account="blade",Phase="CharacterList",GamePort=20012,Authed=true,Stream=new MemoryStream(),Roster=db.ListCharacters("blade")};
    Spawn21();await Op(4,[0,0,0,0]);await Op(120,[]);
    Check(s.Town==38 && !s.AcceptedQuests.Contains(12450u) && s.AcceptedQuests.Contains(12451u),"keep later progress");
    Pass("new bound Blade direct town, story and relog");return;
}
if(route21 && args.Contains("--rooms")){
    var rosterMethod=typeof(GameServer).GetMethod("BladeSongRosterBody",flags)!;
    var packet=(byte[])rosterMethod.Invoke(server,[s])!;
    Check(packet[1]==1&&ToUInt16(packet,6)==1,"level one binding");
    s=Player(1);await Op(681,Words(368,1,0,0));await Op(681,Words(851,0,16));
    Spawn21();
    async Task DoorMove(uint t,byte area,ushort x,ushort y){
        await Op(36,[..GetBytes(t),area,..GetBytes(x),..GetBytes(y),5,..new byte[11]]);
        Check((s.Town,s.Area)==(t,area),"door landing");
    }
    await DoorMove(39,0,582,177);await DoorMove(38,1,433,311);
    async Task RepeatGate(){
        await DoorMove(133,0,370,155);
        await DoorMove(38,1,433,311);
        var before=new FileInfo(log.Path).Length;
        await Op(1418,[]);
        using var file=File.Open(log.Path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);
        file.Position=before;
        Check(new StreamReader(file).ReadToEnd().Contains("village=39"),"bottom must preserve previous village");
        await DoorMove(39,0,582,177);await DoorMove(38,1,433,311);
    }
    for(int visit=0;visit<10;visit++)await RepeatGate();
    Pass("10 right portal visits to 133, bottom exits to 39, same session");
    // Separate explicit room access from the native return gate.
    await DoorMove(133,0,370,155);
        await DoorMove(133,1,433,311);
        await Op(1418,[]);
        Check((s.Town,s.Area,s.X,s.Y)==(133u,0u,370,155),"private room bottom to Nameless Town");
        await DoorMove(133,1,433,311);
        await Op(36,[..GetBytes(132u),0,..GetBytes((ushort)370),..GetBytes((ushort)155),5,..new byte[11]]);
        Check((s.Town,s.Area)==(133,0),"shared room local exit");
        await RoomCmd("/普通房间");
        Check((s.Town,s.Area)==(38,1),"return to normal room");
    async Task RoomCmd(string cmd){
        var b=Encoding.GetEncoding(54936).GetBytes(cmd);
        await Op(17,[3,0,0,0,0,0,0,..GetBytes(b.Length),..b]);
    }
    Spawn21();
    var journalBefore=JsonSerializer.Serialize(db.GetBladeSong("elite").Journal);
    for(int i=0;i<3;i++){
        await RoomCmd("/刃影房间");Check(s.Town==132&&s.Area==1,"enter room");
        if(i==1){await Op(1418,[]);Check(s.Town==133&&s.Area==0,"town via room");}
        await RoomCmd("/普通房间");Check(s.Town==38&&s.Area==1,"leave room");
    }
    var normalStart=new FileInfo(log.Path).Length;
    await Op(1418,[]);
    using(var logFile=File.Open(log.Path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite)){
        logFile.Position=normalStart;
        Check(new StreamReader(logFile).ReadToEnd().Contains("village=39"),"explicit normal exit");
    }
    await DoorMove(39,0,582,177);await DoorMove(38,1,433,311);await RepeatGate();
    Check(journalBefore==JsonSerializer.Serialize(db.GetBladeSong("elite").Journal),"travel preserved journal");
    var replay=db.GetBladeSong("elite");replay.Journal.Experiences=1;replay.Journal.ExperienceStarted=2;
    Check(db.SaveBladeSong(replay),"prepare completed card");
    await Op(681,Words(368,3,0,1));
    Check(s.Town==132&&s.Area==1&&db.GetBladeSong("elite").Journal.ExperienceStarted==2,"revisit completed card");
    await RoomCmd("/普通房间");s.PartyId=11;await RoomCmd("/刃影房间");Check(s.Town==38,"party denied");
    s=Player(2);Spawn21();await RoomCmd("/刃影房间");Check(s.Town==38,"unbound denied");
    await Op(36,[..GetBytes(133u),0,..GetBytes((ushort)370),..GetBytes((ushort)155),5,..new byte[11]]);
    Check((s.Town,s.Area)==(38,1),"unbound portal denied");
    var reconcile=typeof(GameServer).GetMethod("ReconcileBladeIntro",flags)!;
    List<uint> introCheck=[3145,649];
    reconcile.Invoke(server,[s,introCheck]);Check(introCheck.SequenceEqual(new uint[]{3145,649}),"ordinary");
    s=Player(1);reconcile.Invoke(server,[s,introCheck]);Check(introCheck.Contains(3145u),"cap");
    s=Player(chosen.CharId);s.Selected=db.SetTutorialFinished(s.Account,s.Selected.Id);
    reconcile.Invoke(server,[s,introCheck]);reconcile.Invoke(server,[s,introCheck]);
    Check(introCheck.SequenceEqual(new uint[]{649,12450}),"bound intro once");
    introCheck=[12451];reconcile.Invoke(server,[s,introCheck]);Check(introCheck.SequenceEqual(new uint[]{12451}),"later quest");
    Spawn21();await Op(1418,[]);Check(s.Town==38 && s.Area==0,"new blade normal bottom fallback");
    await Exit21(130);
    Pass("room travel, eligibility, completed card and new blade registration");return;
}
if(route21){
    s=Player(5);Spawn21();await Op(1418,[]);Check(s.Town==38 && s.Area==0,"unbound exit");
    s.Town=130;await Move21(130,2);await Enter(100002458);await Leave();
    Check(s.Town==130 && s.Area==2,"ordinary class story");
    await Enter(400001401,false);
    s=Player(2);Spawn21();await Op(1418,[]);Check(s.Town==38,"ordinary exit");
    await Op(36,[130,0,0,0,0,1,0,1,0,5]);Check(s.Town==38,"unbound");
}
s = Player(chosen.CharId); if(route21)Spawn21(); Check(TutorialCatalog.For(s.Selected).Dungeon == 100002457, "tutorial route"); await Enter(100002457); await Leave();
if(route21){
    Check((s.Town,s.Area,s.X,s.Y)==(130u,0u,1234,316),$"tutorial {s.Town}/{s.Area} {s.X}/{s.Y}");
    await Exit21(130);
    await Move21(130,2);
    Check(s.AcceptedQuests.Remove(12450u),"intro assigned on tutorial exit");
    await Enter(100002458,false);
    s.AcceptedQuests.Add(12450u);
    await Move21(130,0);
    await Op(36,[132,0,0,0,0,1,0,1,0,5]);Check(s.Town==130,"early move");
}
Check(BladeSongRestrictions.IsRestricted(s.Selected), "marked");
await Op(681, Words(851, 0, 16));
if(args.Contains("--blade21")){
    var sword21=Player(2);
    var relog21=typeof(GameServer).GetMethod("ReconcileTicketProjectionAsync",flags)!;
    Check(CharStore.GetGrowType(sword21.Selected)==52,"sword fixture");
    for(int repeat21=0;repeat21<2;repeat21++){
        sword21=Player(2);
        await (Task)relog21.Invoke(server,[sword21.Stream,sword21,(ushort)1715])!;
        Check(sword21.TicketProjectionCharacter==2&&CharStore.GetGrowType(sword21.Selected)==52,"relog state");
    }
    Check((bool)typeof(CharStore).GetMethod("HasNeo",flags)!.Invoke(db,[sword21.Selected])!,"completed quest 8891");
    Console.WriteLine("PASS sword replay x2");
    var ct21=ChannelTable.Load(channel,log);
    var neo21=ct21.DirectoryEndpoints.Single(v=>v.Def.Type==79);
    Check(ct21.GroupOrder.Contains(neo21.Def.Group)&&ct21.ScriptText.Contains("100000739")&&ct21.ScriptText.Contains("[neo_dimension]"),"neo listed");
    var probe21=new GameSession{ GamePort=neo21.Port };
    typeof(GameServer).GetMethod("SetChannelEntryTown",flags)!.Invoke(server,[probe21]);
    Check(probe21.Town==138&&probe21.Area==0,"neo spawn");
    var tiger21=new CharStore.SeasonState();
    var jf=new BladeJournal();
    var fest=typeof(GameServer).Assembly.GetType("FreshRoot.Festival")!;
    int TP(int i)=>(int)fest.GetMethod("TigerProgress",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,[tiger21,i])!;
    foreach(var key21 in new[]{"disjoint","event-clears","upgrades"})tiger21.Counts["fest/"+key21]=200;
    Check(TP(2)==0&&TP(5)==0&&TP(8)==0,"unrelated progress");
    jf.Counts[20]=15;jf.Counts[2]=160;jf.Level=7;
    fest.GetMethod("SyncTigerBlade",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,[tiger21,jf]);
    Check(TP(2)==15&&TP(5)==160&&TP(8)==1,"blade stamp targets");
    Console.WriteLine($"PASS Neo group={neo21.Def.Group} port={neo21.Port} town=138 and Tiger 15/160/7");
    // Legacy fixture: 17/20 growth boxes and the first collection and
    // dismantle chapters were credited before any of their receipts existed.
    var history21=new CharStore.BladeSongState{InitialLevel=1};
    history21.Journal.Counts[5]=19;history21.Journal.Counts[20]=8;
    history21.Journal.Exp=200;
    var journalApi=typeof(GameServer).Assembly.GetType("FreshRoot.Blade2021")!;
    var oldKeys=new HashSet<string>();
    void RebuildJournal(int xp){
        journalApi.GetMethod("Refresh")!.Invoke(null,[history21,25,"20261227",oldKeys,0u,0]);
        byte[] packet=new byte[1024];
        journalApi.GetMethod("Packet")!.Invoke(null,[packet,history21,s.Selected]);
        Check(history21.Journal.Exp==xp && ToInt32(packet,4)==xp,"legacy and N2085 XP "+xp);
        history21=JsonSerializer.Deserialize<CharStore.BladeSongState>(JsonSerializer.Serialize(history21));
    }
    RebuildJournal(200);
    oldKeys.UnionWith(["level-17","level-20","blade21/chapter/5/1","blade21/chapter/20/1"]);
    RebuildJournal(200);
    history21.Journal.Counts[5]=24;
    RebuildJournal(200);
    oldKeys.Add("blade21/chapter/5/2");RebuildJournal(270);RebuildJournal(270);
    oldKeys.Add("level-25");RebuildJournal(300);
    history21.Journal.Counts[21]=4;RebuildJournal(300);
    oldKeys.Add("blade21/chapter/21/1");RebuildJournal(320);
    Console.WriteLine("CHECK legacy 200 / pending gear +70 / level +30 / region +20 / N2085 / reload passed");
    var log21=db.GetBladeSong("blade");
    Check(log21.Journal.Counts[1]==1,"new login");
    await Op(680,Words(851,1));
    Check(Count(490022512)==0,"first chapter needs three logins");
    log21.Journal.Counts[1]=3;
    Check(db.SaveBladeSong(log21),"three logins fixture");
    await Op(681,Words(851,0,16));
    Check(db.GetBladeSong("blade").Journal.Exp==0,"chapter is ready but no XP before click");
    await Op(680,Words(851,1));
    Check(Count(490022512)==80,"chapter and half milestone delivered once");
    Check(new CharStore(cfg,log,root).GetBladeSong("blade").Journal.Exp==250,"claim XP saved");
    await Op(681,Words(851,0,16));
    await Op(680,Words(851,1));Check(Count(490022512)==80&&db.GetBladeSong("blade").Journal.Exp==250,"no duplicate");
    await Op(680,Words(851,33));Check(Count(490022753)==0,"early myth denied");
    await Op(680,Words(851,7));await Op(680,Words(851,7));
    Check(Count(490022512)==80,"half reward once");
    Check(!log21.Mission(1).Claimed,"legacy isolated");
}else{
Check(db.GetBladeSong("blade").Mission(1).Progress == 1, "login");
await Op(680, Words(851, 1)); await Op(680, Words(851, 1));
Check(db.GetBladeSong("blade").Mission(1).Claimed, "daily reward");
}
await Enter(400001401, false);
Pass("create branch 5, register, login and duplicate claim");
for (uint quest = 12450; quest <= 12461; quest++)
{
    if(route21){
        if(quest==12455){s=Player(s.Selected.Id);await Exit21(131);}
        await Move21(quest<12455?130u:131u,(byte)(quest==12451?0:2));
    }
    await Accept(quest);
    await Op(34, Quest(34, quest));
    Check(!CharStore.GetCompletedQuests(s.Selected).Contains(quest), "premature quest");
    if(route21 && quest==12454){
        await Enter(100002461);await Leave();Check(s.Town==130 && s.Area==2,"abandon scenario");
    }
    if (quest == 12451) await Op(33, Quest(33, quest));
    else await BladeClear(quest == 12450 ? 100002458 : 100002459 + quest - 12452);
    if(route21 && quest==12461)
        Check(RoomSnapshot(38,1)[4+3149]==0,"no Seria before turning in the last Blade story quest");
    if(quest==12461 && CharStore.GetExpansionStage(s.Selected)==0 &&
       CharStore.GetInventory(s.Selected).Count(i=>i.Slot is >=9 and <=32)>18)
    {
        var prior=CharStore.GetInventory(s.Selected);
        await Op(34,Quest(34,quest));
        Check(!CharStore.GetCompletedQuests(s.Selected).Contains(quest) &&
            CharStore.GetInventory(s.Selected).SequenceEqual(prior),"retain story quest and rewards on full bag");
        var open=db.AdvanceExpansionStage(s.Account,s.Selected.Id,0);
        Check(open.Row!=null && open.NewStage==1,"sandbox opens equipment slots for Seria rewards");
        s.Selected=open.Row;
    }
    await Finish(quest);
    if(quest==12461)Check(Count(101010373)>0 && Count(100260138)>0,"last story gear delivered");
    if(route21 && quest==12454)Check(s.Town==131&&s.Area==2,"story 131");
    if(route21 && quest==12461){
        Check(s.Town==132&&s.Area==1,"story 132");
        Check(RoomSnapshot(132,1)[4+3149]==0 && RoomSnapshot(38,1)[4+3149]==1,
            "meet Seria immediately on story completion, before the four guides");
    }
}
if(route21){
    await Op(1418,[]);Check(s.Town==132&&s.Area==0,"local exit");
    online.TryRemove(s.Selected.Id,out _);
    s=new GameSession{Account="blade",Phase="CharacterList",GamePort=s.GamePort,Authed=true,
        Stream=new MemoryStream(),Roster=db.ListCharacters("blade"),ChannelReconnect=true,Town=132,Area=1};
    await Op(4,[0,0,0,0]);
    var login=((MemoryStream)s.Stream).ToArray();
    int snapshots=0;
    for(int at=0;at<login.Length;at+=ToInt32(login,at+3)){
        if(login[at]!=0 || ToUInt16(login,at+1)!=342)continue;
        Check(login[at+15]==1 && login.AsSpan(at+16,ToInt32(login,at+3)-16).SequenceEqual(PackedRoom(38,1)),
            "selection and town snapshots both use the new channel room");
        snapshots++;
    }
    Check(snapshots>=2,"early selection and town snapshots present");
    await Op(36,[..GetBytes(132u),1,..GetBytes((ushort)450),..GetBytes((ushort)255),5]);
    Check((s.Town,s.Area)==(38,1),"channel switch keeps shared room");
    var transition=((MemoryStream)s.Stream).ToArray();
    int bitmap=ToInt32(transition,3);
    int scene=bitmap+ToInt32(transition,bitmap+3);
    Check(ToUInt16(transition,1)==23 && ToUInt16(transition,bitmap+1)==342 &&
        transition[bitmap+15]==1 && ToUInt16(transition,scene+1)==24,"publish quest status before scene");
    Check(transition.AsSpan(bitmap+16,scene-bitmap-16).SequenceEqual(PackedRoom(38,1)),
        "channel return sends Seria and warp together");
    await Exit21(132);
    await Move21(132,2);
    int f21=CharStore.GetFatigue(s.Selected);
    await Enter(400001451,false);
    Check(CharStore.GetFatigue(s.Selected)==f21,"wrong gate");
}
Check(s.Selected.Level >= 17, "level 17");
if(route21)Check(db.GetBladeSong("blade").Journal.Exp==250,"unclaimed level box has no XP");
await Op(680, Words(368, 1)); await Op(680, Words(368, 1));
Check(Count(490022926) == 1, "lv17 box");
if(route21)Check(db.GetBladeSong("blade").Journal.Exp==280,"lv17 box XP once");
for (uint quest = 12443; quest <= 12446; quest++)
{
    await Accept(quest);
    if (quest == 12446) await Op(33, Quest(33, quest));
    else {if(route21)await Move21(132,(byte)(quest-12443+2));await BladeClear(400001401 + (quest - 12443) * 50);}
    await Finish(quest);
}
if(args.Contains("--blade21")){
    var j21=db.GetBladeSong("blade");
    {
        var inn = RoomSnapshot(38, 1);
        var bladeRoom = RoomSnapshot(132, 1);
        Check(inn[4+3149] == 1 && bladeRoom[4+3149] == 0 && RoomSnapshot(38, 0)[4+3149] == 0,
            "Seria only in shared inn for Blade without the rescue quest");
        inn[4+3149] = 0;
        Check(inn.SequenceEqual(bladeRoom) && inn[4+29998] == 1, "preserve Nameless warp and quest bitmap");
        Check(!QuestCatalog.EffectiveCompleted(db.FindCharacter(s.Selected.Id)).Contains(3149u), "no stored rescue or progression");
        var location = (s.Town, s.Area);
        (s.Town,s.Area)=(38,1);
        Check(RoomSnapshot(0,0)[4+3149]==1, "keep Seria during untargeted reward refresh");
        (s.Town,s.Area)=location;
    }
    Console.WriteLine(JsonSerializer.Serialize(j21.Journal));
    Check(j21.Journal.Counts.GetValueOrDefault(2)==3,"three regional clears");
    Check(j21.Journal.Counts.GetValueOrDefault(4)>0,"kill counters");
    Check(j21.Journal.Counts.GetValueOrDefault(3)>=3,"boss counters");
    Check(j21.Journal.Counts[1]==3,"same day does not advance the three-login fixture");
    Check(j21.Journal.Counts.GetValueOrDefault(5)==1,"gear exists");
    var gear21=CharStore.GetInventory(s.Selected).First(g=>j21.Journal.Equipment.ContainsKey(g.ItemId));
    activities.Update(activities.Read().Revision,true,[new ActivityControl.Entry(62006,"虎虎新春",true)]);
    int bladeChar=s.Selected.Id;
    (int idx,int item,string key)[] special=[(2,490024928,"fest/tiger-gear-paid"),(5,490024929,"fest/tiger-road-paid"),(8,490024930,"fest/tiger-upgrade-paid")];
    byte[] Stamp21(int i)=>[..new byte[13],..Words(1),(byte)(i/4),(byte)(i%4)];
    j21.Journal.Counts[20]=14;j21.Journal.Counts[2]=159;
    j21.Journal.Level=6;
    Check(db.SaveBladeSong(j21),"near threshold");
    foreach(var (idx21,item21,key21) in special){
        await Op(1949,Stamp21(idx21));
        Check(!db.GetSeason(s.Account).Counts.ContainsKey(key21)&&Count(item21)==0,"early tiger "+idx21);
    }
    var beforeBreak=Count(490022512);
    await Op(26,[0,255,255,0,0,0,0,1,..GetBytes((ushort)gear21.Slot)]);
    Check(Count(490022512)==beforeBreak+1 && db.GetBladeSong("blade").Journal.Counts.GetValueOrDefault(20)==15,"gear disassembly");
    j21=db.GetBladeSong("blade");
    Check(!j21.Mission(1).Claimed,"legacy still unmodified");
    await Move21(132,2);
    await BladeClear(400001401);
    j21=db.GetBladeSong("blade");
    Check(j21.Journal.Counts[2]==160,"clear 160");
    j21.Journal.Counts[1]=29;j21.Journal.Counts[3]=2250;j21.Journal.Counts[4]=18900; // Chapter 10 for bosses, chapter 6 for monsters
    Check(db.SaveBladeSong(j21),"before level 7");
    foreach(var (id,n) in new[]{(1,8),(2,3),(3,10),(4,6),(20,1)})
        for(int k=0;k<n;k++)await Op(680,Words(851,id));
    await Op(681,Words(851,0,16));
    j21=db.GetBladeSong("blade");
    Check(j21.Journal.Level==6,"actual level 6");
    await Op(1949,Stamp21(8));
    Check(!db.GetSeason(s.Account).Counts.ContainsKey(special[2].key),"reject level 6");
    j21.Journal.LastDay="20000101";
    Check(db.SaveBladeSong(j21),"threshold trial");
    await Op(681,Words(851,0,16));
    Check(db.GetBladeSong("blade").Journal.Level==6,"last login outstanding");
    long amount=Count(490022512);
    await Op(680,Words(851,1));await Op(680,Words(851,1));
    Check(Count(490022512)==amount+50,"final login chapter once");
    Check(db.GetBladeSong("blade").Journal.Level==7,"train qualified");
    foreach(var (idx21,item21,key21) in special){
        await Op(1949,Stamp21(idx21));
        var earned21=db.GetSeason(s.Account);
        Check(earned21.Counts.ContainsKey(key21)&&Count(item21)==1,"paid tiger "+idx21);
        var panel21=Packets.TigerPanel(earned21);
        Check(panel21[13+idx21*5+idx21/4]==1,"tiger flag "+idx21);
        s=Player(bladeChar);
        await Op(1949,Stamp21(idx21));
        Check(db.GetSeason(s.Account).Revision==earned21.Revision&&Count(item21)==1,"tiger replay "+idx21);
        Console.WriteLine($"PASS tiger submit {idx21} reward {item21} once");
    }
    j21=db.GetBladeSong("blade");
    for(int k=1;k<=71;k++)j21.Journal.Counts[k]=40500;
    Check(db.SaveBladeSong(j21),"fixture saved");
    await Op(681,Words(851,0,16));
    async Task CollectChapters(){
        foreach(int id in new[]{1,2,3,4,5,20,21,22,24,25,26,27,29,30,31,32,34,35,36,37,39}.Concat(Enumerable.Range(58,14))){
            var receipts=BladeSongRestrictions.Parse(s.Selected).Claimed;
            if(receipts.Contains($"blade21/{id}/1"))continue;
            int max=id<=20?10:5;
            for(int k=1;k<=max;k++)if(!receipts.Contains($"blade21/chapter/{id}/{k}"))await Op(680,Words(851,id));
        }
    }
    Check(db.GetBladeSong("blade").Journal.Level==7,"progress alone never unlocks next rank");
    await CollectChapters();
    foreach(int id in new[]{33,38,43,48,33,38,43,48})await Op(680,Words(851,id));
    Check(Count(490022753)==1&&Count(490022758)==1&&Count(490022754)==6,"7/8/9/10 training prizes, no replay");
    Check(db.GetBladeSong("blade").Journal.Level==10,"training cap");
    await Op(680,Words(851,40));Check(!BladeSongRestrictions.Parse(s.Selected).Claimed.Contains("blade21/40/1"),"premature point shop");
    Check(BladeSongRestrictions.Parse(s.Selected).Claimed.Contains("blade21/1/1"),"final login receipt persisted");
    s=Player(1);await Op(681,Words(368,1,0,0));await Op(681,Words(851,0,16));
    await Op(680,Words(368,1));await Op(680,Words(368,1));
    Check(BladeSongShopCatalog.LevelRewards.All(r=>Count(r.Items[0].Item)==0),"existing Lv100 participants cannot claim new-character growth boxes");
    var cap21=db.GetBladeSong("elite");
    Check(cap21.Journal.Exp==0,"no retroactive level XP");
    var refresh21=typeof(GameServer).GetMethod("RefreshBladeSongProgress",BindingFlags.Static|BindingFlags.NonPublic);
    for(int n=0;n<2;n++)refresh21.Invoke(null,[cap21,s.Selected,null,400001401u,0,0]);
    Check(cap21.Journal.Points==215,"first and repeat points");
    Check(db.SaveBladeSong(cap21),"road");
    var ctr=Count(490022737);
    var scrolls=Count(490022735);
    foreach(int node in new[]{0,0,1,2})await Op(680,Words(368,3,node));
    Check(Count(490022737)==ctr+1&&Count(490022735)==scrolls+20,"points prevent overdraw");
    await Op(681,Words(851,0,16));
    cap21=db.GetBladeSong("elite");
    Check(cap21.Journal.Points==15,"215 points minus two purchases at 100 each, no duplicate or overdraft");
    void CheckConquerors(int first,int second,int third,byte paid){
        var wire=((MemoryStream)s.Stream).ToArray();
        int found=0;
        for(int at=0;at<wire.Length;){
            int len=ToInt32(wire,at+3);
            Check(len>=16 && len<=wire.Length-at,"journal frame");
            if(wire[at]==0&&ToUInt16(wire,at+1)==2085){
                Check(len==824,"journal frame length");
                int slot=at+16+8+72*8;
                foreach(int expected in new[]{first,second,third}){
                    Check(ToInt32(wire,slot)==expected && wire[slot+4]==paid,"conqueror "+expected+" receipt "+paid);
                    slot+=8;
                }
                found++;
            }
            at+=len;
        }
        Check(found>0,"journal refresh");
        Console.WriteLine($"CHECK conquerors {first}/45 {second}/50 {third}/50 paid={paid}");
    }
    CheckConquerors(0,0,0,0);
    cap21.Journal.Counts[21]=4;
    cap21.Journal.Counts[62]=11;
    cap21.Journal.Counts[39]=59;
    Check(db.SaveBladeSong(cap21),"partial chapter progress");
    await Op(680,Words(851,72));
    CheckConquerors(1,2,4,0);
    Check(Count(400330381)==0,"early title denied");
    cap21=db.GetBladeSong("elite");
    for(int k=1;k<=71;k++)cap21.Journal.Counts[k]=50000;
    Check(db.SaveBladeSong(cap21),"cap goals");await Op(681,Words(851,0,16));await Op(681,Words(851,0,16));
    CheckConquerors(45,50,50,1);
    for(int title=72;title<=74;title++)await Op(680,Words(851,title));
    CheckConquerors(45,50,50,1);
    Check(Count(400330381)==1&&Count(400330382)==1&&Count(400330383)==1,"three titles once");
    Check(db.GetBladeSong("elite").Journal.Exp==0,"conqueror titles do not implicitly credit chapters");
    await CollectChapters();
    Check(db.GetBladeSong("elite").Journal.Level==10&&db.GetBladeSong("elite").Journal.Exp==9850,"training cap accessible to existing characters");
    await BladeClear(100002469);
    Check(s.Phase=="Town","imperial prison scenario returns");
    s.GamePort=ChannelTable.Load(channel,log).DirectoryEndpoints.Single(e=>e.Def.Type==79).Port;
    typeof(GameServer).GetMethod("SetChannelEntryTown",flags)!.Invoke(server,[s]);
    Check(s.Town==138&&s.Area==0,"bound special spawn");
    await Enter(400001401,false);
    Spawn21();await Move21(133,0);
    await Move21(133,1);
    await Op(36,[132,0,0,0,0,1,0,1,0,5]);Check(s.Town==133&&s.Area==0,"shared room");
    if(args.Contains("--all-blade-gates")){
        int visited=0;var day21=DateTimeOffset.UtcNow;
        foreach(var l in BladeSongDungeons.Layouts.Value.Where(l=>l.Kind=="activity")){
            byte gate=(byte)(l.Area+2);
            await Move21(133,gate);
            if(CharStore.GetFatigue(s.Selected)<12)
                s.Selected=db.RefreshDailyFatigue(s.Selected,day21=day21.AddDays(1));
            await BladeClear(l.Id);
            Check(s.Town==133&&s.Area==gate,"return "+l.Id);
            await Move21(133,0);visited++;
        }
        Check(visited==150,"150 layouts "+visited);
        Pass("150 gates, boss clears and returns");
    }
    await Move21(38,1);await Move21(133,0);
    Pass("2021 sandbox: story / area / equipment / chapter / exp / 7-10 prizes / replay / points / titles");return;
}
Pass("12 scenario acts and 4 guides, level " + s.Selected.Level);
s = Player(3); await Enter(400001401, false);
s = Player(2); await Enter(400001401, false);
s = Player(1);
await Op(681, Words(368, 1, 0, 0)); await Op(681, Words(368, 1, 1, 0));
Check(db.GetBladeSong("elite").CharId == 1, "one per account");
await Op(680, Words(368, 1)); await Op(680, Words(368, 1));
Check(BladeSongShopCatalog.LevelRewards.All(r => Count(r.Items[0].Item) == (r.RequiredLevel == 100 ? 1 : 0)), "bound at cap: one Lv100 box on replay, no retroactive levels");
Check(CharStore.AvatarExpansionStages.Length == 45 && Enumerable.Range(0,45).All(i =>
    CharStore.AvatarExpansionStages[i].Commodity == ExpansionCatalog.CashAvatarCommodity(i)
    && CharStore.AvatarExpansionStages[i].Expansion == (i+1)*8), "avatar commodities");
foreach (string legacy in new[]{"""{"avatar_expansion_stage":3}""","""{"avatar_expansion":24}""","""{"avatar_expansion":8,"avatar_expansion_stage":3}"""})
    Check(CharStore.GetAvatarCapacity(s.Selected with { StateJson=legacy })==144,"avatar legacy capacity");
await Enter(400002101, false);
await Op(1421, [.. GetBytes((ushort)281), 38, 49, 255, 255]);
Check(db.GetBladeSong("elite").Mission(15).Progress == 1, "track switch");
Give(490025849, 5);
foreach (uint d in new uint[] { 400002101, 400002102, 400002103, 400002104, 400002101 }) await Run(d);
Check(Count(490025849) == 0 && db.GetBladeSong("elite").Mission(3).Progress == 5, "cards and progress");
Pass("bound at cap and four growth maps");
s = Player(3); s.Town = 156;
await Enter(500000003, false);
await Enter(500000002); s.Season.Started = DateTimeOffset.UtcNow.AddSeconds(-90);
await Op(45, [1, 0]); Check(s.MapId == s.Season.Dungeon.First, "forest timeout"); await Leave();
for (uint i = 500000002; i <= 500000021; i++) await Run(i);
Check(db.GetSeason(s.Account).ForestStage == 20 && Count(490025700) == 1 && Count(490025720) == 1 && Count(490025721) == 0, "forest 20");
Pass("forest 20 stages, timeout and first/daily rewards");


async Task Open(int item)
{
    var slot = CharStore.GetInventory(s.Selected).First(i => i.ItemId == item).Slot;
    long before = Count(item);
    await Op(160, [.. GetBytes((ushort)slot), .. Words(1)]);
    Check(Count(item) == before - 1, "open gift " + item);
}
async Task Buy(int item, int qty = 1)
{
    var offer = SeasonCatalog.Data.Shop.First(o => o.Item == item);
    await Op(21, [.. Words(item, qty, (int)offer.Shop, (int)offer.Npc), 0]);
}
long leaves = Count(490025698); await Open(490025700); Check(Count(490025698) == leaves + 5, "forest gift");
Give(490025698, 150);
await Buy(490025794); Check(Count(490025698) == leaves + 150 && Count(490025794) == 1, "tree shop debit");
await Open(490025794); Check(Count(490025698) == leaves + 150, "double charge");
await Buy(490025794); Check(Count(490025698) == leaves + 150, "day limit");
s = Player(4); Give(490025698, 10); await Buy(490025794); Check(Count(490025698) == 10, "cross char limit");
s = Player(3); s.Town = 156;
await Op(1954, Words(101)); Check(!db.GetSeason("other").Counts.ContainsKey("tech/101"), "research prerequisite");
await Op(1954, Words(100)); Check(db.GetSeason("other").Counts.ContainsKey("tech/100"), "research");
await Op(1955, Words(30)); Check(s.DefenseStage == 0, "tower skip");
await Op(1955, Words(0)); Check(s.DefenseStart != default, "tower");
for (int stage = 1; stage <= 30; stage++) { await Op(1953, [1]); await Op(1955, Words(stage)); Check(s.DefenseStage == stage, "stage " + stage); }
Check(db.GetSeason("other").Tree[5] == 1 && db.GetSeason("other").Tree[12] == 3, "stage 30");
Check(SeasonCatalog.Data.DefenseTries == 5 && db.GetSeason(s.Account).Research > 25, "tower resources");
for (int attempt = 2; attempt <= 5; attempt++)
{
    await Op(1955, Words(0)); Check(s.DefenseStage == 0, "try " + attempt);
    for (int i = 1; i <= 30; i++) { await Op(1953, [1]); await Op(1955, Words(i)); }
    Check(s.DefenseStage == 30, "last stage");
}
await Op(1955, Words(0)); Check(s.DefenseStage == 30, "attempt limit");
await Buy(490026072);
int ticketSlot = CharStore.GetInventory(s.Selected).First(i => i.ItemId == 490026072).Slot;
await Op(44, [.. GetBytes((ushort)ticketSlot), 0, .. Words(0, 490026072, 0)]);
await Op(1955, Words(0)); Check(s.DefenseStage == 0 && Count(490026072) == 0, "ticket");
foreach (var gem in SeasonCatalog.Data.Gems) Give(gem, 35);
foreach (var recipe in SeasonCatalog.Data.Recipes)
{
    int[] g = recipe.Key.Reverse().Select(c => SeasonCatalog.Data.Gems[c - 'A']).ToArray();
    await Op(681, Words(4181, 1, g[0], g[1], g[2]));
    Check(db.GetSeason("other").Ring == recipe.Value, "ring " + recipe.Key);
}
var beforeGems = Count(490025758);
await Op(681, Words(4181, 1, 490025758, 490025758, 490025758));
Check(db.GetSeason("other").Recipes.Count == 35 && Count(490025758) == beforeGems, "gem duplicate");
Pass("tree shop, tower stages and 35 recipes");
s = Player(1); s.Town = 77;
await Accept(12213); await Run(100000286); await Finish(12213);
await Accept(12214); await Run(100000286); await Finish(12214);
await Accept(12215); await Op(33, Quest(33, 12215)); await Finish(12215);
await Accept(12216); await Run(100000287); await Finish(12216);
await Accept(12217); await Op(33, Quest(33, 12217)); await Finish(12217);
// The V34 special-reward table also rolls trace items, independently of event grants.
long traceBase=Count(10315595), traceTrade=Count(10315739);
await Run(9650); await Run(100000285); await Run(9651);
long traces=Count(10315595), trade=Count(10315739);
Check(traces >= traceBase+2 && trade >= traceTrade+1, "traces");
await Buy(10315595); Check(Count(10315739) == trade-1 && Count(10315595) == traces+1, "Santorini");
await Enter(400000898, false);
var fatigue = CharStore.GetFatigue(s.Selected);
for (uint floor = 400000897; floor <= 400000916; floor++) await Run(floor);
Check(Count(490016958) == 20 && CharStore.GetFatigue(s.Selected) == fatigue - 20, "courtyard costs");
await Run(400000916); Check(Count(490016958) == 20, "weekly repeat");
Pass("two quest mazes, traces, courtyard 20 floors, weekly limit");
s.Town = 135; await Accept(8886);
await Enter(400001963);
var rs = s.Season;
await Op(1920, Words(14)); Check(rs.Node == 0, "invalid node");
for (int phase = 0; phase < 5; phase++)
{
    int steps = 0;
    while (phase == rs.Phase && ++steps < 20)
    {
        var grid = SeasonCatalog.Data.Grids[phase];
        int id = grid[rs.Node].Next[0];
        await Op(1920, Words(id)); Check(rs.InNode && rs.Node == id, "node " + id); await Op(37, []);
        if (rs.Monsters.Length > 0) { await Op(1921, Words(id)); Check(rs.InNode, "unearned"); }
        await KillAll();
        await Op(1921, Words(id)); Check(!rs.InNode, "clear node");
    }
    Check(rs.Phase == phase + 1 && Count(490023499 + phase) == 1, "phase " + phase);
}
await Clear(); await Finish(8886);
Check(db.GetSeason("elite").AngelPoints > 0, "angel points");
Check(Enumerable.Range(490023499, 5).All(i => Count(i) == 1) && Count(490023497) == 1, "phase items");
await Open(490023499); Check(Count(490023498) == 10, "stamps");
Pass("destiny five phases, invalid nodes and reward boxes");



s = Player(5);
await Op(681, Words(368, 1, 0, 0));
await Op(680, Words(368, 1));
foreach (var (gift, ticket, action) in new[] { (933, 727, 119), (935, 728, 130), (936, 729, 130), (938, 730, 122), (941, 731, 130) })
{
    Give(490022000 + gift, 1); // isolate ticket tests from registration level
    await Open(490022000 + gift);
    int item = 490022000 + ticket;
    Check(Count(item) == 1, "ticket in gift " + item);
    int slot = CharStore.GetInventory(s.Selected).First(i => i.ItemId == item).Slot;
    s.LastTicketUse = default;
    await Op(507, [.. GetBytes((ushort)slot), 0, .. Words(0, action == 130 ? 119 : 130, 0, 0)]);
    Check(Count(item) == 1, "wrong ticket action");
    await Op(507, [.. GetBytes((ushort)slot), 0, .. Words(0, action, 0, 0)]);
    Check(Count(item) == 0, "use ticket " + item);
}
Check(CharStore.GetGrowType(s.Selected) == 37 && (CharStore.GetEquipSlotStat(s.Selected) & 19) == 19 &&
  new uint[] { 649, 650, 2636 }.All(q => CharStore.GetCompletedQuests(s.Selected).Contains(q)), "awaken and unlock");
Give(490022932, 1); await Open(490022932);
var badges = Count(490022512); var pots = Count(490022735);
await Op(21, [.. Words(490022735, 1, 0, 100000775), 0]);
Check(badges >= 1 && Count(490022512) == badges - 1 && Count(490022735) == pots + 1, "blade badge shop");
Pass("five native event tickets and badge shop");
s = Player(1);
var fixture = JsonNode.Parse(s.Selected.StateJson);
fixture["equipment"] = new JsonArray(new JsonArray(32, 10000001));
fixture["skill_switch"] = new JsonObject { ["skill"] = 281 };
var model = s.Selected with { StateJson = fixture.ToJsonString() };
var progress = db.GetBladeSong(s.Account);
var refresh = typeof(GameServer).GetMethod("RefreshBladeSongProgress", BindingFlags.NonPublic | BindingFlags.Static);
var today = DateTimeOffset.UtcNow;
void Fact(uint d = 0, int raid = 0, int cast = 0) => refresh.Invoke(null, [progress, model, today, d, raid, cast]);
Fact(cast: 297); Fact(cast: 300);
for (int i = 0; i < 180; i++) Fact(100000151);
for (int i = 0; i < 200; i++) Fact((uint)(400002101 + i % 4));
for (int i = 0; i < 4; i++) { Fact(raid: 6); Fact(raid: 7); }
var incomplete = BladeSongCatalog.Missions.Where(m => progress.Mission(m.Id).Progress != m.Target).ToList();
Check(incomplete.Count == 0, "missions " + string.Join(",", incomplete.Select(m => m.Id + " " + m.Type)));
Check(db.SaveBladeSong(progress), "save simulated facts");
foreach (var m in BladeSongCatalog.Missions)
{
    await Op(680, Words(851, m.Id));
    Check(db.GetBladeSong(s.Account).Mission(m.Id).Claimed == (m.RewardItem > 0), "mission claim " + m.Id);
}
progress = db.GetBladeSong(s.Account);
today = new DateTimeOffset(2026, 12, 23, 5, 59, 59, TimeSpan.FromHours(8)); Fact();
foreach (var m in progress.Missions) m.Claimed = true;
today = today.AddSeconds(1); Fact();
Check(BladeSongCatalog.Missions.All(m => progress.Mission(m.Id).Claimed == (m.ResetType != 1)), "06 daily");
today = today.AddDays(1); Fact();
Check(BladeSongCatalog.Missions.All(m => progress.Mission(m.Id).Claimed == (m.ResetType == 0)), "Thursday 06 weekly");
Pass("57 mission targets, mail claims and reset clocks");



s = Player(6);
var settle = typeof(CharStore).GetMethod("SettleSeason", flags);
var state = db.GetSeason(s.Account);
var full = CharStore.GetInventory(s.Selected);
var original = full.ToList();
var range = CharStore.CategoryRange(490025698);
for (int slot = range.Start; slot <= range.End; slot++)
    if (!full.Any(i => i.Slot == slot)) full.Add((slot, 500000 + slot, 1));
state.Grant(490025698, 10);
s.Selected = (CharRow)settle.Invoke(db, [s.Selected, state, full]);
Check(Count(490025698) == 0 && db.GetSeason(s.Account).Undelivered[6][490025698] == 10, "full");
var reload = new CharStore(cfg, log, root);
Check(reload.GetSeason("other").Recipes.Count == 35 && reload.GetBladeSong("elite").Mission(57).Claimed &&
    reload.GetSeason("full").Undelivered.ContainsKey(6), "disk persistence");
state = db.GetSeason(s.Account);
s.Selected = (CharRow)settle.Invoke(db, [s.Selected, state, original]);
Check(Count(490025698) == 10 && db.GetSeason(s.Account).Undelivered.Count == 0, "retry");
s.Selected = (CharRow)settle.Invoke(db, [s.Selected, state, null]);
Check(Count(490025698) == 10, "no duplicate");
Pass("full bag, persistence and pending retry");
await Enter(100002511, false);
Give(10312874, 53);
await Run(100002511, 27);
long afterWatcher = Count(10312874);
await Enter(100002512, false); Check(Count(10312874) == afterWatcher, "insufficient light");
s.Town = 156;
foreach (char letter in "ACF") Give(SeasonCatalog.Data.Gems[letter - 'A'], 1);
await Op(681, Words(4181, 1, 490025758, 490025742, 490025745));
s.Town = 78;
await Run(100002511, 26);
Check(db.GetSeason("full").RingUses == 9, "discount");
Give(490025679, 1);
await Run(100002511, 0);
Check(Count(490025679) == 1 && db.GetSeason("full").RingUses == 9, "infinite pass");
state = db.GetSeason(s.Account);
state.WatcherGauge[6] = 100000;
s.Selected = (CharRow)settle.Invoke(db, [s.Selected, state, null]);
int Gear() => CharStore.GetInventory(s.Selected).Count(i => i.Slot is >= 9 and <= 64);
int oldGear = Gear();
await Run(100002512);
Check(db.GetSeason("full").WatcherGauge[6] == 0 && Gear() >= oldGear + 1 && Gear() <= oldGear + 2 && Count(490025679) == 1, "guaranteed epic plus optional mythic");
Pass("watcher, lead, gauge, entry stones, ring discount and pass");
s = Player(1); s.Town = 135;
await Enter(400001963);
while (s.Season.Phase == 0)
{
    var id = SeasonCatalog.Data.Grids[0][s.Season.Node].Next[0];
    await Op(1920, Words(id)); await Op(37, []); await KillAll(); await Op(1921, Words(id));
}
await Leave();
Check(Count(490023499) == 0 && Count(490023497) == 1, "partial repeat");
Pass("destiny abandoned replay awards nothing twice");


foreach (var item in Enumerable.Range(490022926, 18).Concat([490025757, 490016958, 490016959, 490016960]).Concat(Enumerable.Range(490023499, 5)))
{
    var copy = JsonNode.Parse(Init(11, 100, 53));
    copy["inventory"] = new JsonArray(new JsonArray(65, item, 1));
    var row = s.Selected with { StateJson = copy.ToJsonString() };
    var plan = GiftCatalog.Build(row, [65, 0, 1, 0, 0, 0], 160, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    Check(plan.Rewards.Count > 0, "gift " + item);
}
Pass("18 level boxes, gem bag, 3 courtyard and 5 phase gift definitions");


var saturday = new DateTimeOffset(2026, 12, 19, 8, 0, 0, TimeSpan.FromHours(8));
Check(!SeasonCatalog.DarkHunt(saturday.AddSeconds(-1)) && SeasonCatalog.DarkHunt(saturday) &&
    !SeasonCatalog.DarkHunt(saturday.AddMinutes(10)) && SeasonCatalog.DarkHunt(saturday.AddHours(40)) &&
    !SeasonCatalog.DarkHunt(saturday.AddDays(2)), "hunt windows");
var hunt = db.GetSeason("full");
hunt.CourtClear(6, 20, saturday);
hunt.CourtClear(6, 20, saturday.AddHours(1));
s = Player(6); s.Selected = (CharRow)settle.Invoke(db, [s.Selected, hunt, null]);
Check(Count(490016960) == 1 && Count(490016959) == 1 && Count(490016958) == 1, "hunt rewards");
Pass("weekend hunt and weekly reward caps");
if (!args.Contains("--fast"))
{
    s = Player(chosen.CharId);
    var date = DateTimeOffset.UtcNow;
    int runs = 0, refills = 0;
    while (s.Selected.Level < 100 && ++runs <= 500)
    {
        if (CharStore.GetFatigue(s.Selected) == 0)
        {
            date = date.AddDays(1); s.Selected = db.RefreshDailyFatigue(s.Selected, date); refills++;
        }
        // Clear surplus flip gear in this fixture to isolate the XP curve.
        if (Gear() > 22)
        {
            var inv = CharStore.GetInventory(s.Selected);
            inv.RemoveAll(i => i.Slot is >= 9 and <= 64);
            s.Selected = (CharRow)settle.Invoke(db, [s.Selected, db.GetSeason(s.Account), inv]);
        }
        int stage = Array.FindIndex(BladeSongDungeons.RecommendLevelByStage, x => s.Selected.Level >= x.Min && s.Selected.Level <= x.Max) + 1;
        var xp = CharStore.GetExp(s.Selected);
        await BladeClear((uint)(400001400 + stage));
        Check(CharStore.GetExp(s.Selected) > xp, "level progression " + s.Selected.Level + " stage=" + stage);
        if (runs % 10 == 0) Console.WriteLine($"PROGRESS blade {runs} lv={s.Selected.Level} exp={CharStore.GetExp(s.Selected)}");
    }
    Check(s.Selected.Level == 100 && !BladeSongRestrictions.IsRestricted(s.Selected), "graduation");
    await Op(680, Words(368, 1));
    Check(db.GetBladeSong("blade").ClaimedLevelReward == 100 && Count(490022943) == 1, "level 100 last box");
    Check(BladeSongShopCatalog.LevelRewards.All(r=>Count(r.Items[0].Item)==1), "new character earned all milestones");
    Pass($"same character level 1 to 100, post-guide runs={runs} simulated fatigue resets={refills}");
}


var visitor = typeof(SeasonRun).GetMethod("Visitor", BindingFlags.Static | BindingFlags.NonPublic);
uint Visit(uint id, int ring, int value, bool prionBoosted = false, bool prionPerfect = false) => (uint)visitor.Invoke(null, [id, ring, value, prionBoosted, prionPerfect]);
Check(Visit(100002511, 0, 165000) == 0 && Visit(100002511, 21, 165000) == 109013261, "good fortune");
Check(Visit(100002512, 0, 90000) == 0 && Visit(100002512, 31, 90000) != 0, "fortune");
long Fixed(long bound) => bound == 100000 ? 50000 : bound * 6 / 100;
Check(DungeonRewards.PrepareWisdom(0, Fixed).NativeType == 0 && DungeonRewards.PrepareWisdom(0, Fixed, true).NativeType == 3, "lucky");
s = Player(5); s.Town = 156;
foreach (char letter in "ABF") Give(SeasonCatalog.Data.Gems[letter - 'A'], 1);
await Op(681, Words(4181, 1, 490025758, 490025741, 490025745));
Check(db.GetSeason(s.Account).ActiveRing(5) == 14 && db.GetSeason(s.Account).HasOpal, "opal");
Give(CharStore.WisdomBuffPotionItem,1);
int potionSlot=CharStore.GetInventory(s.Selected).Single(i=>i.ItemId==CharStore.WisdomBuffPotionItem).Slot;
var potionTime=DateTimeOffset.UtcNow;
s.Selected=db.ActivateWisdomBuff(s.Selected,potionSlot,potionTime.ToUnixTimeSeconds(),potionTime.ToUnixTimeMilliseconds(),out var whyPotion);
Check(s.Selected!=null,"activate potion "+whyPotion);
Give(10312874, 18); await Enter(100000151);
Check(CharStore.WisdomBuffRemaining(db.FindCharacter(5),DateTimeOffset.UtcNow.ToUnixTimeSeconds())==4,"live C16 potion and ring use together");
Check(Count(10312874) == 0 && db.GetSeason(s.Account).RingUses == 9, "lucky debit");
await Leave();
{
    // Exercise the entry transaction used by C16, including rejected and party entries.
    var charge=typeof(CharStore).GetMethods(BindingFlags.Instance|BindingFlags.NonPublic)
        .Single(m=>m.Name=="ChargeGuide" && m.GetParameters().Length==6 && m.GetParameters()[5].ParameterType==typeof(bool).MakeByRefType());
    (CharRow Row,int Ring,bool Boosted) TryCharge(CharRow row,bool solo){
        object[] values=[row,100000151u,true,solo,0,false];
        var saved=(CharRow)charge.Invoke(db,values);
        return (saved,(int)values[4],(bool)values[5]);
    }
    var empty=db.FindCharacter(5);
    var denied=TryCharge(empty,true);
    Check(denied.Row==null && !denied.Boosted && db.FindCharacter(5)==empty
        && db.GetSeason(s.Account).RingUses==9,"no ticket preserves potion, ring and fatigue");
    Give(10312874,18);
    var paid=db.FindCharacter(5);
    var party=TryCharge(paid,false);
    Check(party.Row!=null && !party.Boosted && party.Ring==0 &&
        CharStore.WisdomBuffRemaining(party.Row,DateTimeOffset.UtcNow.ToUnixTimeSeconds())==4 &&
        CharStore.WisdomStoneCount(party.Row)==0 && db.GetSeason(s.Account).RingUses==9,
        "party entry pays tickets without consuming solo buffs");
    var replay=TryCharge(paid,true);
    Check(replay.Row==null && !replay.Boosted && db.FindCharacter(5)==party.Row &&
        db.GetSeason(s.Account).RingUses==9,"stale solo replay cannot consume a potion or ring");
}
Pass("jewel bonuses, drop rates and visitor rates, rejected and party entries");
s = Player(4); s.Town = 156; s.Area = 0;
long initial = Count(490025698);
foreach (uint quest in new uint[] { 9758, 9759 })
{
    s.X = (ushort)(quest == 9758 ? 697 : 594); s.Y = (ushort)(quest == 9758 ? 378 : 237);
    await Accept(quest);
    await Op(33, Quest(33, quest));
    await Finish(quest);
}
Check(Count(490025698) == initial + 14, "world tree story");
Pass("both world tree town quests and leaves");


s=Player(7);
Check(s.AcceptedQuests.SequenceEqual(new uint[]{8885}),"active filter");
var retired=Enumerable.Range(1,29999).Select(n=>(uint)n).Where(QuestCatalog.IsRetired).ToArray();
Check(retired.Length==320 && !QuestCatalog.Available(s.Selected).Intersect(retired).Any(),"retired list");
Check(Packets.ActiveQuestList(retired,s.Selected).Length==4 &&
    Packets.QuestList(100,retired).SequenceEqual(Packets.QuestList(100,Array.Empty<uint>())),"retired packets");
foreach(var id in retired)
    Check(!QuestCatalog.CanRequestStory(s.Selected,id) && !QuestCatalog.CharacterEligible(s.Selected,id),"reject "+id);
var previousRow=s.Selected;
foreach(ushort op in new ushort[]{31,32,33,34})await Op(op,Quest(op,8746));
Check(previousRow==db.FindCharacter(7),"no side effects");
var revised=db.SkipPastQuests(s.Selected,[3145u]);
var savedActive=JsonNode.Parse(revised.StateJson)["accepted_quests"].Deserialize<uint[]>();
Check(savedActive.Contains(8746u) && savedActive.Contains(20501u),"preserve historical data");
foreach(uint id in new uint[]{3145,649,650,2636,8885,8895,9758,12212,12450,12462,8717,20737,20738,20743})
    Check(!QuestCatalog.IsRetired(id),"preserve "+id);
Pass("320 retired quests, hidden active entries, blocked claims and dormant progress");
s=Player(8);
await Accept(12483);
await Op(34,Quest(34,12483));
Check(Count(490022949)==0,"no early box");
await Enter(100002576);await KillAll();
await Op(45,[1,0,..new byte[62]]);await Op(37,[]);await KillAll();
Check(CharStore.WisdomReady(s.Selected,12483),"watcher ready");
await Clear();
Check(!Packets.HasMichelleShield(s.DungeonId),"town shield");
await Finish(12483);
await Op(34,Quest(34,12483));
Check(Count(490022949)==1,"single watcher box");
var boxSlot=CharStore.GetInventory(s.Selected).Single(x=>x.ItemId==490022949).Slot;
await Op(44,[..GetBytes((ushort)boxSlot),0,..Words(0,490022949,0)]);
Check(Count(490022949)==0 && db.GetSeason(s.Account).WatcherGauge[8]==30000,"open box");
Pass("watcher quest, reward, duplicate claim and 30000 light");
var recent=new Queue<uint>();
for(int i=0;i<200;i++){
    var old=recent.ToArray();
    Check(!old.Contains(Packets.NextStorm(recent)),"storm recent");
}
foreach(uint id in Enumerable.Range(100000008,131).Select(n=>(uint)n).Append(100000003u)){
    var route=Packets.StormRoute(id);
    var info=Packets.DungeonInfo(id,4);
    Check(route.Length==6 && info[8]==route[5][0] && info[9]==route[5][1],"storm coords");
    foreach(int pos in new[]{1,4})Check(Packets.BaseRoomMonsters(route[pos][2]).Any(m=>StormMaterials.IsAioliteEnemy(route[pos][2],m.Item2)),"storm ore "+id);
    foreach(var point in route){
        var map=Packets.RoomAt(id,(byte)point[0],(byte)point[1]).MapId;
        Check(map==point[2] && Packets.RoomMonsterCount(map)>0 && Packets.IsBossRoom(map)==(map==route[5][2]),"storm room "+map);
    }
}
for(int i=0;i<14;i++){
    var entry=new byte[25];GetBytes(100000003u).CopyTo(entry,0);
    await Op(16,entry);await Op(37,[]);
    // Test each hidden route in an isolated session without a live route override.
    if(i>=2){
        s.DungeonId=100000139u+(uint)i-2;
        s.MapId=Packets.DungeonFirstRoom(s.DungeonId);s.LoadedStoryRooms.Clear();await Op(37,[]);
    }
    bool secret=s.DungeonId>=100000139;
    var route=Packets.StormRoute(s.DungeonId);
    if(secret){
        var hdr=Packets.DungeonInfo(s.DungeonId);
        Check(hdr[8]==route[3][0] && hdr[9]==route[3][1] && route[3][2]==100000218,"hidden boss");
    }
    await Op(45,[(byte)route[^1][0],(byte)route[^1][1],..new byte[62]]);
    Check(s.MapId==route[0][2],"no skipping storm rooms");
    foreach(var point in route.Take(secret?4:6)){
        if(point!=route[0]){await Op(45,[(byte)point[0],(byte)point[1],..new byte[62]]);await Op(37,[]);}
        Check(s.MapId==point[2],"storm move "+s.MapId+" "+point[2]);await KillAll();
        if(secret && point==route[1]){
            foreach(var again in route.Take(2)){
                await Op(45,[(byte)again[0],(byte)again[1],..new byte[62]]);await Op(37,[]);
                Check(s.MapId==again[2] && s.KilledByMap[again[2]].Count>0,"hidden revisit");
            }
        }
    }
    Check(s.GroundDrops.Values.Count(d=>d.Item==10312876)==2 && (!secret || s.GroundDrops.Values.Count(d=>d.Item==10312876 && d.Map==100000218)==1),"storm ore drops including hidden Prion");
    await Clear();
    Check(s.DungeonId==0 && s.MapId==0,"storm town cleanup");
}
Check(!Packets.HasMichelleShield(100000002) && !Packets.HasMichelleShield(100000152) && !Packets.HasMichelleShield(3),"unrelated shield");
Pass("132 normal routes, all 12 Prion clears, revisit and town cleanup");
var resetDate=DateTimeOffset.Parse("2026-12-20T05:59:00+08:00");
var dayState=CharStore.NormalizeFatigueState("""{"completed_quests":[12483,6117],"epic_hunt_counts":{"6117":[1],"12186":[3]}}""",resetDate);
Check(CharStore.NormalizeFatigueState(dayState,resetDate)==dayState,"daily before reset");
var reset=JsonNode.Parse(CharStore.NormalizeFatigueState(dayState,resetDate.AddMinutes(1)));
Check(reset["completed_quests"].Deserialize<uint[]>().SequenceEqual(new uint[]{12483}) && reset["epic_hunt_counts"]["6117"]==null && reset["epic_hunt_counts"]["12186"]!=null,"daily reset");
Pass("daily reset and non-daily preservation");

await Accept(6117);
await Op(34,Quest(34,6117));
Check(!CharStore.GetCompletedQuests(s.Selected).Contains(6117u),"daily early");
await Enter(7322);
for(byte x=0;x<=8;x++){
    if(x!=0){await Op(45,[x,0,..new byte[62]]);await Op(37,[]);}
    await KillAll();
    Check(EpicQuests.HuntRemaining(s.Selected,6117)==(x==8?0u:1u),"daily boss only "+x);
}
await Clear();await Finish(6117);
Pass("daily sleepy hollow, boss only and delivery");
await Accept(7917);
for(int i=0;i<20;i++)s.Selected=db.RecordEpicHuntKill(s.Selected,154,59054).Row;
Check(EpicQuests.HuntRemaining(s.Selected,7917)==0,"adventure 20 kills");await Finish(7917);
await Accept(12184);
for(int i=0;i<10;i++)s.Selected=db.GrantQuestCollections(s.Selected,100000177,0,107002223).Row;
Check(Count(10313606)==10,"collection grant");await Finish(12184);Check(Count(10313606)==0,"collection debit");
Pass("adventure kill and collection quest");
foreach(var id in new uint[]{6371,12376}){
    var route=SirocoQuestChain.ForQuest(id);
    await Accept(id);
    await Enter(route.Dungeon);
    foreach(var r in route.Rooms){
        if(r.Id!=route.First){await Op(45,[r.X,r.Y,..new byte[62]]);await Op(37,[]);}
        Check(s.MapId==r.Id,"episode move "+id+" "+r.Id);
        foreach(var m in Packets.BaseRoomMonsters(s.MapId).Where(m=>!Packets.IsExtendedFriend(s.MapId,m.Item1)))await Op(39,Words(m.Item1,0,0,0));
        if(r.Id==route.Target)break;
    }
    await Clear();await Finish(id);
}
Pass("episode 6371 and 12376 clear, town and delivery");

await Accept(8662);
s.Town=39;s.Area=0;s.X=100;s.Y=100;
await Op(33,Quest(33,8662));
Check(!CharStore.WisdomReady(s.Selected,8662),"outside npc range");
s.X=838;s.Y=156;
await Op(33,Quest(33,8662));await Finish(8662);
Pass("8662 range rejection and NPC proximity");
await CheckObjectives();
async Task CheckObjectives(){
s=Player(9);
async Task StartObjective(uint id)
{
    await Accept(id);
    await Op(34,Quest(34,id));
    Check(!CharStore.GetCompletedQuests(s.Selected).Contains(id),"early delivery "+id);
}
var initialFatigue=CharStore.GetFatigue(s.Selected);
async Task Tower(uint dungeon)
{
    await Enter(dungeon);await KillAll();
    if(!s.SettlementStarted){await Op(45,[1,0,..new byte[62]]);await Op(37,[]);await KillAll();}
    await Clear();
}
int floorNo=0;
foreach(uint dungeon in Enumerable.Range(7601,20).Concat(Enumerable.Range(7651,10)).Concat(Enumerable.Range(7701,3)).Select(x=>(uint)x)){
    Check(Packets.IsBossRoom(Packets.DungeonRooms(dungeon)[^1]),"tower boss "+dungeon);
    if(floorNo%7==0)s=Player(20+floorNo/7);
    await Tower(dungeon);
    if(++floorNo%7==0){
        Check(Count(10307466)==3,"tower weekly keys");
        await Enter(7601,false);
    }
}
s=Player(9);
await StartObjective(6400);await Tower(7601);await Finish(6400);
await StartObjective(6401);await Op(33,Quest(33,6401));await Finish(6401);
await StartObjective(6402);await Tower(7651);Check(!CharStore.WisdomReady(s.Selected,6402),"no early key");
await Tower(7701);Check(Count(10307466)==1,"third floor key");await Finish(6402);
await StartObjective(6403);
await Op(1584,[99]);Check(!CharStore.WisdomReady(s.Selected,6403),"no invalid claim");
await Op(1584,[0]);var chestBefore=s.Selected.StateJson;await Op(1584,[0]);Check(s.Selected.StateJson==chestBefore,"no duplicate chest");
Check(Count(10307466)==0,"chest consumes key");await Finish(6403);Check(CharStore.GetFatigue(s.Selected)==initialFatigue,"tower fatigue");
Pass("tower 33 layouts, 6401-6403, 3 floors, key, chest and replay");
await StartObjective(10023);Give(10163130,1);await Finish(10023);
await StartObjective(10024);
await Op(1409,Words(101000747));
Check(!CharStore.WisdomReady(s.Selected,10024)&&Count(10163130)==1,"selection alone cannot process");
await Op(1411,Words(10163130));await Op(1411,Words(10163130));
Check(Count(10163135)==0 && Count(10163130)==0,"production debit once");
await Finish(10024);await StartObjective(10025);Give(10163132,1);await Finish(10025);
await StartObjective(10026);await Op(1411,[]);
Check(Count(10163132)==1 && !CharStore.WisdomReady(s.Selected,10026),"no catalyst loss without carbon");
await Tower(7602);Check(Count(10163135)==0,"no carbon for zero fatigue");
await Enter(7322);
for(byte x=0;x<=8;x++){
    if(x!=0){await Op(45,[x,0,..new byte[62]]);await Op(37,[]);}
    await KillAll();
}
await Clear();Check(Count(10163135)==1,"carbon from level 55+ boss");
await Op(1411,[]);
Check(JsonNode.Parse(s.Selected.StateJson)["production_points"].GetValue<int>()==8000 && Count(10163135)==0,"weapon points");
await Finish(10026);Pass("weapon selection, two processing tasks and debits");
s=Player(11);
await StartObjective(355);
int baseTp=CharStore.AvailableTp(s.Selected);
foreach(uint id in new uint[]{2672,2673,2674,2676,2677,2678,2679}){
    await StartObjective(id);
    s.GamePort=ChannelTable.FreeDuelPort;s.Phase="DuelLobby";
    await Op(1262,[0]);await Op(1264,[]);await Op(1263,[1]);
    Check(!CharStore.WisdomReady(s.Selected,id),"timeout "+id);
    if(id is 2672 or 2674 or 2676 or 2678){
        await Op(1262,[2]);await Op(1263,[1]);
        Check(!CharStore.WisdomReady(s.Selected,id),"combo required");
        await Op(29,[0,1,1,0,0,1,1,0,0,0,0]);
        Check(s.PracticeAuto==s.Selected.Id,"practice auto skill "+id);
    }
    await Op(1262,[2]);await Op(403,[1]);await Op(1263,[1]);
    s.GamePort=20012;s.Phase="Town";await Finish(id);
}
await Finish(355);Check(CharStore.AvailableTp(s.Selected)==baseTp+2,"practice tp");
Pass("seven training steps and Albert 355");
s=Player(12);await StartObjective(8736);
for(int n=0;n<12;n++){
    s.Sirocco=new SiroccoRun(12,DateTimeOffset.UtcNow){TrialMode=true};
    s.SpecialRunKind=10;s.SpecialRunMembers=1;s.Phase="Dungeon";
    foreach(uint id in new uint[]{8737,8738,8739,8740,8741,8742}){
        int required=id<=8739?10:5;
        s.Sirocco.Phase=(byte)(id<=8739?1:2);
        s.MapId=id switch {8737=>100000720u,8738=>100000743u,8739=>100000766u,_=>100000862u};
        s.DungeonId=id switch{8737=>100000235u,8738=>100000238u,8739=>100000245u,_=>100000269u};
        if(n%3!=0){
            s.DungeonId=(id switch{8737=>100000391u,8738=>100000394u,8739=>100000401u,_=>100000411u})+(n%3==2?60u:0u);
            s.MapId=id switch{8737=>100001547u,8738=>100001570u,8739=>100001593u,_=>100001690u};
        }
        s.LoadedStoryRooms.Add(s.MapId);
        s.Sirocco.TrialMode=false;
        uint previous=EpicQuests.HuntRemaining(s.Selected,id);
        await Op(33,Quest(33,id));Check(EpicQuests.HuntRemaining(s.Selected,id)==previous,"normal raid excluded");
        s.Sirocco.TrialMode=true;
        await Op(33,Quest(33,id));await Op(33,Quest(33,id));
        Check(EpicQuests.HuntRemaining(s.Selected,id)==Math.Max(0,required-n-1),"trial count "+id);
    }
    await (Task)typeof(GameServer).GetMethod("SeriesFactAsync",flags).Invoke(server,[s.Stream,s,"raid",6u]);
}
s.Phase="Town";s.SpecialRunKind=0;s.Sirocco=null;
await Finish(8736);
Check(Enumerable.Range(8737,7).All(x=>CharStore.GetCompletedQuests(s.Selected).Contains((uint)x)),"all seven subgoals");
Pass("six sirocco patterns, replay, 12 raid facts, parent delivery");
}
{
    var blank=new CharStore.SeasonState();
    var strong=Packets.StrongPanel(blank);
    Check(strong.Length==26 && strong[0]==4 && strong.Skip(1).All(x=>x==0),"empty four-week vector");
    for(int n=0;n<=5;n++){
        blank.Counts["fest/strong"]=n;blank.Counts["w/strong/clear"]=n>=4?3:2;
        strong=Packets.StrongPanel(blank);
        for(int i=0;i<4;i++)
            Check(ToInt32(strong,1+4*i)==(i<n?3:i==n?2:0),"strong week "+i);
        Check(ToInt32(strong,17)==(1<<Math.Min(n,4))-1,"claimed week bits");
    }
    var newMine=Packets.MiningPanel(blank,0);
    int selected=Enumerable.Range(0,10).Count(k=>newMine[16+72*k]==1)-1;
    Check(selected==0 && blank.Mines.Zones.Count==0,"empty state has valid initial mine index without side effects");
    var tiger=Packets.TigerPanel(blank);
    Check(tiger.Length==89 && tiger[9]==4,"tiger groups");
    int cursor=10;
    for(int g=0;g<4;g++){
        int size=tiger[cursor++];
        Check(size==(g==3?3:4),"tiger task count");
        for(int i=0;i<size;i++){
            Check(tiger[cursor]==g && tiger[cursor+1]==i &&
                tiger[cursor+2]==0 && ToInt16(tiger,cursor+3)==0,"tiger row");
            cursor+=5;
        }
    }
    Check(cursor==tiger.Length,"tiger exact end");
    Check(Packets.ExplorePanel(blank).Length==373 && Packets.OtherPanel(blank).Length==40
        && Packets.RoadPanel(blank).Length==25 && Packets.MiningPanel(blank,0).Length==950
        && Packets.WatchPanel(blank).Length==41,"native panel sizes");
    ushort[] keys=[62004,62005,62006,62007,62008,62009,62010,62012];
    activities.Update(activities.Read().Revision,true,keys.Select(k=>new ActivityControl.Entry(k,k.ToString(),true)).ToArray());
    s=Player(1);s.Phase="Town";
    var publish=typeof(GameServer).GetMethod("PublishPanelsAsync",flags);
    int start=File.ReadLines(log.Path).Count();
    await (Task)publish.Invoke(server,[s.Stream,s]);
    var panelLog=File.ReadLines(log.Path).Skip(start).ToArray();
    var eligibleRow=s.Selected;
    s.Selected=eligibleRow with {Level=1};
    int lowStart=File.ReadLines(log.Path).Count();
    await (Task)publish.Invoke(server,[s.Stream,s]);
    Check(!File.ReadLines(log.Path).Skip(lowStart).Any(line=>line.Contains("blade-login2093")),"no login panel for low level blade");
    s.Selected=eligibleRow;
    foreach(var (op,len) in new[]{(1616,26),(2152,89),(2093,1),(1748,40),(2035,373),(1981,950),(2123,25),(538,41)})
        Check(panelLog.Count(x=>x.Contains($"opcode={op} body={len} "))==1,"panel dispatch "+op);
    long revision=db.GetSeason(s.Account).Revision;
    for(int attempt=0;attempt<2;attempt++){
        await Op(680,Words(374,1,0));
        await Op(680,Words(2598,1,1));
        await Op(1949,[..new byte[13],..Words(1),0,0]);
        await Op(1949,[..new byte[13],..Words(1),255,255]);
        await Op(1873,[..new byte[13],..Words(7,0,0)]);
        await Op(681,Words(4170,4,0,999,-1));
    }
    Check(db.GetSeason(s.Account).Revision==revision,"status and invalid claims do not mutate inventory");
    Pass("native festival panel initialization and replay");
    s=Player(22);
    var seasonLogin=typeof(GameServer).GetMethod("PublishSeasonAsync",flags);
    await (Task)seasonLogin.Invoke(server,[s.Stream,s]);
    var init=db.GetSeason(s.Account);
    Check(init.Counts.ContainsKey("fest/blade-ready") && Packets.TigerPanel(init)[14]==1,"eligible login and first stamp");
    Check(QuestCatalog.Available(s.Selected).Contains(8891u)&&!QuestCatalog.Available(s.Selected).Contains(8892u),"Luther prerequisite offered in order");
    Check(NpcQuests.Handles(8891)&&NpcQuests.Handles(8892)&&NpcQuests.Handles(8893),"Luther dialogue handlers");
    var xpPanel=Packets.ExplorePanel(init);
    Check(BitConverter.ToInt32(xpPanel,153)==1 && BitConverter.ToInt32(xpPanel,113)==1,"weekly and daily login progress");
    Check(CharStore.GetInventory(s.Selected).Any(x=>x.ItemId==490024893 && x.Slot>=121 && x.Slot<=176 && x.Count==5),"actual second season coin in material tab");
    init.Counts["fest/xp"]=15;
    xpPanel=Packets.ExplorePanel(init);
    Check(xpPanel[0]==2&&BitConverter.ToInt32(xpPanel,1)==5,"15 total XP is Lv2 + 5");
    init.Counts["fest/strong"]=1;
    init.Counts["fest/strong-ready/0"]=1;
    init.Counts["d/other-clears"]=3;
    init.Counts["w/fest/road"]=10;
    init.Counts["fest/road-ready/1"]=1;
    var roadPanel=Packets.RoadPanel(init);
    Check(ToInt32(roadPanel,8)==1 && ToInt32(roadPanel,12)==10 && ToInt32(roadPanel,16)==0,"one unclaimed weekly stage");
    init.Counts["d/fest/watcher"]=5;
    init.Counts["d/watch-ready/1"]=1;
    init.Counts["fest/xp"]=20;
    init.Counts["fest/explore-ready/2"]=1;
    s.Selected=(CharRow)typeof(CharStore).GetMethod("SettleSeason",flags).Invoke(db,[s.Selected,init,null]);
    Check(s.Selected!=null && Packets.StrongPanel(init)[17]==0,"unpaid first week");
    foreach(var (opcode,data,reward) in new (ushort,byte[],long)[]{
        (680,Words(374,1,0),490023680),(680,Words(374,2),490023684),
        (1949,[..new byte[13],..Words(1),0,0],490025195),
        (1913,new byte[21],490023014),(1710,[..new byte[13],..Words(0)],490025075),
        (680,Words(2598,1,1),490023770),(680,Words(2598,2),490023773)})
    {
        long beforeItem=Count(reward);
        await Op(opcode,data);await Op(opcode,data);
        Check(Count(reward)==beforeItem+1,"one reward on repeat "+reward);
    }
    await Op(681,Words(4170,0,0));
    await Op(681,Words(4170,0,0));
    var after=db.GetSeason(s.Account);
    await Op(681,Words(4170,10,123));
    var mp=Packets.MiningPanel(after,0);
    Check(Enumerable.Range(0,29).All(i=>mp[736+7*i]!=0 && mp[737+7*i]==(i<4?1:0))&&mp[939]==0,"mine mission layout");
    long mc=Count(490023733);
    foreach(int index in new[]{-1,29,9,4,4})await Op(681,Words(4170,7,123,index));
    Check(Count(490023733)==mc+50 && Packets.MiningPanel(db.GetSeason(s.Account),0)[766]==1,"mine claim once");
    Check(after.Mines.Zones.Count==1 && Packets.MiningPanel(after,0)[16]==1,"mine open twice");
    Check(Packets.StrongPanel(after)[17]==1&&Packets.StrongPanel(after)[25]==1,"weekly and bonus paid");
    Check(Packets.TigerPanel(after)[13]==1 && Packets.OtherPanel(after)[32]==1,"stamp and daily paid");
    long tickets=Count(490023471),coins=Count(490024893);
    for(int retry=0;retry<2;retry++){
        await Op(614,[1]);
        await Op(1873,[..new byte[13],..Words(1,2,0)]);
    }
    Check(Count(490023471)==tickets+5 && Count(490024893)==coins+10,"watch and explore click once");
    var snapshot=db.GetSeason(s.Account);
    var legacy=CharStore.GetInventory(s.Selected);
    int oldCoin=legacy.FindIndex(x=>x.ItemId==490024893);
    int emptySlot=Enumerable.Range(65,32).First(i=>legacy.All(v=>v.Slot!=i));
    long oldQty=legacy[oldCoin].Count;
    legacy[oldCoin]=(emptySlot,490023476,oldQty);
    s.Selected=(CharRow)typeof(CharStore).GetMethod("SettleSeason",flags).Invoke(db,[s.Selected,snapshot,legacy]);
    Check(s.Selected!=null && Count(490024893)==oldQty && Count(490023476)==0,"legacy coins preserved");
    await (Task)seasonLogin.Invoke(server,[s.Stream,s]);
    Check(Count(490024893)==oldQty,"legacy relog no duplicate");
    var dimensionTest=new CharStore.SeasonState();
    var dim=typeof(GameServer).Assembly.GetType("FreshRoot.Festival").GetMethod("Dimension",BindingFlags.NonPublic|BindingFlags.Static);
    for(int i=0;i<12;i++)dim.Invoke(null,[dimensionTest]);
    Check(Packets.OtherPanel(dimensionTest)[12]==0,"no early tier 13");
    for(int i=0;i<400;i++)dim.Invoke(null,[dimensionTest]);
    Check(Packets.OtherPanel(dimensionTest)[12]==1 && Packets.OtherPanel(dimensionTest)[16]==1,"dimension tier 13 and level 60");
    var earnedTiger=db.GetSeason(s.Account);
    foreach(var (tigerKey,n) in new (string,int)[]{
        ("daily",3),("disjoint",15),("other-weeks",1),("dimension-level",21),
        ("event-clears",160),("tiger-logins",25),("tiger-weekly",15),("upgrades",7),("dimension-days",20),
        ("xp",15000),("tiger-coins",20),("proper",300),("tiger-raid",8)})
        earnedTiger.Counts["fest/"+tigerKey]=n;
    s.Selected=(CharRow)typeof(CharStore).GetMethod("SettleSeason",flags).Invoke(db,[s.Selected,earnedTiger,null]);
    for(int k=1;k<15;k++){
        byte[] cmd=[..new byte[13],..Words(1),(byte)(k/4),(byte)(k%4)];
        await Op(1949,cmd);
        var rev=db.GetSeason(s.Account).Revision;
        await Op(1949,cmd);
        Check(db.GetSeason(s.Account).Revision==rev,"duplicate stamp "+k);
    }
    var fullTiger=Packets.TigerPanel(db.GetSeason(s.Account));
    Check(fullTiger[0]==3 && fullTiger[4]==7,"all 3 stamp groups + 3 spare");
    for(int j=0;j<2;j++)await Op(1949,[..new byte[13],..Words(3),0,0]);
    Check(Count(490024939)==1,"tiger final once");
    var oldStatus=db.GetSeason(s.Account).Revision;
    db.SetAdventureGroup(s.Account,"新手测试团");
    var originalPhase=s.Phase; var originalDungeon=s.DungeonId;
    async Task VerifyTutorialReply(ushort cmd,byte[] data,bool expected){
        await Op(cmd,data);
        var buf=((MemoryStream)s.Stream).ToArray();
        var replies=0;bool roster=false;
        for(int off=0;off<buf.Length;){
            var size=BitConverter.ToInt32(buf,off+3);
            Check(size>16 && size<=buf.Length-off,"valid tutorial reply");
            var id=BitConverter.ToUInt16(buf,off+1);
            if(buf[off]==0 && id==1880)roster=true;
            if(buf[off]==1 && id==cmd){replies++;Check(buf[off+16]==(expected?1:0),"tutorial status "+cmd);}
            off+=size;
        }
        Check(replies==1 && (cmd!=1800||roster==expected),"tutorial reply count "+cmd);
    }
    foreach(var tutorial in new uint[]{10005,100002457})
    foreach(var phase in new[]{"DungeonSelect","Dungeon"}){
        s.Phase=phase;s.DungeonId=tutorial;
        await VerifyTutorialReply(1800,[0],true);
        await VerifyTutorialReply(1800,[1],false);
        await VerifyTutorialReply(1801,[0],false);
        await VerifyTutorialReply(1873,[..new byte[13],..Words(4,0,0)],true);
        await VerifyTutorialReply(1873,[..new byte[13],..Words(1,2,0)],false);
    }
    s.DungeonId=100000151;
    await VerifyTutorialReply(1800,[0],false);
    await VerifyTutorialReply(1873,[..new byte[13],..Words(4,0,0)],false);
    s.Phase=originalPhase;s.DungeonId=originalDungeon;
    Pass("tutorial automatic roster and festival queries");
    await Op(1949,[..new byte[13],..Words(4),0,1]);
    await Op(1873,[..new byte[13],..Words(4,0,0)]);
    Check(db.GetSeason(s.Account).Revision==oldStatus,"real auto status requests never consume spare stamps");
    foreach(uint questId in new uint[]{8891,8892,8893}){
        if(questId==8893)s.Town=138;
        await Accept(questId);await Op(33,Quest(33,questId));await Finish(questId);
    }
    Check(Count(490025141)==1,"Luther third quest once");
    s=Player(23);
    var moved=db.MigrateTitlesToBook(s.Selected);
    Check(CharStore.TitleBookHas(moved,26596)&&!CharStore.GetInventory(moved).Any(i=>i.ItemId==26596),"title moved once");
    Check(CharStore.GetCraftState(moved).Single(kv=>kv.Value.Item==26596 && kv.Value.EnchantCard==1234).Key==0x100000,"title enchant retained");
    Check(ReferenceEquals(db.MigrateTitlesToBook(moved),moved),"title migration idempotent");
    s=Player(23);
    var blade0=s.Selected with{StateJson=Init(11,100,5,3356,3427,12462,12463)};
    Check(QuestCatalog.Available(blade0).Contains(12464u),"Blade first awakening chain");
    s.Phase="CharacterList";s.Selected=null;
    await Op(681,Words(368,1,0,0));
    Check(db.GetBladeSong(s.Account).CharId==23,"existing Lv100 registration");
    // A mailbox saved after the auction counter must still allocate fresh ids.
    var testRoot=Directory.CreateTempSubdirectory("mail-split-").FullName;
    var mailLog=new FileLog(testRoot);
    var mailStore=new CharStore(cfg,mailLog,testRoot);
    Directory.CreateDirectory(mailStore.StateDir);
    var mailbox=Path.Combine(mailStore.StateDir,"mails.json");
    var attachments=Enumerable.Range(1,21).Select(id=>new {ItemId=id,Count=1,Claimed=id==12}).ToArray();
    File.WriteAllText(mailbox,JsonSerializer.Serialize(new[]{new {Id=1,ToCharId=23,Gold=30,Cera=5,Items=attachments}}));
    for(int pass=0;pass<2;pass++){
        var mailServer=new GameServer(cfg,mailStore,mailLog,table:ChannelTable.Load(channel,mailLog));
        await (Task)typeof(GameServer).GetMethod("EnsureAuctionStateAsync",flags).Invoke(mailServer,null);
        var letters=JsonNode.Parse(File.ReadAllText(mailbox)).AsArray();
        Check(letters.Select(m=>m["Id"].GetValue<int>()).Distinct().Count()==3 &&
            letters.Select(m=>m["Items"].AsArray().Count).SequenceEqual(new[]{10,10,1}),"split and restart");
        Check(letters.Sum(m=>m["Gold"].GetValue<int>())==30 && letters.Sum(m=>m["Cera"].GetValue<int>())==5 &&
            letters[1]["Items"][1]["Claimed"].GetValue<bool>(),"mail assets and flags");
    }
    Pass("native festival claims and duplicate clicks");
}

{
    s=Player(2);
    int beforeCera=db.GetCera(s.Selected);
    Give(2681917,7);
    Give(490023015,1);
    var tokenSourceRow=s.Selected;
    var slot=(ushort)CharStore.GetInventory(tokenSourceRow).Single(i=>i.ItemId==490023015).Slot;
    byte[] openToken=[..GetBytes(slot),1,0,0,0];
    var stale=GiftCatalog.Build(tokenSourceRow,openToken,160,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    await Op(160,openToken);
    Check(Count(2681917)==7 && Count(490023015)==0,"leave legacy material intact");
    Check(db.GetHappyTokens(s.Account)==2500 && db.GetCera(s.Selected)==beforeCera,"separate account wallet");
    Check(db.CommitGift(tokenSourceRow,stale)==null && db.GetHappyTokens(s.Account)==2500,"reject stale box replay");
    var persisted=new CharStore(cfg,log,root);
    Check(persisted.GetHappyTokens(persisted.FindCharacter(1).AccountId)==2500 && persisted.GetHappyTokens("other")==0,"token reload and isolation");
    var snapshot=Packets.CeraWallet53(600,2500);
    Check(snapshot.Length==13 && BitConverter.ToInt32(snapshot,1)==600 && BitConverter.ToInt32(snapshot,5)==0 && BitConverter.ToInt32(snapshot,9)==2500,"wallet layout");
    Pass("happy token box, replay, isolation and persistence");
}

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Game.Protocol;
using DNF115CN.Game.Sessions;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;

Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
int count = 0;
void Check(bool ok, string label)
{
    if (!ok) throw new InvalidOperationException(label);
    Console.WriteLine($"OK {++count} {label}");
}

var temp = Directory.CreateTempSubdirectory("cn115-wedding-");
var db = new SqliteConnectionFactory(Path.Combine(temp.FullName, "fixture.db"));
try
{
    var bootstrap = new SqliteBootstrapStore(db);
    bootstrap.Migrate();
    var store = new SqliteMarriageStore(db);
    store.EnsureSchema();
    store.EnsureSchema();
    using var conn = db.Open();
    using var cmd = conn.CreateCommand();
    cmd.CommandText = """
        INSERT INTO account(account_name,salt_hex,hash_hex,iterations,created_at)
          VALUES('fixture','','',1,''),('other','','',1,'');
        INSERT INTO character(account_id,slot,name,name_bytes,job,growth,created_at)
          VALUES(1,0,'alpha',X'616C706861',0,0,''),(1,1,'beta',X'62657461',0,0,''),(2,0,'gamma',X'67616D6D61',0,0,'');
        CREATE TABLE metadata(key TEXT, value TEXT);
        INSERT INTO metadata VALUES('complete','true');
        """;
    cmd.ExecuteNonQuery();
    Check(store.FindByCharacter(1) == null && store.FindCharacter(1)?.AccountId == 1,"bootstrap and idempotent schema");
    Check(store.CreateLocal(1,1,3,1)==null && store.CreateLocal(2,1,2,1)==null && store.FindByCharacter(1)==null,
        "local GM relationship rechecks both account owners under write lock");
    var chars = new SqliteCharacterStore(db);
    var items = new SqliteInventoryStore(db);
    var cash = new SqliteCashShopStore(db);
    var inventory = new Cn115Inventory(items,new PvfContentStore(db.DatabasePath),new Cn115BootstrapOptions());
    var log = new Sink();
    var town = new Cn115TownPresence(new byte[32],log);
    var module = new Cn115Marriage(db,chars,inventory,log,town) { Clock = new FastClock() };
    GameConnectionState Peer(long account,long id)
    {
        var session = new LogicalSession("test" + id);
        session.Authenticate(account,"fixture","");
        if (!session.TryAdvance(SessionState.RosterReady) || !session.SelectCharacter(id)) throw new InvalidDataException("fixture");
        var c = new GameConnectionState(id,0,log,session) {
            Cn115KeyMaterial=RandomNumberGenerator.GetBytes(334), Cn115ChannelNo=1,Cn115ServerNo=1,
            QuestTownId=38,QuestTownArea=0,QuestTownX=10,QuestTownY=20 };
        town.Attach(c);
        return c;
    }
    var first=Peer(1,1);
    var other=Peer(2,3);
    var local=Peer(1,2);
    async Task Wire(GameConnectionState c,ushort op,uint target,byte kind,byte response=0)
    {
        byte[] raw = new byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(1),target);
        raw[5]=kind;
        raw[8]=response;
        byte[] frame = [..new byte[13],..Cn115PacketCipher.Transform(c.Cn115KeyMaterial!,op,raw,true)];
        await new Cn115MarriageHandler(op,module).HandleAsync(c,frame,default);
    }
    await module.HandleChatCommandAsync(first,1,1,"#结婚 gamma",default);
    await module.HandleChatCommandAsync(first,1,1,"#结婚 alpha",default);
    Check(store.FindByCharacter(1)==null,"local marriage rejects another account and self");
    await Wire(other,1027,1,1);
    Check(store.FindByCharacter(1)==null,"unsolicited reply rejected");
    await Wire(first,1026,3,1);
    Check(store.FindByCharacter(1)==null && log.Ops.Contains(988),"request prompts peer, cannot force engagement");
    await Wire(other,1027,1,1,1);
    await Wire(other,1027,1,1);
    Check(store.FindByCharacter(1)==null,"decline consumes invitation");
    await Wire(first,1026,3,1);
    await Wire(other,1027,1,1);
    Check(store.FindByCharacter(1) is {State:1,SecondId:3} && !module.CanEnterHome(1),"both accept engagement");
    await module.HandleChatCommandAsync(first,1,1,"#结婚 beta",default);
    Check(store.FindByCharacter(3)?.State==1 && store.FindByCharacter(2)==null,"offline command cannot overwrite an engagement");
    cmd.CommandText="""
        UPDATE wedding_couple SET state=2,ceremony_type=2,ceremony_at=42,ceremony_payer=1,
            ceremony_gold=100,booked_day='20200101',ring_level=-1;
        UPDATE wedding_couple_member SET love_day='20191231' WHERE character_id=1;
        """;
    cmd.ExecuteNonQuery();
    store.EnsureSchema();
    cmd.CommandText="SELECT count(*) FROM wedding_couple WHERE state=2 AND ceremony_at=42 AND ceremony_gold=100 AND ceremony_payer=1";
    Check(cmd.ExecuteScalar() is 1L && module.ActorState(store.FindCharacter(1)!).State==1,
        "paid booking survives restart and can be re-confirmed by both partners");
    await Wire(first,1026,3,2);
    await Wire(other,1027,1,2);
    for(int n=0; n<100 && !log.Ops.Contains(998);n++) await Task.Delay(10);
    Check(module.CanEnterHome(1) && module.CanEnterHome(3) && log.Ops.Contains(995) && log.Ops.Contains(998),
        "online ceremony requires both peers and publishes completion");
    cmd.CommandText="SELECT count(*) FROM wedding_couple WHERE state=4 AND ceremony_gold=100 AND ceremony_payer=1 AND ceremony_type=2";
    Check(cmd.ExecuteScalar() is 1L && store.FindByCharacter(1)!.RingLevel==0,
        "existing paid tier retained, legacy ring -1 starts at level zero");
    Check(module.PrivateGroup(first,101)==module.PrivateGroup(other,101) && module.PrivateGroup(local,101)==null,
        "wedding room is private to the pair");
    module.CanVisit = (_,hero,townId,area)=>townId==38 && area==0;
    town.IsPublicTownArea=(townId,area)=>townId==38 && area==0;
    other.QuestTownId=38;
    other.QuestTownArea=0;
    await Wire(first,1038,3,0);
    Check(first.QuestTownId==39,"partner visit requires a fresh destination check");
    await Wire(first,1037,3,0);
    other.QuestTownX++;
    await Wire(first,1038,3,0);
    Check(first.QuestTownId==39,"changed partner position invalidates old visit quote");
    await Wire(first,1037,3,0);
    await Wire(first,1038,3,0);
    Check(first.QuestTownId==38 && first.QuestTownX==other.QuestTownX,"partner visit uses same-channel peer position");
    Check(!module.CheckCoupleDungeonMembers([1],out _) && !module.CheckCoupleDungeonMembers([1,2],out _) &&
        !module.CheckCoupleDungeonMembers([1,1],out _),"reject invalid couple dungeon members");
    long pair = store.FindByCharacter(1)!.Id;
    Check(!store.GrantDailyLove(pair,1,"20191231"),"member receipt from previous version is honored");
    Check(store.GrantDailyLove(pair,1,"20200101") && !store.GrantDailyLove(pair,1,"20200101") &&
        store.LovePoints(pair,3)==1,"daily point shared and credited once");
    static byte[] Core(uint id,short slot,uint qty)
    {
        byte[] state=new byte[212];
        BinaryPrimitives.WriteInt16LittleEndian(state,slot);
        BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(2),id);
        BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(6),qty);
        return state;
    }
    void Seed(long id,short slot,uint item,uint qty=1,bool locked=false)
    {
        var core=Core(item,slot,qty);
        if(locked) core[96]=1;
        cmd.Parameters.Clear();
        cmd.CommandText = """
            INSERT INTO character_item(character_id,grant_key,item_id,space,slot,state,sockets,auxiliary)
            VALUES($c,$key,$id,0,$slot,$state,X'',X'')
            """;
        cmd.Parameters.AddWithValue("$c",id);
        cmd.Parameters.AddWithValue("$key", $"fixture-{id}-{slot}");
        cmd.Parameters.AddWithValue("$id",item);
        cmd.Parameters.AddWithValue("$slot",slot);
        cmd.Parameters.AddWithValue("$state",core);
        cmd.ExecuteNonQuery();
    }
    uint Total(long id,uint item) => (uint)items.List(id==3?2:1,id).Where(i=>i.Item==item)
        .Sum(i=>(long)BinaryPrimitives.ReadUInt32LittleEndian(i.State.AsSpan(6)));
    Seed(1,70,10002611,1,true);
    Seed(1,71,10002611);
    Check(!store.UpgradeRing(pair,1,70,1) && !store.UpgradeRing(pair,1,72,1) && Total(1,10002611)==2,
        "locked or stale slot cannot consume a different voucher");
    Check(store.UpgradeRing(pair,1,71,1) && !store.UpgradeRing(pair,1,71,1) && store.FindByCharacter(3)?.RingLevel==1 &&
        Total(1,10002611)==1,"ring consumes exactly one voucher");
    Seed(1,72,490706238,2);
    Check(store.UseLoveItem(pair,1,72,490706238,out var points) && points==521 &&
        !store.UseLoveItem(pair,1,72,490706238,out _) && Total(1,490706238)==1,"love cap does not consume item");
    Check(Cn115Marriage.FurnitureCost(10002684,null,[10002606,80],2)==160 &&
        Cn115Marriage.FurnitureCost(10002684,new Dictionary<uint,uint>{{10002606,160}},null,2)==160,
        "template versus already-multiplied NPC shelf price");
    bool rejectMixed=false;
    try { Cn115Marriage.FurnitureCost(10002684,new Dictionary<uint,uint>{{10002606,160},{2,1}},null,2); }
    catch(InvalidDataException) { rejectMixed=true; }
    Check(rejectMixed,"no mixed-price currency is dropped");
    var delivery = new CashShopDelivery(10002684,new ItemAddress(0,73),Core(10002684,73,1),[],[]);
    CashShopStatus Buy(string key,uint cost) => cash.Purchase(1,1,key,delivery.Item,0,[delivery],commitCondition:
        (d,t)=>SqliteMarriageStore.BuyFurniture(d,t,pair,1,delivery.Item,1,73,cost)).Status;
    Check(Buy("expensive",522)!=CashShopStatus.Applied && store.Storage(pair).Count==0 && Total(1,10002684)==0 &&
        store.LovePoints(pair,1)==521,"failed furniture payment rolls back delivery");
    Check(Buy("buy",10)==CashShopStatus.Applied && store.Storage(pair).Single().Count==1 && Total(1,10002684)==0 &&
        store.LovePoints(pair,3)==511,"furniture paid with shared points into shared storage");
    Check(store.MoveFurniture(pair,1,0,delivery.Item,0,8,delivery.Item)==0 && store.Furniture(pair).Count==1 &&
        store.MoveFurniture(pair,0,8,delivery.Item,1,0,delivery.Item)==0 && store.Storage(pair).Count==1,
        "place and recover last item without zero count");
    Seed(1,74,10002766); Seed(3,74,10002905,2);
    Check(store.PlantTree(pair,1,74,10002766,1,10,1000,"day")==0 &&
        store.WaterTree(pair,3,74,10002905,20,11,"day")==0 && store.WaterTree(pair,3,74,10002905,20,12,"day")==0,
        "partners plant and water the same tree");
    CashShopStatus Harvest(string key,short slot) => cash.Purchase(1,1,key,10002901,0,
        [new CashShopDelivery(10002901,new ItemAddress(0,slot),Core(10002901,slot,1),[],[])],
        commitCondition:(d,t)=>SqliteMarriageStore.HarvestTree(d,t,pair,1,20)).Status;
    Check(Harvest("blocked",70)!=CashShopStatus.Applied && store.Tree(pair,"day")!=null,
        "failed reward delivery preserves mature tree");
    Check(Harvest("first",75)==CashShopStatus.Applied && Harvest("second",76)!=CashShopStatus.Applied &&
        store.Tree(pair,"day")==null && Total(1,10002901)==1,"one tree, one reward");
    CashShopStatus Supply(string key,short slot) => cash.Purchase(1,1,key,10002609,0,
        [new CashShopDelivery(10002609,new ItemAddress(0,slot),Core(10002609,slot,3),[],[])],
        commitCondition:(d,t)=>SqliteMarriageStore.MarkDailySupplyDay(d,t,1,"20200101")).Status;
    Check(Supply("first-day",80)==CashShopStatus.Applied && Supply("same-day",81)!=CashShopStatus.Applied &&
        Total(1,10002609)==3,"daily ticket receipt and delivery commit once");
    Seed(3,80,10002609,2);
    Check(!module.ChargeCoupleDungeonTickets([1,3],out _) && Total(1,10002609)==3 &&
        Total(3,10002609)==2,"both payments roll back when second player lacks tickets");
    Seed(3,81,10002609);
    Check(module.ChargeCoupleDungeonTickets([1,3],out _) && Total(1,10002609)==0 && Total(3,10002609)==0,
        "deduct exactly three tickets each, including split stacks");
    await Wire(first,1046,0,0);
    Check(store.ReadCapsule(pair,1).Owned==0,"no free capsule without gauge");
    cmd.Parameters.Clear();
    cmd.CommandText="INSERT INTO wedding_capsule(couple_id,character_id,gauge) VALUES($id,1,2)";
    cmd.Parameters.AddWithValue("$id",pair);
    cmd.ExecuteNonQuery();
    await Wire(first,1046,0,0);
    await Wire(first,1046,0,0);
    Check(store.ReadCapsule(pair,1) is { Owned:1, Gauge:0 },"capsule costs two gauge units");
    await Wire(first,1047,0,0);
    await Wire(first,1047,0,0);
    Check(store.ReadCapsule(pair,1).Owned==0 && store.ReadCapsule(pair,3).Pending==1,
        "capsule gift spends own count, credits partner once");
    CashShopStatus Claim(string key,short slot) => cash.Purchase(2,3,key,10002910,0,
        [new CashShopDelivery(10002910,new ItemAddress(0,slot),Core(10002910,slot,1),[],[])],
        commitCondition:(d,t)=>SqliteMarriageStore.ClaimCapsule(d,t,pair,3,"20200101")).Status;
    Check(Claim("capsule",90)==CashShopStatus.Applied && Claim("again",91)!=CashShopStatus.Applied &&
        Total(3,10002910)==1 && store.ReadCapsule(pair,3).Pending==0,"one pending capsule, one delivery");
    Check(store.Delete(pair) && store.Storage(pair).Count==0 && !module.CanEnterHome(1) &&
        !module.CanEnterHome(3),"divorce clears shared storage and permissions");
    await module.HandleChatCommandAsync(first,1,1,"#结婚 beta",default);
    Check(store.FindByCharacter(1) is { State:4, SecondId:2 } && !store.GrantDailyLove(store.FindByCharacter(1)!.Id,1,"20200101"),
        "same-account local marriage; cannot re-claim daily love");
    await module.HandleChatCommandAsync(first,1,1,"#离婚",default);
    Check(store.FindByCharacter(2)==null,"local divorce clears both sides");
    if (args.Length==1)
    {
        using var probe=await DNF115CN.Pvf.PvfContentSource.OpenAsync(args[0],Path.Combine(temp.FullName,"pvf"));
        var docs = new DNF115CN.Pvf.PvfDocuments(probe);
        var pvf = new PvfContentStore(docs);
        var names = new PvfStringTable(docs);
        var opts = new Cn115BootstrapOptions {LocalPermanentItems=true};
        var inv = new Cn115Inventory(items,pvf,opts,stackables:pvf);
        var live = new Cn115Marriage(db,chars,inv,log,town);
        var paid = store.CreateLocal(1,1,2,1)!;
        var hero = store.FindCharacter(1)!;
        Check(live.EnsureDailyTickets(hero,out var granted) && granted && Total(1,10002609)==3 &&
            !live.EnsureDailyTickets(hero,out _) && Total(1,10002609)==3,"real PVF quest ticket grant once");
        var shop = new Cn115ShopInventory(pvf,inv,opts);
        Check(shop.Reject(10002609)!=null && shop.Reject(10002609,true)==null &&
            shop.Plan([],[(10002684u,1u)],allowQuestItems:true)?.NewItems.Single().Address.Space==0 &&
            shop.Plan([],[(10002910u,1u)])!=null, "real PVF default quest ban, furniture and capsule planning");
        long sum=0;
        foreach(var (id,qty,slot) in new[]{(490703877u,520,100),(490703880u,52,101)})
        {
            var record=pvf.FindStackable(id)!;
            var name=names.Expand(record.Sections.GetProperty("[name]")[0][0].GetString()!);
            Check(name.Contains(qty.ToString()) && record.Sections.GetProperty("[action type]")[0][0].GetString()=="[love point coupon]" &&
                Cn115ItemExpiration.IsExpired(Core(id,(short)slot,1),PvfStackableInventoryRules.Read(record).ExpirationLocal,DateTimeOffset.UtcNow,false),
                $"real PVF timed love coupon {qty}");
            Seed(1,(short)slot,id,2);
            byte[] use=new byte[8];
            BinaryPrimitives.WriteUInt16LittleEndian(use.AsSpan(1),(ushort)slot);
            byte[] request = [..new byte[13],..Cn115PacketCipher.Transform(first.Cn115KeyMaterial!,1031,use,true)];
            opts.LocalPermanentItems=false;
            await live.HandleAsync(first,1031,request,default);
            Check(Total(1,id)==2 && store.LovePoints(paid.Id,1)==sum,
                $"expired coupon rejected without debit {qty}");
            opts.LocalPermanentItems=true;
            await live.HandleAsync(first,1031,request,default);
            sum+=qty;
            Check(!store.UseLoveItem(paid.Id,1,slot+1,id,out _) && store.LovePoints(paid.Id,1)==sum &&
                Total(1,id)==1 && log.Ops.Contains(994),$"C1031 exact-slot, one-item love coupon debit {qty}");
        }
    }
    Console.WriteLine($"Wedding: {count}/{count}");
}
finally
{
    db.ClearPool();
    temp.Delete(true);
}

sealed class FastClock : TimeProvider
{
    public override ITimer CreateTimer(TimerCallback callback,object? state,TimeSpan due,TimeSpan period) =>
        TimeProvider.System.CreateTimer(callback,state,TimeSpan.FromMilliseconds(20),period);
}
sealed class Sink : IPacketSink, IProtocolLog
{
    public System.Collections.Concurrent.ConcurrentBag<int> Ops { get; } = [];
    public Task SendAsync(ReadOnlyMemory<byte> frame,string description,CancellationToken ct)
    {
        Ops.Add(BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[1..]));
        return Task.CompletedTask;
    }
    public void Dump(long id,string direction,string protocol,string description,ReadOnlySpan<byte> data) {}
    public void Write(ProtocolLogLevel level,string tag,string message,long? connectionId=null)
    {
        if (level==ProtocolLogLevel.Warn) Console.WriteLine($"{tag}: {message}");
    }
}

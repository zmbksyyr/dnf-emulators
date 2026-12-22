using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreshRoot;
using Npgsql;
using TestSupport;

int count = 0;
void Check(bool ok, string label)
{
    if (!ok) throw new Exception(label);
    Console.WriteLine($"PASS {++count} {label}");
}
var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
var channel = Path.GetFullPath("channel_info_s100.etc");
foreach (bool sql in new[] { false, true })
{
    using var pg = sql ? new TestDatabase("gm_pass") : null;
    string root = pg?.Root ?? Directory.CreateTempSubdirectory("gm-pass-").FullName;
    Directory.CreateDirectory(Path.Combine(root,"state"));
    var config = pg?.Cfg ?? new AppConfig();
    if (!sql) { config.Database.Host = "127.0.0.1"; config.Database.Port = 1; }
    var log = pg?.Log ?? new FileLog(root);
    string file = Path.Combine(root, "state", "store.json");
    CharRow[] rows = Enumerable.Range(1,3).Select(id =>
        new CharRow(id,id==3?"beta":"alpha",id-1,"player"+id,100,0,CharStore.NewState(0,100,49))).ToArray();
    string original = """{"Level":20,"Unknown":{"test":1},"Points":[1,2,3,4],"Growth":33}""";
    using var conn = sql ? new NpgsqlConnection(config.ConnectionString) : null;
    if (pg != null)
    {
        pg.Seed(rows);
        conn!.Open();
        using var insert = new NpgsqlCommand("INSERT INTO settings(account_id,kind,body) VALUES('alpha',-18830,@b)",conn);
        insert.Parameters.AddWithValue("b",Encoding.UTF8.GetBytes(original));
        insert.ExecuteNonQuery();
    }
    else File.WriteAllText(file,JsonSerializer.Serialize(new
    {
        Characters=rows,AdventureLedgers=new {alpha=original},NextCharId=4,ExtraMarker=123
    }));
    string Unrelated()
    {
        if (conn != null)
        {
            using var q = new NpgsqlCommand("SELECT json_agg(c ORDER BY id)::text FROM characters c",conn);
            return (string)q.ExecuteScalar()!;
        }
        var data=JsonNode.Parse(File.ReadAllText(file))!.AsObject();
        data.Remove("AdventureLedgers");
        return data.ToJsonString();
    }
    var snapshot=Unrelated();
    var store = new CharStore(config,log,root);
    Check(store.PostgresUp == sql,sql?"PostgreSQL":"file");
    var game = new GameServer(config,store,log,table:ChannelTable.Load(channel,log));
    var gm = new GmApplication(store,game,log);
    var flags = BindingFlags.Instance|BindingFlags.NonPublic;
    var live = (ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",flags)!.GetValue(game)!;
    async Task<JsonElement> Call(string op,object data) =>
        JsonSerializer.SerializeToElement(await gm.Dispatch(op,JsonSerializer.SerializeToElement(data)),options);
    Task<JsonElement> Read(string accountId="alpha") => Call("privilege-status",new {accountId});
    Task<JsonElement> Set(JsonElement v,string action,string mode="forever",int days=30,long until=0) =>
        Call("privilege-update",new {accountId=v.GetProperty("accountId"),revision=v.GetProperty("revision"),
            expectedActive=v.GetProperty("active"),action,mode,days,until});
    async Task Deny(Task<JsonElement> task,string label)
    {
        try {await task;}
        catch(Exception ex) when(ex is InvalidDataException or InvalidOperationException)
        {Check(true,label);return;}
        throw new Exception("Unexpected success "+label);
    }
    string? Raw(CharStore db,string account) =>
        (string?)typeof(CharStore).GetMethod("AdventureRead",flags)!.Invoke(db,[account]);
    var first=await Read();
    Check(!first.GetProperty("active").GetBoolean() && Raw(store,"alpha")==original,"read only");
    await Deny(Read("missing"),"unknown account");
    await Deny(Set(first,"grant","days",0),"zero days");
    await Deny(Set(first,"grant","days",-1),"negative days");
    await Deny(Set(first,"grant","date",until:1),"past date");
    await Deny(Set(first,"grant","date",until:2147483648L),"overflow");
    await Deny(Set(first,"grant","cancel"),"invalid mode");
    await Deny(Set(first,"cancel"),"cancel inactive");
    live[2]=new GameSession();
    await Deny(Set(first,"grant"),"sibling online");
    live.Clear();
    var pass=await Set(first,"grant");
    await Deny(Set(first,"grant"),"stale grant");
    var second=new CharStore(config,log,root);
    string saved=Raw(second,"alpha")!;
    var node=JsonNode.Parse(saved)!.AsObject();
    var obj=JsonSerializer.Deserialize(node["Privilege"]!.ToJsonString(),typeof(CharStore).Assembly.GetType("FreshRoot.PrivilegePass")!)!;
    bool Active(long at)=>(bool)obj.GetType().GetMethod("Active",flags)!.Invoke(obj,[at])!;
    node.Remove("Privilege");
    Check(Active(2208988800L) && pass.GetProperty("forever").GetBoolean(),"permanent beyond 2038 after reload");
    Check(JsonNode.DeepEquals(node,JsonNode.Parse(original)) && Raw(second,"beta")==null,"other fields and account unchanged");
    var limited=await Set(pass,"change","days",7);
    long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    Check(Math.Abs(limited.GetProperty("until").GetInt64()-now-604800)<5 && !limited.GetProperty("forever").GetBoolean(),"seven days");
    var timed=await Set(limited,"change","date",until:now+12345);
    Check(timed.GetProperty("until").GetInt64()==now+12345,"exact date");
    await Deny(Set(limited,"cancel"),"stale cancel");
    var cancelled=await Set(timed,"cancel");
    Check(!cancelled.GetProperty("active").GetBoolean() && cancelled.GetProperty("until").GetInt64()==0,"cancel");
    var b=await Set(await Read("beta"),"grant","days",1);
    Check(b.GetProperty("active").GetBoolean() && !(await Read()).GetProperty("active").GetBoolean(),"insert new ledger");
    await Set(cancelled,"grant");
    Check(snapshot==Unrelated(),"character state, revisions and unrelated data untouched");

    var before=game.Activities.Read();
    var list=before.Events.Where(e=>e.Id!=2636).OrderBy(e=>e.Id).ToArray();
    Task<JsonElement> Jar(long revision,bool enabled,bool masterEnabled) => Call("events-update",
        new {revision,masterEnabled,changes=new[]{new {id=2636,name="土罐的笔记本",enabled}}});
    await Jar(before.Revision,true,false);
    Check(!game.Activities.Active(2636),"jar respects master");
    await Deny(Jar(before.Revision,false,true),"stale activity update");
    await Jar(game.Activities.Read().Revision,true,true);
    Check(game.Activities.Active(2636),"jar on");
    await Jar(game.Activities.Read().Revision,false,true);
    Check(!game.Activities.Active(2636) && list.SequenceEqual(game.Activities.Read().Events.Where(e=>e.Id!=2636)) &&
        snapshot==Unrelated(),"jar off, unrelated switches and saves unchanged");

    var row=store.FindCharacter(1)!;
    object? Open()=>typeof(CharStore).GetMethod("OpenPrivilege",flags)!.Invoke(store,[row]);
    CharRow? Gift(object view)=>(CharRow?)typeof(CharStore).GetMethod("PrivilegeAction",flags)!
        .Invoke(store,[row,view,(ushort)1632,new byte[21],null,null]);
    var oldView=Open()!;
    row=Gift(oldView)!;
    Check(row!=null,"daily claim");
    snapshot=Unrelated();
    var off=await Set(await Read(),"cancel");
    Check(Open()==null && Gift(oldView)==null,"cancel blocks old view");
    await Set(off,"grant");
    Check(Gift(oldView)==null && Gift(Open()!)==null && snapshot==Unrelated(),"regrant cannot duplicate daily reward");
}
Console.WriteLine("PASS total "+count);

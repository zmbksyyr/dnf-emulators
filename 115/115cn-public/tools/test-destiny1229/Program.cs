using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Protocol;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;

Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
int passed = 0;
void Check(bool ok, string description)
{
    if (!ok) throw new InvalidDataException(description);
    Console.WriteLine("OK " + description);
    passed++;
}

var temp = Directory.CreateTempSubdirectory("cn115-destiny-");
var db = new SqliteConnectionFactory(Path.Combine(temp.FullName, "fixture.db"));
try
{
    new SqliteBootstrapStore(db).Migrate();

    using var sql = db.Open();
    using var cmd = sql.CreateCommand();
    void Exec(string query) { cmd.CommandText = query; cmd.ExecuteNonQuery(); }
    long Count(string table) { cmd.CommandText = $"SELECT COUNT(*) FROM {table}"; return (long)cmd.ExecuteScalar()!; }
    Exec("""
        INSERT INTO account(account_name,salt_hex,hash_hex,iterations,created_at) VALUES('fixture','','',1,'');
        INSERT INTO character(account_id,slot,name,name_bytes,job,growth,created_at,level,tutorial_completed,town_id)
            VALUES(1,0,'test',X'74657374',0,0,'',115,1,135);
        """);
    var characters = new SqliteCharacterStore(db);
    var hero = characters.Find(1, 1)!;
    var log = new QuietLog();
    var session = new LogicalSession("fixture");
    session.Authenticate(1, "fixture", Guid.NewGuid().ToString("N"));
    Check(session.TryAdvance(SessionState.RosterReady) && session.SelectCharacter(1), "选中隔离测试角色");
    var sink = new Sink();
    var connection = new GameConnectionState(1, 0, sink, session)
        { Cn115KeyMaterial = System.Security.Cryptography.RandomNumberGenerator.GetBytes(334) };
    var store = new SqliteActivityEventStore(db);

    if (args.Length != 0)
    {
        if (args.Length is < 3 or > 4) throw new ArgumentException("参数：客户端文件目录 独立缓存目录 adventure-protocol.json [server.json]");
        using var source = await PvfContentSource.OpenAsync(args[0], args[1]);
        using var live = new PvfGameContent(source);
        var catalog = live.Activities(new PvfStringTable(live.Documents));
        Check(catalog.Find(4171) != null, "活动目录含 4171");
        var activities = new Cn115Activities(db.DatabasePath, [], () => catalog);
        activities.Apply(new([new(4171, "on", 0)]));
        Check(activities.ActiveIds().Contains((ushort)4171), "隔离活动表可开启 4171");
        var templates = JsonSerializer.Deserialize<PvfAdventureTemplates>(File.ReadAllText(args[2]),
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var adventures = live.Adventures(templates);
        var couple = adventures.Ordinary.Single(p => p.Id == 3541);
        Check(couple.Rooms.Length == 1 && couple.EntryDifficulties.SequenceEqual(new byte[]{2}) && couple.Difficulty == 2 &&
            Cn115DungeonEntry.Parse(Convert.FromHexString(couple.RequestHex)) == new Cn115DungeonEntry(3541,0,2,0) &&
            couple.NoFatigue && !couple.AllowsPractice && couple.DisableExperience && couple.NoClearGold, "夫妻副本实际 PVF 请求与难度一致");
        var destiny = adventures.Ordinary.FirstOrDefault(p => p.Id == 400001963 && p.Quest == 0);
        if (destiny == null)
            Console.WriteLine("Excluded: " + string.Join("; ", adventures.Excluded.Where(x => x.Dungeon == 400001963).Select(x => x.Reason)));
        Check(destiny != null && !destiny.QuestOnlyEntry && destiny.Rooms.Length > 0 &&
            Cn115DungeonEntry.Parse(Convert.FromHexString(destiny.RequestHex))?.Dungeon == 400001963 &&
            destiny.EntryDifficulties.Contains(destiny.Difficulty), "当前 PVF 可生成命运抉择Ⅱ普通模板及有效 C16");
        var items = Enumerable.Range(490023499, 5).Concat([490023497, 490023517]).Concat(Enumerable.Range(490023189, 24)).ToArray();
        Check(items.All(id => live.Items.FindStackable(id) != null || live.Items.FindEquipment(id) != null), "31 种活动奖励存在");
        var options = new Cn115BootstrapOptions { LocalPermanentItems = true, SupportedTownMaximumLevel = 115 };
        if (args.Length == 4)
        {
            using var settings = JsonDocument.Parse(File.ReadAllBytes(args[3]), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            var config = settings.RootElement.GetProperty("game").GetProperty("bootstrap");
            options = config.Deserialize<Cn115BootstrapOptions>(new JsonSerializerOptions(JsonSerializerDefaults.Web)
                { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase) } })!;
            Check(options.QuestAdventureEnabled, "发布配置允许普通副本");
        }
        else
        {
            options.DungeonGateAreaHex = new string('0', 32);
            options.DungeonGateNoticeHex = new string('0', 32);
            options.SceneUserStateHex = new string('0', 32);
        }
        var inventory = new Cn115Inventory(new(db), live.Items, options, stackables: live.Items);
        var plan = Cn115ActivityEvents.Planner(new Cn115ShopInventory(live.Items, inventory, options));
        Check(items.All(id => plan((uint)id, 1) is { Count: 1 }), "31 种奖励均可构造邮件附件");

        var activity = new Cn115ActivityEvents(store, plan, () => null, activities.ActiveIds, characters, options.Fatigue, log);
        var adventure = new Cn115QuestAdventure(characters, new Cn115Progression(characters, options), new PvfQuestRewards(live.Items),
            options, log, "", liveCatalog: new PvfAdventureCatalog(adventures.Ordinary, [], [])) { WeeklyActivity = activity };
        async Task Packet(ushort op, params byte[] plain)
        {
            byte[] encrypted = Cn115PacketCipher.Transform(connection.Cn115KeyMaterial, op, plain, true);
            byte[] frame = new byte[13 + encrypted.Length];
            BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(1), op);
            BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(3), (uint)frame.Length);
            encrypted.CopyTo(frame, 13);
            if (!await adventure.HandleAsync(connection, op, frame, default)) throw new InvalidDataException("unhandled C" + op);
        }
        await Packet(1944);
        Check(connection.QuestAdventure?.Profile.Id == 400001963 && sink.Codes.Contains((ushort)27), "C1944 经普通 C16 进入实际 PVF 模板");
        await Packet(37, new byte[16]);
        Check(connection.QuestAdventure!.Loaded, "C37 加载成功");
        await Packet(1945, [0,0,1,0,0,0,0,0]);
        await Packet(1945, [0,0,14,0,0,0,0,0]);
        await Packet(1895, new byte[8]);
        Check(sink.Codes.Last() == 2047 && Count("character_mail") == 1, "C1945 首阶段奖励邮件、C1895 结算 N2047");
        connection.QuestAdventure = null;
        Exec("DELETE FROM account_activity_event_claim; DELETE FROM account_activity_event; DELETE FROM character_mail; DELETE FROM gm_mail_request;");
        sink.Codes.Clear();
    }

    var guild = new Cn110GuildR28(db, TimeProvider.System, TimeSpan.Zero, 100);
    Check(guild.ActivePersistentCombatBonus(1) == Cn110GuildCombatBonus.Zero, "无公会无常驻加成");
    Exec("""
        INSERT INTO cn110_guild_r28(guild_id,leader,name) VALUES(1,1,'Fixture');
        INSERT INTO cn110_guild_member_r28(character_id,guild_id) VALUES(1,1);
        """);
    bool Stats(int value) => guild.ActivePersistentCombatBonus(1).EqualsStats(new(value,value,value,value,0,0,0,0,0,""));
    Check(Stats(120), "新公会默认一级守护石四维 +120");
    var one = guild.ReadNativeGuildSnapshot(1)!;
    Check(one.GuildBenefits!.Count(x => x.BenefitId == 1003) == 1, "一级公会福利只展示一次");
    var guildService = new Cn115NativeGuildService(db, guild, characters, null, null, null, log);
    await guildService.SyncOnTownEnteredAsync(connection, hero, default);
    Check(new ushort[] {70, 1812, 1813, 1814, 473}.All(sink.Codes.Contains), "进城同步名称、教官、守护石福利与图标");
    sink.Codes.Clear();
    Exec("""
        INSERT OR REPLACE INTO cn110_guild_npc_r30(guild_id,npc,level) VALUES(1,'stone',5);
        INSERT OR REPLACE INTO cn110_guild_npc_r30(guild_id,npc,level,contract) VALUES(1,'coach',2,4102444800);
        INSERT OR REPLACE INTO cn110_guild_buff_r30(guild_id,stat_until) VALUES(1,4102444800);
        """);
    Check(Stats(180), "五级守护石只加一次，与限时属性叠加，不重复写教官");
    var five = guild.ReadNativeGuildSnapshot(1)!;
    Check(five.GuildBenefits!.Count(x => x.BenefitId == 1023) == 1 &&
        !five.GuildBenefits!.Any(x => x.BenefitId == 1003), "升级只展示五级福利");
    var now = DateTimeOffset.UtcNow;
    var bare = five with { Npcs = [], GuildBenefits = [], StatBuffUntil = 0 };
    Check(Cn115NativeGuildService.BuildN70GuildInfo(five, 1, now).Length ==
        Cn115NativeGuildService.BuildN70GuildInfo(bare, 1, now).Length + 10, "N70 附带常驻图标条目");
    await guildService.SyncOnTownEnteredAsync(connection, hero, default);
    Check(sink.Codes.IndexOf(474) >= 0 && sink.Codes.IndexOf(473) > sink.Codes.IndexOf(474), "升级撤旧图标后发新图标");
    Exec("UPDATE cn110_guild_buff_r30 SET stat_until=1 WHERE guild_id=1");
    Check(Stats(120), "限时属性过期保留守护石");
    Exec("DELETE FROM cn110_guild_member_r28 WHERE character_id=1");
    Check(Stats(0), "离开公会移除战斗加成");
    sink.Codes.Clear();

    var clock = new GameClock();
    bool active = true, delivery = true;
    IReadOnlyList<MailAttachment>? Plan(uint id, uint count)
    {
        if (!delivery) return null;
        byte[] row = new byte[212];
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(2), id);
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(6), count);
        return [new MailAttachment(id, count, row, [], [])];
    }
    var events = new Cn115ActivityEvents(store, Plan, () => null, () => active ? [(ushort)4171] : [],
        characters, new(), log) { Clock = clock };
    QuestAdventureState Instance() => new(new QuestAdventureProfile(400001963,0,"","","","","","","","",[],0)) { Loaded = true };
    bool Begin()
    {
        connection.QuestAdventure = Instance();
        return events.BeginDestinyRun(connection, hero);
    }
    bool Clear(int stage, int node) => events.DestinyDungeonClearNode(connection, hero,
        [0, (byte)stage, (byte)node, 0,0,0,0,0]);
    byte[]? Result() => events.DestinyDungeonResult(connection, hero);
    int State(string key)
    {
        using var data = JsonDocument.Parse(store.Find(1,4171)!.State);
        return data.RootElement.GetProperty(key).GetInt32();
    }
    async Task Action(uint action, uint id)
    {
        if (!await events.HandleAsync(connection, 681, new(4171, [action, id]), default))
            throw new InvalidDataException("C681 not handled");
    }
    long Claims() => Count("account_activity_event_claim WHERE event_id=4171");
    long Mail() => Count("character_mail WHERE item_id BETWEEN 490023189 AND 490023517");
    Check(new ushort[] {1944,1945,1895,1896,1897}.All(op => Cn115QuestAdventure.OpCodes.Count(x => x == op) == 1), "命运五条副本路由各注册一次");
    await events.SendLoginAsync(connection, hero, default);
    Check(sink.Codes.Contains(2047), "活动开启登录下发 N2047");
    active = false;
    Check(!Begin() && !Clear(0,1) && Result() == null, "活动关闭拒绝进度");
    active = true;
    Check(!events.BeginDestinyRun(connection, hero with { Level = 99 }), "等级限制");
    Check(!Clear(0,1) && Result() == null, "无进场记录不能清节点或结算");
    Check(Begin(), "创建测试副本");
    connection.QuestAdventure!.Loaded = false;
    Check(!Clear(0,1), "副本尚未加载不能清节点");
    Check(Begin() && Result() is { Length: 57 } empty && BitConverter.ToInt32(empty,1) == 0 &&
        BitConverter.ToInt32(empty,5) == 0 && !Clear(0,1) && Claims() == 0, "空结算不给五阶段，结束后不可补清");
    connection.QuestAdventure = null;
    await Action(1,1);
    await Action(4,1);
    Check(store.Find(1,4171) == null, "点数不足、未通关时拒绝加点");
    Check(Begin() && !Clear(1,1) && !Clear(0,14) && !Clear(0,15) &&
        !events.DestinyDungeonClearNode(connection, hero, [0,0,1]), "拒绝跳关、孤立 Boss、错误节点和短包");
    Check(Clear(0,1) && !Clear(0,1), "重复普通节点不重复计点");
    delivery = false;
    Check(!Clear(0,14) && Claims() == 0 && store.Find(1,4171) == null, "附件构造失败不记账");
    delivery = true;
    long stamp = clock.At.ToUnixTimeSeconds();
    var bag = new SqliteInventoryStore(db);
    Check(bag.QueueMail(1,1,Guid.NewGuid(),"fixture",Enumerable.Repeat(MailAttachment.Gold(1),100).ToArray(),stamp,stamp+3600) &&
        !Clear(0,14) && Claims() == 0 && store.Find(1,4171) == null, "满邮箱事务回滚，保留 Boss 重试资格");
    Exec("DELETE FROM character_mail WHERE item_id=1");
    Check(Clear(0,14) && !Clear(0,14) && Claims() == 1 && Mail() == 1 && State("angel") == 300 && State("chapters") == 0,
        "同一 Boss 重试成功仅一份奖励，未到最终关不加剧情");
    byte[] partial = Result()!;
    Check(Result()!.SequenceEqual(partial) && BitConverter.ToInt32(partial,1) == 1 && BitConverter.ToInt32(partial,5) == 300 && Claims() == 1,
        "中途结算仅返回已过阶段，重复领取只重放回执");
    byte[] Complete()
    {
        if (!Begin()) throw new InvalidDataException("start");
        for (int stage=0; stage<5; stage++)
            if (!Clear(stage,1) || !Clear(stage,14)) throw new InvalidDataException("progress");
        return Result()!;
    }
    var finished = Complete();
    Check(Claims() == 5 && Mail() == 5 && BitConverter.ToInt32(finished,5) == 2300 &&
        State("paid") == 31 && State("chapters") == 1 && State("angel") == 2600, "完整通关仅补首通缺少的四阶段");
    Check(BitConverter.ToInt32(Complete(),5) == 0 && Claims() == 5 && Mail() == 5 && State("chapters") == 1, "同日重刷不重发");
    clock.At = clock.At.AddDays(1);
    Complete();
    Check(State("chapters") == 1 && State("angel") == 5200 && Claims() == 10, "次日首通重置、同周剧情只计一次");
    connection.QuestAdventure = null;
    await Action(1,1);
    Check(store.Find(1,4171)!.State.Contains("\"bless\":[1,"), "C681 庇佑加点持久化");
    int[] caps = [5,5,5,1,1,3,3];
    for (int i=0; i<caps.Length; ++i) for(int j=0; j<caps[i]; ++j) await Action(4,(uint)i+1);
    Check(store.Find(1,4171)!.State.Contains("\"sins\":[5,5,5,1,1,3,3]"), "通关后原罪加点至上限");
    clock.At = clock.At.AddDays(7);
    Complete();
    int relics = State("relicMask");
    Check(State("angel") == 9100 && System.Numerics.BitOperations.PopCount((uint)relics) == 1 &&
        Count("character_mail WHERE item_id=490023517") == 1, "满原罪加成、光环与首件遗物");
    byte[] equip = new byte[8];
    BitConverter.GetBytes(400311032 + System.Numerics.BitOperations.TrailingZeroCount((uint)relics)).CopyTo(equip,0);
    Check(events.DestinyDungeonEquipChange(connection,hero,equip), "遗物可穿戴");
    equip[4]=1;
    Check(!events.DestinyDungeonEquipChange(connection,hero,equip), "同一遗物不可重复穿戴");
    for (int i=0; i<5; ++i) { clock.At = clock.At.AddDays(7); Complete(); }
    Check(State("chapters")==6 && Count("character_mail WHERE item_id=490023497") == 1 &&
        Count("character_mail WHERE item_id=490023517") == 1 &&
        System.Numerics.BitOperations.PopCount((uint)State("relicMask")) == 6, "六章封顶，记忆与光环不重发，遗物不重复");
    Check(Begin() && Clear(0,1) && session.TryAdvance(SessionState.RosterReady) && session.SelectCharacter(1) &&
        !Clear(0,14) && Result() == null, "重选同一角色后不能结算旧副本");
    Console.WriteLine($"PASS {passed}");
}
finally
{
    db.ClearPool();
    temp.Delete(true);
}

sealed class Sink : IPacketSink
{
    public readonly List<ushort> Codes = [];
    public Task SendAsync(ReadOnlyMemory<byte> frame, string description, CancellationToken ct)
    {
        Codes.Add(BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[1..]));
        return Task.CompletedTask;
    }
}
sealed class QuietLog : IProtocolLog
{
    public void Write(ProtocolLogLevel level, string tag, string message, long? id = null)
    {
        if (level >= ProtocolLogLevel.Warn) Console.WriteLine($"LOG {tag}: {level}");
    }
    public void Dump(long id, string direction, string protocol, string description, ReadOnlySpan<byte> data) {}
}
sealed class GameClock : TimeProvider
{
    public DateTimeOffset At = new(2026, 12, 29, 12, 0, 0, TimeSpan.FromHours(8));
    public override DateTimeOffset GetUtcNow() => At;
}

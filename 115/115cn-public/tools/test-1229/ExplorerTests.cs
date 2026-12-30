using System.Buffers.Binary;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Protocol;
using DNF115CN.Game.Protocol.Handlers;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

internal sealed class ExplorerTests : IPacketSink, IProtocolLog
{
    private readonly List<ushort> sent = [];

    public void Write(ProtocolLogLevel level, string tag, string message, long? connectionId = null)
    {
        if (level == ProtocolLogLevel.Error) throw new InvalidDataException(message);
    }
    public void Dump(long id, string direction, string protocol, string description, ReadOnlySpan<byte> data) { }
    public Task SendAsync(ReadOnlyMemory<byte> frame, string description, CancellationToken ct)
    {
        sent.Add(BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[1..]));
        return Task.CompletedTask;
    }

    public async Task Run(PvfGameContent live)
    {
        var temp = Directory.CreateTempSubdirectory("cn115-explorer-");
        var db = new SqliteConnectionFactory(Path.Combine(temp.FullName, "fixture.db"));
        try
        {
            new SqliteBootstrapStore(db).Migrate();
            Cn110EconomicWireReplayR130.ConfigureScoped(db);
            using var connection = db.Open();
            using var sql = connection.CreateCommand();
            sql.CommandText = """
                INSERT INTO account(account_name,salt_hex,hash_hex,iterations,created_at) VALUES('fixture','','',1,'');
                INSERT INTO character(account_id,slot,name,name_bytes,job,growth,created_at,level,tutorial_completed,town_id)
                VALUES(1,0,'test',X'74657374',0,0,'',115,1,135);
                """;
            sql.ExecuteNonQuery();
            var store = new SqliteInventoryStore(db);
            var characters = new SqliteCharacterStore(db);
            var hero = characters.Find(1, 1)!;
            using var settings = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "server.example.json")));
            var opts = System.Text.Json.JsonSerializer.Deserialize<Cn115BootstrapOptions>(
                settings.RootElement.GetProperty("game").GetProperty("bootstrap").GetRawText(),
                new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
            opts.EquipmentBagLastSlot = 64;
            var inv = new Cn115Inventory(store, live.Items, opts, stackables: live.Items);
            var shop = new Cn115ShopInventory(live.Items, inv, opts);
            var session = new LogicalSession("fixture");
            session.Authenticate(1, "fixture", "");
            if (!session.TryAdvance(SessionState.RosterReady) || !session.SelectCharacter(1)) throw new Exception("select");
            var keys = new byte[334];
            var c = new GameConnectionState(1, 0, this, session) { Cn115KeyMaterial = keys, QuestTownId = 135 };
            void Check(bool ok, string name)
            {
                if (!ok) throw new Exception(name);
                Console.WriteLine("OK " + name);
            }
            void Exec(string query)
            {
                sql.Parameters.Clear();
                sql.CommandText = query;
                sql.ExecuteNonQuery();
            }
            static byte[] Body(params int[] fields)
            {
                byte[] data = new byte[fields.Length * 4];
                for (int i = 0; i < fields.Length; i++) BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(i * 4), fields[i]);
                return data;
            }
            async Task Request(IGameMessageHandler handler, byte[] body)
            {
                sent.Clear();
                var encrypted = Cn115PacketCipher.Transform(keys, handler.OpCode, body, true);
                byte[] frame = new byte[13 + encrypted.Length];
                frame[0] = 1;
                BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(1), handler.OpCode);
                BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(11), 47);
                encrypted.CopyTo(frame, 13);
                await handler.HandleAsync(c, frame, default);
            }
            Exec("""
                INSERT INTO account(account_name,salt_hex,hash_hex,iterations,created_at) VALUES('peer','','',1,'');
                INSERT INTO character(account_id,slot,name,name_bytes,job,growth,created_at,level,tutorial_completed)
                VALUES(2,0,'peer',X'70656572',1,0,'',10,1),(1,1,'alt',X'616C74',0,0,'',10,1);
                INSERT INTO cn110_character_pal_r31 VALUES(1,2,1,1);
                ALTER TABLE account_achievement_progress DROP COLUMN maximum;
                INSERT INTO account_achievement_progress(account_id,achievement_id,progress) VALUES(1,4,9);
                """);
            new SqliteBootstrapStore(db).Migrate();
            new SqliteBootstrapStore(db).Migrate();
            var achievements = inv.Achievements = new Cn115Achievements(db, characters, inv);
            static int Total(byte[] snapshot) => BinaryPrimitives.ReadInt32LittleEndian(snapshot.AsSpan(^10));
            var before = achievements.Snapshot(1, 1, 2, 4)!;
            Check(before.Length == 15430 && Total(before) == 0 && BitConverter.ToInt32(before, 76) == 767 &&
                BitConverter.ToInt32(before, 88) == 9 && BitConverter.ToInt16(before, before.Length - 6) == -1, "v83 旧进度、767 项和未达标拒领");
            Check(achievements.Snapshot(2, 1, 2, 1101003) == null && achievements.Snapshot(1, 1, 1, 99) == null,
                "成就归属和分类校验");
            await achievements.LoginAsync(c, hero, default);
            await achievements.LoginAsync(c, hero, default);
            Check(sent.SequenceEqual([ (ushort)2168 ]), "选角只下发一次成就通知");
            await Request(new Cn115Achievements.Request(1983, achievements), Body(2, 1101003, 0, 0));
            Check(sent.SequenceEqual([ (ushort)2168 ]) && Total(achievements.Snapshot(1, 3, 1, 100)!) == 5 &&
                Total(achievements.Snapshot(2, 2, 1, 100)!) == 0, "按职业等级计分、账号去重、无 1983 ACK");
            Exec("UPDATE account_achievement_progress SET progress=10 WHERE account_id=1 AND achievement_id=4");
            Check(Total(achievements.Snapshot(1, 3, 1, 100)!) == 55 &&
                Total(achievements.Snapshot(1, 1, 2, 4)!) == 55, "分类和单项领取共用回执");
            await Request(new Cn115Achievements.Request(1983, achievements), Body(2, 4, 1, 0));
            Check(sent.Count == 0, "成就请求尾部异常不处理");
            var rep = new Cn115Achievements.Request(1984, achievements);
            await Request(rep, Body(9));
            Check(sent.Count == 0 && achievements.Reputation(1) == -1, "拒绝不存在的声誉");
            await Request(rep, Body(53));
            Check(sent.SequenceEqual(new ushort[] { 2168, 1984, 2 }) && BitConverter.ToInt32(inv.EntityState(hero), 142) == 53 &&
                new Cn115Achievements(db, characters, inv).Reputation(1) == 53, "声誉存档和外观刷新顺序");
            await Request(rep, Body(-1));
            Check(achievements.Reputation(1) == -1, "声誉清除");

            var home = new Cn115DungeonLife(db);
            var theme = new byte[48];
            theme[0] = 2;
            theme[4] = 1;
            Body(16, 7, 10).CopyTo(theme, 5);
            var edit = new Cn115DungeonLife.Request(1922, home);
            await Request(edit, theme);
            Check(sent.Count == 0 && Cn115DungeonLife.LoginTown(hero with { TownId = 150 }) is { TownId: 38, AreaId: 1 },
                "非家园编辑拒绝与旧位置修正");
            c.QuestTownId = 136;
            await home.SyncAsync(c, default);
            Check(sent.IndexOf(2081) >= 0 && sent.IndexOf(2079) > sent.IndexOf(2081) && sent[^1] == 2085 &&
                Cn115DungeonLife.Unlocks()[11] == 16, "家园场景、解锁顺序与教程");
            await Request(edit, theme);
            Check(sent.SequenceEqual(new ushort[] { 1922, 2081 }), "主题修改后刷新");
            Body(65535, 2, 65535).CopyTo(theme, 5);
            var town = Cn115DungeonLife.OwnTown(home.ReadOrEdit(1, 1, 1922, theme)!);
            Check(BitConverter.ToInt32(town, 8) == 16 && BitConverter.ToInt32(town, 12) == 2 &&
                BitConverter.ToInt32(town, 16) == 10 && home.ReadOrEdit(1, 3)!.Tile == 1 && home.ReadOrEdit(2, 1) == null, "部分主题保留、同账号角色隔离");
            Body(17, 3, 9).CopyTo(theme, 5);
            Check(home.ReadOrEdit(1, 1, 1922, theme) == null && home.ReadOrEdit(1, 1)!.Tile == 10, "无效主题整次拒绝");
            await Request(new Cn115DungeonLife.Request(1928, home), Body(6, 2));
            home.ReadOrEdit(1, 1, 1928, Body(5, 1));
            await Request(new Cn115DungeonLife.Request(1908, home), Body(123, 3));
            var reloaded = new Cn115DungeonLife(db).ReadOrEdit(1, 1, 1908, Body(123, 1))!;
            Check(reloaded.Step == 6 && reloaded.Sub == 2 && reloaded.Greetings[24] == 3 &&
                sent.SequenceEqual(new ushort[] { 1908, 2074, 2075 }), "教程和问候持久化且不倒退");

            c.QuestTownId = 38;
            var peerSink = new ExplorerTests();
            var peerSession = new LogicalSession("peer");
            peerSession.Authenticate(2, "peer", "");
            peerSession.TryAdvance(SessionState.RosterReady);
            peerSession.SelectCharacter(2);
            var peer = new GameConnectionState(2, 0, peerSink, peerSession) { Cn115KeyMaterial = new byte[334], QuestTownId = 38 };
            var presence = new Cn115TownPresence(new byte[32], this);
            presence.Attach(c);
            presence.Attach(peer);
            var chat = new Cn115ChatHandler(characters, this, presence) { NativeFriends = new(null!, characters, db, this) };
            var whisper = new byte[32];
            whisper[0] = 38;
            whisper[7] = 2;
            "hi"u8.CopyTo(whisper.AsSpan(11));
            whisper[13] = 4;
            "peer"u8.CopyTo(whisper.AsSpan(17));
            await Request(chat, whisper);
            Check(peerSink.sent.SequenceEqual([ (ushort)65 ]) && sent.SequenceEqual(new ushort[] { 65, 17 }), "只向指定在线好友投递私聊");
            whisper[17] = 0;
            await Request(chat, whisper);
            whisper[17] = (byte)'p';
            Exec("INSERT INTO cn110_pal_peer(owner,peer,state) VALUES(2,1,'blocked')");
            await Request(chat, whisper);
            Check(peerSink.sent.Count == 1 && !sent.Contains(65), "收件人无效或屏蔽时不转投");

            byte[] core = new byte[212];
            BinaryPrimitives.WriteInt16LittleEndian(core, 65);
            Body(1085, 3).CopyTo(core, 2);
            Exec($"INSERT INTO character_item(character_id,grant_key,item_id,space,slot,state,sockets,auxiliary) VALUES(1,'slot',1085,0,65,X'{Convert.ToHexString(core)}',X'',X'')");
            var src = store.List(1, 1).Single();
            var drop = new Cn115PlayerDrop(store, inv, shop, characters);
            var body = new byte[16];
            body[5] = 65;
            body[7] = 1;
            await Request(drop, body);
            Check(sent.SequenceEqual([ (ushort)47 ]) && store.PendingDrops(hero).Count == 0 &&
                store.List(1, 1).Single().State.SequenceEqual(core), "城镇丢物不回落为永久删除");
            var frozen = core.ToArray();
            frozen[6] = 1;
            var hold = new PlayerDrop("ordinary:player:fixture:1", new(1085, 1, frozen, [], []));
            Check(store.ReserveDrop(hero, hold, src, false) && !store.ReserveDrop(hero, hold, src, false) &&
                !store.ReserveDrop(hero, hold with { Receipt = "ordinary:player:fixture:2" }, src, false) &&
                store.List(1, 1).Single().State[6] == 2 && store.PendingDrops(hero).Count == 1, "部分堆叠、重复请求和过期快照");
            var held = new SqliteInventoryStore(db).PendingDrops(hero).Single();
            Check(!inv.ReturnPlayerDrop(hero with { AccountId = 2 }, held, out _) &&
                store.PendingDrops(hero).Count == 1, "拒绝跨账号领取保管物品");
            Check(inv.ReturnPlayerDrop(hero, held, out _) && !inv.ReturnPlayerDrop(hero, held, out _) &&
                store.PendingDrops(hero).Count == 0 && store.List(1, 1).Sum(x => x.State[6]) == 3, "重开库返还只执行一次");
            Exec("INSERT INTO account_material(account_id,item_id,count) VALUES(1,3033,8)");
            var shared = new byte[212];
            Body(3033, 2).CopyTo(shared, 2);
            var material = new PlayerDrop("ordinary:player:fixture:3", new(3033, 2, shared, [], []));
            Check(store.ReserveDrop(hero, material, null, false) && !store.ReserveDrop(hero, material, null, false) &&
                store.SharedMaterials(1)[3033] == 6 && store.ReturnSharedDrop(hero, material) &&
                !store.ReturnSharedDrop(hero, material) && store.SharedMaterials(1)[3033] == 8, "共享材料单次扣回");

            byte[] room = new byte[48];
            room[31] = 1;
            var scene = new QuestAdventureRoom(Convert.ToHexString(room), false, [], "");
            var profile = new QuestAdventureProfile(12, 0, "", "", new string('0', 128), "", "", "", "", "", [scene, scene], 0);
            var run = new QuestAdventureState(profile) { Loaded = true };
            c.QuestAdventure = run;
            const System.Reflection.BindingFlags Hidden = System.Reflection.BindingFlags.NonPublic;
            var clock = typeof(QuestAdventureState).GetProperty("OrdinaryClock", Hidden | System.Reflection.BindingFlags.Instance)!;
            clock.SetValue(run, Activator.CreateInstance(clock.PropertyType, true));
            typeof(Cn115QuestAdventure).GetMethod("RememberOrdinaryEntryR98", Hidden | System.Reflection.BindingFlags.Static)!
                .Invoke(null, [run, new Cn115DungeonEntry(12, 0)]);
            // Pick a tradable consumable from this PVF with a valid native bag slot.
            var free = Enumerable.Range(1000, 1000).Select(x => (uint)x).First(item => item != 1085 &&
                shop.Stackable(item) is { } rec && !rec.Sections.TryGetProperty("[do not delete]", out _) &&
                rec.Sections.TryGetProperty("[attach type]", out var types) && types.ToString().Contains("[free]") &&
                shop.Destination(item) is { Space: 0, First: 65 });
            byte[] stack = new byte[212];
            BinaryPrimitives.WriteInt16LittleEndian(stack, 70);
            Body((int)free, 2).CopyTo(stack, 2);
            Exec($"INSERT INTO character_item(character_id,grant_key,item_id,space,slot,state,sockets,auxiliary) VALUES(1,'drop',{free},0,70,X'{Convert.ToHexString(stack)}',X'',X'')");
            body[5] = 70;
            body[7] = 3;
            await Request(drop, body);
            Check(sent.SequenceEqual([ (ushort)47 ]) && store.PendingDrops(hero).Count == 0, "超量丢物拒绝且不扣物");
            body[7] = 1;
            uint key = Math.Max(1u, c.NextOrdinaryDrop);
            await Request(drop, body);
            Check(sent.Take(2).SequenceEqual(new ushort[] { 40, 47 }) && store.PendingDrops(hero).Count == 1 &&
                run.Drops.Count == 0, "普通单人副本 C47 落地且不触发怪物掉落自动拾取");
            await Request(drop, body);
            Check(sent.SequenceEqual([ (ushort)47 ]) && store.PendingDrops(hero).Count == 1, "重复 C47 不再扣物");
            var adventure = new Cn115QuestAdventure(characters, new Cn115Progression(characters, opts), null!, opts,
                this, "", inventory: inv, liveCatalog: new([], [], []));
            async Task Pickup()
            {
                sent.Clear();
                var pickup = new byte[37];
                pickup[0] = 1;
                pickup[1] = 43;
                Cn115PacketCipher.Transform(keys, 43, Body((int)key, 0, 0, 0, 0, 0), true).CopyTo(pickup, 13);
                await adventure.HandleAsync(c, 43, pickup, default);
            }
            run.Room = 1;
            await Pickup();
            Check(sent.SequenceEqual([ (ushort)43 ]) && store.PendingDrops(hero).Count == 1, "异房间拾取拒绝");
            run.Room = 0;
            await Pickup();
            await Pickup();
            Check(sent.Take(2).SequenceEqual(new ushort[] { 39, 43 }) && store.PendingDrops(hero).Count == 0 &&
                store.List(1, 1).Where(x => x.Item == free).Sum(x => x.State[6]) == 2, "C43 可重放回执且不增发物品");

            Check(session.TryAdvance(SessionState.RosterReady) && session.SelectCharacter(1), "重选同一角色");
            await Request(drop, body);
            Check(sent.SequenceEqual([ (ushort)47 ]) && store.PendingDrops(hero).Count == 0, "旧副本不能操作新选角的物品");
            c.QuestAdventure = null;
            sent.Clear();
            await achievements.LoginAsync(c, hero, default);
            Check(sent.SequenceEqual([ (ushort)2168 ]), "同角色重选后重新同步成就");
        }
        finally
        {
            db.ClearPool();
            temp.Delete(true);
        }
    }
}

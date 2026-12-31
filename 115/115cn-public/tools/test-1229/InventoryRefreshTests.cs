using System.Buffers.Binary;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Protocol;
using DNF115CN.Game.Protocol.Handlers;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

internal sealed class InventoryRefreshTests : IPacketSink, IProtocolLog
{
    private readonly List<ushort> sent = [];
    private string? warning;

    public void Write(ProtocolLogLevel level, string tag, string message, long? connectionId = null)
    {
        if (level == ProtocolLogLevel.Warn) warning = message;
    }
    public void Dump(long id, string direction, string protocol, string description, ReadOnlySpan<byte> data) { }
    public Task SendAsync(ReadOnlyMemory<byte> frame, string description, CancellationToken ct)
    {
        sent.Add(BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[1..]));
        return Task.CompletedTask;
    }

    public async Task Run(PvfGameContent live)
    {
        var temp = Directory.CreateTempSubdirectory("cn115-bag-");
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
            var opts = new Cn115BootstrapOptions { EquipmentBagLastSlot = 64 };
            var inv = new Cn115Inventory(store, live.Items, opts, stackables: live.Items);
            var shop = new Cn115ShopInventory(live.Items, inv, opts);
            var storage = new Cn115Storage(new SqliteStorageStore(db, opts.SelectionStorageCapacity), inv, shop, opts);
            var sort = new Cn115StorageHandler(20, characters, storage, inv, this);
            var consume = new Cn115StackableUseHandler(characters, store, inv, shop, this);
            var session = new LogicalSession("fixture");
            session.Authenticate(1, "fixture", "");
            if (!session.TryAdvance(SessionState.RosterReady) || !session.SelectCharacter(1)) throw new Exception("select");
            var keys = new byte[334];
            var c = new GameConnectionState(1, 0, this, session) { Cn115KeyMaterial = keys, QuestTownId = 135 };
            await inv.SendBagsAsync(c, hero, default);
            async Task Send(IGameMessageHandler handler, ushort sequence, byte[] body, params ushort[] expected)
            {
                sent.Clear();
                warning = null;
                byte[] frame = new byte[13 + body.Length];
                frame[0] = 1;
                BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(1), handler.OpCode);
                BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(11), sequence);
                Cn115PacketCipher.Transform(keys, handler.OpCode, body, true).CopyTo(frame, 13);
                await handler.HandleAsync(c, frame, default);
                if (!sent.SequenceEqual(expected))
                    throw new Exception($"C{handler.OpCode} got {string.Join(',', sent)}. {warning}");
            }

            await Send(sort, 1, [0, 1, 0, 0, 0, 0, 0, 0], 13, 20);
            await Send(sort, 1, [0, 1, 0, 0, 0, 0, 0, 0], 13, 20);
            await Send(sort, 2, [7, 5, 0, 0, 0, 0, 0, 0], 13, 20);
            await Send(sort, 3, [0, 99, 0, 0, 0, 0, 0, 0], 20);
            Console.WriteLine("OK 主背包整理、重放、宠物页及非法页签回执顺序");

            async Task Use(uint item, short slot, ushort seq, params ushort[] expected)
            {
                var state = new byte[212];
                BinaryPrimitives.WriteInt16LittleEndian(state, slot);
                BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(2), item);
                BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(6), 2);
                sql.Parameters.Clear();
                sql.CommandText = """
                    INSERT INTO character_item(character_id,grant_key,item_id,space,slot,state,sockets,auxiliary)
                    VALUES(1,$key,$id,0,$slot,$state,X'',X'')
                    """;
                sql.Parameters.AddWithValue("$key", $"fixture-{slot}");
                sql.Parameters.AddWithValue("$id", item);
                sql.Parameters.AddWithValue("$slot", slot);
                sql.Parameters.AddWithValue("$state", state);
                sql.ExecuteNonQuery();
                var body = new byte[16];
                BinaryPrimitives.WriteInt16LittleEndian(body, slot);
                BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(7), item);
                await Send(consume, seq, body, expected);
                await Send(consume, seq, body, 44, 13);
                var saved = store.List(1, 1).Single(i => i.Item == item);
                if (BinaryPrimitives.ReadUInt32LittleEndian(saved.State.AsSpan(6)) != 1) throw new Exception("quantity");
                Console.WriteLine($"OK 消耗品 {item} 单次扣减、重放及定向刷新");
            }
            await Use(1085, 65, 4, 44, 13);
            await Use(490711012, 66, 5, 44, 473, 13);
            var catalog = new PvfOathSelectionCatalog(live.Source);
            int Rarity(uint id) => inv.Equipment(id) is { } record ? (int)PvfNpcShopCatalog.Scalar(record, "[rarity]") : -1;
            uint itemId = catalog.Items.First(i => catalog.Default(i) != 0 && Rarity(i) is 4 or 8);
            var oath = new Cn115OathSelection(new SqliteOathSelectionStore(db), store, catalog, opts)
                { EquipmentRarity = Rarity };
            async Task Equip(bool equipped, params ushort[] expected)
            {
                sql.Parameters.Clear();
                sql.CommandText = equipped
                    ? "INSERT INTO character_item(character_id,grant_key,item_id,space,slot,state,sockets,auxiliary) VALUES(1,'oath',$id,3,49,$state,X'',X'')"
                    : "DELETE FROM character_item WHERE character_id=1 AND space=3 AND slot=49";
                if (equipped)
                {
                    var state = new byte[212];
                    BinaryPrimitives.WriteInt16LittleEndian(state, 49);
                    BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(2), itemId);
                    sql.Parameters.AddWithValue("$id", itemId);
                    sql.Parameters.AddWithValue("$state", state);
                }
                sql.ExecuteNonQuery();
                sent.Clear();
                await oath.SendAsync(c, hero, default);
                if (!sent.SequenceEqual(expected)) throw new Exception("Oath frames " + string.Join(',', sent));
            }
            await Equip(true, 2833);
            await Equip(false);
            await Equip(true, 2833, 2835);
            await Equip(false);
            await Equip(true, 2833);
            Console.WriteLine("OK 誓约登录基线、卸下、首次穿戴演出和重复抑制");
        }
        finally
        {
            db.ClearPool();
            temp.Delete(true);
        }
    }
}

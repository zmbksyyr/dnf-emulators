using System.Buffers.Binary;
using System.IO.Compression;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Protocol;
using DNF115CN.Game.Protocol.Handlers;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

public static class HolyHandlerTests
{
    private sealed class Trace : IPacketSink, IProtocolLog
    {
        public readonly List<byte[]> Frames = [];
        public Action<ushort>? Sent;
        public void Write(ProtocolLogLevel level, string tag, string message, long? connectionId = null) { }
        public void Dump(long id, string direction, string protocol, string description, ReadOnlySpan<byte> data) { }
        public Task SendAsync(ReadOnlyMemory<byte> frame, string description, CancellationToken ct)
        {
            Frames.Add(frame.ToArray());
            Sent?.Invoke(BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[1..]));
            return Task.CompletedTask;
        }
    }

    private static void Check(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException("holy wire: " + name);
    }

    public static void Run(PvfGameContent live)
    {
        var temp = Directory.CreateTempSubdirectory("holy-handler-");
        var db = new SqliteConnectionFactory(Path.Combine(temp.FullName, "fixture.db"));
        try
        {
            new SqliteBootstrapStore(db).Migrate();
            Cn110EconomicWireReplayR130.ConfigureScoped(db);
            using (var conn = db.Open())
            using (var command = conn.CreateCommand())
            {
                command.CommandText = """
                    INSERT INTO account(account_name,salt_hex,hash_hex,iterations,created_at) VALUES('fixture','','',1,'');
                    INSERT INTO character(account_id,slot,name,name_bytes,job,growth,created_at,level,tutorial_completed,town_id,equipment_slot_flags)
                    VALUES(1,0,'alpha',X'616C706861',0,0,'',115,1,135,255),(1,1,'beta',X'62657461',0,0,'',115,1,135,255);
                    """;
                command.ExecuteNonQuery();
            }
            var store = new SqliteInventoryStore(db);
            var characters = new SqliteCharacterStore(db);
            var hero = characters.Find(1, 1)!;
            var opts = new Cn115BootstrapOptions { EquipmentBagLastSlot = 64 };
            var inv = new Cn115Inventory(store, live.Items, opts, stackables: live.Items);
            HolyFixture.Stages(inv, live);
            var service = new Cn115ArmoryTransform(store, inv, new Cn115ShopInventory(live.Items, inv, opts), opts);
            var trace = new Trace();
            var unseal = new Cn115HolyEquipmentHandler(characters, service, inv, trace);
            var transform = new Cn115ArmoryTransformHandler(characters, service, inv, opts, trace);
            var session = new LogicalSession("fixture");
            session.Authenticate(1, "fixture", "");
            void Select(long id) => Check(session.TryAdvance(SessionState.RosterReady) && session.SelectCharacter(id), "select");
            Select(1);
            var keys = new byte[334];
            var c = new GameConnectionState(1, 0, trace, session) { Cn115KeyMaterial = keys, QuestTownId = 135 };
            void Send(IGameMessageHandler handler, byte[]? body = null)
            {
                trace.Frames.Clear();
                byte[] frame = new byte[13 + (body?.Length ?? 0)];
                frame[0] = 1;
                BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(1), handler.OpCode);
                BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(11), 37);
                if (body != null) Cn115PacketCipher.Transform(keys, handler.OpCode, body, true).CopyTo(frame, 13);
                handler.HandleAsync(c, frame, default).GetAwaiter().GetResult();
            }
            byte[] Plain(int index, ushort op)
            {
                var frame = trace.Frames[index];
                Check(frame[0] == (op == 2610 ? 0 : 1) && BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(1)) == op,
                    "notification/ack order");
                return Cn115PacketCipher.Transform(keys, op, frame.AsSpan(16), false);
            }
            void Denied(string reason)
            {
                Check(trace.Frames.Count == 1, reason);
                var ack = Plain(0, 2474);
                Check(ack.Length == 16 && ack[0] == 0 && BinaryPrimitives.ReadUInt16LittleEndian(ack.AsSpan(1)) == 19 &&
                    ack.AsSpan(3).IndexOfAnyExcept((byte)0) < 0, reason);
            }

            Send(unseal);
            Denied("incomplete equipment");
            foreach (var (slot, item) in HolyFixture.Worn) HolyFixture.Wear(store, hero, slot, item);
            Send(unseal, new byte[16]);
            Denied("non-empty request");
            c.QuestDungeonMenu = true;
            Send(unseal);
            Denied("not in town");
            Check(store.ArmoryHolyPartSet(1, 1) == 0, "no mutation on denial");
            c.QuestDungeonMenu = false;

            trace.Sent = op => { if (op == 2610) throw new IOException("lost snapshot"); };
            try { Send(unseal); throw new InvalidOperationException("expected interrupted delivery"); }
            catch (IOException e) when (e.Message == "lost snapshot") { }
            Check(store.ArmoryHolyPartSet(1, 1) == 16203 && trace.Frames.Count == 1, "commit before send");
            trace.Sent = null;
            int usage = 0;
            inv.Armory.SendExtractionUsage = (_, _, _) =>
            {
                Check(trace.Frames.Count == 1, "usage after armory before ack");
                usage++;
                return Task.CompletedTask;
            };
            Send(unseal);
            Check(usage == 1 && trace.Frames.Count == 2, "retry after lost delivery");
            void CheckSnapshot(int expected)
            {
                using var zip = new ZLibStream(new MemoryStream(Plain(0, 2610)), CompressionMode.Decompress);
                var plain = new byte[EquipmentArmoryCn115.BodySize];
                zip.ReadExactly(plain);
                var snapshot = EquipmentArmoryCn115.Parse(plain);
                Check(BinaryPrimitives.ReadInt32LittleEndian(snapshot.Extension.AsSpan(60)) == expected &&
                    snapshot.Items.Count(i => Cn115HolyEquipmentCatalog.IsBaseItem(i.Item) && i.Quantity == 1) == 132,
                    "current selection and permanent stock");
            }
            CheckSnapshot(16203);
            var success = Plain(1, 2474);
            Check(success.Length == 16 && success[0] == 1 && success.AsSpan(1).IndexOfAnyExcept((byte)0) < 0,
                "success layout");

            trace.Sent = op => { if (op == 2610) Select(2); };
            Send(unseal);
            Check(trace.Frames.Count == 1 && usage == 1, "selection change suppresses remaining frames");
            trace.Sent = null;
            Send(unseal);
            Denied("same sequence, different character");
            Check(store.ArmoryHolyPartSet(1, 2) == 0, "other character not unlocked");
            Select(1);

            var body = HolyFixture.Body(HolyFixture.Set(16204));
            c.QuestDungeonMenu = true;
            Send(transform, body);
            Check(trace.Frames.Count == 1 && Plain(0, 2260)[0] == 0 && store.ArmoryHolyPartSet(1, 1) == 16203,
                "transform cannot leave town");
            c.QuestDungeonMenu = false;
            trace.Sent = op => { if (op == 2260) Select(2); };
            Send(transform, body);
            Check(trace.Frames.Count == 1 && Plain(0, 2260)[0] == 1 && store.ArmoryHolyPartSet(1, 1) == 16204 &&
                store.ArmoryHolyPartSet(1, 2) == 0, "transform ack first; no refresh across selections");
            Select(1);
            trace.Sent = null;
            Send(unseal);
            CheckSnapshot(16204);
            Check(Plain(1, 2474).SequenceEqual(success), "replayed unseal must not undo a later transform");
            Console.WriteLine("PASS C2474/C2260: town, identity, loss and retry, N2610, ACK order");
        }
        finally
        {
            db.ClearPool();
            temp.Delete(true);
        }
    }
}

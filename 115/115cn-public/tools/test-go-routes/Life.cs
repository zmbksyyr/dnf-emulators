using System.Buffers.Binary;
using System.Security.Cryptography;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Protocol;
using DNF115CN.Game.Protocol.Handlers;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;

public static class LifeTests
{
    public static void Run(string client, string cache)
    {
        using var live = new PvfGameContent(PvfContentSource.OpenAsync(client, cache).GetAwaiter().GetResult());
        var dir = Directory.CreateTempSubdirectory("life-retry-");
        var db = new SqliteConnectionFactory(Path.Combine(dir.FullName, "fixture.db"));
        try
        {
            new SqliteBootstrapStore(db).Migrate();
            using (var connection = db.Open())
            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText = """
                    INSERT INTO account(account_name,salt_hex,hash_hex,iterations,created_at) VALUES('fixture','','',1,'');
                    INSERT INTO character(account_id,slot,name,name_bytes,job,growth,created_at,level,tutorial_completed,town_id)
                        VALUES(1,0,'test',X'74657374',0,0,'',115,1,135);
                    """;
                cmd.ExecuteNonQuery();
            }
            var characters = new SqliteCharacterStore(db);
            var store = new SqliteInventoryStore(db);
            var wallet = new byte[212];
            wallet[0] = wallet[2] = 1;
            wallet[6] = 3;
            Check(store.Grant(1, 1, "test:coins", 1, new(0, 1), wallet, [], []), "fixture coins");
            uint Coins() => BinaryPrimitives.ReadUInt32LittleEndian(store.List(1, 1).Single(i => i.Item == 1).State.AsSpan(6));
            var options = new Cn115BootstrapOptions
            {
                SupportedTownMaximumLevel = 115, SceneUserStateHex = Zeros(16), TutorialReturnHex = Zeros(16),
                TutorialAreaHex = Zeros(32), TutorialAreaUsersHex = Zeros(24), CashBalanceTemplateHex = "01" + Zeros(23)
            };
            var log = new QuietLog();
            var cash = new SqliteCashShopStore(db);
            var shop = new Cn115CashShopCatalog(live.Shop);
            var inventory = new Cn115Inventory(store, live.Items, options, stackables: live.Items);
            var balances = new Cn115CashBalanceHandler(cash, options);
            var clock = new Clock();
            var prefix = new byte[32];
            prefix[31] = 1;
            var map = StartMapCn115.Build(new(prefix, 500, [], 0, new byte[5]), false);
            var room = new QuestAdventureRoom(Convert.ToHexString(map), false, [], Zeros(16)) { CanRebirth = true };
            var request = new byte[32];
            BinaryPrimitives.WriteUInt32LittleEndian(request, 500);
            request[9] = request[10] = 255;
            var profile = new QuestAdventureProfile(500, 0, Zeros(56), Convert.ToHexString(request), Zeros(64),
                options.LoadingAckHex, Zeros(16), Zeros(16), Zeros(40), Zeros(373), [room], 0);
            var adventure = new Cn115QuestAdventure(characters, new Cn115Progression(characters, options),
                new PvfQuestRewards(live.Items), options, log, "", liveCatalog: new([profile], [], [])) { Clock = clock };
            var session = new LogicalSession("life");
            session.Authenticate(1, "fixture", Guid.NewGuid().ToString("N"));
            void Select() => Check(session.TryAdvance(SessionState.RosterReady) && session.SelectCharacter(1), "select fixture");
            Select();
            var sink = new Sink();
            var keys = RandomNumberGenerator.GetBytes(334);
            var c = new GameConnectionState(1, 0, sink, session) { Cn115KeyMaterial = keys, QuestTownId = 135, QuestTownArea = 1 };
            void Send(ushort op, byte[] body, ushort sequence = 0)
            {
                sink.Frames.Clear();
                var frame = new byte[13 + body.Length];
                frame[0] = 1;
                BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(1), op);
                BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(3), (uint)frame.Length);
                BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(11), sequence);
                if (body.Length > 0) Cn115PacketCipher.Transform(keys, op, body, true).CopyTo(frame, 13);
                if (op == 40 || op == 41)
                    new Cn115CharacterLifeHandler(op, characters, inventory, cash, shop, balances, new(db), log)
                        .HandleAsync(c, frame, default).GetAwaiter().GetResult();
                else
                    Check(adventure.HandleAsync(c, op, frame, default).GetAwaiter().GetResult(), "unhandled C" + op);
            }
            QuestAdventureState Enter()
            {
                c.QuestDungeonMenu = true;
                Send(16, request);
                Send(37, new byte[16]);
                Check(c.QuestAdventure is { Loaded: true, Clear: false }, "C16/C37 ordinary entry");
                return c.QuestAdventure!;
            }
            bool Ack(bool success) => sink.Codes(41) && sink.Frames[0][0] == 1 &&
                Cn115PacketCipher.Transform(keys, 41, sink.Frames[0].AsSpan(16), false)
                    .SequenceEqual(success ? CharacterLifeCn115.Success(1) : CharacterLifeCn115.Failure());
            void Revive(ushort seq, byte who = 1) => Send(41, [who, 0, 0, 0, 0, 0, 0, 0], seq);

            var run = Enter();
            Send(40, new byte[16], 1);
            Revive(2);
            Check(run.Life is { Dead: false } && Coins() == 2, "first revive");
            Revive(2);
            Check(Ack(true) && Coins() == 2 && cash.Balance(1) == 0, "exact retry: S41 only, no healing or debit");
            Revive(3);
            Check(Ack(false), "unrelated sequence");
            Revive(2, 2);
            Check(Ack(false), "different actor");
            run.OrdinaryPartyR175 = new();
            Revive(2);
            Check(Ack(false), "party not eligible");
            run.OrdinaryPartyR175 = null;
            run.RoomGeneration++;
            Revive(2);
            Check(Ack(false), "different room visit");
            Send(40, new byte[16], 4);
            Revive(2);
            Check(Ack(false) && run.Life is { Dead: true } && Coins() == 2, "prior request cannot revive next death");
            Revive(5);
            Revive(5);
            Check(Ack(true) && Coins() == 1, "second revive charged once");
            Select();
            Revive(5);
            Check(Ack(false), "same character, new selection");

            void Exit()
            {
                Send(42, []);
                Check(c.QuestAdventure == null && sink.Codes(36, 42, 23, 24, 3), "initial exit");
            }
            Exit();
            Send(42, []);
            Check(sink.Codes(42, 23, 24, 3), "one refresh");
            Send(42, []);
            Check(sink.Codes(42), "refresh consumed");
            Enter(); Exit();
            c.QuestTownArea++;
            Send(42, []);
            Check(sink.Codes(42), "different area");
            c.QuestTownArea--;
            Send(42, []);
            Check(sink.Codes(42), "returning to original area cannot reuse retry");
            Enter(); Exit();
            c.QuestTownId++;
            Send(42, []);
            Check(sink.Codes(42), "different town");
            Enter(); Exit();
            clock.Utc = clock.Utc.AddSeconds(30);
            Send(42, []);
            Check(sink.Codes(42), "expiry boundary");
            Enter(); Exit();
            Select();
            Send(42, []);
            Check(sink.Codes(42), "selection changed");
            Enter(); Exit();
            Enter();
            Check(c.RecentDungeonAbandon == null, "new dungeon clears replay");
            Console.WriteLine("PASS ordinary C41/C42 retries");
        }
        finally
        {
            db.ClearPool();
            dir.Delete(true);
        }
    }

    private static string Zeros(int bytes) => new('0', bytes * 2);
    private static void Check(bool ok, string scenario)
    {
        if (!ok) throw new InvalidOperationException("C41/C42: " + scenario);
    }
    private sealed class Clock : TimeProvider
    {
        internal DateTimeOffset Utc = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Utc;
    }
    private sealed class Sink : IPacketSink
    {
        internal readonly List<byte[]> Frames = [];
        public Task SendAsync(ReadOnlyMemory<byte> frame, string description, CancellationToken ct)
        {
            Frames.Add(frame.ToArray());
            return Task.CompletedTask;
        }
        internal bool Codes(params ushort[] expected) =>
            Frames.Select(f => BinaryPrimitives.ReadUInt16LittleEndian(f.AsSpan(1))).SequenceEqual(expected);
    }
    private sealed class QuietLog : IProtocolLog
    {
        public void Write(ProtocolLogLevel level, string tag, string message, long? id = null) { }
        public void Dump(long id, string direction, string protocol, string description, ReadOnlySpan<byte> data) { }
    }
}

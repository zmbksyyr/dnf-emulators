using System.Buffers.Binary;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Protocol;
using DNF115CN.Game.Protocol.Handlers;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

internal sealed class RouteFixture : IPacketSink, IDisposable
{
    readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("route-check-");
    internal readonly SqliteConnectionFactory Db;
    internal readonly LogicalSession Session = new("route-check");
    internal readonly GameConnectionState Connection;
    internal readonly List<byte[]> Frames = [];

    internal RouteFixture()
    {
        Db = new(Path.Combine(dir.FullName, "fixture.db"));
        new SqliteBootstrapStore(Db).Migrate();
        Execute("""
            INSERT INTO account(account_name,salt_hex,hash_hex,iterations,created_at) VALUES('fixture','','',1,'');
            INSERT INTO character(account_id,slot,name,name_bytes,job,growth,created_at,level,tutorial_completed,town_id)
                VALUES(1,0,'alpha',X'616C706861',0,0,'',10,1,135),(1,1,'beta',X'62657461',0,0,'',10,1,135);
            """);
        Session.Authenticate(1, "fixture", "");
        Select(1);
        Connection = new(1, 0, this, Session) { Cn115KeyMaterial = new byte[334], QuestTownId = 135 };
    }

    internal void Select(int id) =>
        Check(Session.TryAdvance(SessionState.RosterReady) && Session.SelectCharacter(id), "fixture selection");

    internal void Execute(string sql)
    {
        using var db = Db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    internal Task Send(IGameMessageHandler handler, ushort seq, byte[] body)
    {
        Frames.Clear();
        byte[] frame = new byte[13 + body.Length];
        frame[0] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(1), handler.OpCode);
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(11), seq);
        if (body.Length != 0)
            Cn115PacketCipher.Transform(Connection.Cn115KeyMaterial!, handler.OpCode, body, true).CopyTo(frame, 13);
        return handler.HandleAsync(Connection, frame, default);
    }

    public Task SendAsync(ReadOnlyMemory<byte> frame, string description, CancellationToken ct)
    {
        Frames.Add(frame.ToArray());
        return Task.CompletedTask;
    }

    internal static void Check(bool ok, string test)
    {
        if (!ok) throw new InvalidOperationException(test);
    }

    public void Dispose()
    {
        Db.ClearPool();
        SqliteConnection.ClearAllPools();
        dir.Delete(true);
    }
}

internal static class PreferenceTests
{
    internal static async Task Run()
    {
        using var f = new RouteFixture();
        var store = new Cn110PreferenceStore(f.Db);
        var handler = new Cn110SkillGuides(store, NullProtocolLog.Instance);
        Task Add(ushort seq, byte skill) => f.Send(handler, seq, [1, 0, skill, 0, 1, 0, 0, 0]);
        await Add(31, 9);
        await Add(31, 9);
        await Add(31, 12);
        RouteFixture.Check(store.ReadGuides(1, 1) is [{ Key: 9, Value: 1 }], "C1532 replay and conflicting body");
        f.Select(2);
        await Add(31, 12);
        RouteFixture.Check(store.ReadGuides(1, 2) is [{ Key: 12, Value: 1 }], "new selection reuses sequence");
        f.Select(1);
        await Add(31, 9);
        var saved = store.ReadGuides(1, 1);
        RouteFixture.Check(saved is [{ Key: 9, Value: 2 }], "reselection of same character");

        static byte[] Options(int width, params byte[] ids)
        {
            var b = new byte[width * ids.Length];
            for (int i = 0; i < ids.Length; i++) { b[i * width] = ids[i]; b[i * width + 2] = 1; }
            return b;
        }
        var page = new SkillPageRecord([], Options(7, 1, 2, 3), Options(8, 1, 2, 3, 4, 9), 0);
        var full = Cn110SkillGuides.ForDisplay(saved, [page]);
        RouteFixture.Check(full.Select(x => (int)x.Key).SequenceEqual([1, 2, 3, 4, 9]) &&
            full.All(x => x.Value == 5), "N1485 combines selected skills only");
        RouteFixture.Check(Cn110SkillGuides.ForDisplay(saved, [page with { Points = 1 }]).SequenceEqual(saved) &&
            Cn110SkillGuides.ForDisplay(saved, [page with { Enhancement = Options(7, 1, 1, 3) }]).SequenceEqual(saved),
            "unspent points or duplicate choices retain native counters");
        var almostFull = Enumerable.Range(100, 254).Select(i => KeyValuePair.Create((ushort)i, (byte)1)).ToArray();
        RouteFixture.Check(Cn110SkillGuides.ForDisplay(almostFull, [page]).SequenceEqual(almostFull), "N1485 count limit");
        await handler.RestoreAsync(f.Connection, new SqliteCharacterStore(f.Db).Find(1, 1)!, default, [page]);
        var reply = f.Frames.Single();
        RouteFixture.Check(BinaryPrimitives.ReadUInt16LittleEndian(reply.AsSpan(1)) == 1485 &&
            Cn115PacketCipher.Transform(f.Connection.Cn115KeyMaterial!, 1485, reply.AsSpan(16), false)
                .SequenceEqual(Cn110PreferenceWire.RestoreGuides(full)), "actual N1485 projection");
        RouteFixture.Check(store.ReadGuides(1, 1) is [{ Key: 9, Value: 2 }], "no synthetic C1532 history");
        Console.WriteLine("PASS C1532 and N1485");
    }
}

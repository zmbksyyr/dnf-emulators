#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115DungeonLife(SqliteConnectionFactory database)
{
    public static bool IsHome(uint town) => town is 136 or 150;
    public static CharacterRecord LoginTown(CharacterRecord player) => IsHome(player.TownId)
        ? player with { TownId = 38, AreaId = 1, X = 544, Y = 311, TownState = 5 } : player;

    // CN order is tile, background, weather. All these choices are free on this server.
    public static byte[] Unlocks() =>
        [10, 1,2,3,4,5,6,7,8,9,10, 16, 1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16, 8, 1,2,4,5,6,7,9,10];

    public sealed record State(int Background, int Weather, int Tile, int Step, int Sub, byte[] Greetings);
    private static bool ValidTheme(int background, int weather, int tile) =>
        background is >= 1 and <= 16 && weather is (1 or 2 or 4 or 5 or 6 or 7 or 9 or 10) && tile is >= 1 and <= 10;

    public State? ReadOrEdit(long account, long id, ushort op = 0, byte[]? data = null)
    {
        using var db = database.Open();
        using var tx = db.BeginTransaction(deferred: op == 0);
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.Parameters.AddWithValue("$a", account);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.CommandText = """
            SELECT t.background,t.weather,t.tile,p.step,p.sub FROM character c
            LEFT JOIN dnl_theme_state t USING(character_id) LEFT JOIN character_dnl_progress p USING(character_id)
            WHERE c.account_id=$a AND c.character_id=$id
            """;
        int bg = 1, weather = 1, tile = 1, step = 0, sub = 0;
        using (var row = cmd.ExecuteReader())
        {
            if (!row.Read()) return null;
            if (!row.IsDBNull(0) && ValidTheme(row.GetInt32(0), row.GetInt32(1), row.GetInt32(2)))
                (bg, weather, tile) = (row.GetInt32(0), row.GetInt32(1), row.GetInt32(2));
            if (!row.IsDBNull(3)) (step, sub) = (row.GetInt32(3), row.GetInt32(4));
        }
        int Field(int offset) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset));
        int Select(int offset, int old) => Field(offset) == 65535 ? old : Field(offset);
        switch (op)
        {
            case 0: break;
            case 1922 when data is { Length: 32 or 48 } && Field(0) == 2 && data[4] == 1:
                (bg, weather, tile) = (Select(5, bg), Select(9, weather), Select(13, tile));
                if (!ValidTheme(bg, weather, tile)) return null;
                cmd.Parameters.AddWithValue("$bg", bg);
                cmd.Parameters.AddWithValue("$weather", weather);
                cmd.Parameters.AddWithValue("$tile", tile);
                cmd.CommandText = """
                    INSERT INTO dnl_theme_state(character_id,background,weather,tile,updated_at)
                    VALUES($id,$bg,$weather,$tile,datetime('now'))
                    ON CONFLICT(character_id) DO UPDATE SET background=excluded.background,weather=excluded.weather,
                        tile=excluded.tile,updated_at=excluded.updated_at
                    """;
                cmd.ExecuteNonQuery();
                break;
            case 1928 when data is { Length: 8 }:
                int next = Field(0), part = Field(4);
                if (next is < 0 or > 65535 || part is < 0 or > 65535) return null;
                if (next < step || (next == step && part <= sub)) break;
                (step, sub) = (next, part);
                cmd.Parameters.AddWithValue("$step", step);
                cmd.Parameters.AddWithValue("$sub", sub);
                cmd.CommandText = """
                    INSERT INTO character_dnl_progress(character_id,step,sub) VALUES($id,$step,$sub)
                    ON CONFLICT(character_id) DO UPDATE SET step=excluded.step,sub=excluded.sub
                    """;
                cmd.ExecuteNonQuery();
                break;
            case 1908 when data is { Length: 8 or 16 } && data.AsSpan(8).IndexOfAnyExcept((byte)0) < 0:
                if (Field(0) <= 0 || Field(4) is < 1 or > 255) return null;
                cmd.Parameters.AddWithValue("$npc", Field(0));
                cmd.Parameters.AddWithValue("$progress", Field(4));
                cmd.CommandText = """
                    INSERT INTO character_dnl_greeting(character_id,npc,progress)
                    SELECT $id,$npc,$progress WHERE
                    (SELECT COUNT(*) FROM character_dnl_greeting WHERE character_id=$id)<200
                    OR EXISTS(SELECT 1 FROM character_dnl_greeting WHERE character_id=$id AND npc=$npc)
                    ON CONFLICT(character_id,npc) DO UPDATE SET progress=MAX(progress,excluded.progress)
                    """;
                if (cmd.ExecuteNonQuery() != 1) return null;
                break;
            default: return null;
        }
        cmd.CommandText = "SELECT npc,progress FROM character_dnl_greeting WHERE character_id=$id ORDER BY npc LIMIT 200";
        List<byte> greetings = [0];
        using (var rows = cmd.ExecuteReader())
            while (rows.Read())
            {
                var npc = new byte[24];
                BinaryPrimitives.WriteInt32LittleEndian(npc, rows.GetInt32(0));
                npc[23] = rows.GetByte(1);
                greetings.AddRange(npc);
                greetings[0]++;
            }
        tx.Commit();
        return new(bg, weather, tile, step, sub, greetings.ToArray());
    }

    // Only the initial buildings are projected. No inventory, timers or NPC data from another save.
    public static byte[] OwnTown(State state)
    {
        using var buffer = new MemoryStream();
        using var w = new BinaryWriter(buffer);
        w.Write(0L);
        w.Write(state.Background);
        w.Write(state.Weather);
        w.Write(state.Tile);
        (int Type, int X, int Y, int Level)[] buildings =
        [
            (6,10,0,1), (1,25,1,4), (2,16,6,4), (5,9,2,20), (21,22,8,4),
            (20,24,8,4), (4,29,0,4), (3,17,2,4), (8,22,0,1), (7,18,0,1)
        ];
        w.Write(buildings.Length);
        foreach (var row in buildings)
        {
            w.Write(row.Type);
            w.Write(row.X);
            w.Write(row.Y);
            w.Write(row.Level);
            w.Write(0L);
            w.Write((byte)0);
        }
        w.Write(new byte[32]); // Empty decoration and gathering lists, reserved fields.
        return buffer.ToArray();
    }

    public sealed class Request(ushort op, Cn115DungeonLife service) : IGameMessageHandler
    {
        public byte Category => 1;
        public ushort OpCode => op;
        public Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct) =>
            service.SyncAsync(c, ct, op, frame);
    }

    public async Task SyncAsync(GameConnectionState c, CancellationToken ct, ushort op = 0, ReadOnlyMemory<byte> frame = default)
    {
        var owner = c.Session.ReadIdentity();
        var town = c.QuestTownId;
        bool Current() => c.Session.Owns(owner) && c.QuestTownId == town && c.QuestAdventure == null && !c.QuestDungeonMenu;
        if (town is not (136 or 150) || c.Session.State != SessionState.CharacterSelected || !Current() ||
            owner.Account is not long account || owner.Character is not long id || c.Cn115KeyMaterial is not { Length: 334 }) return;
        if (op != 0 && frame.Length != (op switch { 1908 => 29, 1922 => 61, _ => 21 }) &&
            !(op == 1922 && frame.Length == 45)) return;
        byte[]? data = op == 0 ? null : Cn115TitleBookWire.OpenBody(c, op, frame.Span);
        var state = ReadOrEdit(account, id, op, data);
        if (state == null) return;
        Task Send(ushort code, byte[] body, byte category = 0) =>
            Current() ? Cn115ExplorerClub.SendAsync(c, category, code, body, ct) : Task.CompletedTask;
        if (op == 1922) await Send(op, [1, .. data!], 1);
        if (op == 1908) await Send(op, [1], 1);
        if (op == 0) await Send(2088, [88, 0, 0, 0]);
        if (op is 0 or 1922) await Send(2081, OwnTown(state));
        if (op == 0)
        {
            await Send(2082, new byte[16]);
            foreach (byte bag in new byte[] { 4, 2, 1, 3 })
            {
                byte[] empty = new byte[16];
                empty[0] = 1;
                empty[4] = bag;
                await Send(2086, empty);
            }
            await Send(2077, [1,0,0,0,0,0,0,0]);
            await Send(2079, Unlocks());
        }
        if (op is 0 or 1908)
        {
            await Send(2074, state.Greetings);
            await Send(2075, state.Greetings);
        }
        if (op is 0 or 1928)
        {
            byte[] tutorial = new byte[8];
            tutorial[0] = 20;
            BinaryPrimitives.WriteInt32LittleEndian(tutorial.AsSpan(4), state.Step);
            await Send(2085, tutorial);
        }
    }
}

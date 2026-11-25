using System.Net;
using System.Net.Sockets;

namespace FreshRoot;

// Game port sessions: M1 login/roster, M2 town burst, M3 dungeon, M4 party.
// Opcode numbers are the S4 numbers (M1-OPCODE-RECONCILE.md). Session
// sequence increments per S2C frame except compressed frames (seq 0, no increment).
public sealed class PartyHub
{
    private readonly object _gate = new();
    private readonly Dictionary<uint, List<(string Account, uint CharId)>> _parties = new();
    private uint _nextId = 1;
    private readonly Dictionary<uint, int> _lootNext = new();

    public (uint PartyId, List<(string, uint)> Members) Join(uint partyId, string account, uint charId)
    {
        lock (_gate)
        {
            if (partyId == 0 || !_parties.ContainsKey(partyId))
            {
                partyId = _nextId++;
                _parties[partyId] = new List<(string, uint)>();
                _lootNext[partyId] = 0;
            }
            var members = _parties[partyId];
            if (!members.Any(m => m.Item1 == account)) members.Add((account, charId));
            return (partyId, members.ToList());
        }
    }

    public List<(string, uint)> Leave(uint partyId, string account)
    {
        lock (_gate)
        {
            if (!_parties.TryGetValue(partyId, out var members)) return new List<(string, uint)>();
            members.RemoveAll(m => m.Item1 == account);
            var left = members.ToList();
            if (left.Count == 0) { _parties.Remove(partyId); _lootNext.Remove(partyId); }
            return left;
        }
    }

    public List<(string, uint)> Members(uint partyId)
    {
        lock (_gate)
        {
            return _parties.TryGetValue(partyId, out var m) ? m.ToList() : new List<(string, uint)>();
        }
    }

    public int NextLootIndex(uint partyId)
    {
        lock (_gate)
        {
            if (!_lootNext.TryGetValue(partyId, out var i)) return 0;
            var members = _parties.TryGetValue(partyId, out var m) ? m.Count : 1;
            _lootNext[partyId] = (i + 1) % Math.Max(1, members);
            return i % Math.Max(1, members);
        }
    }
}

public sealed class GameSession
{
    public string? Account;
    public string? AdventureGroup; // 冒险团 name, set via op684
    public int Peer; // connection counter, used as the LOGIN reply peer identity
    public bool Authed;
    public List<CharRow> Roster = new();
    public CharRow? Selected;
    public string Phase = "CharacterList";
    public uint Town = 38, Area;
    public int X = 1677, Y = 222;
    public byte Dir = 5; // facing direction (S100 C2S op36 / S2C op23-op24)
    public uint DungeonId, MapId;
    public int Kills;
    public int Room; // current tutorial-dungeon room index (0-based); op45 advances it
    public int Op43Count; // op43 replies sent in this dungeon run (op14[9] = 17 * count)
    public HashSet<uint> RoomKills = new(); // distinct actors killed in the current room
    public bool Op31Sent; // S2C op31 (dungeon-clear) already sent this dungeon run
    public uint PartyId;
    public List<uint> AcceptedQuests = new() { 3145, 9758 };
    public ushort Seq;
}

public sealed class GameServer
{
    private readonly AppConfig _cfg;
    private readonly CharStore _store;
    private readonly FileLog _log;
    private readonly PartyHub _parties = new();
    private int _peerCounter;

    public GameServer(AppConfig cfg, CharStore store, FileLog log)
    {
        _cfg = cfg; _store = store; _log = log;
    }

    public async Task RunAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(ct); }
            catch (OperationCanceledException) { break; }
            _ = HandleAsync(client, ct);
        }
    }

    private async Task HandleAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            var stream = client.GetStream();
            var remote = client.Client.RemoteEndPoint?.ToString() ?? "?";
            var session = new GameSession();
            try
            {
                int peer = Interlocked.Increment(ref _peerCounter);
                session.Peer = peer;
                // The server sends S2C op1 (54B) FIRST, immediately on TCP
                // connect, before reading anything. The S100 log proves it:
                // the first game packet is S2C op1 (request=0, seq=0,
                // phase=CharacterList) and there is NO C2S LOGIN (op1) in
                // the log at all. The earlier "no hello on connect" note
                // was wrong and caused a deadlock: the client waits for
                // op1 (its log shows "FD_WRITE ... no data to write") while
                // the server waited for a client frame, so the client closed
                // with nothing sent ("Unable to read beyond the end of the
                // stream"). Send op1 here with the same 54B LoginBody.
                // The client never sends a Mid in a game packet, so the
                // session defaults to the single "local" account (the S100
                // server's own default; its local-session.json says
                // accountId "local") and is authed from connect.
                session.Account = "local";
                session.Authed = true;
                _store.EnsureAccount("local");
                await SendAsync(stream, session, 1, 1, Packets.LoginBody(peer, _cfg.PublicAddress, 20181), "login54-connect");
                while (!ct.IsCancellationRequested)
                {
                    var frame = await Wire.ReadClientFrameAsync(stream, ct);
                    var (cls, op, seq, body) = Wire.DecodeClient(frame);
                    _log.LogOp("C2S", "game", op, body.Length, $"from={remote} account={session.Account ?? "-"}");
                    await DispatchAsync(stream, session, remote, op, body);
                }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or InvalidDataException)
            {
                _log.Write($"game session closed {remote} account={session.Account ?? "-"} {ex.Message}");
            }
            catch (Exception ex)
            {
                // DIAG: a handler bug (e.g. op35's 8B read of a 7B body)
                // used to escape uncaught and kill the session with NO log
                // line, so the client just saw 网络连接中断(-1). Log it.
                _log.Write($"DIAG game session handler error {remote} account={session.Account ?? "-"} {ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    private async Task SendAsync(Stream stream, GameSession s, byte cls, ushort op, byte[] body, string what, bool compressed = false)
    {
        ushort seq = compressed ? (ushort)0 : s.Seq++;
        var frame = Wire.EncodeServer(cls, op, seq, body, compressed);
        _log.LogOp("S2C", "game", op, body.Length, what + (compressed ? " compressed seq=0" : $" seq={seq}"));
        await stream.WriteAsync(frame);
    }

    // Marks the selected character as tutorial-complete (persisted in the
    // character's state_json) and refreshes the session's copy so a later
    // op4 in this same session already sees the flag. Idempotent.
    private void MarkTutorialFinished(GameSession s)
    {
        if (s.Selected is null || s.Account is null) return;
        if (CharStore.IsTutorialFinished(s.Selected)) return;
        var updated = _store.SetTutorialFinished(s.Account, s.Selected.Id);
        if (updated is null) { _log.Write($"DIAG tutorial-finished FAILED char={s.Selected.Id} name={s.Selected.Name}"); return; }
        s.Selected = updated;
        var idx = s.Roster.FindIndex(c => c.Id == updated.Id);
        if (idx >= 0) s.Roster[idx] = updated;
        _log.Write($"DIAG tutorial-finished char={updated.Id} name={updated.Name} account={s.Account}");
    }

    private async Task SendRosterAsync(Stream stream, GameSession s)
    {
        s.Roster = _store.ListCharacters(s.Account!);
        await SendAsync(stream, s, 0, 2, Packets.Roster(s.Roster), "roster");
        // Roster burst, byte-for-byte the S100 log (request=5, empty roster):
        // the server sends these right after op2 in reply to C2S op8, and
        // again after every roster resend. FreshRoot sent only op2, so the
        // client never got the data it uses to decide the adventure-group
        // prompt when the user clicks Start Game. op108 is zlib-compressed
        // on the wire (27B; plaintext 63B). op1363 is the empty 5B form
        // (u32 0 + 01) only when no adventure-group name is set; once the
        // account has a name it is the named form (see below). op1331
        // (7561B, log request=33) is still not sent (known gap, P2).
        await SendAsync(stream, s, 0, 108, Convert.FromHexString("789C6361286064644002C1CC28DCCD9C28DC2DA85C06004EAC0249"), "roster-burst108", compressed: true);
        await SendAsync(stream, s, 0, 1588, Convert.FromHexString("0000FFFFFFFF000000"), "roster-burst1588");
        await SendAsync(stream, s, 0, 1631, Convert.FromHexString("FFFFFFFF0200000000000000"), "roster-burst1631");
        // op1363 REPRESENT_ACCOUNT_NAME: the client pops the adventure-group
        // naming dialog when the name here is empty. Once the account has a
        // name (set via op684, stored in the session + CharStore), send the
        // named form `[u32 len][GBK name][01]` (11B for "123456", S100 log
        // request=33); only send the empty 5B form when no name is set.
        // Sending the empty form after a name was set made the dialog pop
        // again right after character creation (user report 2026-11-25).
        var advName = s.AdventureGroup;
        if (string.IsNullOrEmpty(advName) && s.Account != null)
            advName = _store.GetAdventureGroup(s.Account);
        if (!string.IsNullOrEmpty(advName))
        {
            var nb = System.Text.Encoding.GetEncoding(54936).GetBytes(advName);
            var b1363 = new List<byte>();
            Wire.PutU32(b1363, (uint)nb.Length);
            b1363.AddRange(nb);
            b1363.Add(1);
            await SendAsync(stream, s, 0, 1363, b1363.ToArray(), "roster-burst1363-named");
        }
        else
        {
            await SendAsync(stream, s, 0, 1363, Convert.FromHexString("0000000001"), "roster-burst1363");
        }
        await SendAsync(stream, s, 0, 1767, Convert.FromHexString("00000000"), "roster-burst1767");
    }

    // Select burst, byte-for-byte the S100 log request=35 (triggered by C2S
    // op4 SELECT_CHARACTER, S2C seq 25-54). This is the "tutorial preview"
    // burst the server sends after the 246B op4 ACK. Do NOT send a roster
    // resend here (the log has none). op342 is compressed (seq=0); op897
    // and op15 are class 1, the rest class 0. op124 carries the selected
    // character id (U32); the rest are exact log bytes.
    // op2-637 [145..146] is the selected character's Id (U16LE).
    // Evidence (S100 live capture 2026-11-25 12:32-12:35, user-run):
    // server.log CHARACTER_SELECT character=7 name=test; op4 ACK
    // character-selected id=7; town op2-637 (request=154) has [145]=07;
    // full 637B diff template-vs-S100-town is exactly that 1 byte.
    // S100's town op24 carries the same Id at [7..8]; FreshRoot's op24
    // already uses the live Id (AreaUsersSelf), so op2 must match it or
    // the client cannot match the two and does not render the player.
    // Select and town share the TownUserInfo637 template, but S100 sends
    // different [15] (phase) and [157] (level) per site: select is [15]=1
    // (preview) + live level, town is [15]=2 + live level. The template
    // bakes in [15]=2 / [157]=2 (town, Lv.2 at capture), so a fresh Lv.1
    // character got "town phase, Lv.2" at select and the client never
    // treated the tutorial as a dungeon (no op45 room transition).
    // Evidence: S100 log 637s are [15]=1/[157]=1 at select+dungeon and
    // [15]=2/[157]=2 in town; FreshRoot's select 637 was [15]=2/[157]=2.
    // REVERTED 2026-11-25 15:05 (user: 修复导致进不去房间 2) -- send the
    // S100 template as-is (all Id fields = 1). The Id/phase/level writes
    // (12:43 op2 patch, 13:13 ACK+op2, 13:23 dungeon 637, 13:44 dungeon
    // 549, 14:25 select phase/level) are all reverted; the p6680 run with
    // template values is the proven working configuration for room 2.
    private byte[] UserInfo637For(GameSession s, byte phase)
    {
        var b = S100LogBytes.TownUserInfo637.ToArray();
        var id = (ushort)(s.Selected?.Id ?? 0);
        b[145] = (byte)(id & 0xFF);
        b[146] = (byte)(id >> 8);
        var level = (byte)(s.Selected?.Level ?? 1);
        b[15] = level;
        b[157] = level;
        _log.Write($"DIAG userinfo637 id={id} level={level} phase={phase} name={s.Selected?.Name}");
        return b;
    }

    // Dungeon-entry op2-637 (S100LogBytes.DungeonOp2_637, sent by case 16)
    // has the SAME layout: [145..146] is the character Id (U16LE), name at
    // [151..], [15]=1 / [157]=1 (dungeon phase / Lv.1 at first entry).
    // Evidence (FreshRoot live run 2026-11-25 13:15, client.log): the
    // dungeon 637 still said Id=1 while myServerId=2, so the client read
    // only "-user : test Lv1" with NO MyCharacterCache(Reset) and NO
    // "equip : 12 - 训练用巨剑" line -> naked model + black skills in the
    // dungeon, while town (patched Id=2) rendered correctly. op19 is
    // byte-identical in dungeon and town, so the skills are not the cause.
    // [157] (level) and the 549/204 serverId errors are NOT touched here:
    // the 549 error also fires in town where the model is fine (harmless).
    // REVERTED 2026-11-25 15:05 -- send the S100 template as-is ([145]=1).
    private byte[] DungeonUserInfo637For(GameSession s)
    {
        var b = S100LogBytes.DungeonOp2_637.ToArray();
        var id = (ushort)(s.Selected?.Id ?? 0);
        b[145] = (byte)(id & 0xFF);
        b[146] = (byte)(id >> 8);
        var level = (byte)(s.Selected?.Level ?? 1);
        b[15] = level;
        b[157] = level;
        _log.Write($"DIAG dungeon-userinfo637 id={id} level={level} name={s.Selected?.Name}");
        return b;
    }

    // Dungeon-entry op2-549 (S100LogBytes.DungeonOp2_549, sent by case 16)
    // is Mode1: [26..27] is the character Id (U16LE), [28..35] U64 exp,
    // [36..39] U32 Stats length (92). Evidence: Serve100 decompile
    // CharacterPackets.Mode1 writes U16(c.Id) right before U64(exp), with
    // HonorPackets (U32+U64 = 12B) + Z(7) ahead of it; the template's
    // [28..35] is exactly the exp (0 at dungeon entry, 1000 in town) and
    // [36..39] is 92 = Stats()'s byte count. The client FATALs
    // "serverId(1)" on receipt when the Id does not match myServerId, so
    // createCharacter never runs and the dungeon model never appears.
    // The town 549 is NOT touched here (its Error is harmless, town works).
    // REVERTED 2026-11-25 15:05 -- send the S100 template as-is ([26]=1).
    private byte[] DungeonUserInfo549For(GameSession s)
    {
        var b = S100LogBytes.DungeonOp2_549.ToArray();
        var id = (ushort)(s.Selected?.Id ?? 0);
        b[26] = (byte)(id & 0xFF);
        b[27] = (byte)(id >> 8);
        _log.Write($"DIAG dungeon-userinfo549 id={id} name={s.Selected?.Name}");
        return b;
    }

    // Town op2-549 (S100LogBytes.TownUserInfo549, sent by TownBurstAsync)
    // is Mode1: [26..27] is the character Id (U16LE). S100 town 549
    // [26..27]=01 00 (Id=1); FreshRoot's town 549 was never patched
    // (left at template 1 while op24 carried the real Id). Write the
    // real Id here so town 549 matches op24/ACK/op2-637.
    private byte[] TownUserInfo549For(GameSession s)
    {
        var b = S100LogBytes.TownUserInfo549.ToArray();
        var id = (ushort)(s.Selected?.Id ?? 0);
        b[26] = (byte)(id & 0xFF);
        b[27] = (byte)(id >> 8);
        _log.Write($"DIAG town-userinfo549 id={id} name={s.Selected?.Name}");
        return b;
    }

    private async Task SelectBurstAsync(Stream stream, GameSession s)
    {
        await SendAsync(stream, s, 0, 376, S100LogBytes.Select376.ToArray(), "select-376");
        await SendAsync(stream, s, 0, 440, S100LogBytes.Select440.ToArray(), "select-440");
        await SendAsync(stream, s, 0, 402, S100LogBytes.Select402.ToArray(), "select-402");
        await SendAsync(stream, s, 0, 426, S100LogBytes.Select426.ToArray(), "select-426");
        await SendAsync(stream, s, 0, 397, S100LogBytes.Select397.ToArray(), "select-397");
        await SendAsync(stream, s, 0, 1372, S100LogBytes.Select1372.ToArray(), "select-1372");
        await SendAsync(stream, s, 0, 715, new byte[] { 0 }, "select-715");
        await SendAsync(stream, s, 0, 2086, new byte[4], "select-2086");
        await SendAsync(stream, s, 1, 897, S100LogBytes.Select897.ToArray(), "select-897");
        await SendAsync(stream, s, 0, 1370, S100LogBytes.Select1370.ToArray(), "select-1370");
        await SendAsync(stream, s, 0, 99, new byte[] { 0, 0 }, "select-mailbox99");
        await SendAsync(stream, s, 1, 15, new byte[] { 1, 1, 0 }, "select-op15ack");
        await SendAsync(stream, s, 0, 36, S100LogBytes.Fatigue10.ToArray(), "select-fatigue36");
        await SendAsync(stream, s, 0, 344, S100LogBytes.Select344_0.ToArray(), "select-344-0");
        await SendAsync(stream, s, 0, 344, S100LogBytes.Select344_1.ToArray(), "select-344-1");
        await SendAsync(stream, s, 0, 344, S100LogBytes.Select344_2.ToArray(), "select-344-2");
        await SendAsync(stream, s, 0, 344, S100LogBytes.Select344_3.ToArray(), "select-344-3");
        await SendAsync(stream, s, 0, 344, S100LogBytes.Select344_4.ToArray(), "select-344-4");
        await SendAsync(stream, s, 0, 1585, S100LogBytes.Select1585.ToArray(), "select-1585");
        await SendAsync(stream, s, 0, 362, S100LogBytes.Select362.ToArray(), "select-362");
        await SendAsync(stream, s, 0, 1, S100LogBytes.SelectOp1_28.ToArray(), "select-op1-28");
        await SendAsync(stream, s, 0, 105, new byte[] { 0 }, "select-105");
        await SendAsync(stream, s, 0, 2, UserInfo637For(s, phase: 1), "select-userinfo637");
        var op2_204 = S100LogBytes.SelectOp2_204.ToArray();
        op2_204[26] = (byte)s.Selected.Id; op2_204[140] = (byte)s.Selected.Id; // op2 204B [26]/[140] = character Id (S100: 01 for Id=1, 08 for Id=8)
        await SendAsync(stream, s, 0, 2, op2_204, "select-userinfo204");
        await SendAsync(stream, s, 0, 345, new byte[20], "select-345");
        await SendAsync(stream, s, 0, 561, new byte[4], "select-561");
        await SendAsync(stream, s, 0, 342, S100LogBytes.QuestSnapshot342Compressed.ToArray(), "select-snapshot342", compressed: true);
        await SendAsync(stream, s, 0, 21, S100LogBytes.SelectOp21.ToArray(), "select-questlist21");
        var c124 = new List<byte>(); Wire.PutU32(c124, (uint)(s.Selected?.Id ?? 0));
        await SendAsync(stream, s, 0, 124, c124.ToArray(), "select-complete124");
        await SendAsync(stream, s, 0, 118, S100LogBytes.Select118.ToArray(), "select-118");
        s.Phase = "Selected";
    }

    // Town-entry sequence, byte-for-byte the S100 log request=121
    // (triggered by C2S op36 SET_USER_AREA). Bodies are the exact log bytes
    // (S100LogBytes / Packets builders); op2 637B/549B and op13 464B are the
    // observed fresh-character templates (see S100LogBytes comments).
    // op1367 is NOT sent: S100 has 0 occurrences in the whole log (packet
    // -content comparison 2026-11-25, user-ordered removal). The old
    // placeholder (U32 40) was removed; S100's town entry ends at op473.
    // op124 is NOT in request=121, so it is not sent here.
    private async Task TownBurstAsync(Stream stream, GameSession s)
    {
        await SendAsync(stream, s, 0, 23, Packets.UserArea((uint)(s.Selected?.Id ?? 0), s.Town, s.Area, s.X, s.Y, s.Dir), "town-area23");
        await SendAsync(stream, s, 0, 24, Packets.AreaUsersSelf(s.Town, (uint)(s.Selected?.Id ?? 0), s.X, s.Y, s.Dir), "town-areausers24");
        await SendAsync(stream, s, 0, 9, S100LogBytes.TownParty9.ToArray(), "town-party9");
        await SendAsync(stream, s, 0, 105, S100LogBytes.TownParty105.ToArray(), "town-party105");
        await SendAsync(stream, s, 0, 2, UserInfo637For(s, phase: 2), "town-userinfo637");
        await SendAsync(stream, s, 0, 13, Packets.ItemHead13(), "town-item13-head");
        await SendAsync(stream, s, 0, 1437, S100LogBytes.Town1437.ToArray(), "town-1437");
        await SendAsync(stream, s, 0, 13, Packets.ItemContainer13(47), "town-item13-c47");
        await SendAsync(stream, s, 0, 2, TownUserInfo549For(s), "town-userinfo549");
        await SendAsync(stream, s, 0, 13, Packets.ItemMain13(), "town-item13-main");
        await SendAsync(stream, s, 0, 13, Packets.ItemContainer13(7), "town-item13-c7");
        await SendAsync(stream, s, 0, 13, Packets.ItemContainer13(31), "town-item13-c31");
        await SendAsync(stream, s, 0, 13, Packets.ItemContainer13(38), "town-item13-c38");
        await SendAsync(stream, s, 0, 13, Packets.ItemContainer13(46), "town-item13-c46");
        await SendAsync(stream, s, 0, 13, Packets.ItemContainer13(48), "town-item13-c48");
        // Warehouse containers (2026-11-25 21:16): the Seria-room golden
        // chest opens BOTH the personal warehouse (container 2) and the
        // account warehouse (container 12) (user confirmed). S100 never
        // sends 2/12 in the tutorial->town flow (0 times) -- that is why
        // S100's chest ALSO crashes (the client opens the warehouse UI
        // with no warehouse data, stalls, sends op682, disconnects).
        // Send both empty here so every town entry (op36/op16-redirect)
        // carries warehouse data. Container 2 (6B: [U8 2][U16 cap 8]
        // [U16 items 0][U8 0]) and container 12 (9B: [U8 12][U16 cap 0]
        // [U32 gold 0][U16 items 0]). The select-path direct entry sends
        // the same two containers next to op19 (case 4).
        await SendAsync(stream, s, 0, 13, new byte[] { 2, 8, 0, 0, 0, 0 }, "town-item13-c2");
        await SendAsync(stream, s, 0, 13, new byte[] { 12, 0, 0, 0, 0, 0, 0, 0, 0 }, "town-item13-c12");
        await SendAsync(stream, s, 0, 205, S100LogBytes.Town205.ToArray(), "town-205");
        await SendAsync(stream, s, 0, 537, S100LogBytes.Town537_0.ToArray(), "town-537-0");
        await SendAsync(stream, s, 0, 537, S100LogBytes.Town537_1.ToArray(), "town-537-1");
        await SendAsync(stream, s, 0, 537, S100LogBytes.Town537_2.ToArray(), "town-537-2");
        await SendAsync(stream, s, 0, 537, S100LogBytes.Town537_3.ToArray(), "town-537-3");
        await SendAsync(stream, s, 0, 1947, S100LogBytes.Town1947.ToArray(), "town-1947");
        await SendAsync(stream, s, 0, 14, Packets.ItemUpdate14A(), "town-item14a");
        await SendAsync(stream, s, 0, 14, Packets.ItemUpdate14B(), "town-item14b");
        await SendAsync(stream, s, 0, 1617, S100LogBytes.Town1617.ToArray(), "town-1617");
        var op86t = S100LogBytes.Town86.ToArray();
        op86t[1] = (byte)s.Selected.Id; // op86 [1] = character Id (S100 logs: 01 for Id=1, 08 for Id=8)
        await SendAsync(stream, s, 0, 86, op86t, "town-86");
        await SendAsync(stream, s, 0, 251, S100LogBytes.Town251.ToArray(), "town-251");
        await SendAsync(stream, s, 0, 1546, S100LogBytes.Town1546_0.ToArray(), "town-1546-0");
        await SendAsync(stream, s, 0, 1546, S100LogBytes.Town1546_1.ToArray(), "town-1546-1");
        await SendAsync(stream, s, 0, 1546, S100LogBytes.Town1546_2.ToArray(), "town-1546-2");
        await SendAsync(stream, s, 0, 1546, S100LogBytes.Town1546_3.ToArray(), "town-1546-3");
        await SendAsync(stream, s, 0, 19, Packets.SkillInfoTown(), "town-skill19");
        await SendAsync(stream, s, 0, 120, S100LogBytes.TownOp120Noti.ToArray(), "town-noti120");
        await SendAsync(stream, s, 0, 1361, S100LogBytes.Town1361.ToArray(), "town-1361");
        await SendAsync(stream, s, 0, 172, S100LogBytes.Town172.ToArray(), "town-172");
        await SendAsync(stream, s, 0, 174, S100LogBytes.Town174.ToArray(), "town-174");
        await SendAsync(stream, s, 0, 528, S100LogBytes.Town528.ToArray(), "town-528");
        await SendAsync(stream, s, 0, 473, S100LogBytes.Town473.ToArray(), "town-473");
        s.Phase = "Town";
    }

    private async Task DispatchAsync(Stream stream, GameSession s, string remote, ushort op, byte[] body)
    {
        switch (op)
        {
            case 0: // CHECK_CONNECTION
                await SendAsync(stream, s, 1, 0, Packets.Ack(), "ack-check");
                break;
            case 65534: // SPO1 handshake (S100 log req=51/52/68/78/99).
            // C2S 20B "SPO1" -> S2C 32B (class=1, [12..15]=U32 char Id,
            // [16..31]=16B token, S100 token bytes); C2S 28B token echo ->
            // no reply; C2S 30B (after each op45 room change) -> S2C 12B
            // (class=1, [8..11]=counter echoed from C2S [24..27]).
            // Token is per-session in S100 (unproven fixed vs random);
            // the client only echoes it, so the S100 log token is reused.
            {
                if (body.Length == 20)
                {
                    var b32 = new byte[32];
                    b32[0] = 0x53; b32[1] = 0x50; b32[2] = 0x4F; b32[3] = 0x31;
                    b32[4] = 0x01; b32[5] = 0x00; b32[6] = 0x02; b32[7] = 0x00;
                    b32[8] = 0x03; b32[9] = 0x00; b32[10] = 0x00; b32[11] = 0x00;
                    var sid = (uint)(s.Selected?.Id ?? 0);
                    b32[12] = (byte)(sid & 0xFF); b32[13] = (byte)((sid >> 8) & 0xFF);
                    b32[14] = (byte)((sid >> 16) & 0xFF); b32[15] = (byte)((sid >> 24) & 0xFF);
                    var token = new byte[] { 0x09, 0x74, 0xca, 0xc0, 0x71, 0x42, 0xc4, 0x4b, 0xb7, 0xb5, 0x12, 0xd0, 0x85, 0x84, 0xa9, 0x61 };
                    Array.Copy(token, 0, b32, 16, 16);
                    await SendAsync(stream, s, 1, 65534, b32, "spo1-32");
                    _log.Write($"DIAG spo1-32 id={sid}");
                }
                else if (body.Length == 28)
                {
                    _log.Write("DIAG spo1-28 echo (no reply)");
                }
                else if (body.Length == 30)
                {
                    var b12 = new byte[12];
                    b12[0] = 0x53; b12[1] = 0x50; b12[2] = 0x4F; b12[3] = 0x31;
                    b12[4] = 0x01; b12[5] = 0x00; b12[6] = 0x08; b12[7] = 0x00;
                    b12[8] = body[24]; b12[9] = body[25]; b12[10] = body[26]; b12[11] = body[27];
                    await SendAsync(stream, s, 1, 65534, b12, "spo1-12");
                    _log.Write($"DIAG spo1-12 counter={body[24] | (body[25] << 8) | (body[26] << 16) | (body[27] << 24)}");
                }
                else
                {
                    _log.Write($"op65534 unexpected body={body.Length} (no reply)");
                }
                break;
            }
            case 2: // C2S op2 31B check packet (S100 log req=56, dungeon) ->
            // S2C op2 class=1 1B `01`. Only the 31B form gets a reply;
            // the class-0 S2C op2 USERINFO (637B/549B) is a different packet.
            {
                if (body.Length == 31)
                {
                    await SendAsync(stream, s, 1, 2, new byte[] { 1 }, "ack-op2-31");
                }
                else
                {
                    _log.Write($"op2 unexpected body={body.Length} (no reply)");
                }
                break;
            }
            case 682: // STATICS_RUNTIME_TING (1B `00`).
            // NO REPLY (S100 behaviour). 2026-11-25 21:05 subagent
            // finding: op682 is a "giving up" signal, NOT a request
            // waiting for a reply. Evidence: 2026-11-19
            // op682-disconnect-findings.md (server-540) -- the client,
            // stuck ~7s waiting for a town-entry completion signal,
            // sends op682 then disconnects 59ms later; HF's client
            // never sends op682. S100 has NO handler for C2S op682
            // (only listed in IsAuxiliaryClientReport, fire-and-forget).
            // The 20:49 container-12 reply (op13 9B) was deployed and
            // the user tested it 21:01:43 -- the client received it and
            // STILL crashed immediately after (server log: op682 ->
            // op13 cargo12-empty -> session closed, same second). The
            // container-12 premise is also disproved: S100 sends
            // containers 2/12 ZERO times in the select->tutorial->town
            // flow, so the client cannot be waiting for container 12.
            // Reverted to S100 behaviour (no reply). The chest crash's
            // strongest remaining candidate is the missing op173 (410B,
            // AccountOptions, sent once by S100 at select request 26) --
            // NOT proven, and op173 previously froze the client with a
            // wrong 384B body, so it needs the user's explicit go-ahead.
            _log.Write("DIAG op682 give-up-signal (no reply, S100 behaviour)");
            break;
            case 469: // INFORM_NOTICE: C2S 4B [U32 noticeId] -> S2C noti
            case 495: // INFORM_NOTICE_2ND: same shape, second notice set.
            // Evidence (Serve100 decompile, GameOptionProtocolHandler.cs:329
            // + InformNoticePackets): the client sends op469/op495 to mark a
            // notice read; the server replies with the notice Snapshot as a
            // noti -- op469 -> noti 402, op495 -> noti 426. Snapshot(null)
            // (no notices stored) is 1B `[00]` (count=0), byte-identical to
            // the S100 select-time noti 402/426 (fresh log request=26, body=1
            // hex `00`; also S100LogBytes.Select402/Select426). FreshRoot
            // left these "unknown, no reply", and the live client crashed
            // (flash-crash, session closed) after clicking the Seria-room
            // storage chest -- the click sends op469 (notice id 8, body
            // `08 00 00 00`, server log 2026-11-25 19:36:16) and the client
            // waits for the noti 402 reply that never comes. Reply `[00]`
            // (no notices) for now; notice-read state is not persisted.
            {
                var noti = (ushort)(op == 469 ? 402 : 426);
                await SendAsync(stream, s, 0, noti, new byte[] { 0 }, $"inform-notice-{noti}");
                _log.Write($"DIAG inform-notice op={op} -> noti {noti} [00]");
                break;
            }
            case 475: // LEVEL_UP: C2S 0B -> S2C op475 1B `01` + op37 +
            // op21 16B + op1337. S100 fresh log 7152-7166 (CORRECTED
            // 2026-11-25: the earlier "6-packet" reading double-counted
            // server-view + client-view of the SAME batch; the server
            // sends op475 `01`, op37, op21, op1337 ONCE -- 4 packets):
            // the client sends op475 after the dungeon-clear (op46); the
            // server replies op475 `01`, op37 (current level/totalExp),
            // op21 16B (level-up notification, [7]=[9]=level), op1337
            // (advExp counter). Without this the client's SP never
            // increases after levelling (user 2026-11-25 16:35: "升到
            // 第二级之后 SP点也没有涨"). FreshRoot had no op475 handler.
            {
                await SendAsync(stream, s, 1, 475, new byte[] { 1 }, "ack-op475");
                int lvl475 = 1; ulong totExp475 = 0;
                if (s.Selected is not null)
                {
                    (lvl475, totExp475) = _store.AddExp(s.Account!, s.Selected.Id, 0);
                }
                await SendAsync(stream, s, 0, 37, Packets.ExpBody((byte)lvl475, totExp475), "op475-exp37");
                var lv21 = S100LogBytes.SelectOp21.ToArray();
                lv21[7] = (byte)lvl475; lv21[9] = (byte)lvl475;
                await SendAsync(stream, s, 0, 21, lv21, "op475-levelup21");
                var k1337b = new byte[50];
                var kcidb = (ushort)(s.Selected?.Id ?? 0);
                k1337b[0] = (byte)(kcidb & 0xFF); k1337b[1] = (byte)((kcidb >> 8) & 0xFF);
                k1337b[2] = 0x28; k1337b[6] = 1;
                var advExpb = (ulong)Math.Floor(totExp475 * 0.3);
                BitConverter.GetBytes(advExpb).CopyTo(k1337b, 14);
                k1337b[23] = 0x65; k1337b[24] = 0xCD; k1337b[25] = 0x1D;
                await SendAsync(stream, s, 0, 1337, k1337b, "op475-1337");
                _log.Write($"DIAG op475 level={lvl475} totalExp={totExp475} advExp={advExpb}");
                break;
            }
            case 191: // C2S op191 2B -> S2C op170 4B ([0..1]=U16 char Id
            // + body echo, class=0); if body[0]==01, also S2C op3 4B
            // ([1]=char Id, class=0). S100 logs: op170 `08 00 00 01` /
            // `08 00 01 01` (Id=8), `01 00 00 01` / `01 00 01 01`
            // (Id=1); op3 `01 08 00 01` (Id=8), `01 01 00 01` (Id=1).
            // The body[0]==01 -> op3 rule rests on 2 samples only.
            {
                if (body.Length >= 2)
                {
                    var id191 = (ushort)s.Selected.Id;
                    var m170 = new byte[] { (byte)(id191 & 0xFF), (byte)((id191 >> 8) & 0xFF), body[0], body[1] };
                    await SendAsync(stream, s, 0, 170, m170, "ack-op191-170");
                    if (body[0] == 0x01)
                    {
                        await SendAsync(stream, s, 0, 3, new byte[] { 0x01, (byte)id191, 0x00, 0x01 }, "ack-op191-op3");
                    }
                    _log.Write($"DIAG op191 body={body[0]:X2}{body[1]:X2} id={s.Selected.Id}");
                }
                else
                {
                    _log.Write($"op191 unexpected body={body.Length} (no reply)");
                }
                break;
            }
            case 1: // LOGIN: long S4 body (Mid + launcher signature + TenBount 512B
            // + versions + group). Admission is by Mid only: the real client sends
            // no password, and the old server proved this parse live (town entry).
            // Receipts are NOT consulted: no receipt files exist in the user's flow.
            {
                LoginRequest login;
                try { login = LoginRequest.Parse(body); }
                catch (Exception ex) when (ex is InvalidDataException or ArgumentException)
                {
                    _log.Write($"auth login-parse-fail {ex.Message} body={body.Length}");
                    await SendAsync(stream, s, 1, 1, Packets.Fail(1), "fail-login-parse");
                    break;
                }
                _log.Write($"auth mid={login.MidText} sig={login.GameSignature} ver={login.VersionFront}/{login.VersionBack}/{login.PackedVersion} group={login.ServerGroup}");
                s.Account = login.MidText;
                _store.EnsureAccount(s.Account);
                s.Authed = true;
                await SendAsync(stream, s, 1, 1, Packets.LoginBody(s.Peer, _cfg.PublicAddress, 20181), "login54-mid");
                break;
            }
            case 8: // GET_USERINFO
                if (!s.Authed) { await SendAsync(stream, s, 1, 8, Packets.Fail(1), "fail-userinfo-unauth"); break; }
                await SendRosterAsync(stream, s);
                break;
            case 3: // EXIT: C2S 1B `00` -> S2C class-1 1B `01`, then close.
            // S100 log request=223 (Town): C2S op3 `00`, S2C op3 `01`
            // (class 1, same request). The client exits on the ack. FreshRoot
            // had no case 3, so 结束游戏 did nothing. (The class-0 S2C op3
            // 4B `01 01 00 01` in the Dungeon phase is a different packet.)
            {
                await SendAsync(stream, s, 1, 3, new byte[] { 1 }, "ack-exit");
                _log.Write($"exit account={s.Account}");
                throw new IOException("client exit (op3)");
            }
            case 5: // CREATE_CHARACTER (real format, S100 log request=33, 21B):
            // [U8 slot][U32 nameLen][GBK name][U32 job][U16 0][U8 0xFF][U8 0][U32 advancement]
            // The old parse ([U16 slot][U16-len Str][U32 job]) was wrong: it
            // read slot=0x0400=1024, name="" (len 0), job=garbage, so every
            // real create failed (fail-create). S100 strings are U32-length
            // + GBK (see Packets.PutStr32Gbk). ACK: [01][U16 charId]
            // [U32 nameLen][GBK name] (11B for "test").
            {
                if (!s.Authed) break;
                if (body.Length < 9) { await SendAsync(stream, s, 1, 5, Packets.Fail(20), "fail-create-short"); break; }
                var slot = body[0];
                var off = 1;
                var nameLen = (int)Wire.ReadU32(body, ref off);
                if (nameLen < 0 || off + nameLen + 4 > body.Length) { await SendAsync(stream, s, 1, 5, Packets.Fail(20), "fail-create-namelen"); break; }
                var name = System.Text.Encoding.GetEncoding(54936).GetString(body, off, nameLen);
                off += nameLen;
                // Job is the U32 right after the name (0 = base job, roster
                // job 0 for S100 "test"). The trailing U32 (=5 in the log)
                // is the advancement pick (剑影 is the 5th), not the roster
                // job; the bytes between job and it (U16 0, U8 0xFF, U8 0)
                // are reserved/flags and are ignored.
                var job = (int)Wire.ReadU32(body, ref off);
                var created = _store.CreateCharacter(s.Account!, name, job, slot);
                if (created is null) { await SendAsync(stream, s, 1, 5, Packets.Fail(20), "fail-create"); break; }
                var ack = new List<byte> { 1 };
                Wire.PutU16(ack, (ushort)created.Id);
                var nameBytes = System.Text.Encoding.GetEncoding(54936).GetBytes(created.Name);
                Wire.PutU32(ack, (uint)nameBytes.Length);
                ack.AddRange(nameBytes);
                await SendAsync(stream, s, 1, 5, ack.ToArray(), "ack-create");
                await SendRosterAsync(stream, s);
                break;
            }
            case 6: // DELETE_CHARACTER: [U16 0][U32 nameLen][GBK name].
            // The live client sends the character NAME (10B for "test":
            // `00 00 04 00 00 00 74 65 73 74`), NOT a charId. FreshRoot read
            // the first U32 as an id (0x00040000 = 262144) so the delete
            // always failed (`fail-delete`, user 2026-11-25 11:05:53).
            {
                if (!s.Authed) break;
                var off = 0;
                Wire.ReadU16(body, ref off); // reserved 0
                int nameLen = body.Length >= off + 4 ? (int)Wire.ReadU32(body, ref off) : 0;
                string name = nameLen > 0 && off + nameLen <= body.Length
                    ? System.Text.Encoding.GetEncoding(54936).GetString(body, off, nameLen)
                    : "";
                var deletedId = string.IsNullOrEmpty(name) ? null : _store.DeleteCharacterByName(s.Account!, name);
                if (deletedId is not null)
                {
                    var ack = new List<byte> { 1 }; Wire.PutU16(ack, (ushort)deletedId.Value);
                    await SendAsync(stream, s, 1, 6, ack.ToArray(), "ack-delete");
                    _log.Write($"DIAG delete-char name={name} id={deletedId.Value} account={s.Account}");
                }
                else await SendAsync(stream, s, 1, 6, Packets.Fail(20), "fail-delete");
                await SendRosterAsync(stream, s);
                break;
            }
            case 4: // SELECT_CHARACTER: U16 roster index
            // S100 log request=35: S2C op4 ACK is a 246B fixed body (not the
            // 17B short ACK FreshRoot used to send). [227]=0 marks a tutorial
            // character (the log session's "test"); the client then sends op15.
            // A character that already cleared the tutorial gets [227]=1 and
            // [228]=31 (normal character, doc-only: no S100 log sample of a
            // returning character exists); the client then skips the tutorial
            // and goes straight to the Seria room (town 38). [231]=38 is the
            // town id and is the same in both forms.
            // After the ACK the server sends the request=35 burst (seq 25-54),
            // NOT a roster resend (the log has no roster resend here).
            {
                if (!s.Authed) break;
                var off = 0;
                var index = Wire.ReadU16(body, ref off);
                if (index >= s.Roster.Count) { await SendAsync(stream, s, 1, 4, Packets.Fail(20), "fail-select"); break; }
                s.Selected = s.Roster[index];
                // NOTE (2026-11-25 12:07, corrected 18:41): the FIRST
                // tutorial-finished ACK patch ([227]=1 [228]=31) was
                // REVERTED -- it was WRONG. The flag list is NOT at
                // [227]: tracing CharacterPackets.Select (Serve100
                // decompile) byte-by-byte gives flag-count at 226+L
                // where L = ActiveList length; the template proves L=10
                // (U32(38) sits at [231] = 221+10), so the count is at
                // [236] and the first flag at [237]. [227]/[228] are
                // inside the Z(16) zero padding -- writing there
                // corrupted the ACK and the client sent a dungeon-phase
                // C2S op2 (31B) at the select screen and stalled
                // ("点了游戏开始没反应"). The CORRECT form (2026-11-25
                // 18:41, user: no opening animation for finished chars):
                // a finished character's ACK is 247B -- [236]=1 (count),
                // [237]=31 (flag), trailing 9B shifted by one. The
                // decompile builds it exactly this way (PacketWriter
                // U8(count) then U8(flag) per flag). Unfinished chars
                // keep the 246B template ([236]=0).
                // SelectAck246 [9..12] is the selected character's Id (U32LE).
                // Evidence (S100 live capture 2026-11-25 12:32-12:35): the ACK
                // for test (id=7) has [9..12]=07 00 00 00, for test2 (id=6)
                // 06 00 00 00, template (old id=1) 01 00 00 00. The client
                // takes myServerId from here; if it differs from op2-637
                // [145..146] the client logs FATAL "serverId is wrong",
                // getMyCharacter() is null and select stalls (live test
                // 2026-11-25 13:04). [5..8] left as template (proven harmless
                // 2026-11-25 12:23); [227]=0/[231]=38 untouched.
                var ack246 = S100LogBytes.SelectAck246.ToArray();
                var ackId = (ushort)(s.Selected?.Id ?? 0);
                ack246[9] = (byte)(ackId & 0xFF);
                ack246[10] = (byte)(ackId >> 8);
                var created = s.Selected is null ? 0 : CharStore.GetCreated(s.Selected);
                if (created > 0)
                {
                    var cu = (uint)created;
                    ack246[5] = (byte)(cu & 0xFF);
                    ack246[6] = (byte)((cu >> 8) & 0xFF);
                    ack246[7] = (byte)((cu >> 16) & 0xFF);
                    ack246[8] = (byte)((cu >> 24) & 0xFF);
                }
                if (s.Selected is not null && CharStore.IsTutorialFinished(s.Selected))
                {
                    var ack247 = new List<byte>(ack246);
                    ack247[236] = 1; // tutorial-flag count
                    ack247.Insert(237, 31); // flag 31 = tutorial finished
                    ack246 = ack247.ToArray(); // 247B
                    _log.Write($"DIAG select-ack246 id={ackId} tutorial-finished flag31 (247B)");
                }
                _log.Write($"DIAG select-ack246 id={ackId} created={created} char={s.Selected?.Id} name={s.Selected?.Name}");
                await SendAsync(stream, s, 1, 4, ack246, "ack-select246");
                await SelectBurstAsync(stream, s);
                // Tutorial-finished character: the client enters town
                // DIRECTLY after select (flag-31 path) without sending
                // op16 or op36, so no TownBurstAsync ever fires and the
                // client sits in the Seria room with no op19 -> all
                // skills Lv.0, SP 0 (live 2026-11-25 21:01 screenshot;
                // server log: no C2S op16/op36 and no op19 sent after
                // 19:30:50 in the 20:45/21:00 sessions). Send just the
                // town-variant op19 here (SkillInfoTown) so the K window
                // shows the learned skills. Only op19, not the full town
                // burst: the client already rendered the Seria room, and
                // the full burst (36 packets) would break the probe's
                // select-burst sequence; op19 alone is one packet and
                // the probe drains it after the select burst.
                // PLUS the two warehouse containers (2026-11-25 21:16):
                // the golden chest opens BOTH the personal warehouse
                // (container 2) and the account warehouse (container 12)
                // (user confirmed). The client has NEITHER -- S100 never
                // sends 2/12 in the tutorial->town flow (0 times), which
                // is why S100's chest ALSO crashes. Send both empty
                // containers here so the client has warehouse data before
                // it walks into town and clicks the chest. Container 2
                // (6B, ScenePackets.Inventory type 2: [U8 2][U16 cap 8]
                // [U16 items 0][U8 0]; capacity 8 = 8+stage*16, new char
                // stage 0) and container 12 (9B, AccountCargoInventory:
                // [U8 12][U16 cap 0][U32 gold 0][U16 items 0]; Capacity 0
                // = not created, truthful for a Lv.2 char).
                if (s.Selected is not null && CharStore.IsTutorialFinished(s.Selected))
                {
                    await SendAsync(stream, s, 0, 19, Packets.SkillInfoTown(), "town-skill19-direct-entry");
                    await SendAsync(stream, s, 0, 13, new byte[] { 2, 8, 0, 0, 0, 0 }, "cargo2-empty-direct-entry");
                    await SendAsync(stream, s, 0, 13, new byte[] { 12, 0, 0, 0, 0, 0, 0, 0, 0 }, "cargo12-empty-direct-entry");
                    _log.Write($"DIAG select-op19-cargo id={ackId} tutorial-finished direct-entry (town op19 + cargo2 + cargo12)");
                }
                break;
            }
            case 7: // RETURN_SELECT_CHARACTER
                s.Selected = null; s.Phase = "CharacterList";
                await SendAsync(stream, s, 1, 7, Packets.Ack(), "ack-return");
                await SendRosterAsync(stream, s);
                break;
            case 63: // C2S 0B -> S2C class-1 op63 1B `01` + class-0 op53 13B.
            // S100 log request=37 (after select, before op15): the client sends
            // op63 and waits for this reply. FreshRoot left it "unknown, no
            // reply", and the client disconnected right after the select
            // burst's small requests (user: 网络连接中断(-1), 2026-11-25 10:15).
            // op495/op433/op140/op1554/op35 in the same gap have NO S2C reply
            // in the log (fire-and-forget); op120 already has its 3B ack.
            await SendAsync(stream, s, 1, 63, new byte[] { 1 }, "ack-63");
            await SendAsync(stream, s, 0, 53, Convert.FromHexString("01000000000000000000000000"), "noti-53");
            break;
            case 120: // REQUEST_BLACKLIST: S100 replies class-1 op120 3B 01 00 00
                // (log requests 40 and 125, empty C2S body). NOT a town trigger.
                await SendAsync(stream, s, 1, 120, new byte[] { 1, 0, 0 }, "ack-blacklist120");
                break;
            case 485: // REQUEST_CHARAC_SKILL_INFO: town uses the town
                // op19 variant ([9]=0x1E, [54]=02), dungeon the dungeon one.
                await SendAsync(stream, s, 0, 19, s.Phase == "Town" ? Packets.SkillInfoTown() : Packets.SkillInfo(), "skill19-on-485");
                break;
            case 31: // ACCEPT_QUEST: C2S body [u16 op][u16 questId] (log req127: 1F00490C)
            {
                var off = 2; // skip the echoed opcode
                var qid = Wire.ReadU16(body, ref off);
                if (!s.AcceptedQuests.Contains(qid)) s.AcceptedQuests.Add(qid);
                await SendAsync(stream, s, 1, 31, Packets.AcceptQuestAck(qid), "ack-accept31");
                await SendAsync(stream, s, 0, 345, new byte[20], "quest-zero345");
                await SendAsync(stream, s, 0, 561, Packets.QuestNoti561(qid), "quest-noti561");
                await SendAsync(stream, s, 0, 342, S100LogBytes.QuestSnapshot342Compressed.ToArray(), "quest-snapshot342", compressed: true);
                await SendAsync(stream, s, 0, 21, Packets.QuestList(s.AcceptedQuests), "quest-list21");
                break;
            }
            case 34: // FINISH_QUEST: no C2S sample in the S100 log; by analogy
                // to op31 the body is [u16 op][u16 questId]. S2C ack shape is
                // likewise unverified (kept as the old 1B ack + new protobuf op21).
            {
                var off = 2;
                var qid = Wire.ReadU16(body, ref off);
                s.AcceptedQuests.Remove(qid);
                await SendAsync(stream, s, 1, 34, Packets.Ack(), "ack-finish34");
                await SendAsync(stream, s, 0, 21, Packets.QuestList(s.AcceptedQuests), "quest-list21");
                break;
            }
            case 35: // SET_USER_POSITION. Real body is 7B, NOT [I32 x][I32 y]:
            // S100 log req=42 `c2 01 ea 00 05 68 00` and req=126
            // `8d 06 de 00 05 68 00` parse as [U16 x][U16 y][U8 dir][U16 104]
            // (x=450/1677, y=234/222, dir=5; the 1677/222/5 matches the
            // op36 town trigger). The old handler read two I32s (8B) from
            // the 7B body: the second ReadI32 threw ArgumentOutOfRange,
            // which neither DispatchAsync nor HandleAsync caught, so the
            // session died silently (no log line) and the client lost op15
            // and failed op197 with WSAECONNABORTED -> 网络连接中断(-1).
            // S100 sends NO reply to op35 (S2C op22 count in the log is 0),
            // so this is fire-and-forget: parse defensively, reply nothing.
            if (body.Length >= 5)
            {
                var off = 0;
                s.X = Wire.ReadU16(body, ref off); s.Y = Wire.ReadU16(body, ref off);
                if (body.Length > off) s.Dir = body[off];
            }
            break;
            case 36: // SET_USER_AREA: C2S body (log req121, 21B):
                // U32 town, U8 0, U16 x, U16 y, U8 dir, U32 town, U32 1, Z(3).
                // This is the town-entry trigger: S100 answers with the
                // request=121 sequence (TownBurstAsync).
            {
                if (s.Selected is null) { await SendAsync(stream, s, 1, 36, Packets.Fail(20), "fail-area-noselect"); break; }
                var off = 0;
                s.Town = Wire.ReadU32(body, ref off);
                off += 1; // 0
                s.X = Wire.ReadU16(body, ref off);
                s.Y = Wire.ReadU16(body, ref off);
                if (body.Length > off) s.Dir = body[off];
                await TownBurstAsync(stream, s);
                break;
            }
            case 132: // BACK_2_VILLAGE: no C2S sample in the S100 log (找不到);
                // kept as a town-entry trigger by purpose, unverified.
                if (s.Selected is null) break;
                await TownBurstAsync(stream, s);
                break;
            case 143: // CHANGE_TUTORIAL_FLAG: C2S 6B.
            // TWO different replies in the S100 log, by context:
            // - request=46 (dungeon entry, room 1): S2C class-1 2B `01 00`.
            // - request=96 (room 3, after the 5 kills): S2C class-1 12B
            //   `01 01 03 00 1A 21 00 00 01 00 00 00` + class-0 op13 464B
            //   (the room-3 clear trigger). FreshRoot always sent the 2B
            //   entry reply, so the live client (which DOES send op143 in
            //   room 3, server log 2026-11-25 11:25:04) never got the op13 it
            //   expects, never sent op43, and fell back to op45 (room 4) --
            //   no clear, no cutscene, no potion. Fixed: room 3 (s.Room==2)
            //   gets the 12B + op13 464B reply; entry gets the 2B reply.
            if (s.DungeonId == 7115 && s.Room == 2)
            {
                await SendAsync(stream, s, 1, 143, S100LogBytes.Op143_Room3_12, "ack-tutorial-flag143-room3");
                await SendAsync(stream, s, 0, 13, S100LogBytes.Op13_Room3_464, "tutorial-room3-op13");
                _log.Write($"DIAG op143 room3 char={s.Selected?.Id} sent op13 464B (clear trigger)");
            }
            else
            {
                await SendAsync(stream, s, 1, 143, new byte[] { 1, 0 }, "ack-tutorial-flag143");
            }
            break;
            case 15: // ENTER_SELECT_DUNGEON
            // S100 log: S2C op15 ACK is 3B `01 01 00` (not 1B), and op27 is
            // 47 zero bytes (not the 38B DungeonList). Appears twice in the
            // log: once in the select burst (request=35) and once as the
            // reply to C2S op15 (request=43).
            await SendAsync(stream, s, 1, 15, new byte[] { 1, 1, 0 }, "ack-enter-dungeon15");
            await SendAsync(stream, s, 0, 27, new byte[47], "dungeon-list27-zeros");
            break;
            case 16: // SELECT_DUNGEON: U32 dungeonId
            // S100 log request=45 (seq 62-95): op9 11B comes BEFORE the op16
            // ACK; the ACK is 4B `[01 03 U16 charId]`; then op5-class0 7B,
            // then the character-body packets (same templates as the town
            // burst except op2-637/op2-549/op13-main, which are the dungeon
            // entry versions), then op28, op29, op36, op120.
            {
                var off = 0;
                s.DungeonId = Wire.ReadU32(body, ref off);
                // Tutorial-finished redirect (2026-11-25, user: a finished
                // character re-logging in should land in the Seria room,
                // town 38, not re-enter the tutorial). EVIDENCE (Serve100
                // decompile, SceneService.cs:449-450): `if
                // (c.TutorialFinished | directTown)` the server goes
                // directly to town (sets town_id=38, pos, direction=5)
                // instead of the tutorial. LANDING SPOT (PVF, 2026-11-25):
                // town 38 script etc/jumpingserver/town/new_elvengard.twn
                // (read with pvf-s100 from the ClientPatch matched set)
                // lists the Seria room as area 1 (`new_seria_room.map`)
                // with login gate [gate] 450 234 -- that is the S100
                // LoginRoom (TownCatalog: the area whose map path contains
                // `seria_room`). Area 0 (1677,222) is Elvenguard street,
                // NOT the Seria room. The client IS told the char is
                // finished now (op4 ACK flag 31, correct offsets [236]/[237],
                // 247B -- see case 4), so it skips the opening animation
                // and the redirect lands it in the Seria room. Send the
                // op16 ACK, then the town burst (TownBurstAsync) in place
                // of the dungeon burst.
                if (s.DungeonId == 7115 && s.Selected is not null && CharStore.IsTutorialFinished(s.Selected))
                {
                    s.Town = 38; s.Area = 1; s.X = 450; s.Y = 234; s.Dir = 5;
                    s.Phase = "Town";
                    var ack16r = new List<byte> { 1, 3 };
                    Wire.PutU16(ack16r, (ushort)s.Selected.Id);
                    await SendAsync(stream, s, 1, 16, ack16r.ToArray(), "ack-select-dungeon16");
                    _log.Write($"DIAG op16 tutorial-finished redirect id={s.Selected.Id} -> town 38 seria-room area1 (450,234)");
                    await TownBurstAsync(stream, s);
                    break;
                }
                // Tutorial dungeon 7115 starts in room (0,0) = map 53127
                // (S100 log request=45); other ids keep the old identity mapping.
                s.MapId = s.DungeonId == 7115 ? 53127u : s.DungeonId;
                s.Kills = 0;
                s.Room = 0; // room 1 (index 0); op45 advances to 1/2/3
                s.Op43Count = 0; // op43 reply counter resets per dungeon run
                s.RoomKills.Clear();
                s.Op31Sent = false;
                s.Phase = "DungeonSelect";
                await SendAsync(stream, s, 0, 9, S100LogBytes.DungeonOp9.ToArray(), "dungeon-op9");
                var ack16 = new List<byte> { 1, 3 };
                Wire.PutU16(ack16, (ushort)(s.Selected?.Id ?? 0));
                await SendAsync(stream, s, 1, 16, ack16.ToArray(), "ack-select-dungeon16");
                await SendAsync(stream, s, 0, 5, S100LogBytes.DungeonOp5.ToArray(), "dungeon-op5");
                await SendAsync(stream, s, 0, 105, new byte[] { 0 }, "dungeon-105");
                await SendAsync(stream, s, 0, 2, DungeonUserInfo637For(s), "dungeon-userinfo637");
                await SendAsync(stream, s, 0, 13, Packets.ItemHead13(), "dungeon-item13-head");
                await SendAsync(stream, s, 0, 1437, S100LogBytes.Town1437.ToArray(), "dungeon-1437");
                await SendAsync(stream, s, 0, 13, Packets.ItemContainer13(47), "dungeon-item13-c47");
                await SendAsync(stream, s, 0, 2, DungeonUserInfo549For(s), "dungeon-userinfo549");
                await SendAsync(stream, s, 0, 13, S100LogBytes.DungeonOp13_Main.ToArray(), "dungeon-item13-main");
                await SendAsync(stream, s, 0, 13, Packets.ItemContainer13(7), "dungeon-item13-c7");
                await SendAsync(stream, s, 0, 13, Packets.ItemContainer13(31), "dungeon-item13-c31");
                await SendAsync(stream, s, 0, 13, Packets.ItemContainer13(38), "dungeon-item13-c38");
                await SendAsync(stream, s, 0, 13, Packets.ItemContainer13(46), "dungeon-item13-c46");
                await SendAsync(stream, s, 0, 13, Packets.ItemContainer13(48), "dungeon-item13-c48");
                await SendAsync(stream, s, 0, 205, S100LogBytes.Town205.ToArray(), "dungeon-205");
                await SendAsync(stream, s, 0, 537, S100LogBytes.Town537_0.ToArray(), "dungeon-537-0");
                await SendAsync(stream, s, 0, 537, S100LogBytes.Town537_1.ToArray(), "dungeon-537-1");
                await SendAsync(stream, s, 0, 537, S100LogBytes.Town537_2.ToArray(), "dungeon-537-2");
                await SendAsync(stream, s, 0, 537, S100LogBytes.Town537_3.ToArray(), "dungeon-537-3");
                await SendAsync(stream, s, 0, 1947, S100LogBytes.Town1947.ToArray(), "dungeon-1947");
                await SendAsync(stream, s, 0, 14, Packets.ItemUpdate14A(), "dungeon-item14a");
                await SendAsync(stream, s, 0, 14, Packets.ItemUpdate14B(), "dungeon-item14b");
                await SendAsync(stream, s, 0, 1617, S100LogBytes.Town1617.ToArray(), "dungeon-1617");
                var op86d = S100LogBytes.Town86.ToArray();
                op86d[1] = (byte)s.Selected.Id; // op86 [1] = character Id (S100 logs: 01 for Id=1, 08 for Id=8)
                await SendAsync(stream, s, 0, 86, op86d, "dungeon-86");
                await SendAsync(stream, s, 0, 251, S100LogBytes.Town251.ToArray(), "dungeon-251");
                await SendAsync(stream, s, 0, 1546, S100LogBytes.Town1546_0.ToArray(), "dungeon-1546-0");
                await SendAsync(stream, s, 0, 1546, S100LogBytes.Town1546_1.ToArray(), "dungeon-1546-1");
                await SendAsync(stream, s, 0, 1546, S100LogBytes.Town1546_2.ToArray(), "dungeon-1546-2");
                await SendAsync(stream, s, 0, 1546, S100LogBytes.Town1546_3.ToArray(), "dungeon-1546-3");
                await SendAsync(stream, s, 0, 28, Packets.DungeonInfo(s.DungeonId), "dungeon-info28");
                await SendAsync(stream, s, 0, 29, Packets.StartMap(s.MapId, 0x1F2E3D4C), "start-map29");
                await SendAsync(stream, s, 0, 36, S100LogBytes.Fatigue10.ToArray(), "dungeon-fatigue36");
                await SendAsync(stream, s, 0, 120, S100LogBytes.TownOp120Noti.ToArray(), "dungeon-noti120");
                break;
            }
            case 37: // FINISH_LOADING
            // S100 log request=55 (seq 99-109): op37 ACK 1B, then op30 is 5
            // zero bytes (not 4B charId), then op19, op1361, op120, op36,
            // op3 (4B, class 0, [1]=char Id: `01 08 00 01` Id=8,
            // `01 01 00 01` Id=1), op172, op174, op528, op473.
            s.Phase = "Dungeon";
            await SendAsync(stream, s, 1, 37, Packets.Ack(), "ack-finish-loading37");
            await SendAsync(stream, s, 0, 30, new byte[5], "finish-loading30-zeros");
            await SendAsync(stream, s, 0, 19, Packets.SkillInfo(), "finish-skill19");
            await SendAsync(stream, s, 0, 1361, S100LogBytes.Town1361.ToArray(), "finish-1361");
            await SendAsync(stream, s, 0, 120, S100LogBytes.TownOp120Noti.ToArray(), "finish-noti120");
            await SendAsync(stream, s, 0, 36, S100LogBytes.Fatigue10.ToArray(), "finish-fatigue36");
            var op3b = S100LogBytes.DungeonOp3.ToArray();
            op3b[1] = (byte)s.Selected.Id;
            await SendAsync(stream, s, 0, 3, op3b, "finish-op3");
            await SendAsync(stream, s, 0, 172, S100LogBytes.Town172.ToArray(), "finish-172");
            await SendAsync(stream, s, 0, 174, S100LogBytes.Town174.ToArray(), "finish-174");
            await SendAsync(stream, s, 0, 528, S100LogBytes.Town528.ToArray(), "finish-528");
            await SendAsync(stream, s, 0, 473, S100LogBytes.Town473.ToArray(), "finish-473");
            break;
            case 38: // USE_SKILL: S100 NEVER replies to C2S op38 (fresh
            // log: 14 C2S op38, 0 S2C op38 1B). FreshRoot used to send
            // Packets.Ack() here every time -- removed 2026-11-25
            // (packet-content comparison item 7, user-ordered fix).
                break;
            case 39: // DIE_MONSTER: U32 actorId
            {
                var off = 0;
                var actor = Wire.ReadU32(body, ref off);
                s.Kills++;
                // S2C op38 is 9B for normal kills (S100 log): [U16 actorId]
                // [U32 0][U8 0xFF][U16 0]. BUT two specific kills in dungeon
                // 7115 get a 170B op38 instead -- actor 412 (room 3) and
                // 416 (room 4) -- and that 170B is the trigger for the
                // client to send op43: its [4..5] holds the echo value the
                // client sends back as op43's first U16 (412->415,
                // 416->421), [8] is a counter (1/2). EVIDENCE (fresh S100
                // log 2026-11-25, checked 2026-11-25 16:18): 170B ONLY for
                // 412 (counter 1) and 416 (counter 2); actor 420 gets a
                // 9B, NOT a 170B. FreshRoot sent a 170B for 420 (counter
                // 3, from the OLD log req=92/102/109) and the client never
                // sent op43 after room 4 (live log 2026-11-25 16:15:
                // 5 room-4 kills answered, then only heartbeats, no op43).
                // The extra 170B for 420 is the blocker; removed. The
                // room-3 actor was 410 in the OLD log but 412 in the FRESH
                // log (kill-order verified 2026-11-25 17:12: S100 room 3
                // kills 408/411/409/410/412, 170B to 412; FreshRoot kills
                // 409/411/408/410/412, 170B to 410) -- matched to the fresh
                // log: 412 gets the 170B, 410 gets a 9B. [163] is the real
                // character Id (see Op38_Clear170).
                ushort echo = 0; byte clearCtr = 0;
                if (s.DungeonId == 7115)
                {
                    if (actor == 412) { echo = 415; clearCtr = 1; }
                    else if (actor == 416) { echo = 421; clearCtr = 2; }
                }
                if (echo != 0)
                {
                    await SendAsync(stream, s, 0, 38, S100LogBytes.Op38_Clear170((ushort)actor, echo, clearCtr, (byte)s.Selected.Id), "die-monster38-clear170");
                    _log.Write($"DIAG op38 clear170 actor={actor} echo={echo} ctr={clearCtr} id={s.Selected.Id}");
                }
                else
                {
                    var dm = new List<byte>();
                    Wire.PutU16(dm, (ushort)actor);
                    Wire.PutU32(dm, 0);
                    dm.Add(0xFF);
                    Wire.PutU16(dm, 0);
                    await SendAsync(stream, s, 0, 38, dm.ToArray(), "die-monster38");
                }
                // EXP is persistent per character (state_json "exp") and
                // levels up at 1000 total EXP (Lv.1->Lv.2; S100 log op37
                // flips level 1->2 and totalExp jumps to 1000 at req=112).
                // The old code sent the session-only kill count and always
                // level 1, so the character never levelled up and the EXP
                // bar never moved across sessions (user 2026-11-25 11:06).
                int level = s.Selected?.Level ?? 1;
                ulong totalExp = (ulong)s.Kills * 46;
                if (s.Selected is not null)
                {
                    (level, totalExp) = _store.AddExp(s.Account!, s.Selected.Id, 46);
                    s.Selected = s.Selected with { Level = level };
                    var ridx = s.Roster.FindIndex(c => c.Id == s.Selected.Id);
                    if (ridx >= 0) s.Roster[ridx] = s.Selected;
                }
                await SendAsync(stream, s, 0, 37, Packets.ExpBody((byte)level, totalExp), "exp37");
                // S2C op1337 ADVENTURE_LV_EXP 50B (decompile
                // AdventureProgressPackets.Updated, S100 logs 34/34):
                // [0..1]=U16 character Id; [2..5]=U32 40; [6..9]=U32
                // adventure Lv (1); [14..21]=U64 account adventure EXP
                // total = floor(totalCharExp * 0.3) -- matches both S100
                // logs (old Id=1: 13,27,41...300 at level-up; new Id=8:
                // 655,669...941); [22..29]=U64 next Lv threshold
                // 500,000,000 (bytes 65 CD 1D at [23..25]); rest 0.
                // FreshRoot used to hardcode [0]=1 and counter
                // 13+(kills-1)*14 -- wrong when Id!=1, and wrong at
                // level-up even for Id=1 (237 vs 300).
                var k1337 = new byte[50];
                var kcid = (ushort)s.Selected.Id;
                k1337[0] = (byte)(kcid & 0xFF); k1337[1] = (byte)((kcid >> 8) & 0xFF);
                k1337[2] = 0x28; k1337[6] = 1;
                var advExp = (ulong)Math.Floor(totalExp * 0.3);
                BitConverter.GetBytes(advExp).CopyTo(k1337, 14);
                k1337[23] = 0x65; k1337[24] = 0xCD; k1337[25] = 0x1D;
                await SendAsync(stream, s, 0, 1337, k1337, "kill1337");
                _log.Write($"DIAG op1337 id={s.Selected.Id} advExp={advExp} totalExp={totalExp}");
                // Dungeon-clear (S2C op31, class 0, 1B `00`): FRESH S100
                // log (re-checked 2026-11-25 17:33): op31 is sent ONCE,
                // after the LAST room-4 kill (actor 418, the 5th of
                // 416-420) -- NOT on the 3rd op43. The old-log rule
                // (Op43Count==3) never fires in the fresh flow (1 op43)
                // or in the live run (2 op43s: room 3 + room 4), so the
                // client never got op31 and never sent op46 (user
                // 2026-11-25 17:32: "还是回不到城镇"; the room-4 door was
                // lit = the client knew the room was clear, but op31
                // never arrived). Room 4 (53130) has exactly 5 monsters;
                // when all 5 distinct actors are dead, the room is clear.
                s.RoomKills.Add(actor);
                if (!s.Op31Sent && s.DungeonId == 7115 && s.Room == 3 && s.RoomKills.Count >= 5)
                {
                    s.Op31Sent = true;
                    _log.Write($"DIAG op31 dungeon-clear room4 kills={s.RoomKills.Count}");
                    await SendAsync(stream, s, 0, 31, new byte[] { 0 }, "dungeon-clear31");
                }
                // NO clear here: the tutorial dungeon has FOUR rooms and the
                // client advances with op45. The old code sent op31+op35
                // after 3 kills total, which told the client the dungeon was
                // done after room 1 and it teleported out to town with the
                // tutorial unfinished (user 2026-11-25 10:46). The clear is
                // client-driven: op43 (last room) -> op31, then op46/op42.
                break;
            }
            case 45: // NEXT_ROOM: C2S 100B, first U16 = target room index
            // (1/2/3). S100 log req=67/77/98: S2C op45 ACK 1B `01` + the
            // room's op29 StartMap + op36 fatigue 10B. The client sends
            // this on its own once the current room's monsters are dead;
            // the server must NOT send a dungeon-clear before it.
            {
                int target = 0;
                if (body.Length >= 2) { var off = 0; target = Wire.ReadU16(body, ref off); }
                byte[]? room29 = target switch
                {
                    1 => S100LogBytes.DungeonRoom2_Op29,
                    2 => S100LogBytes.DungeonRoom3_Op29,
                    3 => S100LogBytes.DungeonRoom4_Op29,
                    _ => null,
                };
                if (room29 is null) break;
                s.Room = target;
                s.RoomKills.Clear(); // new room, new kill set (op31 counts per-room kills)
                await SendAsync(stream, s, 1, 45, new byte[] { 1 }, "ack-next-room45");
                await SendAsync(stream, s, 0, 29, room29.ToArray(), $"start-map29-room{target}");
                await SendAsync(stream, s, 0, 36, S100LogBytes.Fatigue10.ToArray(), "next-room-fatigue36");
                break;
            }
            case 43: // C2S 20B -> S2C op43 ACK 1B `01` + op39 55B + op14
            // 156B (S100 log req=97/110/114). EVIDENCE (S100 log, checked
            // 2026-11-25 12:20): req=97 (room 3) -> op43+op39+op14, NO op31;
            // req=110 (room 4, 1st) -> op43+op39+op14, NO op31; req=114
            // (room 4, 2nd) -> op43+op39+op14+op31 (1B `00`, class 0).
            // op31 (dungeon-clear) is sent ONLY on the 3rd op43 of the run
            // (Op43Count==3), NOT on every room-4 op43. The old
            // `Room==3` gate sent op31 on the 1st room-4 op43 too, kicking
            // the player to town with monsters still alive (user 2026-11-25
            // 12:19: "怪还没打完就出来了").
            // CORRECTION 2026-11-25 17:33: the Op43Count==3 rule is now a
            // FALLBACK only. The primary trigger is the kill-based one in
            // case 39 (room 4 fully cleared, 5 distinct kills), per the
            // FRESH S100 log (op31 once, after the last kill 418). The
            // count rule never fires in the fresh flow (1 op43) or the
            // live run (2 op43s), which is why the client got no op31 and
            // no town return. The fallback is guarded by Op31Sent so op31
            // is sent at most once per run.
            {
                var off = 0;
                ushort echo = body.Length >= 2 ? Wire.ReadU16(body, ref off) : (ushort)0;
                s.Op43Count++;
                var r39 = S100LogBytes.DungeonOp43_39.ToArray();
                r39[0] = (byte)(echo & 0xFF); r39[1] = (byte)(echo >> 8);
                var r14 = S100LogBytes.DungeonOp43_14.ToArray();
                r14[9] = (byte)(17 * s.Op43Count);
                await SendAsync(stream, s, 1, 43, new byte[] { 1 }, "ack-43");
                await SendAsync(stream, s, 0, 39, r39, "op43-39");
                await SendAsync(stream, s, 0, 14, r14, "op43-14");
                if (s.Op43Count == 3 && !s.Op31Sent)
                {
                    s.Op31Sent = true;
                    _log.Write($"DIAG op43 #{s.Op43Count} echo={echo} room={s.Room} sending op31 dungeon-clear (fallback)");
                    await SendAsync(stream, s, 0, 31, new byte[] { 0 }, "dungeon-clear31");
                }
                break;
            }
            case 46: // DUNGEON_CLEAR / settlement: C2S 53B -> S2C 3B zeros
            // (S100 log req=115). Sent by the client after the last room's
            // op31; then it sends op123 (no reply) and op42 to exit.
            await SendAsync(stream, s, 1, 46, new byte[] { 0, 0, 0 }, "ack-clear46");
            // Tutorial complete: op46 only arrives after the LAST room
            // (Room==3) of the tutorial dungeon 7115 is cleared. A client
            // that exits early (Room<3, e.g. the 2026-11-25 room-1 exit) sends
            // op46 too but must NOT be marked finished, or it could never
            // re-enter the tutorial.
            if (s.DungeonId == 7115 && s.Room == 3) MarkTutorialFinished(s);
            break;
            case 42: // EXIT_DUNGEON: C2S 0B -> town-entry sequence (S100 log
            // req=120): op23 + op24 + op2086 + op1734 + op345 + op561 +
            // op342 (compressed) + op21 + op42 ACK 1B `01`. The client then
            // sends op36, which triggers the full town burst.
            // Backup for the op46 marking above: if the clear packet was
            // somehow missed, exiting the last room of 7115 still counts as
            // a completed tutorial.
            if (s.DungeonId == 7115 && s.Room == 3) MarkTutorialFinished(s);
            var ex23 = S100LogBytes.ExitOp23.ToArray();
            ex23[0] = (byte)s.Selected.Id; // op23 [0] = character Id (S100: 01 for Id=1, 08 for Id=8)
            await SendAsync(stream, s, 0, 23, ex23, "exit-area23");
            var ex24 = S100LogBytes.ExitOp24.ToArray();
            ex24[7] = (byte)s.Selected.Id; // op24 [7] = character Id (S100: 01 for Id=1, 08 for Id=8)
            await SendAsync(stream, s, 0, 24, ex24, "exit-areausers24");
            await SendAsync(stream, s, 0, 2086, S100LogBytes.ExitOp2086.ToArray(), "exit-2086");
            await SendAsync(stream, s, 0, 1734, S100LogBytes.ExitOp1734.ToArray(), "exit-1734");
            await SendAsync(stream, s, 0, 345, S100LogBytes.ExitOp345.ToArray(), "exit-345");
            await SendAsync(stream, s, 0, 561, S100LogBytes.ExitOp561.ToArray(), "exit-561");
            await SendAsync(stream, s, 0, 342, S100LogBytes.QuestSnapshot342Compressed.ToArray(), "exit-snapshot342", compressed: true);
            await SendAsync(stream, s, 0, 21, S100LogBytes.ExitOp21.ToArray(), "exit-questlist21");
            await SendAsync(stream, s, 1, 42, new byte[] { 1 }, "ack-exit42");
            break;
            case 12: // SET_PARTY_INFO: U32 partyId (0 = create)
            {
                if (s.Selected is null) { await SendAsync(stream, s, 1, 12, Packets.Fail(20), "fail-party-noselect"); break; }
                var off = 0;
                var want = Wire.ReadU32(body, ref off);
                var (pid, members) = _parties.Join(want, s.Account!, (uint)s.Selected.Id);
                s.PartyId = pid;
                await SendAsync(stream, s, 1, 12, Packets.Ack(), "ack-party12");
                await SendAsync(stream, s, 0, 9, Packets.PartyInfo(pid, members), "party-info9");
                break;
            }
            case 13: // LEAVE_PARTY
            {
                var left = _parties.Leave(s.PartyId, s.Account ?? "");
                s.PartyId = 0;
                await SendAsync(stream, s, 1, 13, Packets.Ack(), "ack-leave13");
                await SendAsync(stream, s, 0, 9, Packets.PartyInfo(0, left), "party-info9");
                var w = new List<byte>(); Wire.PutU32(w, 0);
                await SendAsync(stream, s, 0, 10, w.ToArray(), "walkout10");
                break;
            }
            case 166: // CALL_PARTY_MEMBER_REALTIME_INFO
            {
                var members = _parties.Members(s.PartyId)
                    .Select(m => (m.Item2, s.X, s.Y)).ToList();
                await SendAsync(stream, s, 0, 153, Packets.PartyRealtime(s.PartyId, members), "party-realtime153");
                break;
            }
            case 1430: // CHECK_NAME (same shape as op1436). S100 log request=19:
            // C2S "123456" (06 00 00 00 + 123456), S2C 01 + the same
            // [u32 len][name] (11B). The client sends both op1436 and op1430
            // to validate the adventure-group name; without this reply it
            // keeps retrying and Set stays dead.
            {
                var off = 0;
                var len = (int)Wire.ReadU32(body, ref off);
                if (len < 0 || off + len > body.Length) { await SendAsync(stream, s, 1, 1430, Packets.Fail(1), "fail-check-name1430"); break; }
                var name = System.Text.Encoding.GetEncoding(54936).GetString(body, off, len);
                _log.Write($"check-name1430 account={s.Account} name={name}");
                var ack = new List<byte> { 1 };
                Wire.PutU32(ack, (uint)len);
                ack.AddRange(System.Text.Encoding.GetEncoding(54936).GetBytes(name));
                await SendAsync(stream, s, 1, 1430, ack.ToArray(), "ack-check-name1430");
                break;
            }
            case 1436: // CHECK_ADVENTURE_GROUP_NAME: [u32 len][GBK name]. S100 log
            // request=18: C2S "123456" (06 00 00 00 + 123456), S2C 01 + the
            // same [u32 len][name] (11B). The client sends this to validate the
            // adventure-group name before the Set button works; without the
            // reply it retries every second and Set does nothing.
            {
                var off = 0;
                var len = (int)Wire.ReadU32(body, ref off);
                if (len < 0 || off + len > body.Length) { await SendAsync(stream, s, 1, 1436, Packets.Fail(1), "fail-check-name"); break; }
                var name = System.Text.Encoding.GetEncoding(54936).GetString(body, off, len);
                _log.Write($"check-adventure-group-name account={s.Account} name={name}");
                var ack = new List<byte> { 1 };
                Wire.PutU32(ack, (uint)len);
                ack.AddRange(System.Text.Encoding.GetEncoding(54936).GetBytes(name));
                await SendAsync(stream, s, 1, 1436, ack.ToArray(), "ack-check-name1436");
                break;
            }
            case 684: // CREATE_ADVENTURE_GROUP: [u32 len][GBK name]. S100 log
            // request=32: C2S "test" (04 00 00 00 + test), S2C 01. The client
            // prompts for the adventure-group (冒险团) name on a fresh account
            // before the first character is created; the server acks 01.
            {
                var off = 0;
                var len = (int)Wire.ReadU32(body, ref off);
                if (len < 0 || off + len > body.Length) { await SendAsync(stream, s, 1, 684, Packets.Fail(1), "fail-adventure-group"); break; }
                var name = System.Text.Encoding.GetEncoding(54936).GetString(body, off, len);
                s.AdventureGroup = name;
                _store.SetAdventureGroup(s.Account!, name);
                _log.Write($"adventure-group account={s.Account} name={name}");
                await SendAsync(stream, s, 1, 684, new byte[] { 1 }, "ack-adventure-group");
                break;
            }
            case 1715: // HEARTBEAT echo. S100 log: C2S 17B, S2C 5B = 01 + the
            // client's 3-byte counter at body[13..16] + 00 (two verified pairs:
            // 79FF4E -> 0179FF4E00, 84264F -> 0184264F00). Sent ~every 10s.
            {
                if (body.Length >= 16)
                    await SendAsync(stream, s, 1, 1715, new byte[] { 1, body[13], body[14], body[15], 0 }, "heartbeat1715");
                break;
            }
            case 1314: // fire-and-forget opening packets: S100 sends no reply
            case 1256: // to any of these (verified: zero S2C in the S100 log).
            case 585:
            case 433:
            case 1929:
            case 1959:
            case 1957:
            case 1270:
                break;
            case 105: // GATHERING_PARTY_STATUS
                await SendAsync(stream, s, 0, 9, Packets.PartyInfo(s.PartyId, _parties.Members(s.PartyId)), "party-info9");
                break;
            case 197: // C2S 44B -> S2C class-0 op343 3B `01 00 04`. S100
                // fresh log requests 44 and 221: both C2S bodies identical,
                // both replies `010004`. Body not parsed (no field evidence).
                await SendAsync(stream, s, 0, 343, new byte[] { 1, 0, 4 }, "ack-197-op343");
                break;
            default:
                _log.Write($"game unknown opcode={op} from={remote} account={s.Account ?? "-"} body={body.Length} (no reply)");
                break;
        }
    }
}

// C2S LOGIN body (op 1). The real S4 client sends no password: a sequence of
// [u32 LE length][bytes] blobs — Mid (printable ASCII, 1-30), one unknown byte,
// launcher game signature, website byte, numeric blob, TenBount (512B),
// version front/back/packed (u32 each), server group (u16) — then opaque tail
// bytes the server ignores. Admission is by Mid only; the other fields are
// parsed and logged, never strictly validated. Layout proven by the old
// server's live play (town entry); the S100 log carries no C2S LOGIN request.
public sealed record LoginRequest(
    string MidText,
    string GameSignature,
    byte WebSite,
    uint VersionFront,
    uint VersionBack,
    uint PackedVersion,
    ushort ServerGroup)
{
    public static LoginRequest Parse(byte[] body)
    {
        if (body.Length == 0 || body.Length > 1048576)
            throw new InvalidDataException("Invalid LOGIN body size.");
        var off = 0;
        var mid = ReadBlobAscii(body, ref off, "account", 1, 30);
        foreach (var c in mid)
            if (c < 0x21 || c > 0x7e)
                throw new InvalidDataException("LOGIN account is not printable ASCII.");
        off += 1; // unknown byte
        var signature = ReadBlobAscii(body, ref off, "game signature", 0, 64);
        var webSite = ReadByte(body, ref off);
        _ = ReadBlob(body, ref off, "numeric blob");
        var tenBount = ReadBlob(body, ref off, "TenBount blob");
        if (tenBount.Length != 512)
            throw new InvalidDataException("LOGIN TenBount blob must be 512 bytes.");
        var versionFront = ReadU32(body, ref off);
        var versionBack = ReadU32(body, ref off);
        var packedVersion = ReadU32(body, ref off);
        var serverGroup = ReadU16(body, ref off);
        return new LoginRequest(mid, signature, webSite, versionFront, versionBack, packedVersion, serverGroup);
    }

    private static byte[] ReadBlob(byte[] body, ref int off, string name, int minLength = 0, int maxLength = int.MaxValue)
    {
        var len = ReadU32(body, ref off);
        if (len < minLength || len > maxLength || off + len > body.Length)
            throw new InvalidDataException($"Invalid LOGIN {name} length {len}.");
        var value = body.AsSpan(off, (int)len).ToArray();
        off += (int)len;
        return value;
    }

    private static string ReadBlobAscii(byte[] body, ref int off, string name, int minLength, int maxLength) =>
        System.Text.Encoding.ASCII.GetString(ReadBlob(body, ref off, name, minLength, maxLength));

    private static byte ReadByte(byte[] body, ref int off)
    {
        if (off >= body.Length) throw new InvalidDataException("LOGIN body truncated.");
        return body[off++];
    }

    private static ushort ReadU16(byte[] body, ref int off)
    {
        if (off + 2 > body.Length) throw new InvalidDataException("LOGIN body truncated.");
        var v = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(off));
        off += 2;
        return v;
    }

    private static uint ReadU32(byte[] body, ref int off)
    {
        if (off + 4 > body.Length) throw new InvalidDataException("LOGIN body truncated.");
        var v = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(off));
        off += 4;
        return v;
    }
}

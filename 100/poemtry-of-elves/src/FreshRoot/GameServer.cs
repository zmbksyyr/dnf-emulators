using System.Collections.Concurrent;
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
    public int Op43Count; // op43 (GET_ITEM pickup) replies sent in this dungeon run
    public HashSet<uint> PickedDrops = new(); // objectKeys already picked up this run (dedup: the client can re-send op43 for the same ground drop; S100 consumes the drop -- CombatProtocolHandler.PickupDungeonDrop / ConsumeDrop -- so a repeat must not grant gold twice)
    public HashSet<uint> RoomKills = new(); // distinct actors killed in the current room
    public bool Op31Sent; // S2C op31 (dungeon-clear) already sent this dungeon run
    public uint PartyId;
    // Live TCP stream for cross-session sends (party endpoint distribution).
    // Set in HandleAsync, cleared on disconnect. Writes to a session's
    // stream are serialised by SendLock (own sends + sends from other
    // sessions' handlers must not interleave frames).
    public Stream? Stream;
    public readonly SemaphoreSlim SendLock = new(1, 1);
    // UDP endpoint reported by this session (C2S op2 SET_UDP_IP_PORT),
    // null until reported. See PartyUdp.cs for the evidence.
    public PartyUdp.UdpEndpoint? UdpEndpoint;
    // Last noti 26 host slot sent to this session (PublishHost dedup).
    public byte? LastUdpHostSlot;
    // Accepted quests, per character. Loaded from the character's
    // persisted state on select (case 4) -- NOT a hardcoded pair:
    // the old default {3145, 9758} told every fresh character it had
    // already accepted both quests, so op561 (the ACTIVE list) was
    // wrong for new characters and op21 (the AVAILABLE list) was fed
    // the wrong source. New characters start empty; the store's
    // migration covers the one pre-fix character (Id=3 Lv.4).
    public List<uint> AcceptedQuests = new();
    public ushort Seq;
}

public sealed class GameServer
{
    private readonly AppConfig _cfg;
    private readonly CharStore _store;
    // Online character registry for the GM offline rules (and the
    // multiplayer design P1). A session registers its selected character
    // on op4 select and unregisters on op3 exit-to-select and on
    // disconnect. "Online" = registered here; "in dungeon" = the
    // session's Phase is Dungeon. Gold/cera/level/quest-complete/
    // quest-uncomplete require offline; fatigue may be changed while
    // online in town but not inside a dungeon.
    private readonly ConcurrentDictionary<int, GameSession> _online = new();

    public bool IsOnline(int charId) => _online.ContainsKey(charId);
    public bool IsInDungeon(int charId) => _online.TryGetValue(charId, out var s) && s.Phase == "Dungeon";

    private void RegisterOnline(GameSession s)
    {
        if (s.Selected is null) return;
        _online[s.Selected.Id] = s;
    }

    private void UnregisterOnline(GameSession s)
    {
        foreach (var kv in _online)
            if (ReferenceEquals(kv.Value, s)) _online.TryRemove(kv.Key, out _);
    }

    private readonly FileLog _log;
    private readonly PartyHub _parties = new();
    private int _peerCounter;
    // Launcher auth pending login (AuthHttpHost). Null when the server was
    // started without the auth endpoint (e.g. unit/probe paths that build
    // a GameServer directly); then every session is "local" as before.
    private readonly AuthPending? _pending;

    public GameServer(AppConfig cfg, CharStore store, FileLog log, AuthPending? pending = null)
    {
        _cfg = cfg; _store = store; _log = log; _pending = pending;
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
            session.Stream = stream;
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
                // The client never sends a Mid in a game packet, so without
                // a launcher login the session defaults to the single
                // "local" account (the S100 server's own default; its
                // local-session.json says accountId "local") and is authed
                // from connect. With a launcher login (POST /auth/login on
                // 127.0.0.1:5052, valid 60s, one-time), the session takes
                // that Mid as its account instead. The account is the
                // identity: whoever presents the Mid+password gets that
                // account's own character list.
                string account = "local";
                if (_pending is not null && _pending.TryTake(out var mid))
                {
                    account = mid;
                    _log.Write($"DIAG session-account mid={mid} from=pending-login");
                }
                session.Account = account;
                session.Authed = true;
                _store.EnsureAccount(account);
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
            finally { session.Stream = null; UnregisterOnline(session); }
        }
    }

    private async Task SendAsync(Stream stream, GameSession s, byte cls, ushort op, byte[] body, string what, bool compressed = false)
    {
        // Serialise all writes to this session's stream: the session's own
        // handler and other sessions' handlers (party endpoint distribution)
        // can otherwise interleave frames on the same socket.
        await s.SendLock.WaitAsync();
        try
        {
            ushort seq = compressed ? (ushort)0 : s.Seq++;
            var frame = Wire.EncodeServer(cls, op, seq, body, compressed);
            _log.LogOp("S2C", "game", op, body.Length, what + (compressed ? " compressed seq=0" : $" seq={seq}"));
            await stream.WriteAsync(frame);
        }
        finally { s.SendLock.Release(); }
    }

    // Send a frame to another session (party endpoint distribution). The
    // target may have disconnected mid-send; a failed write is logged
    // and skipped instead of killing the sender's session.
    private async Task SendToSessionAsync(GameSession target, byte cls, ushort op, byte[] body, string what)
    {
        var stream = target.Stream;
        if (stream is null) return;
        try
        {
            await SendAsync(stream, target, cls, op, body, what);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            _log.Write($"DIAG udp-send-to char={target.Selected?.Id} op={op} failed: {ex.Message}");
        }
    }

    // Distribute UDP endpoints to party members (RefreshEndpoints,
    // PartyProtocolHandler.cs:609-642). Triggered by an op2 report.
    // For each member: noti 11 with the OTHER members' endpoints
    // (PortWord > 0 only, at most 4 peers), battle-aware (same dungeon,
    // or both out of any run); noti 26 host slot (leader = lowest slot
    // in the same context), only when it changed for that member.
    // Members without a live session are skipped. No loopback check:
    // remote parties are allowed by design (see PartyUdp.cs policy note).
    private async Task RefreshPartyEndpointsAsync(GameSession reporter)
    {
        if (reporter.PartyId == 0) return;
        var members = _parties.Members(reporter.PartyId);
        if (members.Count == 0) return;
        foreach (var (_, charId) in members)
        {
            if (!_online.TryGetValue((int)charId, out var target) || target.Stream is null) continue;
            var peers = new List<(ushort, PartyUdp.UdpEndpoint, uint, byte)>();
            foreach (var (_, c2) in members)
            {
                if (c2 == charId) continue;
                if (!_online.TryGetValue((int)c2, out var ms) || ms.UdpEndpoint is null) continue;
                var ep = ms.UdpEndpoint;
                if (ep.PortWord == 0) continue;
                if (!SameUdpContext(target, ms)) continue;
                if (ms.Peer == 0) continue; // NetworkIdentity must be != 0
                peers.Add(((ushort)c2, ep, (uint)ms.Peer, PartyUdp.DefaultStamina));
                if (peers.Count >= 4) break; // noti 11 count is 1..4
            }
            if (peers.Count > 0)
                await SendToSessionAsync(target, 0, 11, PartyUdp.BuildPeers11(peers), "udp-peers-11");
            var hostSlot = HostSlotFor(target, members);
            if (target.LastUdpHostSlot != hostSlot)
            {
                target.LastUdpHostSlot = hostSlot;
                await SendToSessionAsync(target, 0, 26, PartyUdp.BuildHost26(hostSlot), "udp-host-26");
            }
        }
    }

    // Same UDP context: both in the same dungeon run, or both out of any
    // run (town). Maps the decompile's battle filter (same PartyBattle,
    // or both Run == null) onto FreshRoot's Phase/DungeonId.
    private static bool SameUdpContext(GameSession a, GameSession b)
    {
        var aDung = a.Phase == "Dungeon";
        var bDung = b.Phase == "Dungeon";
        if (aDung != bDung) return false;
        if (aDung && a.DungeonId != b.DungeonId) return false;
        return true;
    }

    // Host slot for a member: index of the first party member in the same
    // UDP context (0 = party leader in town; lowest slot among dungeon
    // participants in a dungeon). Matches PublishHost's "lowest slot
    // among participants" for the battle case.
    private byte HostSlotFor(GameSession target, List<(string Account, uint CharId)> members)
    {
        for (byte i = 0; i < members.Count && i <= 3; i++)
        {
            var (_, c) = members[i];
            if (!_online.TryGetValue((int)c, out var ms)) continue;
            if (SameUdpContext(target, ms)) return i;
        }
        return 0;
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

    // Persists the session's accepted quest list to the selected
    // character's state_json and refreshes the session/roster copy,
    // mirroring MarkTutorialFinished. Called on accept (op31) and
    // finish (op34) so the list survives logout/restart -- without
    // this the client forgets every accepted quest on re-login and
    // shows 3145 as "click to accept" again.
    private void PersistAcceptedQuests(GameSession s)
    {
        if (s.Selected is null || s.Account is null) return;
        var updated = _store.SetAcceptedQuests(s.Account, s.Selected.Id, s.AcceptedQuests);
        if (updated is null) { _log.Write($"DIAG persist-quests FAILED char={s.Selected.Id} name={s.Selected.Name}"); return; }
        s.Selected = updated;
        var idx = s.Roster.FindIndex(c => c.Id == updated.Id);
        if (idx >= 0) s.Roster[idx] = updated;
    }

    // Available SP for a session at the given level: total SP earned
    // (PVF sptable, CharStore.TotalSpForLevel) minus SP spent on skill
    // training (CharStore.GetSpSpent). The level is passed explicitly
    // because after AddExp the session row may still carry the old
    // level; sp_spent is read from the row's state_json (unchanged by
    // a level-up). Before the BUY_SKILL fix this was just
    // TotalSpForLevel(level) -- the old code assumed no spending.
    private static int AvailableSp(GameSession s, int level) =>
        (int)Math.Max(0, CharStore.TotalSpForLevel(level) - (s.Selected is null ? 0 : CharStore.GetSpSpent(s.Selected)));

    // The character's learned skills as op19 (slot, skillId, level)
    // entries, ordered by slot. Built from the stored state (CharStore.
    // GetSkills, migrated to the 7 initial skills for pre-fix chars);
    // a null selection falls back to the initial set (probe/roster).
    private static List<(int Slot, int Skill, int Level)> SkillList(GameSession s)
    {
        if (s.Selected is null) return Packets.DefaultSkills.Select(d => ((int)d.Slot, (int)d.Skill, (int)d.Level)).ToList();
        var map = CharStore.GetSkills(s.Selected);
        return map.OrderBy(kv => kv.Value.Slot).Select(kv => (kv.Value.Slot, kv.Key, kv.Value.Level)).ToList();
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
    // Mode0 (op2-637) Summary: fixed 14-slot array (actorSlots 0-13,
    // count at [160], 25B/row from [161]). Slot 13 is the shoulder;
    // the template leaves it empty (0xFFFFFFFF). Fill it with the
    // character's shoulder so the summary carries it. (Jacket/pants/
    // belt/shoes, actorSlots 14/15/16/18, are outside Mode0's range by
    // S100 design -- they ride on Mode1, op2-549.)
    private static void FillMode0Shoulder(byte[] b, GameSession s)
    {
        if (s.Selected is null) return;
        var shoulder = CharStore.GetEquipment(s.Selected).FirstOrDefault(e => e.EquipSlot == 12);
        if (shoulder.ItemId == 0) return;
        var sb = BitConverter.GetBytes(shoulder.ItemId);
        Array.Copy(sb, 0, b, 487, 4);
    }

    private byte[] UserInfo637For(GameSession s, byte phase)
    {
        var b = S100LogBytes.TownUserInfo637.ToArray();
        var id = (ushort)(s.Selected?.Id ?? 0);
        b[145] = (byte)(id & 0xFF);
        b[146] = (byte)(id >> 8);
        var level = (byte)(s.Selected?.Level ?? 1);
        b[15] = level;
        b[157] = level;
        FillMode0Shoulder(b, s);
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
        FillMode0Shoulder(b, s);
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
        // Mode1 rebuilt with the character's full starter 6 (count 3->6,
        // 894B): the template's 3 rows (weapon/jacket/pants) gain the
        // shoulder, belt and shoes. Id patch [26..27] as before.
        var equip = s.Selected is null ? CharStore.StarterEquipmentForJob(0) : CharStore.GetEquipment(s.Selected);
        var b = Packets.Mode1WithEquipment(equip, S100LogBytes.DungeonOp2_549);
        var id = (ushort)(s.Selected?.Id ?? 0);
        b[26] = (byte)(id & 0xFF);
        b[27] = (byte)(id >> 8);
        _log.Write($"DIAG dungeon-userinfo549 id={id} name={s.Selected?.Name} equip={equip.Count}");
        return b;
    }

    // Town op2-549 (S100LogBytes.TownUserInfo549, sent by TownBurstAsync)
    // is Mode1: [26..27] is the character Id (U16LE). S100 town 549
    // [26..27]=01 00 (Id=1); FreshRoot's town 549 was never patched
    // (left at template 1 while op24 carried the real Id). Write the
    // real Id here so town 549 matches op24/ACK/op2-637.
    private byte[] TownUserInfo549For(GameSession s)
    {
        // Mode1 rebuilt with the character's full starter 6 (count 3->6,
        // 894B): the template's 3 rows (weapon/jacket/pants) gain the
        // shoulder, belt and shoes. Id patch [26..27] as before.
        var equip = s.Selected is null ? CharStore.StarterEquipmentForJob(0) : CharStore.GetEquipment(s.Selected);
        var b = Packets.Mode1WithEquipment(equip, S100LogBytes.TownUserInfo549);
        var id = (ushort)(s.Selected?.Id ?? 0);
        b[26] = (byte)(id & 0xFF);
        b[27] = (byte)(id >> 8);
        _log.Write($"DIAG town-userinfo549 id={id} name={s.Selected?.Name} equip={equip.Count}");
        return b;
    }

    // Dynamic FATIGUE (noti 36) body for the session's character:
    // used = limit - remaining, limit = 156. Replaces the static
    // S100LogBytes.Fatigue10 template (used=0 always).
    private static byte[] FatiguePacketFor(GameSession s)
    {
        var remaining = s.Selected is null ? 156 : CharStore.GetFatigue(s.Selected);
        var limit = s.Selected is null ? 156 : CharStore.GetFatigueLimit(s.Selected);
        return Packets.Fatigue(limit - remaining, limit);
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
        await SendAsync(stream, s, 0, 36, FatiguePacketFor(s), "select-fatigue36");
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
        // op561 is the ACCEPTED quest list (QuestPackets.Active), NOT a
        // zero placeholder: the old `new byte[4]` told the client 0
        // quests accepted, so right after select the client showed the
        // already-accepted 3145 as "click to accept" and hid Mirkwood
        // (quest-connected to 3145). Send the session's real list.
        _log.Write($"DIAG select-quest561 id={s.Selected?.Id} active=[{string.Join(",", s.AcceptedQuests)}]");
        await SendAsync(stream, s, 0, 561, Packets.ActiveQuestList(s.AcceptedQuests), "select-quest561");
        await SendAsync(stream, s, 0, 342, S100LogBytes.QuestSnapshot342Compressed.ToArray(), "select-snapshot342", compressed: true);
        // Dynamic quest list (was the static SelectOp21, whose level
        // fields are frozen at 1): a Lv.2 character got told level 1.
        // op21 is the AVAILABLE list (what can be accepted), NOT the
        // accepted list -- that is op561 (Active). Send the available
        // quests with the character's actual level.
        await SendAsync(stream, s, 0, 21, Packets.QuestList(s.Selected?.Level ?? 1, Packets.AvailableQuestIds), "select-questlist21");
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
        var op23 = Packets.UserArea((uint)(s.Selected?.Id ?? 0), s.Town, s.Area, s.X, s.Y, s.Dir);
        _log.Write($"DIAG op23-layout id={s.Selected?.Id} town={s.Town} area={s.Area} x={s.X} y={s.Y} bytes={BitConverter.ToString(op23)}");
        await SendAsync(stream, s, 0, 23, op23, "town-area23");
        await SendAsync(stream, s, 0, 24, Packets.AreaUsersSelf(s.Town, s.Area, (uint)(s.Selected?.Id ?? 0), s.X, s.Y, s.Dir), "town-areausers24");
        await SendAsync(stream, s, 0, 9, S100LogBytes.TownParty9.ToArray(), "town-party9");
        await SendAsync(stream, s, 0, 105, S100LogBytes.TownParty105.ToArray(), "town-party105");
        await SendAsync(stream, s, 0, 2, UserInfo637For(s, phase: 2), "town-userinfo637");
        await SendAsync(stream, s, 0, 13, Packets.ItemHead13(), "town-item13-head");
        await SendAsync(stream, s, 0, 1437, S100LogBytes.Town1437.ToArray(), "town-1437");
        await SendAsync(stream, s, 0, 13, Packets.ItemContainer13(47), "town-item13-c47");
        await SendAsync(stream, s, 0, 2, TownUserInfo549For(s), "town-userinfo549");
        // Town main inventory (op13 type 0): built from the character's
        // real stored gold + stored backpack (gold/coin/HP-potion plus
        // anything bought in the cash shop). NO equipment rows -- the 6
        // starter items used to be appended here (and to the dungeon
        // op13), which put a second set of the same gear into the
        // backpack (user 2026-11-26: "装备你多给我发一套"). The equipped
        // display rides on op2-549 (Mode1WithEquipment) + op2-637
        // (shoulder), exactly as in the S100 log, whose op13 has no
        // equipment rows and whose panel still shows the gear.
        uint townGold = s.Selected is null ? 0 : (uint)Math.Max(0, CharStore.GetGold(s.Selected));
        var townInv = s.Selected is null ? new List<(int Slot, long ItemId, long Count)>() : CharStore.GetInventory(s.Selected);
        await SendAsync(stream, s, 0, 13, Packets.ItemMain13Town(townGold, townInv), "town-item13-main");
        _log.Write($"DIAG town-item13-main id={s.Selected?.Id} count={2 + townInv.Count + (townInv.Any(i => i.ItemId == 8474) ? 0 : 1)} gold={townGold} (no equip rows, equipped stays in op2)");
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
        await SendAsync(stream, s, 0, 19, Packets.SkillInfoTown(AvailableSp(s, s.Selected?.Level ?? 1), SkillList(s)), "town-skill19");
        await SendAsync(stream, s, 0, 120, S100LogBytes.TownOp120Noti.ToArray(), "town-noti120");
        await SendAsync(stream, s, 0, 1361, S100LogBytes.Town1361.ToArray(), "town-1361");
        await SendAsync(stream, s, 0, 172, S100LogBytes.Town172.ToArray(), "town-172");
        await SendAsync(stream, s, 0, 174, S100LogBytes.Town174.ToArray(), "town-174");
        await SendAsync(stream, s, 0, 528, S100LogBytes.Town528.ToArray(), "town-528");
        await SendAsync(stream, s, 0, 473, S100LogBytes.Town473.ToArray(), "town-473");
        // WorldTree state (noti 2163, 238B, initial all-zero). S100's
        // town sends N2163 after publishing the event catalog (regression
        // test); FreshRoot never sent it, so the client opens the 9758
        // WorldTree entry-quest popup with no WorldTree state and faults
        // (0xC0000005 reading 0x100000008). Send it at the end of the
        // town burst so the state exists before any 9758 popup opens.
        _log.Write($"DIAG town-worldtree2163 id={s.Selected?.Id} bytes=238");
        await SendAsync(stream, s, 0, 2163, Packets.WorldTreeState(), "town-worldtree2163");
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
            case 2: // C2S op2 31B = SET_UDP_IP_PORT endpoint report (S100 log
            // req=56, dungeon) -> S2C op2 class=1 1B `01`. The 31B body is
            // the client's UDP endpoint (PartyUdp.ParseReport); it is stored
            // on the session and distributed to party members as noti 11
            // (+ noti 26 host). The class-0 S2C op2 USERINFO (637B/549B)
            // is a different packet. The ACK is sent for any 31B body
            // (existing behaviour); the endpoint is only stored when the
            // report parses.
            {
                if (body.Length == 31)
                {
                    var ep = PartyUdp.ParseReport(body);
                    if (ep is not null)
                    {
                        s.UdpEndpoint = ep;
                        _log.Write($"DIAG udp-report account={s.Account} char={s.Selected?.Id} net={ep.NetworkType} addr0={ep.Address0} addr1={ep.Address1} port={ep.PortWord} mtu={ep.NativeSize}");
                        await RefreshPartyEndpointsAsync(s);
                    }
                    else
                    {
                        _log.Write($"DIAG udp-report-bad body={body.Length} (no endpoint stored)");
                    }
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
                    int oldLevel475 = s.Selected.Level;
                    (lvl475, totExp475) = _store.AddExp(s.Account!, s.Selected.Id, 0);
                    if (lvl475 != oldLevel475)
                        _log.Write($"DIAG exp-levelup id={s.Selected.Id} level={oldLevel475}->{lvl475} totalExp={totExp475}");
                }
                await SendAsync(stream, s, 0, 37, Packets.ExpBody((byte)lvl475, totExp475, (ushort)AvailableSp(s, lvl475)), "op475-exp37");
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
                _log.Write($"DIAG op475 level={lvl475} totalExp={totExp475} advExp={advExpb} sp={AvailableSp(s, lvl475)}");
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
                // A re-select on the same connection replaces the old
                // registration (the old character goes offline).
                UnregisterOnline(s);
                RegisterOnline(s);
                // Starter equipment: characters created before the
                // equipment field existed (the live Id=3 Lv.4) have no
                // gear stored. Grant the per-job 6 here, on select, so
                // the existing character gets its gear on its next login
                // -- not only future new characters (which already carry
                // it from NewState). The grant is by the character's own
                // job (a Swordman gets the greatsword, a Gunner its own
                // weapon); a character that already has equipment is
                // left untouched.
                if (s.Selected is not null && s.Account is not null)
                {
                    var (updated, granted) = _store.EnsureStarterEquipment(s.Account, s.Selected.Id);
                    if (updated is not null) s.Selected = updated;
                    if (granted)
                        _log.Write($"DIAG equip-grant id={s.Selected.Id} job={s.Selected.Job} weapon={CharStore.StarterWeaponForJob(s.Selected.Job)} slots=11-16");
                }
                // Load this character's accepted quests from its
                // persisted state (op561 ACTIVE list + the quest
                // tracker read it; a fresh character has none).
                s.AcceptedQuests = CharStore.GetAcceptedQuests(s.Selected);
                _log.Write($"DIAG select-quests id={s.Selected.Id} accepted=[{string.Join(",", s.AcceptedQuests)}]");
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
                // Fatigue: [11..12] = used (limit - remaining), [13..14] =
                // limit. (S100 CharacterPackets.Select: v = fatigue_limit
                // - fatigue, then U16(Id).U16(v).U16(limit).) Template is
                // used=0/limit=156; overwrite with the character's values.
                if (s.Selected is not null)
                {
                    var fRemaining = CharStore.GetFatigue(s.Selected);
                    var fLimit = CharStore.GetFatigueLimit(s.Selected);
                    var fUsed = fLimit - fRemaining;
                    ack246[11] = (byte)(fUsed & 0xFF);
                    ack246[12] = (byte)(fUsed >> 8);
                    ack246[13] = (byte)(fLimit & 0xFF);
                    ack246[14] = (byte)(fLimit >> 8);
                }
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
                    // Sync server state with the client's flag-31 landing
                    // spot (Seria room, town 38 area 1, 450,234, dir 5).
                    // The client enters town directly after select without
                    // op16/op36, so without this the server still thinks
                    // the character is in area 0 (1677,222) until the
                    // first op36 arrives.
                    s.Town = 38; s.Area = 1; s.X = 450; s.Y = 234; s.Dir = 5;
                    await SendAsync(stream, s, 0, 19, Packets.SkillInfoTown(AvailableSp(s, s.Selected?.Level ?? 1), SkillList(s)), "town-skill19-direct-entry");
                    await SendAsync(stream, s, 0, 13, new byte[] { 2, 8, 0, 0, 0, 0 }, "cargo2-empty-direct-entry");
                    await SendAsync(stream, s, 0, 13, new byte[] { 12, 0, 0, 0, 0, 0, 0, 0, 0 }, "cargo12-empty-direct-entry");
                    _log.Write($"DIAG select-op19-cargo id={ackId} tutorial-finished direct-entry (town op19 + cargo2 + cargo12)");
                }
                break;
            }
            case 7: // RETURN_SELECT_CHARACTER
                s.Selected = null; s.Phase = "CharacterList";
                UnregisterOnline(s);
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
            // noti 53 is the CERA wallet (decompile CharacterPackets.
            // AccountWallet: [U8 1][U32 cera][U32 0][U32 0], NotiPacketType.
            // CERA = 53; S100 live log fresh line 4533 req=28: `01 00000000
            // 00000000 00000000` for a new account). The old code hardcoded
            // cera=0, so GM-sent cera never displayed (user 2026-11-26:
            // "发点券了 没生效" -- store had cera=100000, client was told 0).
            // Now it carries the character's real stored cera.
            await SendAsync(stream, s, 1, 63, new byte[] { 1 }, "ack-63");
            int cera63 = s.Selected is null ? 0 : CharStore.GetCera(s.Selected);
            _log.Write($"DIAG cera53 id={s.Selected?.Id} cera={cera63}");
            await SendAsync(stream, s, 0, 53, Packets.CeraWallet53(cera63), "noti-53");
            break;
            case 64: // BUY_CERASHOP_ITEM: C2S 4+15*count -> S2C class-1 op64
            // 24B (Purchased/Rejected) + noti 53 (cera wallet).
            // EVIDENCE: S4 CSV CmdPacketType BUY_CERASHOP_ITEM = 64; decompile
            // CashPurchaseRequest.ReadCart (body [U8 payment][U8 0][U8 count
            // 1..32][U8 0] + count x 15B rows, row = [U8 0][U8 ability][U8
            // period][U32 commodity][8 zeros], total 4+15*count) and
            // CashShopPackets.Purchased/Rejected (24B, see Packets.cs).
            // Live proof: server log 2026-11-26 22:09:20, C2S op64 body=19
            // account=456789 (one row), and the server had NO case 64, so
            // it logged "unknown opcode=64 (no reply)" and the client
            // waited forever — the shop UI froze (user: 点券购物不生效).
            // Prices come from CashShopCatalog (PVF etc/(r)cerashop.etc:
            // ordinary + package + privilege + premium + visual rows,
            // plus the 38,365-row avatar table whose prices come from
            // each item's own equipment PVF file); only rows with
            // Cera > 0 are sellable.
            // On success the bought item is granted into the backpack
            // (CharStore "inventory", persisted before any packet is
            // sent): a fresh slot gets op916 (new-item), stacking onto
            // an existing slot gets op14 (update) -- decompile
            // InventoryGainPackets.Item; the gain notification is sent
            // between the Purchased ack and noti 53, as in S100's
            // BuyCashShopItem. Rejected errors: 20 unknown/no-cera-price,
            // 11 insufficient-cera (decompile CashShopPackets valid set
            // {4, 10, 11, 20, 21}).
            {
                int count64 = 0;
                uint commodity64 = 0;
                bool malformed64 = body.Length < 4 || body[1] != 0 || body[3] != 0 || body[2] < 1 || body[2] > 32 || body.Length < 4 + 15 * body[2];
                if (!malformed64)
                {
                    count64 = body[2];
                    int o64 = 7; // first row starts at 4, commodity at row offset 3
                    commodity64 = Wire.ReadU32(body, ref o64);
                    // All rows must be the same commodity: FreshRoot prices
                    // the cart from the first row only, so a mixed cart is
                    // rejected rather than charged at the wrong price.
                    for (int r64 = 1; r64 < count64; r64++)
                    {
                        int ro64 = 4 + 15 * r64 + 3;
                        if (Wire.ReadU32(body, ref ro64) != commodity64) { malformed64 = true; break; }
                    }
                }
                int cera64 = s.Selected is null ? 0 : CharStore.GetCera(s.Selected);
                if (malformed64)
                {
                    _log.Write($"DIAG buy-cerashop64-malformed id={s.Selected?.Id} body={body.Length} count={count64} commodity={commodity64} -> Rejected(20)");
                    await SendAsync(stream, s, 1, 64, Packets.CashShopRejected(20, commodity64), "buy-cerashop64-rejected-malformed");
                    await SendAsync(stream, s, 0, 53, Packets.CeraWallet53(cera64), "buy-cerashop64-noti53");
                    break;
                }
                // Ordinary offers first (existing behavior); avatar
                // commodities second. AvatarCashCatalog.Resolve: the
                // row's period must equal the requested PeriodChoice
                // (body[6] of the first row, 1 = 7 days, 2 = 30 days,
                // 3 = permanent), and an ability must be selected
                // (ability byte 255 = none). The price comes from the
                // item's own PVF price table for that period (see
                // CashShopCatalog.AvatarData); all rows of a multi-row
                // cart must agree on period/ability, like the existing
                // same-commodity rule, since the cart is priced from
                // the first row only.
                CashShopCatalog.Offer? offer64 = null;
                if (CashShopCatalog.TryGet(commodity64, out var ordinary64) && ordinary64 is not null)
                {
                    offer64 = ordinary64;
                }
                else if (CashShopCatalog.TryGetAvatar(commodity64, out var avatar64) && avatar64 is not null)
                {
                    int ability64 = body[5];
                    int period64 = body[6];
                    bool avatarMismatch64 = period64 < 1 || period64 > 3 || avatar64.Period != period64 || ability64 == 255;
                    if (!avatarMismatch64)
                    {
                        for (int r64 = 1; r64 < count64; r64++)
                        {
                            int ro64 = 4 + 15 * r64;
                            if (body[ro64 + 1] != ability64 || body[ro64 + 2] != period64) { avatarMismatch64 = true; break; }
                        }
                    }
                    if (avatarMismatch64)
                    {
                        _log.Write($"DIAG buy-cerashop64-avatar-period id={s.Selected?.Id} commodity={commodity64} rowPeriod={avatar64.Period} reqPeriod={period64} ability={ability64} -> Rejected(20)");
                        await SendAsync(stream, s, 1, 64, Packets.CashShopRejected(20, commodity64), "buy-cerashop64-rejected-avatar-period");
                        await SendAsync(stream, s, 0, 53, Packets.CeraWallet53(cera64), "buy-cerashop64-noti53");
                        break;
                    }
                    offer64 = new CashShopCatalog.Offer(avatar64.Item, 1, avatar64.Cera);
                }
                if (offer64 is null)
                {
                    _log.Write($"DIAG buy-cerashop64-unknown id={s.Selected?.Id} commodity={commodity64} count={count64} cera={cera64} -> Rejected(20)");
                    await SendAsync(stream, s, 1, 64, Packets.CashShopRejected(20, commodity64), "buy-cerashop64-rejected-unknown");
                    await SendAsync(stream, s, 0, 53, Packets.CeraWallet53(cera64), "buy-cerashop64-noti53");
                    break;
                }
                if (offer64.Cera <= 0)
                {
                    _log.Write($"DIAG buy-cerashop64-no-cera-price id={s.Selected?.Id} commodity={commodity64} item={offer64.Item} count={offer64.Count} cera={offer64.Cera} -> Rejected(20)");
                    await SendAsync(stream, s, 1, 64, Packets.CashShopRejected(20, commodity64), "buy-cerashop64-rejected-noprice");
                    await SendAsync(stream, s, 0, 53, Packets.CeraWallet53(cera64), "buy-cerashop64-noti53");
                    break;
                }
                long total64 = offer64.Cera * count64;
                if (total64 > cera64)
                {
                    _log.Write($"DIAG buy-cerashop64-insufficient id={s.Selected?.Id} commodity={commodity64} item={offer64.Item} count={count64} price={offer64.Cera} total={total64} cera={cera64} -> Rejected(11)");
                    await SendAsync(stream, s, 1, 64, Packets.CashShopRejected(11, commodity64), "buy-cerashop64-rejected-insufficient");
                    await SendAsync(stream, s, 0, 53, Packets.CeraWallet53(cera64), "buy-cerashop64-noti53");
                    break;
                }
                int newCera64 = (int)(cera64 - total64);
                int grantSlot64 = -1;
                long grantCount64 = 0;
                bool grantIsNew64 = false;
                if (s.Selected is not null && s.Account is not null)
                {
                    var updated64 = _store.SetCera(s.Account, s.Selected.Id, newCera64);
                    if (updated64 is not null)
                    {
                        s.Selected = updated64;
                        var ridx64 = s.Roster.FindIndex(c => c.Id == updated64.Id);
                        if (ridx64 >= 0) s.Roster[ridx64] = updated64;
                    }
                    // Grant the bought item into the backpack: a fresh
                    // slot gets op916 (new-item), stacking onto an
                    // existing slot gets op14 (update) -- decompile
                    // InventoryGainPackets.Item. The grant is persisted
                    // in state_json "inventory" before any packet is
                    // sent, so a disconnect cannot lose it.
                    var grant64 = _store.AddInventoryItem(s.Account, s.Selected.Id, offer64.Item, offer64.Count * count64);
                    if (grant64.Row is not null)
                    {
                        s.Selected = grant64.Row;
                        var ridx64b = s.Roster.FindIndex(c => c.Id == grant64.Row.Id);
                        if (ridx64b >= 0) s.Roster[ridx64b] = grant64.Row;
                        grantSlot64 = grant64.Slot;
                        grantCount64 = grant64.NewCount;
                        grantIsNew64 = grant64.IsNew;
                    }
                }
                _log.Write($"DIAG buy-cerashop64 id={s.Selected?.Id} commodity={commodity64} item={offer64.Item} itemCount={offer64.Count} count={count64} price={offer64.Cera} total={total64} cera={cera64}->{newCera64} -> Purchased");
                _log.Write($"DIAG buy-cerashop64-item-granted commodity={commodity64} item={offer64.Item} count={offer64.Count * count64} slot={grantSlot64} slotCount={grantCount64} isNew={grantIsNew64}");
                // Purchased counters follow the decompile's
                // CommerceProtocolHandler.BuyCashShopItem: a single-item
                // cart is acked (0, 0); a multi-row cart is acked
                // (rows, rows) once, instead of one ack per row.
                int purchasedTotal64 = count64 == 1 ? 0 : count64;
                int purchasedCompleted64 = count64 == 1 ? 0 : count64;
                await SendAsync(stream, s, 1, 64, Packets.CashShopPurchased(commodity64, purchasedTotal64, purchasedCompleted64), "buy-cerashop64-purchased");
                // Gain notification order follows S100's BuyCashShopItem:
                // Purchased ack, then the inventory gain (op916/op14),
                // then the cera wallet (noti 53).
                if (grantSlot64 >= 0)
                {
                    if (grantIsNew64)
                        await SendAsync(stream, s, 0, 916, Packets.NewItem916(grantSlot64, offer64.Item, grantCount64), "buy-cerashop64-noti916");
                    else
                        await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(grantSlot64, offer64.Item, grantCount64), "buy-cerashop64-noti14");
                }
                await SendAsync(stream, s, 0, 53, Packets.CeraWallet53(newCera64), "buy-cerashop64-noti53");
                break;
            }
            case 120: // REQUEST_BLACKLIST: S100 replies class-1 op120 3B 01 00 00
                // (log requests 40 and 125, empty C2S body). NOT a town trigger.
                await SendAsync(stream, s, 1, 120, new byte[] { 1, 0, 0 }, "ack-blacklist120");
                break;
            case 485: // REQUEST_CHARAC_SKILL_INFO: town uses the town
                // op19 variant (skill 174 Lv.2), dungeon the dungeon one.
                // SP (inner field1) comes from the character's level.
                int sp485 = AvailableSp(s, s.Selected?.Level ?? 1);
                await SendAsync(stream, s, 0, 19, s.Phase == "Town" ? Packets.SkillInfoTown(sp485, SkillList(s)) : Packets.SkillInfo(sp485, SkillList(s)), "skill19-on-485");
                break;
            case 29: // BUY_SKILL: C2S 15B (client log 2026-11-26 10:23
                // `0002050000012E00000100A2200B7D`, 10:24
                // `00022E0000010500000100061F0479`): [U8 tree][U8 count]
                // then count rows of [U16LE skillId][U8 refund 0=learn]
                // [U8 levels], then [U8 mode], then 4 trailing bytes
                // (decompile SkillTrainingRequest.Read: body length =
                // 3+4*count or +4). FreshRoot had NO case 29, so the
                // client waited for an S2C op29 ack + updated op19 and
                // got nothing -- "学习" did nothing. S100 reply
                // (SkillProtocolHandler.TrainSkills): success = S2C op29
                // class 1 (SkillTrainingPackets.Success) + S2C op19
                // class 0 (ScenePackets.Skills); failure = op29 class 1
                // 3B [0][U16 code] (code 217 for a training error).
                // Training requires a selected character in town
                // (AllowsSkillTraining); costs/caps/prereqs come from
                // the PVF-extracted SkillCatalog (job 0 Swordman only;
                // TP skills rejected, TP is 0 below Lv.50).
            {
                async Task FailBuySkill(ushort code, string why)
                {
                    _log.Write($"DIAG buy-skill29 FAIL id={s.Selected?.Id} code={code} {why}");
                    await SendAsync(stream, s, 1, 29, Packets.BuySkillFail(code), "buy-skill29-fail");
                    // Resync the client's SP display. The client deducts SP
                    // optimistically when the user clicks 学习; on a server
                    // FAIL it does not restore the display on its own, so a
                    // failed learn left the panel showing SP already spent
                    // (user 2026-11-26: "失败还扣 SP"). The server never
                    // deducts SP on FAIL (no SetSkillsAndSpSpent here), so
                    // re-send op19 with the true available SP and the panel
                    // snaps back to the server value.
                    if (s.Selected is not null)
                        await SendAsync(stream, s, 0, 19, Packets.SkillInfoTown(AvailableSp(s, s.Selected.Level), SkillList(s)), "buy-skill29-fail-resync19");
                }
                if (s.Selected is null || s.Account is null) { await FailBuySkill(217, "no-selected-character"); break; }
                if (s.Phase != "Town") { await FailBuySkill(217, $"not-in-town phase={s.Phase}"); break; }
                if (s.Selected.Job != 0) { await FailBuySkill(217, $"unsupported-job job={s.Selected.Job}"); break; }
                if (body.Length < 3) { await FailBuySkill(217, $"body-too-short len={body.Length}"); break; }
                int tree = body[0];
                int count = body[1];
                if (tree != 0) { await FailBuySkill(217, $"unsupported-tree tree={tree}"); break; }
                if (count <= 0 || count > 20) { await FailBuySkill(217, $"bad-count count={count}"); break; }
                if (body.Length < 2 + 4 * count + 1) { await FailBuySkill(217, $"body-too-short len={body.Length} count={count}"); break; }
                int mode = body[2 + 4 * count];
                if (mode != 0 && mode != 1 && mode != 3) { await FailBuySkill(217, $"unsupported-mode mode={mode}"); break; }
                int charLevel = s.Selected.Level;
                var skills = CharStore.GetSkills(s.Selected);
                long spSpent = CharStore.GetSpSpent(s.Selected);
                long availSp = CharStore.TotalSpForLevel(charLevel) - spSpent;
                var planned = new List<(int Skill, int NewLevel, int Slot, long Cost)>();
                var usedSlots = new HashSet<int>(skills.Values.Select(v => v.Slot));
                long totalCost = 0;
                string? failWhy = null;
                for (int i = 0; i < count; i++)
                {
                    int off = 2 + 4 * i;
                    int skillId = body[off] | (body[off + 1] << 8);
                    int refund = body[off + 2];
                    int levels = body[off + 3];
                    if (refund != 0) { failWhy = $"refund-not-supported skill={skillId}"; break; }
                    if (levels <= 0) { failWhy = $"bad-levels skill={skillId} levels={levels}"; break; }
                    var def = SkillCatalog.Swordman.TryGetValue(skillId, out var d) ? d : null;
                    if (def is null) { failWhy = $"unknown-skill skill={skillId}"; break; }
                    if (def.UsesTp) { failWhy = $"tp-skill skill={skillId}"; break; }
                    int cur = skills.TryGetValue(skillId, out var curV) ? curV.Level : 0;
                    int newLevel = cur + levels;
                    int cap = SkillCatalog.Cap(def, charLevel);
                    if (newLevel > cap) { failWhy = $"over-cap skill={skillId} new={newLevel} cap={cap} charLevel={charLevel}"; break; }
                    // Prereq is a flat int[] of [skillId, level] pairs.
                    for (int p = 0; p + 1 < def.Prereq.Length; p += 2)
                    {
                        int preId = def.Prereq[p];
                        int preLevel = def.Prereq[p + 1];
                        int preCur = skills.TryGetValue(preId, out var preV) ? preV.Level : 0;
                        if (preCur < preLevel) { failWhy = $"prereq skill={skillId} needs {preId}>={preLevel} have={preCur}"; break; }
                    }
                    if (failWhy is not null) break;
                    long cost = 0;
                    for (int r = cur + 1; r <= newLevel; r++) cost += SkillCatalog.Cost(def, r);
                    int slot;
                    if (skills.TryGetValue(skillId, out var ex)) slot = ex.Slot;
                    else
                    {
                        try { slot = SkillCatalog.AllocateSlot(usedSlots, def.Active); }
                        catch (InvalidDataException) { failWhy = $"no-free-slot skill={skillId}"; break; }
                    }
                    usedSlots.Add(slot);
                    planned.Add((skillId, newLevel, slot, cost));
                    totalCost += cost;
                }
                if (failWhy is not null) { await FailBuySkill(217, failWhy); break; }
                if (totalCost > availSp) { await FailBuySkill(217, $"insufficient-sp need={totalCost} have={availSp}"); break; }
                foreach (var (skillId, newLevel, slot, _) in planned)
                    skills[skillId] = (newLevel, slot);
                long newSpSpent = spSpent + totalCost;
                var updated = _store.SetSkillsAndSpSpent(s.Account, s.Selected.Id, skills, newSpSpent);
                if (updated is null) { await FailBuySkill(217, "persist-failed"); break; }
                s.Selected = updated;
                var ridx = s.Roster.FindIndex(c => c.Id == updated.Id);
                if (ridx >= 0) s.Roster[ridx] = updated;
                int availAfter = (int)Math.Max(0, CharStore.TotalSpForLevel(charLevel) - newSpSpent);
                var changed = planned.Select(p => (p.Slot, p.Skill, p.NewLevel)).ToList();
                _log.Write($"DIAG buy-skill29 OK id={s.Selected.Id} tree={tree} mode={mode} changed=[{string.Join(",", changed.Select(c => $"{c.Skill}->{c.NewLevel}"))}] cost={totalCost} sp={availAfter} (was {availSp})");
                await SendAsync(stream, s, 1, 29, Packets.BuySkillAck(tree, availAfter, 0, changed, mode), "buy-skill29-ack");
                await SendAsync(stream, s, 0, 19, Packets.SkillInfoTown(availAfter, SkillList(s)), "buy-skill29-skill19");
                break;
            }
            case 31: // ACCEPT_QUEST: C2S body [u16 op][u16 questId] (log req127: 1F00490C)
            {
                var off = 2; // skip the echoed opcode
                var qid = Wire.ReadU16(body, ref off);
                if (!s.AcceptedQuests.Contains(qid)) s.AcceptedQuests.Add(qid);
                PersistAcceptedQuests(s);
                await SendAsync(stream, s, 1, 31, Packets.AcceptQuestAck(qid), "ack-accept31");
                await SendAsync(stream, s, 0, 345, new byte[20], "quest-zero345");
                // op561 = the whole ACTIVE list, not just the newly
                // accepted quest: S100's Active is built from ALL of
                // c.ActiveQuests, so a character holding 3145 who then
                // accepts 9758 must get both in op561, not just 9758.
                _log.Write($"DIAG accept-quest561 id={s.Selected?.Id} quest={qid} active=[{string.Join(",", s.AcceptedQuests)}]");
                await SendAsync(stream, s, 0, 561, Packets.ActiveQuestList(s.AcceptedQuests), "quest-active561");
                await SendAsync(stream, s, 0, 342, S100LogBytes.QuestSnapshot342Compressed.ToArray(), "quest-snapshot342", compressed: true);
                await SendAsync(stream, s, 0, 21, Packets.QuestList(s.Selected?.Level ?? 1, Packets.AvailableQuestIds), "quest-list21");
                break;
            }
            case 32: // GIVEUP_QUEST: C2S body [u16 op][u16 questId] (live
                // 2026-11-26 11:35:45/11:35:48: `20 00 1E 26` = op32 +
                // quest 9758). EVIDENCE (Serve100 decompile):
                // CmdPacketType enum (GIVEUP_QUEST = 32, right after
                // ACCEPT_QUEST = 31); ClientRequests.Quest parses [U16 op]
                // [U16 questId] and returns the questId; QuestService.
                // GiveUp removes the quest from ActiveQuests (no-op if not
                // active); QuestProtocolHandler replies with the op32 ACK
                // ([01][U16 questId]) + the quest-state refresh (op561
                // active list, op342 snapshot). FreshRoot had no case 32,
                // so the client's give-up for the stuck 9758 went
                // unanswered and the client crashed at the WorldTree popup
                // lookup minutes later. Mirror the accept flow's refresh
                // (op345 + op561 + op342) so the tracker updates at once.
            {
                if (s.Selected is null || s.Account is null) { await SendAsync(stream, s, 1, 32, Packets.Fail(20), "fail-giveup32-noselect"); break; }
                int qid;
                if (body.Length >= 4) qid = body[2] | (body[3] << 8);
                else if (body.Length >= 2) qid = body[0] | (body[1] << 8);
                else { await SendAsync(stream, s, 1, 32, Packets.Fail(20), "fail-giveup32-short"); break; }
                if (qid <= 0 || qid >= 30000) { await SendAsync(stream, s, 1, 32, Packets.Fail(20), "fail-giveup32-range"); break; }
                bool wasActive = s.AcceptedQuests.Remove((uint)qid);
                PersistAcceptedQuests(s);
                _log.Write($"DIAG giveup-quest32 id={s.Selected.Id} quest={qid} wasActive={wasActive} active=[{string.Join(",", s.AcceptedQuests)}]");
                await SendAsync(stream, s, 1, 32, Packets.GiveupQuestAck((uint)qid), "ack-giveup32");
                await SendAsync(stream, s, 0, 345, new byte[20], "giveup-quest-zero345");
                await SendAsync(stream, s, 0, 561, Packets.ActiveQuestList(s.AcceptedQuests), "giveup-quest-active561");
                await SendAsync(stream, s, 0, 342, S100LogBytes.QuestSnapshot342Compressed.ToArray(), "giveup-quest-snapshot342", compressed: true);
                break;
            }
            case 34: // FINISH_QUEST: no C2S sample in the S100 log; by analogy
                // to op31 the body is [u16 op][u16 questId]. S2C ack shape is
                // likewise unverified (kept as the old 1B ack + new protobuf op21).
            {
                var off = 2;
                var qid = Wire.ReadU16(body, ref off);
                s.AcceptedQuests.Remove(qid);
                PersistAcceptedQuests(s);
                await SendAsync(stream, s, 1, 34, Packets.Ack(), "ack-finish34");
                await SendAsync(stream, s, 0, 21, Packets.QuestList(s.Selected?.Level ?? 1, Packets.AvailableQuestIds), "quest-list21");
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
                // 21B layout (S100 ClientRequests.TownChange, verified
                // against the S100 live capture): [0..3] U32 town,
                // [4] U8 target Area, [5..6] U16 x, [7..8] U16 y,
                // [9] U8 dir, [10..13] U32 previous town,
                // [14] U8 previous area, [15..20] Z(6).
                // BUG (2026-11-25): [4] was skipped as "U8 0" and s.Area
                // was never set, so it stayed 0 for the whole session and
                // every op23 in the town burst carried area=0 -- the client
                // always loaded Elvenguard no matter which door was used
                // (user: left the Seria room, could not get back in).
                // This is the town-entry trigger: S100 answers with the
                // request=121 sequence (TownBurstAsync).
            {
                if (s.Selected is null) { await SendAsync(stream, s, 1, 36, Packets.Fail(20), "fail-area-noselect"); break; }
                var off = 0;
                s.Town = Wire.ReadU32(body, ref off);
                s.Area = body[off]; off += 1; // [4] target area
                s.X = Wire.ReadU16(body, ref off);
                s.Y = Wire.ReadU16(body, ref off);
                if (body.Length > off) s.Dir = body[off];
                _log.Write($"DIAG op36-set-area id={s.Selected?.Id} town={s.Town} area={s.Area} x={s.X} y={s.Y} dir={s.Dir}");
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
                // Fatigue charge (S100 FatigueService.Charge: -1 per
                // non-tutorial dungeon entry). Tutorial dungeon 7115 does
                // NOT deduct (user 2026-11-25: 教程本不扣除疲劳; S100 log
                // shows used=0 through the whole tutorial). Deduct here so
                // the op36 sent below carries the new value.
                var fatigueRemaining = s.Selected is null ? 156 : CharStore.GetFatigue(s.Selected);
                var fatigueLimit = s.Selected is null ? 156 : CharStore.GetFatigueLimit(s.Selected);
                if (s.DungeonId != 7115 && s.Selected is not null)
                {
                    (fatigueRemaining, var used) = _store.ChargeFatigue(s.Account!, s.Selected.Id, 1);
                    fatigueLimit = CharStore.GetFatigueLimit(s.Selected);
                    _log.Write($"DIAG fatigue-charge id={s.Selected.Id} dungeon={s.DungeonId} remaining={fatigueRemaining} used={used} limit={fatigueLimit}");
                    // Refresh the session snapshot: ChargeFatigue updated
                    // the store, but s.Selected still holds the pre-charge
                    // state_json, so FatiguePacketFor (case 37/45, town and
                    // select bursts) kept reading fatigue=156 and sending
                    // used=0. EVIDENCE (client packets log 2026-11-25):
                    // entry op36 used=1 (correct, local vars) but
                    // finish-loading op36 used=0 (stale snapshot). Reload
                    // the row so every later op36 carries the charged value.
                    var refreshed = _store.ListCharacters(s.Account!).FirstOrDefault(c => c.Id == s.Selected.Id);
                    if (refreshed is not null)
                    {
                        s.Selected = refreshed;
                        var ridx = s.Roster.FindIndex(c => c.Id == refreshed.Id);
                        if (ridx >= 0) s.Roster[ridx] = refreshed;
                    }
                }
                // First room MapId for the dungeon (Packets.DungeonFirstRoom):
                // 7115 -> 53127 (S100 log), 3 -> 58548 (MirkWood.dgn first
                // maze start). Unknown dungeons keep the old identity mapping.
                s.MapId = Packets.DungeonFirstRoom(s.DungeonId);
                s.Kills = 0;
                s.Room = 0; // room 1 (index 0); op45 advances to 1/2/3
                s.Op43Count = 0; // op43 reply counter resets per dungeon run
                s.PickedDrops.Clear(); // picked-up drop keys reset per dungeon run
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
                // Dungeon main inventory (op13 type 0): built from the
                // character's real stored gold + stored backpack -- the
                // TRUE stored inventory. Unlike the town main, there is
                // NO HP-potion display row here: the S100 log's
                // dungeon-entry main (req 45, same session/character as
                // the town main req 121) is 311B count 2, i.e. gold +
                // coin only. NO equipment rows -- same duplicate-set
                // reason as the town op13 above.
                uint dungeonGold = s.Selected is null ? 0 : (uint)Math.Max(0, CharStore.GetGold(s.Selected));
                var dungeonInv = s.Selected is null ? new List<(int Slot, long ItemId, long Count)>() : CharStore.GetInventory(s.Selected);
                await SendAsync(stream, s, 0, 13, Packets.ItemMain13(dungeonGold, dungeonInv), "dungeon-item13-main");
                _log.Write($"DIAG dungeon-item13-main id={s.Selected?.Id} count={2 + dungeonInv.Count} gold={dungeonGold} (no equip rows, equipped stays in op2)");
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
                await SendAsync(stream, s, 0, 36, Packets.Fatigue(fatigueLimit - fatigueRemaining, fatigueLimit), "dungeon-fatigue36");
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
            await SendAsync(stream, s, 0, 19, Packets.SkillInfo(AvailableSp(s, s.Selected?.Level ?? 1), SkillList(s)), "finish-skill19");
            await SendAsync(stream, s, 0, 1361, S100LogBytes.Town1361.ToArray(), "finish-1361");
            await SendAsync(stream, s, 0, 120, S100LogBytes.TownOp120Noti.ToArray(), "finish-noti120");
            await SendAsync(stream, s, 0, 36, FatiguePacketFor(s), "finish-fatigue36");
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
                // levels up against the real PVF curve (CharStore
                // LevelForTotalExp; Lv.1->2 at 1000 total EXP, S100 log
                // op37 flips level 1->2 and totalExp jumps to 1000 at
                // req=112; Lv.2->3 at 3035, Lv.3->4 at 6350).
                // The old code sent the session-only kill count and always
                // level 1, so the character never levelled up and the EXP
                // bar never moved across sessions (user 2026-11-25 11:06).
                int level = s.Selected?.Level ?? 1;
                ulong totalExp = (ulong)s.Kills * 46;
                if (s.Selected is not null)
                {
                    int oldLevel = s.Selected.Level;
                    (level, totalExp) = _store.AddExp(s.Account!, s.Selected.Id, 46);
                    if (level != oldLevel)
                        _log.Write($"DIAG exp-levelup id={s.Selected.Id} level={oldLevel}->{level} totalExp={totalExp} sp={AvailableSp(s, level)}");
                    s.Selected = s.Selected with { Level = level };
                    var ridx = s.Roster.FindIndex(c => c.Id == s.Selected.Id);
                    if (ridx >= 0) s.Roster[ridx] = s.Selected;
                }
                await SendAsync(stream, s, 0, 37, Packets.ExpBody((byte)level, totalExp, (ushort)AvailableSp(s, level)), "exp37");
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
            case 45: // NEXT_ROOM: C2S 100B. [0]=target room X, [1]=target
            // room Y (U8 grid coords -- the same (X,Y) op29 sends, NOT a
            // linear room index). EVIDENCE (client log 2026-11-25
            // 23:47:25: "Send Move Map Packet : Map Pos (1, 1), Direction
            // (1)"; S100 log req=60/80/99 op45 bodies start 01 00 / 02 00
            // / 03 00 for tutorial rooms (1,0)/(2,0)/(3,0); the live
            // dungeon-3 op45 starts 01 01 for room (1,1)=58549). The old
            // code read a U16 at [0..1] as a room index: tutorial Y=0
            // made it coincide with the index, but (1,1) read as 257,
            // out of range for the 6-room list, so case 45 silently
            // dropped it and the client stayed stuck in room 1 (server
            // log 23:47:25: op45 received, no reply, no DIAG). S2C: op45
            // ACK 1B `01` + the room's op29 StartMap + op36 fatigue 10B
            // (S100 log req=67/77/98).
            {
                if (body.Length < 2)
                {
                    _log.Write($"DIAG next-room45 DROP id={s.Selected?.Id} dungeon={s.DungeonId} bodyLen={body.Length} (<2)");
                    break;
                }
                byte tx = body[0], ty = body[1];
                byte[]? room29;
                if (s.DungeonId == 7115)
                {
                    // Tutorial rooms are (0,0)..(3,0): X == room index.
                    room29 = tx switch
                    {
                        1 => S100LogBytes.DungeonRoom2_Op29,
                        2 => S100LogBytes.DungeonRoom3_Op29,
                        3 => S100LogBytes.DungeonRoom4_Op29,
                        _ => null,
                    };
                    if (room29 is null)
                    {
                        _log.Write($"DIAG next-room45 DROP id={s.Selected?.Id} dungeon=7115 tx={tx} ty={ty} (no room)");
                        break;
                    }
                    s.Room = tx;
                }
                else
                {
                    var (mapId, idx) = Packets.RoomAt(s.DungeonId, tx, ty);
                    if (idx < 0)
                    {
                        _log.Write($"DIAG next-room45 DROP id={s.Selected?.Id} dungeon={s.DungeonId} tx={tx} ty={ty} (no room at coords)");
                        break;
                    }
                    s.MapId = mapId;
                    s.Room = idx;
                    room29 = Packets.StartMap(mapId, 0x1F2E3D4C);
                    _log.Write($"DIAG next-room45 id={s.Selected?.Id} dungeon={s.DungeonId} tx={tx} ty={ty} roomIdx={idx} mapId={mapId}");
                }
                s.RoomKills.Clear(); // new room, new kill set (op31 counts per-room kills)
                await SendAsync(stream, s, 1, 45, new byte[] { 1 }, "ack-next-room45");
                await SendAsync(stream, s, 0, 29, room29.ToArray(), $"start-map29-room{s.Room}");
                await SendAsync(stream, s, 0, 36, FatiguePacketFor(s), "next-room-fatigue36");
                break;
            }
            case 43: // GET_ITEM pickup: C2S 20B -> S2C op43 ACK 1B `01` +
            // op39 55B (gold PickupResult) + op14 156B (gold-wallet delta).
            // EVIDENCE: decompile CmdPacketType.GET_ITEM = 43, ClientRequests.
            // PickupObjectKey (20B body, [0..3] U32 objectKey, [4] must be 0),
            // CombatProtocolHandler.PickupDungeonDrop (gold += drop.Amount,
            // then ACK + noti 39 PickupResult + UPDATE_ITEM_LIST with the new
            // total), DungeonPackets.PickupResult; S100 log (fresh req=109,
            // old req=97/110/114): C2S 20B -> ACK `01` + op39 55B (amount 17)
            // + op14 156B ([9..12] = running total 17/34/51).
            // The old code replayed STATIC templates (frozen picker=1, frozen
            // op14 total 17*count) and NEVER added gold to the store, so the
            // picked-up gold vanished on logout (user 2026-11-26: "我捡的金币
            // 也没生效"). Now the grant is real: +17 per pickup, persisted.
            // Amount 17 is the only measured value (4 logged tutorial
            // pickups, all 17); Mirkwood's true S100 amount is unmeasured
            // (no Mirkwood S100 capture exists) -- see GoldForMonster in the
            // decompile (PVF table, level-based, not recoverable here).
            // op31 (dungeon-clear) fallback below is UNCHANGED: sent ONLY on
            // the 3rd op43 of the run (Op43Count==3), guarded by Op31Sent
            // (the kill-based trigger in case 39 is primary; 2026-11-25).
            {
                var koff = 0;
                uint objectKey = body.Length >= 4 ? Wire.ReadU32(body, ref koff) : 0;
                ushort picker = (ushort)(s.Selected?.Id ?? 0);
                int before = s.Selected is null ? 0 : CharStore.GetGold(s.Selected);
                int total = before;
                bool dup = !s.PickedDrops.Add(objectKey);
                if (!dup && s.Selected is not null && s.Account is not null)
                {
                    // S100 caps gold at u32 (PickupDungeonDrop throws past
                    // uint.MaxValue); FreshRoot stores int, so clamp there.
                    long want = (long)before + 17;
                    total = (int)Math.Min(want, int.MaxValue);
                    var updated = _store.SetGold(s.Account, s.Selected.Id, total);
                    if (updated is not null)
                    {
                        s.Selected = updated;
                        var ridx = s.Roster.FindIndex(c => c.Id == updated.Id);
                        if (ridx >= 0) s.Roster[ridx] = updated;
                    }
                    _log.Write($"DIAG gold-pickup43 id={s.Selected.Id} obj={objectKey} amount=17 before={before} total={total}");
                }
                else if (dup)
                {
                    _log.Write($"DIAG gold-pickup43-dup id={picker} obj={objectKey} total={before} (already picked this run, no grant)");
                }
                s.Op43Count++;
                await SendAsync(stream, s, 1, 43, new byte[] { 1 }, "ack-43");
                await SendAsync(stream, s, 0, 39, Packets.PickupGoldResult39(objectKey, picker, 17), "op43-39");
                await SendAsync(stream, s, 0, 14, Packets.GoldWallet14((uint)Math.Max(0, total)), "op43-14");
                if (s.Op43Count == 3 && !s.Op31Sent)
                {
                    s.Op31Sent = true;
                    _log.Write($"DIAG op43 #{s.Op43Count} obj={objectKey} room={s.Room} sending op31 dungeon-clear (fallback)");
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
            // Exit landing point, by dungeon. EVIDENCE (op35 decode,
            // 2026-11-26): the dungeon-gate portal is town 38 area 2
            // (131,249) -- the client walks to (131,249) and stops there.
            // The old (1085,249) was the user's pre-entry standing spot,
            // not the gate, so exiting a dungeon landed the character at
            // the wrong place (user 2026-11-26: "副本返回城镇还是在之前
            // 的位置"). Tutorial 7115 keeps the S100 log exit (38/0,
            // 1677,222); any other dungeon exits at the dungeon gate
            // (38/2, 131,249). Generate op23/op24 dynamically (Packets.
            // UserArea / AreaUsersSelf, same builders as TownBurstAsync)
            // and sync the session state so the following op36 town burst
            // uses the gate.
            uint exitTown = 38; uint exitArea; int exitX; int exitY; byte exitDir;
            if (s.DungeonId == 7115)
            {
                exitArea = 0; exitX = 1677; exitY = 222; exitDir = 5;
            }
            else
            {
                exitArea = 2; exitX = 131; exitY = 249; exitDir = 5;
            }
            s.Town = exitTown; s.Area = exitArea; s.X = exitX; s.Y = exitY; s.Dir = exitDir;
            // The character is back in town now. The old code left
            // s.Phase as "Dungeon" and relied on the client sending op36
            // to trigger TownBurstAsync (which sets Phase="Town"). But the
            // live log (2026-11-26 11:35:07-11:35:18) proves the client
            // does NOT send op36 after a dungeon exit -- it just starts
            // moving (op35) -- so the phase stayed "Dungeon" and the next
            // skill learn in town failed with code 217 "not-in-town".
            // Set the phase here, at the exit.
            s.Phase = "Town";
            _log.Write($"DIAG exit-phase id={s.Selected?.Id} phase=Town (exit-dungeon, was Dungeon)");
            var ex23 = Packets.UserArea((uint)s.Selected.Id, exitTown, exitArea, exitX, exitY, exitDir);
            _log.Write($"DIAG exit-dungeon id={s.Selected.Id} dungeon={s.DungeonId} -> town={exitTown} area={exitArea} x={exitX} y={exitY}");
            await SendAsync(stream, s, 0, 23, ex23, "exit-area23");
            await SendAsync(stream, s, 0, 24, Packets.AreaUsersSelf(exitTown, exitArea, (uint)s.Selected.Id, exitX, exitY, exitDir), "exit-areausers24");
            await SendAsync(stream, s, 0, 2086, S100LogBytes.ExitOp2086.ToArray(), "exit-2086");
            await SendAsync(stream, s, 0, 1734, S100LogBytes.ExitOp1734.ToArray(), "exit-1734");
            await SendAsync(stream, s, 0, 345, S100LogBytes.ExitOp345.ToArray(), "exit-345");
            // op561 = ACTIVE list (was the static ExitOp561 4B zeros):
            // exiting with 0 quests told the client "none accepted",
            // so right after leaving Mirkwood the tracker reverted
            // 3145 to "click to accept" and the dungeon select hid
            // Mirkwood. Send the session's real accepted list.
            _log.Write($"DIAG exit-quest561 id={s.Selected?.Id} active=[{string.Join(",", s.AcceptedQuests)}]");
            await SendAsync(stream, s, 0, 561, Packets.ActiveQuestList(s.AcceptedQuests), "exit-quest561");
            await SendAsync(stream, s, 0, 342, S100LogBytes.QuestSnapshot342Compressed.ToArray(), "exit-snapshot342", compressed: true);
            // Dynamic quest list (was the static ExitOp21): the static
            // template only ever lists the default quests and its level
            // fields are frozen at the S100 character's level. op21 is
            // the AVAILABLE list -- send it with the character's actual
            // level. (The "accepted quest reverted to unaccepted" the
            // user saw on 2026-11-25 was the op561 ACTIVE list being 0,
            // fixed by exit-quest561 above, not this op21.)
            _log.Write($"DIAG exit-quest21 id={s.Selected?.Id} level={s.Selected?.Level} quests=[{string.Join(",", s.AcceptedQuests)}]");
            await SendAsync(stream, s, 0, 21, Packets.QuestList(s.Selected?.Level ?? 1, Packets.AvailableQuestIds), "exit-questlist21");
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

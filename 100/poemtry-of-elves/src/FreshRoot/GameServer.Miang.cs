using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed class MiangRunState
{
    public MiangCatalog.CompassDef Compass { get; }
    public MiangCatalog.FloorDef Floor { get; }
    public MiangCatalog.DungeonTemplate Template { get; }
    public byte[] Options { get; }
    public byte NormalCount { get; }
    public byte FollowerCount { get; }
    public ushort FusionPower { get; }
    public int RemainingNormal { get; set; }
    public int RemainingFollower { get; set; }
    public int OwnerCharId { get; }
    public string OwnerAccount { get; }
    public bool Cleared { get; set; }
    public bool DamagedMailSent { get; set; }
    public uint NextDropKey { get; set; } = 60000;
    public ushort NextDropScene { get; set; } = 600;
    public List<int> TrialPendingDrops { get; } = new();

    public Dictionary<uint, (ushort Actor, uint Code, byte Level, byte Type, byte Special, byte Ai)[]> RoomMonsters { get; } = new();
    public Dictionary<uint, Dictionary<ushort, string>> MonsterRoles { get; } = new();

    public MiangRunState(MiangCatalog.CompassDef compass, byte[] compassRaw, int ownerCharId, string ownerAccount, int seed)
    {
        var cat = MiangCatalog.Current;
        Compass = compass;
        Floor = cat.FloorsById[compass.Floor];
        Template = cat.FindDungeon((uint)compass.DungeonId) ?? throw new InvalidDataException("Miang dungeon template missing");
        Options = compassRaw.AsSpan(128, 8).ToArray();
        NormalCount = compassRaw[136];
        FollowerCount = compassRaw[137];
        FusionPower = BinaryPrimitives.ReadUInt16LittleEndian(compassRaw.AsSpan(138));
        RemainingNormal = NormalCount;
        RemainingFollower = FollowerCount;
        OwnerCharId = ownerCharId;
        OwnerAccount = ownerAccount;

        BuildRooms(seed);
    }

    private void BuildRooms(int seed)
    {
        var cat = MiangCatalog.Current;
        var rng = new Random(seed);

        int addCommon = (!Compass.Damaged && !Compass.Special) ? NormalCount : 0;
        int addFollower = (!Compass.Damaged && !Compass.Special) ? FollowerCount : 0;

        // Determine rooms eligible for dynamic event monster spawns (exclude start room 0 and boss room)
        var eligible = Template.Rooms
            .Where(r => r.Index != 0 && (r.X != Template.BossX || r.Y != Template.BossY) && (cat.FindMap(r.MapId)?.EventPos.Length ?? 0) > 0)
            .ToArray();
        if (eligible.Length == 0)
            eligible = Template.Rooms.Where(r => (cat.FindMap(r.MapId)?.EventPos.Length ?? 0) > 0).Take(1).ToArray();

        for (int rIdx = 0; rIdx < Template.Rooms.Length; rIdx++)
        {
            var r = Template.Rooms[rIdx];
            var map = cat.FindMap(r.MapId);
            var list = new List<(ushort Actor, uint Code, byte Level, byte Type, byte Special, byte Ai)>();
            var roles = new Dictionary<ushort, string>();
            ushort actor = 403;

            if (map != null)
            {
                foreach (var m in map.Monsters)
                {
                    byte mType = (byte)Math.Clamp(m.Type, 0, 255);
                    byte mLvl = (byte)Math.Clamp(m.Level, 1, 255);
                    list.Add((actor, (uint)m.Code, mLvl, mType, 0, 255));
                    roles[actor] = m.Boss ? "boss" : (m.Type == 2 ? "follower" : "common");
                    actor++;
                }
            }

            // Inject dynamic common/follower monsters for this room
            int posInEligible = Array.FindIndex(eligible, e => e.MapId == r.MapId && e.Index == r.Index);
            if (posInEligible >= 0 && eligible.Length > 0)
            {
                int nCommon = addCommon / eligible.Length + (posInEligible < addCommon % eligible.Length ? 1 : 0);
                int nFollow = addFollower / eligible.Length + (posInEligible < addFollower % eligible.Length ? 1 : 0);
                byte basisLvl = (byte)Math.Clamp(Template.BasisLevel, 1, 255);

                for (int i = 0; i < nCommon && Template.Common.Length > 0; i++)
                {
                    uint code = (uint)Template.Common[rng.Next(Template.Common.Length)];
                    list.Add((actor, code, basisLvl, 0, 0, 255));
                    roles[actor] = "common";
                    actor++;
                }
                for (int i = 0; i < nFollow && Template.Follower.Length > 0; i++)
                {
                    uint code = (uint)Template.Follower[rng.Next(Template.Follower.Length)];
                    list.Add((actor, code, basisLvl, 2, 0, 255));
                    roles[actor] = "follower";
                    actor++;
                }
            }

            // Altar / Villain monster spawn for floor >= 6 when compass has villain/altar option
            if (r.Index == Template.Rooms.Length - 1 && Floor.AlterCount > 0 && Template.Villain.Length > 0 && HasVillainOption())
            {
                uint vCode = (uint)Template.Villain[rng.Next(Template.Villain.Length)];
                list.Add((actor, vCode, (byte)Math.Clamp(Template.BasisLevel, 1, 255), 2, 0, 255));
                roles[actor] = "villain";
                actor++;
            }

            RoomMonsters[(uint)r.MapId] = list.ToArray();
            MonsterRoles[(uint)r.MapId] = roles;
        }
    }

    private bool HasVillainOption()
    {
        var effects = MiangCatalog.Current.Data.Effects;
        foreach (byte opt in Options)
        {
            if (opt == 0 || !effects.TryGetValue(opt, out var eff)) continue;
            if (eff.Type.Contains("Villain", StringComparison.OrdinalIgnoreCase) || eff.Type.Contains("Altar", StringComparison.OrdinalIgnoreCase))
                return true;
            if (eff.Components.Any(c => c.Type.Contains("Villain", StringComparison.OrdinalIgnoreCase) || c.Type.Contains("Altar", StringComparison.OrdinalIgnoreCase)))
                return true;
        }
        return false;
    }

    public (uint MapId, int Index) RoomAt(byte x, byte y)
    {
        foreach (var r in Template.Rooms)
            if (r.X == x && r.Y == y) return ((uint)r.MapId, r.Index);
        return (0u, -1);
    }

    public byte[] BuildDungeonInfo1926()
    {
        var b = new List<byte>(18);
        b.AddRange(Options);
        b.Add(NormalCount);
        b.Add(FollowerCount);
        Wire.PutU32(b, (uint)Compass.Floor);
        Wire.PutU32(b, FusionPower);
        return b.ToArray();
    }
}

public sealed partial class GameServer
{
    private static byte[] MiangDungeonAck(uint result, byte action, int slot)
    {
        var b = new List<byte>(10) { 1 };
        Wire.PutU32(b, result);
        b.Add(action);
        Wire.PutU32(b, unchecked((uint)slot));
        return b.ToArray();
    }

    private static byte[] MiangItemResultAck(uint result, int slot)
    {
        var b = new List<byte>(9) { 1 };
        Wire.PutU32(b, result);
        Wire.PutU32(b, unchecked((uint)slot));
        return b.ToArray();
    }

    private static byte[] MiangEnterableCompass1927(JadeItem? compass)
    {
        if (compass == null) return new byte[] { 1 };
        var b = new List<byte>(154) { 0 };
        var raw = (byte[])compass.Raw.Clone();
        BitConverter.GetBytes((ushort)compass.Slot).CopyTo(raw, 0);
        BitConverter.GetBytes(1u).CopyTo(raw, 6);
        b.AddRange(raw);
        return b.ToArray();
    }

    private static byte[] MiangFundingPrice2051(ushort member, uint price)
    {
        var b = new List<byte>(8);
        Wire.PutU16(b, member);
        Wire.PutU16(b, 0);
        Wire.PutU32(b, price);
        return b.ToArray();
    }

    private MoveOutcome MoveMiangItemspace(GameSession s, byte srcList, ushort srcSlot, byte dstList, ushort dstSlot, uint count)
    {
        if (s.Selected == null || count > 1) return MoveFail("miang invalid count");
        if (srcList == 47 && dstList == 47)
        {
            var res = _store.MoveOddItem(s.Selected, srcSlot, dstSlot);
            if (res.Row == null) return MoveFail("odd move rejected");
            ApplyTicketRow(s, res.Row);
            return new MoveOutcome(true, "", res.ItemId, 1, res.DstSlot, false, srcSlot >= 200 || res.DstSlot >= 200, new());
        }
        if (srcList == 48 && dstList == 48)
        {
            if (s.MiangPlacedSlot >= 0 && (srcSlot == s.MiangPlacedSlot || dstSlot == s.MiangPlacedSlot))
                return MoveFail("placed compass locked");
            var res = _store.MoveCompassItem(s.Selected, srcSlot, dstSlot);
            if (res.Row == null) return MoveFail("compass move rejected");
            ApplyTicketRow(s, res.Row);
            return new MoveOutcome(true, "", res.ItemId, 1, res.DstSlot, false, false, new());
        }
        return MoveFail($"miang unsupported route {srcList}->{dstList}");
    }

    private async Task HandleMiangDisassembleAsync(Stream stream, GameSession s, byte[] body)
    {
        if (!CurrentPlayer(s) || body.Length < 8)
        {
            await SendAsync(stream, s, 1, 26, Packets.Fail(20), "miang-disjoint-bad");
            return;
        }
        byte list = body[0];
        ushort toolSlot = BitConverter.ToUInt16(body, 1);
        uint npcId = BitConverter.ToUInt32(body, 3);
        int count = body[7];
        if (list != 47 || toolSlot != ushort.MaxValue || count < 1 || count > 56 || body.Length != 8 + 2 * count)
        {
            await SendAsync(stream, s, 1, 26, Packets.Fail(20), "miang-disjoint-badbody");
            return;
        }
        var slots = new List<ushort>(count);
        for (int i = 0; i < count; i++) slots.Add(BitConverter.ToUInt16(body, 8 + 2 * i));

        var committed = _store.CommitMiangDisassembly(s.Selected!, slots);
        if (committed.Row == null || committed.Rewards == null)
        {
            await SendAsync(stream, s, 1, 26, Packets.Fail(20), "miang-disjoint-rejected");
            return;
        }
        ApplyTicketRow(s, committed.Row);
        var w = new List<byte> { 1, (byte)slots.Count };
        foreach (ushort slot in slots) Wire.PutU16(w, slot);
        w.Add(47);
        Wire.PutU16(w, toolSlot);
        w.Add((byte)committed.Rewards.Count);
        foreach (var (slot, itemId, granted) in committed.Rewards)
        {
            Wire.PutU16(w, slot);
            Wire.PutU32(w, itemId);
            Wire.PutU32(w, granted);
        }
        await SendAsync(stream, s, 1, 26, w.ToArray(), "miang-disjoint-done26");
        await SendItemMain13Async(stream, s);
        await SendJadesAsync(stream, s);
        _log.Write($"DIAG miang-disjoint char={s.Selected!.Id} npc={npcId} slots={slots.Count} rewards={string.Join(",", committed.Rewards.Select(r => r.ItemId + "x" + r.Granted))}");
    }

    private async Task HandleMiangPacketAsync(Stream stream, GameSession s, string remote, ushort op, byte[] body)
    {
        if (!CurrentPlayer(s))
        {
            await SendAsync(stream, s, 1, op, Packets.Fail(19), "miang-unauth");
            return;
        }
        // Serve100 MiangRequests skips 13-byte native header; FreshRoot DispatchAsync already strips the 13-byte frame header!
        switch (op)
        {
            case 1782: // MIANG_DEVIL_PALACE_DUNGEON (5 bytes: action:u8, slot:i32)
            {
                if (body.Length < 5) { await SendAsync(stream, s, 1, 1782, Packets.Fail(19), "miang1782-badlen"); return; }
                byte action = body[0];
                int slot = BitConverter.ToInt32(body, 1);
                if (action == 0) // Place
                {
                    if (slot < 0 || slot > 99) { await SendAsync(stream, s, 1, 1782, MiangDungeonAck(4, action, slot), "miang-place-badslot"); return; }
                    var compass = JadeInventory.ReadCompasses(s.Selected!).FirstOrDefault(c => c.Slot == slot);
                    if (compass == null) { await SendAsync(stream, s, 1, 1782, MiangDungeonAck(4, action, slot), "miang-place-missing"); return; }
                    var def = MiangCatalog.Current.FindCompass(compass.ItemId);
                    if (def == null || s.Selected!.Level < def.MinLevel)
                    {
                        await SendAsync(stream, s, 1, 1782, MiangDungeonAck(7, action, slot), "miang-place-level");
                        return;
                    }
                    s.MiangPlacedSlot = slot;
                    await SendCompassesAsync(stream, s);
                    await SendAsync(stream, s, 0, 1927, MiangEnterableCompass1927(compass), "miang-place-1927");
                    await SendAsync(stream, s, 1, 1782, MiangDungeonAck(0, action, slot), "miang-place-ok1782");
                    return;
                }
                if (action == 1) // Remove
                {
                    s.MiangPlacedSlot = -1;
                    s.MiangFundingPrice = 0;
                    await SendAsync(stream, s, 0, 1927, MiangEnterableCompass1927(null), "miang-remove-1927");
                    await SendAsync(stream, s, 1, 1782, MiangDungeonAck(0, action, slot), "miang-remove-ok1782");
                    return;
                }
                if (action == 2) // Enter
                {
                    await EnterMiangDungeonAsync(stream, s, slot);
                    return;
                }
                await SendAsync(stream, s, 1, 1782, Packets.Fail(19), "miang1782-badaction");
                return;
            }
            case 1783: // MIANG_DEVIL_PALACE_ODD_COMPOUND (21 bytes: mode:u8, slotA:i32, idA:i32, slotB:i32, idB:i32, matSlot:i32)
            {
                if (body.Length < 21 || s.Phase != "Town") { await SendAsync(stream, s, 1, 1783, MiangItemResultAck(4, -1), "miang-compound-bad"); return; }
                byte mode = body[0];
                int slotA = BitConverter.ToInt32(body, 1), idA = BitConverter.ToInt32(body, 5);
                int slotB = BitConverter.ToInt32(body, 9), idB = BitConverter.ToInt32(body, 13);
                int matSlot = BitConverter.ToInt32(body, 17);
                var res = _store.CommitMiangOddCompound(s.Selected!, mode, slotA, idA, slotB, idB, matSlot);
                if (res.Row == null) { await SendAsync(stream, s, 1, 1783, MiangItemResultAck(res.ErrorCode, -1), "miang-compound-fail"); return; }
                ApplyTicketRow(s, res.Row);
                await SendItemMain13Async(stream, s);
                await SendJadesAsync(stream, s);
                await SendAsync(stream, s, 1, 1783, MiangItemResultAck(0, res.ResultSlot), "miang-compound-ok1783");
                _log.Write($"DIAG miang-odd-compound char={s.Selected!.Id} mode={mode} outSlot={res.ResultSlot} outItem={res.ResultItemId}");
                return;
            }
            case 1784: // MIANG_DEVIL_PALACE_ODD_SEAL (12 bytes: slot:i32, id:i32, matSlot:i32)
            {
                if (body.Length < 12 || s.Phase != "Town") { await SendAsync(stream, s, 1, 1784, MiangItemResultAck(4, -1), "miang-seal-bad"); return; }
                int slot = BitConverter.ToInt32(body, 0), id = BitConverter.ToInt32(body, 4), matSlot = BitConverter.ToInt32(body, 8);
                var res = _store.CommitMiangOddSeal(s.Selected!, slot, id, matSlot);
                if (res.Row == null) { await SendAsync(stream, s, 1, 1784, MiangItemResultAck(res.ErrorCode, -1), "miang-seal-fail"); return; }
                ApplyTicketRow(s, res.Row);
                await SendItemMain13Async(stream, s);
                await SendJadesAsync(stream, s);
                await SendAsync(stream, s, 1, 1784, MiangItemResultAck(0, res.ResultSlot), "miang-seal-ok1784");
                _log.Write($"DIAG miang-odd-seal char={s.Selected!.Id} slot={res.ResultSlot} item={res.ResultItemId}");
                return;
            }
            case 1822: // MIANG_DEVIL_PALACE_COMPASS_COMPOUND (32 bytes: 4 * (slot:i32, id:i32))
            {
                if (body.Length < 32 || s.Phase != "Town") { await SendAsync(stream, s, 1, 1822, MiangItemResultAck(4, -1), "miang-ccomp-bad"); return; }
                var sources = new List<(int Slot, int ItemId)>(4);
                for (int i = 0; i < 4; i++)
                {
                    int sl = BitConverter.ToInt32(body, i * 8);
                    int id = BitConverter.ToInt32(body, i * 8 + 4);
                    if (s.MiangPlacedSlot == sl) { await SendAsync(stream, s, 1, 1822, MiangItemResultAck(4, -1), "miang-ccomp-locked"); return; }
                    sources.Add((sl, id));
                }
                var res = _store.CommitMiangCompassCompound(s.Selected!, sources);
                if (res.Row == null) { await SendAsync(stream, s, 1, 1822, MiangItemResultAck(res.ErrorCode, -1), "miang-ccomp-fail"); return; }
                ApplyTicketRow(s, res.Row);
                await SendCompassesAsync(stream, s);
                await SendAsync(stream, s, 1, 1822, MiangItemResultAck(0, res.ResultSlot), "miang-ccomp-ok1822");
                _log.Write($"DIAG miang-compass-compound char={s.Selected!.Id} outSlot={res.ResultSlot} outItem={res.ResultItemId}");
                return;
            }
            case 1823: // MIANG_DEVIL_PALACE_COMPASS_FUSION (12 bytes: compassSlot:i32, compassId:i32, oddSlot:i32)
            {
                if (body.Length < 12 || s.Phase != "Town") { await SendAsync(stream, s, 1, 1823, MiangItemResultAck(4, -1), "miang-cfuse-bad"); return; }
                int cSlot = BitConverter.ToInt32(body, 0), cId = BitConverter.ToInt32(body, 4), oSlot = BitConverter.ToInt32(body, 8);
                if (s.MiangPlacedSlot == cSlot) { await SendAsync(stream, s, 1, 1823, MiangItemResultAck(4, -1), "miang-cfuse-locked"); return; }
                var res = _store.CommitMiangCompassFusion(s.Selected!, cSlot, cId, oSlot);
                if (res.Row == null) { await SendAsync(stream, s, 1, 1823, MiangItemResultAck(res.ErrorCode, -1), "miang-cfuse-fail"); return; }
                ApplyTicketRow(s, res.Row);
                await SendJadesAsync(stream, s);
                await SendCompassesAsync(stream, s);
                await SendAsync(stream, s, 1, 1823, MiangItemResultAck(0, res.ResultSlot), "miang-cfuse-ok1823");
                _log.Write($"DIAG miang-compass-fusion char={s.Selected!.Id} compassSlot={cSlot} oddSlot={oSlot}");
                return;
            }
            case 1891: // MIANG_DEVIL_PALACE_COMPASS_FUNDING (4 bytes: price:i32)
            {
                if (body.Length < 4 || s.Phase != "Town" || s.MiangPlacedSlot < 0)
                {
                    await SendAsync(stream, s, 1, 1891, Packets.Fail(19), "miang-fund-bad");
                    return;
                }
                int price = BitConverter.ToInt32(body, 0);
                if (price < 0) { await SendAsync(stream, s, 1, 1891, Packets.Fail(19), "miang-fund-neg"); return; }
                s.MiangFundingPrice = price;
                await SendAsync(stream, s, 0, 2051, MiangFundingPrice2051(0, (uint)price), "miang-fund-2051");
                await SendAsync(stream, s, 1, 1891, new byte[] { 1 }, "miang-fund-ok1891");
                return;
            }
        }
    }

    private async Task EnterMiangDungeonAsync(Stream stream, GameSession s, int slot)
    {
        if (s.MiangPlacedSlot != slot || slot < 0 || slot > 99)
        {
            await SendAsync(stream, s, 1, 1782, MiangDungeonAck(4, 2, slot), "miang-enter-not-placed");
            return;
        }
        var compass = JadeInventory.ReadCompasses(s.Selected!).FirstOrDefault(c => c.Slot == slot);
        if (compass == null)
        {
            await SendAsync(stream, s, 1, 1782, MiangDungeonAck(4, 2, slot), "miang-enter-missing");
            return;
        }
        var def = MiangCatalog.Current.FindCompass(compass.ItemId);
        if (def == null)
        {
            await SendAsync(stream, s, 1, 1782, MiangDungeonAck(4, 2, slot), "miang-enter-def-missing");
            return;
        }

        // Gather solo or party sessions
        GameSession[] members;
        if (s.PartyId != 0)
        {
            members = SpecialMembers(s);
            if (members.Length == 0) members = new[] { s };
            if (!def.Party && members.Length > 1)
            {
                await SendAsync(stream, s, 1, 1782, MiangDungeonAck(4, 2, slot), "miang-enter-solo-only");
                return;
            }
            if (members[0] != s)
            {
                await SendAsync(stream, s, 1, 1782, MiangDungeonAck(4, 2, slot), "miang-enter-leader-only");
                return;
            }
        }
        else
        {
            members = new[] { s };
        }

        var now = DateTimeOffset.UtcNow;
        var floor = MiangCatalog.Current.FloorsById[def.Floor];
        // Pre-validate all members (level, 玉荣力, fatigue)
        foreach (var m in members)
        {
            if (m.Selected == null || m.Selected.Level < def.MinLevel)
            {
                await SendAsync(stream, s, 1, 1782, MiangDungeonAck(7, 2, slot), "miang-enter-level");
                return;
            }
            if (JadeInventory.WornVirtualPower(m.Selected) < floor.RequiredPower)
            {
                await SendAsync(stream, s, 1, 1782, MiangDungeonAck(22, 2, slot), "miang-enter-power");
                return;
            }
            var refRow = _store.RefreshDailyFatigue(m.Selected, now);
            if (CharStore.GetFatigue(refRow) < def.MinFatigue)
            {
                await SendAsync(stream, s, 1, 1782, MiangDungeonAck(8, 2, slot), "miang-enter-fatigue");
                return;
            }
        }

        // Commit consumption (leader consumes compass + fatigue; members consume fatigue only)
        var committedRows = new CharRow[members.Length];
        for (int i = 0; i < members.Length; i++)
        {
            var (row, err) = _store.CommitMiangEntry(members[i].Selected!, slot, def, i == 0, now);
            if (row == null)
            {
                await SendAsync(stream, s, 1, 1782, MiangDungeonAck(err, 2, slot), "miang-enter-commit-fail");
                return;
            }
            committedRows[i] = row;
        }

        int seed = Random.Shared.Next(1, int.MaxValue);
        var run = new MiangRunState(def, compass.Raw, s.Selected!.Id, s.Account!, seed);
        uint firstMap = (uint)run.Template.Rooms[0].MapId;
        byte[] info1926 = run.BuildDungeonInfo1926();

        for (int i = 0; i < members.Length; i++)
        {
            var m = members[i];
            var ms = m.Stream!;
            ApplyTicketRow(m, committedRows[i]);
            m.MiangPlacedSlot = -1;
            m.MiangFundingPrice = 0;
            m.MiangRun = run;
            m.PreDungeonTown = m.Town;
            m.PreDungeonArea = m.Area;
            m.PreDungeonX = m.X;
            m.PreDungeonY = m.Y;
            m.PreDungeonDir = m.Dir;
            m.DungeonId = (uint)def.DungeonId;
            m.DungeonDifficulty = def.Difficulty;
            m.MapId = firstMap;
            m.Room = 0;
            m.Kills = 0;
            m.Op43Count = 0;
            m.PickedDrops.Clear();
            m.RoomKills.Clear();
            m.KilledByMap.Clear(); m.KillSummary.Reset();
            m.GroundDrops.Clear();
            m.PlayerDead = false;
            m.SettlementStarted = false;
            m.SettlementPublished = false;
            m.CardScrollReady = m.CardLayoutReady = m.FreeCardClaimed = m.PaidCardRevealed = false;
            m.FreeCardIndex = m.PaidCardIndex = -1;
            m.CardRound = null;
            m.AutoCardDue = default;
            m.DungeonEnteredAt = now;
            m.Op31Sent = false;
            m.Phase = "DungeonSelect";

            await SendAsync(ms, m, 0, 27, new byte[47], "miang-enter-selector27");
            await SendCompassesAsync(ms, m);
            await SendAsync(ms, m, 0, 1927, MiangEnterableCompass1927(null), "miang-enter-clear1927");
            await SendAsync(ms, m, 0, 9, members.Length > 1 ? NativePartyInfo(m, refresh: true) : S100LogBytes.DungeonOp9.ToArray(), "miang-dgn-op9");
            await SendAsync(ms, m, 0, 5, S100LogBytes.DungeonOp5.ToArray(), "miang-dgn-op5");
            await SendAsync(ms, m, 0, 105, new byte[1], "miang-dgn-105");
            await SendAsync(ms, m, 0, 2, DungeonUserInfo637For(m), "miang-dgn-userinfo637");
            await SendAsync(ms, m, 0, 13, Packets.ItemHead13(), "miang-dgn-item13-head");
            await SendAsync(ms, m, 0, 1437, S100LogBytes.Town1437.ToArray(), "miang-dgn-1437");
            await SendJadesAsync(ms, m);
            await SendSelfActorAsync(ms, m, DungeonUserInfo549For(m), "miang-dgn-userinfo549");
            uint gold = (uint)Math.Max(0, CharStore.GetGold(m.Selected!));
            var inv = CharStore.GetInventory(m.Selected!);
            ushort extra = CharStore.GetExpansionExtraSlots(m.Selected!);
            await SendAsync(ms, m, 0, 13, Packets.ItemMain13(gold, inv, extra, CharStore.GetUnsealed(m.Selected!), CharStore.GetDurability(m.Selected!), CharStore.GetItemEnchant(m.Selected!), CharStore.GetBagSortLocks(m.Selected!)), "miang-dgn-item13-main");
            await SendPetsAsync(ms, m);
            await SendAsync(ms, m, 0, 13, Packets.ItemContainer13(31u), "miang-dgn-c31");
            await SendAsync(ms, m, 0, 13, MedalInventory(m.Selected!), "miang-dgn-c38");
            await SendAsync(ms, m, 0, 13, TalismanInventory(m.Selected!), "miang-dgn-c46");
            await SendCompassesAsync(ms, m);

            byte[] info28 = Packets.DungeonInfo(m.DungeonId, m.DungeonDifficulty);
            info28[8] = (byte)run.Template.BossX;
            info28[9] = (byte)run.Template.BossY;
            await SendAsync(ms, m, 0, 28, info28, "miang-dgn-info28");
            await SendAsync(ms, m, 0, 1926, info1926, "miang-dgn-info1926");
            await SendAsync(ms, m, 0, 29, StartMapFor(m, firstMap, null), "miang-dgn-startmap29");
            m.Phase = "Dungeon";
            if (i == 0)
                await SendAsync(ms, m, 1, 1782, MiangDungeonAck(0, 2, slot), "miang-enter-ok1782");
        }
        _log.Write($"DIAG miang-enter-ok char={s.Selected!.Id} dungeon={def.DungeonId} floor={def.Floor} party={def.Party} members={members.Length} special={def.Special} damaged={def.Damaged}");
    }

    private async Task<bool> HandleMiangRoomMoveAsync(Stream stream, GameSession s, byte[] body)
    {
        if (s.MiangRun == null || body.Length < 2) return false;
        byte tx = body[0], ty = body[1];
        var (mapId, idx) = s.MiangRun.RoomAt(tx, ty);
        if (idx < 0)
        {
            await SendAsync(stream, s, 1, 45, Packets.Fail(20), "miang-move-noroom45");
            return true;
        }
        s.MapId = mapId;
        s.Room = idx;
        s.KilledByMap.TryGetValue(mapId, out var killed);
        await SendAsync(stream, s, 1, 45, new byte[] { 1 }, "miang-move-ack45");
        await SendAsync(stream, s, 0, 29, StartMapFor(s, mapId, killed), "miang-move-map29");
        return true;
    }

    private async Task<bool> HandleMiangMonsterDropsAsync(Stream stream, GameSession s, ushort actor)
    {
        var run = s.MiangRun;
        if (run == null || s.Selected == null) return false;
        string role = "common";
        if (run.MonsterRoles.TryGetValue(s.MapId, out var mapRoles) && mapRoles.TryGetValue(actor, out var r))
            role = r;

        if (role == "common" && run.RemainingNormal > 0) run.RemainingNormal--;
        else if (role == "follower" && run.RemainingFollower > 0) run.RemainingFollower--;

        var rolled = MiangCatalog.Current.RollDropItems(run.Compass.Floor, role, run.Compass.Party, run.Options, Random.Shared);
        // Damaged compasses never drop new compasses
        if (run.Compass.Damaged || run.Compass.Special)
            rolled.RemoveAll(id => JadeInventory.IsCompass(id));

        if (run.Compass.Special)
        {
            // Trial dungeon: hold all drops until boss death, then drop 100% 辟邪玉 + 玉荣 (no compasses)
            run.TrialPendingDrops.AddRange(rolled);
            if (role != "boss") return false;
            // Guarantee at least 1 辟邪玉 and 1 玉荣 on trial dungeon clear
            if (!run.TrialPendingDrops.Any(id => MiangCatalog.Current.FindOdd(id)?.Real == true))
            {
                var realPool = MiangCatalog.Current.Data.RealOddTemplates.Where(t => t.Rank <= (run.Compass.Floor >= 15 ? 4 : run.Compass.Floor >= 12 ? 3 : run.Compass.Floor >= 6 ? 2 : 1)).ToArray();
                if (realPool.Length > 0) run.TrialPendingDrops.Add(realPool[Random.Shared.Next(realPool.Length)].ItemId);
            }
            if (!run.TrialPendingDrops.Any(id => MiangCatalog.Current.FindOdd(id)?.Real == false))
            {
                var virtPool = MiangCatalog.Current.Data.VirtualOddTemplates.Where(t => t.Rank == 1).ToArray();
                if (virtPool.Length > 0) run.TrialPendingDrops.Add(virtPool[Random.Shared.Next(virtPool.Length)].ItemId);
            }
            rolled = new List<int>(run.TrialPendingDrops);
            run.TrialPendingDrops.Clear();
        }

        if (rolled.Count == 0) return false;

        var newDrops = new List<DungeonGroundDrop>(rolled.Count);
        foreach (int itemId in rolled)
        {
            byte[]? raw = null;
            if (JadeInventory.IsJade(itemId)) raw = JadeInventory.Create(itemId, run.Compass.Floor);
            else if (JadeInventory.IsCompass(itemId)) raw = JadeInventory.CreateCompass(itemId);
            uint key = run.NextDropKey++;
            ushort scene = run.NextDropScene++;
            var drop = new DungeonGroundDrop(key, scene, itemId, 1, s.MapId, false, -1, raw);
            s.GroundDrops[key] = drop;
            newDrops.Add(drop);
        }
        await SendAsync(stream, s, 0, 38, Packets.GroundDeath(actor, (ushort)s.Selected.Id, newDrops), "miang-ground38");
        return true;
    }

    private void OnMiangDungeonCleared(GameSession s)
    {
        if (s.MiangRun != null) s.MiangRun.Cleared = true;
    }

    private async Task TryIssueDamagedCompassMailAsync(GameSession s)
    {
        var run = s.MiangRun;
        if (run == null) return;
        s.MiangRun = null;
        if (run.Cleared || run.DamagedMailSent || run.Compass.Damaged || run.Compass.Special || run.Compass.DamagedItemId <= 0)
            return;
        if (s.Selected == null || s.Selected.Id != run.OwnerCharId) return;

        run.DamagedMailSent = true;
        try
        {
            var raw = MiangCatalog.Current.CreateCompassRaw(run.Compass.DamagedItemId);
            run.Options.CopyTo(raw, 128);
            raw[136] = (byte)Math.Clamp(run.RemainingNormal, 0, 255);
            raw[137] = (byte)Math.Clamp(run.RemainingFollower, 0, 255);
            BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(138), run.FusionPower);

            var st = await EnsureAuctionStateAsync();
            await _auctionLock.WaitAsync();
            try
            {
                AppendAuctionMail(st, run.OwnerCharId, run.OwnerAccount, "未央幻境", "损坏的司南补偿",
                    $"您在未央幻境 {run.Compass.Floor} 阶中途退出或掉线，系统为您补发对应阶段的损坏司南。", 0, 0,
                    new List<(long, long)> { (run.Compass.DamagedItemId, 1) }, rawItem: raw);
            }
            finally { _auctionLock.Release(); }
            _log.Write($"DIAG miang-damaged-mail char={run.OwnerCharId} floor={run.Compass.Floor} damagedItem={run.Compass.DamagedItemId} remNormal={run.RemainingNormal} remFollower={run.RemainingFollower}");
        }
        catch (Exception ex)
        {
            _log.Write($"DIAG miang-damaged-mail-error char={run.OwnerCharId} err={ex.Message}");
        }
    }
}

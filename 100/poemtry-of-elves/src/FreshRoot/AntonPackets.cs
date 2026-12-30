using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace FreshRoot;

// Anton raid wire formats. Behavior mirrors S100's AntonPackets
// (serve100-decompile, protocol-behavior reference only); re-implemented
// in FreshRoot style on top of Wire. Strings are U32 length + GBK bytes
// (the game's raid-packet reader), NOT Wire.PutStr (U16 + UTF-8).
// Op numbers: S2C noti 569-588, C2S cmd 650-662.
public static class AntonPackets
{
    static AntonPackets()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    private static readonly Encoding Gbk = Encoding.GetEncoding(54936);

    public static void PutStr(List<byte> w, string s, int maxBytes = 80)
    {
        byte[] bytes = Gbk.GetBytes(s ?? "");
        if (bytes.Length > maxBytes) bytes = bytes.Take(maxBytes).ToArray();
        Wire.PutU32(w, (uint)bytes.Length);
        w.AddRange(bytes);
    }

    private static void Z(List<byte> w, int n)
    {
        for (int i = 0; i < n; i++) w.Add(0);
    }

    // CHANNELINFO fields 7 and 8 are group and channel respectively. V34 N578
    // filters by both, and N571 looks up the first actor in that directory.
    // Little-endian bytes: local number (u16), channel (u8), group (u8).
    internal static uint DirectoryId(byte group, byte channel, int leader)
        => ((uint)group << 24) | ((uint)channel << 16) | ((uint)leader & 0xffffu);

    // One raid member (used by the directory Object and the Modify create body).
    public readonly record struct Seat(CharRow Row, byte Squad, byte Position);
    private static void Member(List<byte> w, CharRow row, AntonRaid raid, byte squad = 1, byte position = 0)
    {
        Wire.PutU16(w, (ushort)row.Id);
        // The local participant lookup matches name and origin server. LV is at +0x3D.
        w.Add((byte)(raid.Id >> 16)); // preserve the existing member identity byte
        PutStr(w, row.Name, 30);
        w.Add((byte)row.Job);
        w.Add((byte)CharStore.GetGrowType(row));
        w.Add(squad);
        w.Add(position);
        Wire.PutU32(w, (uint)row.Id);
        w.Add((byte)(raid.Id >> 24));
        // The raid list projects member +0x3D into character level.
        // The channel index is already in the raid ID, not this byte.
        w.Add(checked((byte)row.Level));
        // In a V34 Fiend War roster the byte following level is personal
        // dungeon wins in this raid (the client supplies the /1 denominator).
        w.Add(raid.RaidType switch {
            2 => raid.FiendWarClears?.GetValueOrDefault(row.Id) ?? (byte)0,
            3 => (byte)Math.Min(255, raid.PreyClears?.GetValueOrDefault((uint)row.Id) ?? 0),
            _ => (byte)row.Level
        });
        Wire.PutU32(w, 0);
        Wire.PutU16(w, 0);
        Wire.PutU32(w, 0);
        w.Add(0);
        PutStr(w, "", 30);
        w.Add(raid.RaidType == 3 && squad > 0 ? checked((byte)(10*squad+position+1)) : (byte)0);
        Wire.PutU16(w, 0);
        Wire.PutU32(w, 0);
        Wire.PutU32(w, 0);
        w.Add(0);
        w.Add(0);
        Wire.PutU32(w, 0);
        w.Add(0);
        Wire.PutU16(w, 0);
        w.Add(0);
        Wire.PutU32(w, 0);
        Z(w, 3);
        Wire.PutU32(w, 0);
        Wire.PutU32(w, 0);
        w.Add(0);
    }

    // One raid object (directory entry + create body).
    private static void Object(List<byte> w, AntonRaid raid, CharRow row, string displayTitle=null)
    {
        Wire.PutU32(w, raid.Id);
        PutStr(w, displayTitle??raid.Title, 80);
        w.Add(raid.RaidType);
        w.Add((byte)raid.State);
        w.Add((byte)raid.Phase);
        Wire.PutU32(w, 0);
        // Object offsets 138,13a,13b..13f,141,140,145,142.
        w.Add(raid.InviteMode);
        w.Add(raid.HardMode);
        Z(w,6);
        w.Add(raid.RoleMask);
        w.Add(0);
        w.Add(raid.ModeOption);
        Member(w, row, raid);
    }

    // N743 uses the same object as N577 followed by a count and one role/id pair per seat.
    internal static void SearchEntry(List<byte> w, AntonRaid raid, CharRow leader, CharRow[] members)
    {
        Object(w,raid,leader);
        w.Add(checked((byte)members.Length));
        foreach(var member in members)
        {
            w.Add(0); // no special role declared
            Wire.PutU32(w,(uint)member.Id);
        }
    }

    // noti 577 RAID_LIST (directory): U32(count) + [Object + U8(1)] per raid.
    public static byte[] Directory(IEnumerable<(AntonRaid Raid, CharRow Row, byte Count)> raids)
    {
        List<byte> w = new();
        var list = raids.ToArray();
        Wire.PutU32(w, (uint)list.Length);
        foreach (var (raid, row, count) in list)
        {
            Object(w, raid, row);
            w.Add(count);
        }
        return w.ToArray();
    }

    // 1353 reads kind + raid ID, then object (0), roster (1), or both (2).
    internal static void AppendInfo(List<byte> w, AntonRaid raid, CharRow leader, byte kind, IReadOnlyList<Seat> roster)
    {
        if(kind is 0 or 2)Object(w,raid,leader);
        if(kind is 1 or 2){
            w.Add(checked((byte)roster.Count));
            foreach(var member in roster)Member(w, member.Row, raid, member.Squad, member.Position);
        }
    }

    // noti 578 RAID_MODIFY, kind 0 = create (Object + members), 2 = object only, 3 = roster only.
    public static byte[] Modify(AntonRaid raid, CharRow row, int kind, IReadOnlyList<Seat>? members=null)
    {
        List<byte> w = new();
        Wire.PutU32(w, raid.Id);
        Wire.PutU32(w, (uint)kind);
        if (kind == 0)
        {
            Object(w, raid, row);
            var roster=members??new[]{new Seat(row,1,0)};
            w.Add((byte)roster.Count);
            foreach(var member in roster)Member(w, member.Row, raid, member.Squad, member.Position);
        }
        else if (kind == 3)
        {
            AppendInfo(w,raid,row,1,members ?? throw new ArgumentNullException(nameof(members)));
        }
        else if (kind == 2)
        {
            Object(w, raid, row);
        }
        return w.ToArray();
    }

    // noti 578 RAID_MODIFY, kind 1 = remove.
    public static byte[] ModifyRemove(uint raidId)
    {
        List<byte> w = new();
        Wire.PutU32(w, raidId);
        Wire.PutU32(w, 1u);
        return w.ToArray();
    }

    // noti 574 RAID_STATE: [state, phase].
    public static byte[] State(AntonRaid raid)
        => new byte[] { (byte)raid.State, (byte)raid.Phase };

    // noti 570 RAID_SET_SYMBOL: U8 count + sorted (U32 key, U32 value).
    public static byte[] Symbols(AntonRaid raid)
    {
        List<byte> w = new();
        var entries = raid.Symbols.OrderBy(kv => kv.Key).ToArray();
        w.Add((byte)entries.Length);
        foreach (var kv in entries)
        {
            Wire.PutU32(w, (uint)kv.Key);
            Wire.PutU32(w, (uint)kv.Value);
        }
        return w.ToArray();
    }

    // noti 572 RAID_DUNGEON_STATE: U8(0) + U8 count + sorted
    // (U32 dungeon, U8 state) + U32 hatchery (Symbols[8] if Symbols[7] > 0).
    public static byte[] Dungeons(AntonRaid raid)
    {
        List<byte> w = new();
        w.Add(0);
        var entries = raid.DungeonStates.OrderBy(kv => kv.Key).ToArray();
        w.Add((byte)entries.Length);
        foreach (var kv in entries)
        {
            Wire.PutU32(w, (uint)kv.Key);
            w.Add((byte)kv.Value);
        }
        uint hatchery = raid.GetSymbol(7) > 0 ? (uint)raid.GetSymbol(8) : 0u;
        Wire.PutU32(w, hatchery);
        return w.ToArray();
    }

    // noti 571 RAID_DUNGEON_PARTICIPATION_INFO:
    // U8(1) U32 dungeon U8(entered) U8(1) U16 charId.
    public static byte[] Participation(int dungeon, bool entered, int charId)
    {
        List<byte> w = new();
        w.Add(1);
        Wire.PutU32(w, (uint)dungeon);
        w.Add((byte)(entered ? 1 : 0));
        w.Add(1);
        Wire.PutU16(w, (ushort)charId);
        return w.ToArray();
    }

    // noti 585 RAID_ENTRY_COST_INFO: U32(1) U16 charId U8 ready U16 ticket count.
    public static byte[] EntryCost(int charId, bool ready, int ticketCount)
    {
        List<byte> w = new();
        Wire.PutU32(w, 1u);
        Wire.PutU16(w, (ushort)charId);
        w.Add((byte)(ready ? 1 : 0));
        Wire.PutU16(w, (ushort)ticketCount);
        return w.ToArray();
    }

    // noti 583 RAID_SET_TIMER: U8 kind + U32 dungeon + U32 due + U32 remaining.
    public static byte[] Timer(AntonTimer timer, long now)
    {
        List<byte> w = new();
        w.Add((byte)timer.Kind);
        Wire.PutU32(w, (uint)timer.Dungeon);
        Wire.PutU32(w, (uint)timer.Due);
        Wire.PutU32(w, (uint)Math.Max(0, timer.Due - now));
        return w.ToArray();
    }

    // noti 584 RAID_REMAIN_TIME: U8 kind + U32 seconds.
    public static byte[] Remaining(int kind, int seconds)
    {
        List<byte> w = new();
        w.Add((byte)kind);
        Wire.PutU32(w, (uint)Math.Max(0, seconds));
        return w.ToArray();
    }

    // noti 588 RAID_RESULT: U8(0) U8 phase U32 clearSeconds U16 deaths
    // U8(rank+2) U8(0).
    public static byte[] Result(AntonRaid raid)
    {
        List<byte> w = new();
        w.Add(0);
        w.Add((byte)raid.Phase);
        Wire.PutU32(w, (uint)raid.ClearSeconds);
        Wire.PutU16(w, (ushort)raid.Deaths);
        w.Add((byte)(AntonRaidCatalog.ResolveRank(raid.Deaths) + 2));
        w.Add(0);
        return w.ToArray();
    }

    // noti 587 RAID_REWARD_LIST: U8 type(0/1/3) U8 rowcount(0/1) +
    // [U16 charId U8 card Str name U8 job U8 itemcount(0/1) +
    //  (U8 flags U32 itemId U16 count U8(0) U32(0) U32(0))].
    public static byte[] Reward(AntonRaid raid, int type, CharRow row)
    {
        List<byte> w = new();
        w.Add((byte)type);
        AntonLoot loot = raid.Rewards.TryGetValue(type, out var l) ? l : new AntonLoot(0, 0, 0);
        int card = raid.SelectedCards.TryGetValue(type, out int c) ? c : 0;
        w.Add(1);
        Wire.PutU16(w, (ushort)row.Id);
        w.Add((byte)card);
        PutStr(w, row.Name, 30);
        w.Add((byte)row.Job);
        bool hasItem = loot.ItemId != 0 && loot.Count > 0;
        w.Add((byte)(hasItem ? 1 : 0));
        if (hasItem)
        {
            w.Add((byte)loot.Flags);
            Wire.PutU32(w, (uint)loot.ItemId);
            Wire.PutU16(w, (ushort)loot.Count);
            w.Add(0);
            Wire.PutU32(w, 0);
            Wire.PutU32(w, 0);
        }
        return w.ToArray();
    }

    // noti 575 RAID_MESSAGE style failure: U8(0) U16 code (used by
    // AntonProject for out-of-band failures like "raid state changed").
    public static byte[] Failure(int code)
    {
        List<byte> w = new();
        w.Add(0);
        Wire.PutU16(w, (ushort)code);
        return w.ToArray();
    }
}

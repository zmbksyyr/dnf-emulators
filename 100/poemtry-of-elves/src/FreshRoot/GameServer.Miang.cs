using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

internal sealed record MiangLoading(GameSession[] Members, JadeItem Ticket, int[] Funding, uint PartyId, int[] Characters)
{
    internal HashSet<GameSession> Ready { get; } = new();
}

// The ticket stays with its purchaser. Movement authority follows the
// remaining players. All changes are serialized by the run's PartyGate.
internal sealed class MiangParticipants(int[] members)
{
    internal List<int> Active {get;} = new(members);
    internal bool Finished {get;set;}
}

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
    public System.Threading.SemaphoreSlim PartyGate { get; init; } = new(1,1);
    public bool IsBoss(int room) => Template.Rooms[room].X==Template.BossX && Template.Rooms[room].Y==Template.BossY;
    internal MiangLoading? Loading { get; set; }
    public bool Cleared { get; set; }
    public bool DamagedMailSent { get; internal set; }
    internal Guid ReturnKey { get; set; }
    internal MiangParticipants? Participants { get; set; }
    internal int Navigator => Participants is { Active.Count: >0 } p ? p.Active[0] : OwnerCharId;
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
        var random = new Random(seed);
        Template = Template.SelectMaze(random.Next(100));
        compassRaw = (byte[])compassRaw.Clone();
        cat.NormalizeCounts(compass, compassRaw);
        Options = compassRaw.AsSpan(128, 8).ToArray();
        NormalCount = compassRaw[136];
        FollowerCount = compassRaw[137];
        FusionPower = BinaryPrimitives.ReadUInt16LittleEndian(compassRaw.AsSpan(138));
        RemainingNormal = NormalCount;
        RemainingFollower = FollowerCount;
        OwnerCharId = ownerCharId;
        OwnerAccount = ownerAccount;

        BuildRooms(random, compass.Damaged || compass.Special ? Array.Empty<int>() : cat.Villains(compassRaw));
    }

    private void BuildRooms(Random rng, int[] villains)
    {
        var cat = MiangCatalog.Current;
        var rooms = Template.Rooms;
        var bosses = rooms.Where(r => IsBoss(r.Index)).SelectMany(r => cat.Dungeons.Maps[r.MapId].Monsters)
            .Where(m => m.Boss).Select(m => m.Code).ToHashSet();
        var followers = Template.Follower.Where(id => !bosses.Contains(id)).ToArray();
        int[] altars = (int[])Template.Altars.Clone();
        rng.Shuffle(altars);
        var commonRooms = rooms.Where(r => r.Index != 0 && !IsBoss(r.Index) && !altars.Contains(r.Index)
            && cat.Dungeons.Maps[r.MapId].EventPos.Length > 0).ToArray();
        rng.Shuffle(commonRooms);
        var counts = new int[rooms.Length];
        int remaining = NormalCount;
        for (int pass = 0; remaining > 0; pass++)
        {
            int before = remaining;
            foreach (var r in commonRooms)
            {
                if (pass >= cat.Dungeons.Maps[r.MapId].EventPos.Length) continue;
                counts[r.Index]++;
                if (--remaining == 0) break;
            }
            if (before == remaining) throw new InvalidDataException($"Miang capacity {Compass.DungeonId}");
        }

        foreach (var r in rooms)
        {
            var list = new List<(ushort Actor, uint Code, byte Level, byte Type, byte Special, byte Ai)>();
            var roles = new Dictionary<ushort,string>();
            void Add(int id, int level, int type, string role)
            {
                ushort actor = checked((ushort)(403 + r.Index * 256 + list.Count));
                list.Add((actor, (uint)id, checked((byte)level), checked((byte)type), 0, 255));
                roles.Add(actor,role);
            }
            foreach (var m in cat.Dungeons.Maps[r.MapId].Monsters)
                Add(m.Code,m.Level,m.Type,m.Boss ? "boss" : "chest");
            for (int i=0; i<counts[r.Index]; i++)
                Add(Template.Common[rng.Next(Template.Common.Length)],Template.BasisLevel,0,"common");

            // Spawn on altar-room entry. Named (4) avoids the random super-champion (2) affixes.
            int altar = Array.IndexOf(altars,r.Index);
            if (altar >= 0 && altar < villains.Length)
                Add(villains[altar],Template.BasisLevel,4,"villain");
            else if (altar >= villains.Length && altar < villains.Length + FollowerCount)
                Add(followers[rng.Next(followers.Length)],Template.BasisLevel,4,"follower");
            RoomMonsters[(uint)r.Index] = list.ToArray();
            MonsterRoles[(uint)r.Index] = roles;
        }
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

    private static bool CanUseMiangCompass(GameSession member, GameSession leader)
    {
        if (leader.Phase == "Town" && leader.MiangRun == null)
            return member.Phase == "Town" && member.MiangRun == null && member.Town == leader.Town;

        return member.Phase == "Dungeon" && member.SettlementStarted && member.SettlementPublished
            && member.MiangRun is { Cleared: true, Loading: null } run
            && run.PartyGate == leader.MiangRun?.PartyGate && run.OwnerCharId == leader.Selected?.Id
            && member.DungeonId == run.Compass.DungeonId
            && (uint)member.Room < run.Template.Rooms.Length && run.IsBoss(member.Room);
    }

    // Serialize placement and funding with ordinary party joins and departures.
    private async Task HandleMiangPacketAsync(Stream stream, GameSession s, string remote, ushort op, byte[] body)
    {
        bool serialize=op is 1782 or 1891;
        if(serialize)await _partyGate.WaitAsync();
        try { await HandleMiangCoreAsync(stream,s,remote,op,body); }
        finally { if(serialize)_partyGate.Release(); }
    }

    private async Task ClearMiangPledgesAsync(GameSession[] members,bool allSlots=false)
    {
        var slots=Enumerable.Range(0,allSlots?4:members.Length)
            .Where(i=>allSlots || members[i].MiangFundingPrice!=0).ToArray();
        foreach(var member in members)member.MiangFundingPrice=0;
        foreach(int slot in slots)
            foreach(var m in members)
                await SendToSessionAsync(m,0,2051,MiangFundingPrice2051((ushort)slot,0),"miang-funding-clear");
    }

    private async Task RebindMiangPartyAsync(List<(string Account,uint Id)> roster,GameSession departed=null)
    {
        bool active=departed?.MiangPlacedItem!=null || departed?.MiangFundingPrice>0;
        if(departed!=null)
        {
            departed.MiangFundingPrice=0;
            departed.MiangPlacedItem=null;
            departed.MiangPlacedSlot=-1;
        }
        var online=roster.Select(x=>_online.GetValueOrDefault((int)x.Id))
            .Where(m=>m!=null && m.Selected!=null).ToArray();
        if(!active && !online.Any(m=>m.MiangPlacedItem!=null || m.MiangFundingPrice!=0))return;
        JadeItem ticket=null;
        if(online.Length==roster.Count && online.Length>0 && online[0].MiangPlacedItem is {} old
            && online.All(m=>CanUseMiangCompass(m,online[0]))
            && MiangCatalog.Current.FindCompass(old.ItemId) is {} def && (def.Party || online.Length==1))
            ticket=JadeInventory.ReadCompasses(online[0].Selected).FirstOrDefault(c=>
                c.Slot==old.Slot && c.ItemId==old.ItemId && c.Raw.SequenceEqual(old.Raw));
        foreach(var m in online)
        {
            m.MiangPlacedItem=m==online[0]?ticket:null;
            m.MiangPlacedSlot=m.MiangPlacedItem?.Slot??-1;
        }
        await ClearMiangPledgesAsync(online,true);
        foreach(var m in online)
            await SendToSessionAsync(m,0,1927,MiangEnterableCompass1927(ticket),"miang-roster-ticket");
    }

    private async Task HandleMiangCoreAsync(Stream stream, GameSession s, string remote, ushort op, byte[] body)
    {
        if (!CurrentPlayer(s))
        {
            await SendAsync(stream, s, 1, op, Packets.Fail(19), "miang-unauth");
            return;
        }
        // The native crafting requests include an inner 13-byte header.
        int payload=op switch {1783=>21,1784 or 1823=>12,1822=>32,_=>0};
        if(payload!=0){
            if(body.Length==payload+13)body=body[13..];
            if(body.Length!=payload || (op==1783 && body[0]>1)){
                await SendAsync(stream,s,1,op,MiangItemResultAck(4,-1),"miang-invalid-craft");
                return;
            }
        }
        switch (op)
        {
            case 1782:
            {
                if (body.Length is not (5 or 18) || !CanUseMiangCompass(s,s))
                { await SendAsync(stream,s,1,1782,Packets.Fail(19),"miang1782-context");return; }
                int pos=body.Length-5;
                byte action=body[pos];
                int slot=BitConverter.ToInt32(body,pos+1);
                _log.Write($"DIAG miang1782 char={s.Selected.Id} action={action} slot={slot} len={body.Length} party={s.PartyId}");
                var party=s.PartyId==0 ? new[]{s} : SpecialMembers(s);
                if (action == 1 && s.MiangPlacedSlot>=0) // Remove
                {
                    if(party.Length==0 || party[0]!=s) party=new[]{s};
                    s.MiangPlacedItem=null;
                    s.MiangPlacedSlot = -1;
                    await ClearMiangPledgesAsync(party);
                    foreach(var member in party) await SendAsync(member.Stream!, member, 0, 1927, MiangEnterableCompass1927(null), "miang-remove-1927");
                    await SendAsync(stream, s, 1, 1782, MiangDungeonAck(0, action, slot), "miang-remove-ok1782");
                    return;
                }
                if(party.Length==0 || party[0]!=s || party.Any(m=>!CanUseMiangCompass(m,s)))
                { await SendAsync(stream,s,1,1782,MiangDungeonAck(4,action,slot),"miang-party-unavailable");return; }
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
                    if(!def.Party && party.Length>1)
                    { await SendAsync(stream,s,1,1782,MiangDungeonAck(4,action,slot),"miang-place-solo-only");return; }
                    await ClearMiangPledgesAsync(party);
                    _log.Write($"DIAG miang-place char={s.Selected.Id} power={JadeInventory.WornVirtualPower(s.Selected)} required={MiangCatalog.Current.FloorsById[def.Floor].RequiredPower}");
                    s.MiangPlacedItem=compass;
                    s.MiangPlacedSlot = slot;
                    await SendCompassesAsync(stream, s);
                    foreach(var member in party) await SendAsync(member.Stream!, member, 0, 1927, MiangEnterableCompass1927(compass), "miang-place-1927");
                    await SendAsync(stream, s, 1, 1782, MiangDungeonAck(0, action, slot), "miang-place-ok1782");
                    return;
                }
                if (action == 2) // Enter
                {
                    await EnterMiangDungeonAsync(stream, s, slot, party);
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
            case 1891: // Optional 13-byte request header, then price:i32
            {
                var party=SpecialMembers(s);
                int index=Array.IndexOf(party,s);
                if (body.Length is not (4 or 17) || index<=0 || party.Length is <2 or >4 ||
                    party.Any(m=>!CanUseMiangCompass(m,party[0])) ||
                    party[0].MiangPlacedItem is not {} ticket || MiangCatalog.Current.FindCompass(ticket.ItemId)?.Party!=true)
                {
                    await SendAsync(stream, s, 1, 1891, Packets.Fail(19), "miang-fund-bad");
                    return;
                }
                int price = BitConverter.ToInt32(body, body.Length-4);
                var proposed=party.Select(m=>m.MiangFundingPrice).ToArray();
                proposed[index]=price;
                if(!CharStore.ValidMiangFunding(party.Select(m=>m.Selected!).ToArray(),proposed,out _))
                { await SendAsync(stream,s,1,1891,Packets.Fail(19),"miang-fund-invalid");return; }
                s.MiangFundingPrice = price;
                foreach(var member in party) await SendAsync(member.Stream!, member, 0, 2051, MiangFundingPrice2051((ushort)index, (uint)price), "miang-fund-2051");
                await SendAsync(stream, s, 1, 1891, new byte[] { 1 }, "miang-fund-ok1891");
                return;
            }
        }
    }

    private async Task SendDungeonGearAsync(Stream stream, GameSession member)
    {
        var row = member.Selected;
        if (row == null) return;
        await SendAsync(stream, member, 0, 13, Packets.WornSnapshot13(row), "dungeon-worn13");
        await SendAsync(stream, member, 0, 13, TalismanInventory(row), "dungeon-item13-c46");
        foreach (var worn in CharStore.GetWornTalismans(row))
            await SendAsync(stream, member, 0, 14, TalismanWorn14(worn), "dungeon-talisman-worn14");
    }

    private async Task EnterMiangDungeonAsync(Stream stream, GameSession s, int slot, GameSession[] members)
    {
        if (s.MiangPlacedSlot != slot || slot < 0 || slot > 99)
        {
            await SendAsync(stream, s, 1, 1782, MiangDungeonAck(4, 2, slot), "miang-enter-not-placed");
            return;
        }
        var compass = JadeInventory.ReadCompasses(s.Selected!).FirstOrDefault(c => c.Slot == slot);
        if (compass == null || s.MiangPlacedItem is not {} placed || placed.ItemId!=compass.ItemId || !placed.Raw.SequenceEqual(compass.Raw))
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

        var now=DateTimeOffset.UtcNow;
        int seed=Random.Shared.Next(1,int.MaxValue);
        var gate=new System.Threading.SemaphoreSlim(1,1);
        // Identical layouts, independent loot and kill counters.
        var runs=members.Select(_=>new MiangRunState(def,compass.Raw,s.Selected.Id,s.Account!,seed){PartyGate=gate}).ToArray();
        var run=runs[0];
        var participation=new MiangParticipants(members.Select(m=>m.Selected!.Id).ToArray());
        var token=Guid.NewGuid();
        foreach(var sessionRun in runs){sessionRun.ReturnKey=token;sessionRun.Participants=participation;}
        _log.Write($"DIAG miang-spawn ticket={def.ItemId} floor={def.Floor} power={run.FusionPower} options={Convert.ToHexString(run.Options)} roles={string.Join(",",run.MonsterRoles.Values.SelectMany(m=>m.Values).GroupBy(v=>v).Select(g=>$"{g.Key}={g.Count()}"))}");
        uint firstMap=(uint)run.Template.Rooms[0].MapId;
        byte[] info1926=run.BuildDungeonInfo1926();
        var pending=new MiangLoading(members,placed,members.Select(m=>m.MiangFundingPrice).ToArray(),
            s.PartyId,members.Select(m=>m.Selected!.Id).ToArray());
        var (validated,err)=_store.CommitMiangAdmission(members.Select(m=>m.Selected!).ToArray(),placed,def,now,true,Guid.Empty,pending.Funding);
        if(validated==null || members.Any(m=>_store.FindCharacter(m.Selected!.Id)?.StateJson!=m.Selected.StateJson))
        {
            await SendAsync(stream,s,1,1782,MiangDungeonAck(validated==null?err:4u,2,slot),"miang-enter-commit-fail");
            return;
        }
        bool retry = s.MiangRun != null;
        if (retry)
        {
            // Keep the old settlement and ticket intact if any reward cannot be delivered.
            foreach (var member in members)
            {
                await ClaimFreeCardOnExitAsync(member.Stream!, member, "miang-retry");
                if (member.FreeCardIndex < 0)
                {
                    await SendAsync(stream,s,1,1782,MiangDungeonAck(4,2,slot),"miang-retry-reward-pending");
                    return;
                }
            }
            _log.Write($"DIAG miang-retry char={s.Selected.Id} from={s.DungeonId} to={def.DungeonId} members={members.Length}");
        }
        for (int i = 0; i < members.Length; i++)
        {
            var m = members[i];

            runs[i].Loading=pending;
            m.MiangPlacedSlot = -1;
            m.MiangFundingPrice = 0;
            m.MiangPlacedItem=null;
            m.MiangLoadCancelled=false;
            m.MiangRun = runs[i];
            if (!retry)
            {
                m.PreDungeonTown = m.Town;
                m.PreDungeonArea = m.Area;
                m.PreDungeonX = m.X;
                m.PreDungeonY = m.Y;
                m.PreDungeonDir = m.Dir;
            }
            m.CardEquipment = 0;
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

        }
        for (int i=0;i<members.Length;i++)
        {
            var m=members[i];
            var ms=m.Stream!;
            if(i==0) await SendAsync(ms,m,1,1782,MiangDungeonAck(0,2,slot),"miang-enter-accepted1782");
            await SendAsync(ms, m, 0, 27, new byte[47], "miang-enter-selector27");
            await SendCompassesAsync(ms, m);
            await SendAsync(ms, m, 0, 1927, MiangEnterableCompass1927(null), "miang-enter-clear1927");
            // C1782 preserves town actor and party. No ordinary C16 selection handshake.
            var permission=S100LogBytes.DungeonOp5.ToArray();
            BinaryPrimitives.WriteUInt32LittleEndian(permission.AsSpan(2),m.DungeonId);
            await SendAsync(ms, m, 0, 5, permission, "miang-dgn-op5");
            await SendPetsAsync(ms,m);
            await SendAsync(ms, m, 0, 13, Packets.ItemHead13(), "miang-dgn-item13-head");
            await SendAsync(ms, m, 0, 1437, S100LogBytes.Town1437.ToArray(), "miang-dgn-1437");
            await SendJadesAsync(ms, m);
            uint gold = (uint)Math.Max(0, CharStore.GetGold(m.Selected!));
            var inv = CharStore.GetInventory(m.Selected!);
            ushort extra = CharStore.GetExpansionExtraSlots(m.Selected!);
            await SendAsync(ms, m, 0, 13, Packets.ItemMain13(gold, inv, extra, CharStore.GetUnsealed(m.Selected!), CharStore.GetDurability(m.Selected!), CharStore.GetItemEnchant(m.Selected!)), "miang-dgn-item13-main");
            await SendAsync(ms, m, 0, 13, Packets.ItemContainer13(31u), "miang-dgn-c31");
            await SendAsync(ms, m, 0, 13, MedalInventory(m.Selected!), "miang-dgn-c38");
            await SendDungeonGearAsync(ms, m);
            await SendCompassesAsync(ms, m);

            byte[] info28 = Packets.DungeonInfo(m.DungeonId, m.DungeonDifficulty);
            info28[8] = (byte)run.Template.BossX;
            info28[9] = (byte)run.Template.BossY;
            await SendAsync(ms, m, 0, 28, info28, "miang-dgn-info28");
            await SendAsync(ms, m, 0, 1926, info1926, "miang-dgn-info1926");
            await SendAsync(ms, m, 0, 29, StartMapFor(m, firstMap, null), "miang-dgn-startmap29");
            await SendAsync(ms,m,0,36,FatiguePacketFor(m),"miang-loading-fatigue36");
            await SendAsync(ms,m,0,120,S100LogBytes.TownOp120Noti.ToArray(),"miang-dgn-noti120");
        }
        _log.Write($"DIAG miang-loading char={s.Selected!.Id} power={JadeInventory.WornVirtualPower(s.Selected)} map={firstMap} dungeon={def.DungeonId} floor={def.Floor} party={def.Party} members={members.Length} special={def.Special} damaged={def.Damaged}");
    }

    // The town client can reject a transfer (132) even after receiving map 29.
    private void CancelMiangLoading(MiangLoading pending, string reason)
    {
        foreach(var m in pending.Members)
        {
            if(m.MiangRun?.Loading!=pending)continue;
            m.MiangLoadCancelled=true;
            m.MiangRun=null;
            m.DungeonId=m.MapId=0;
            m.DungeonDifficulty=0;
            m.Phase="Town";
        }
        _log.Write($"DIAG miang-load-cancel reason={reason} ticket={pending.Ticket.ItemId}");
    }

    private async Task<bool> HandlePendingMiangAsync(GameSession s,string remote,ushort op,byte[] body)
    {
        if(s.MiangRun is not { Loading: {} pending } run)return false;
        await run.PartyGate.WaitAsync();
        try
        {
            if(s.MiangRun!=run || run.Loading==null)return true;
            bool expired=DateTimeOffset.UtcNow-s.DungeonEnteredAt>TimeSpan.FromMinutes(2);
            // N27 automatically sends C132 before the client reads N28/N29.
            // Replying with town data here overrides the pending Miang transfer.
            if(op==132 && body.Length==0 && !expired && s.Phase=="DungeonSelect" &&
               s.DungeonId==run.Compass.DungeonId && pending.Members.Contains(s) && CurrentPlayer(s))
            {
                _log.Write($"DIAG miang-selector-cancel-ignored char={s.Selected!.Id} dungeon={s.DungeonId} map={s.MapId}");
                return true;
            }
            if(op is 132 or 42 or 35 || expired)
            {
                CancelMiangLoading(pending,$"op{op}");
                return op is not (132 or 35 or 1782);
            }
            if(op!=37)return op is not (469 or 1270 or 1715);
            if(body.Length!=8 || !pending.Ready.Add(s) || pending.Ready.Count!=pending.Members.Length)return true;
            var members=pending.Members;
            CharRow[] rows;
            uint error;
            await _partyGate.WaitAsync();
            try
            {
                if(members.Any(m=>m.MiangRun?.Loading!=pending || !CurrentPlayer(m) ||
                    m.Phase!="DungeonSelect" || m.PartyId!=pending.PartyId) ||
                    !members.Select(m=>m.Selected!.Id).SequenceEqual(pending.Characters) ||
                    (pending.PartyId!=0 && !SpecialMembers(members[0]).SequenceEqual(members)))
                {
                    CancelMiangLoading(pending,"membership");
                    return true;
                }
                (rows,error)=_store.CommitMiangAdmission(members.Select(m=>m.Selected!).ToArray(),
                    pending.Ticket,run.Compass,DateTimeOffset.UtcNow,false,members[0].MiangRun!.ReturnKey,pending.Funding);
            }
            finally { _partyGate.Release(); }
            if(rows==null)
            {
                CancelMiangLoading(pending,$"commit-{error}");
                foreach(var m in members)await SendAsync(m.Stream!,m,1,37,Packets.Fail(19),"miang-load-failed");
                return true;
            }
            if(members.Length>1 && CharStore.PendingCompass(rows[0])!=null)
                _liveCompassClaims.TryAdd(run.ReturnKey,0);
            for(int i=0;i<members.Length;i++)
            {
                ApplyTicketRow(members[i],rows[i]);
                members[i].MiangRun!.Loading=null;
                members[i].Phase="Dungeon";
            }
            if(pending.Funding.Any(price=>price>0))
                for(int i=0;i<members.Length;i++)
                    if(i==0 || pending.Funding[i]>0)
                        await SendAsync(members[i].Stream!,members[i],0,14,
                            Packets.UpdateItem14(0,0,CharStore.GetGold(rows[i])),"miang-funding-gold14");
            _log.Write($"DIAG miang-loaded char={run.OwnerCharId} ticket={pending.Ticket.ItemId} members={members.Length}");
            await SendCompassesAsync(members[0].Stream!,members[0]);
            foreach(var m in members)
                await DispatchCoreAsync(m.Stream!,m,remote,37,body);
            return true;
        }
        finally {run.PartyGate.Release();}
    }

    private async Task<bool> RouteMiangPartyAsync(GameSession s,string remote,ushort op,byte[] body)
    {
        if (_specialDispatch.Value==s || s.MiangRun is not {} run) return false;
        if (s.Phase=="Dungeon" && run.Template.Altars.Contains(s.Room) && op is not (35 or 132 or 707))
            _log.Write($"DIAG miang-altar map={s.MapId} room={s.Room} op={op} length={body.Length}");
        if (s.PartyId==0 || op is not (39 or 45)) return false;
        var room=s.Room;
        await run.PartyGate.WaitAsync();
        try
        {
            if(s.MiangRun!=run || room!=s.Room) return true;
            var party=SpecialMembers(s).Where(m=>m.MiangRun?.PartyGate==run.PartyGate && m.Phase=="Dungeon").ToArray();
            if(party.Length==0 || !party.Contains(s) || party.Any(m=>m.Room!=room) ||
               op==45 && s.Selected?.Id!=run.Navigator)
            {
                if(op==45) await SendAsync(s.Stream!,s,1,45,Packets.Fail(20),"miang-move-leader");
                return true;
            }
            foreach(var member in party) await SpecialDispatchAsync(member,remote,op,body);
            return true;
        }
        finally { run.PartyGate.Release(); }
    }

    private async Task<bool> HandleMiangRoomMoveAsync(Stream stream, GameSession s, byte[] body)
    {
        if (s.MiangRun == null || body.Length < 2) return false;
        byte tx = body[0], ty = body[1];
        var (mapId, idx) = s.MiangRun.RoomAt(tx, ty);
        if(idx==s.Room) { await SendAsync(stream,s,1,45,new byte[]{1},"miang-same-room");return true; }
        var current=s.MiangRun.Template.Rooms[s.Room];
        int gate=(tx-current.X,ty-current.Y) switch {(1,0)=>1,(0,-1)=>2,(-1,0)=>4,(0,1)=>8,_=>0};
        if (idx < 0 || (current.Gates & gate)==0 || s.Phase!="Dungeon" || s.SettlementStarted || !RoomClearedFor(s))
        {
            await SendAsync(stream, s, 1, 45, Packets.Fail(20), "miang-move-noroom45");
            return true;
        }
        s.MapId = mapId;
        s.Room = idx;
        s.RoomKills.Clear();
        s.KilledByMap.TryGetValue(mapId, out var killed);
        if (s.MiangRun.Template.Altars.Contains(idx))
            _log.Write($"DIAG miang-altar-entry map={mapId} room={idx} followers={s.MiangRun.FollowerCount} actors={string.Join(",",s.MiangRun.RoomMonsters[(uint)idx].Select(m=>$"{m.Actor}/{m.Code}"))}");
        await SendAsync(stream, s, 1, 45, new byte[] { 1 }, "miang-move-ack45");
        await SendAsync(stream, s, 0, 29, StartMapFor(s, mapId, killed), "miang-move-map29");
        return true;
    }

    private async Task<bool> HandleMiangMonsterDropsAsync(Stream stream, GameSession s, ushort actor)
    {
        var run = s.MiangRun;
        if (run == null || s.Selected == null) return false;
        string role = "common";
        if (run.MonsterRoles.TryGetValue((uint)s.Room, out var mapRoles) && mapRoles.TryGetValue(actor, out var r))
            role = r;

        if (role == "common" && run.RemainingNormal > 0) run.RemainingNormal--;
        else if (role == "follower" && run.RemainingFollower > 0) run.RemainingFollower--;

        var rolled = MiangCatalog.Current.RollDropItems(run.Compass.Floor, role == "chest" ? "common" : role, run.Compass.Party, run.Options, Random.Shared);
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
        await SendAsync(stream, s, 0, 38, GroundDeathWithPot(s,actor, (ushort)s.Selected.Id, newDrops), "miang-ground38");
        return true;
    }

    private void OnMiangDungeonCleared(GameSession s)
    {
        if(s.MiangRun is not {} run)return;
        run.Cleared=true;
        if(CurrentPlayer(s) && _store.SettleFragments(s,run) is {} saved)
        {
            ApplyTicketRow(s,saved);
            s.CompassBalances=_store.FragmentBalance(saved);
        }
    }

    private async Task TryIssueDamagedCompassMailAsync(GameSession s)
    {
        var run = s.MiangRun;
        if (run == null) return;
        s.MiangPlacedItem = null;
        s.MiangPlacedSlot = -1;
        s.MiangFundingPrice = 0;
        if(run.Loading!=null)
        {
            await run.PartyGate.WaitAsync();
            try
            {
                if(s.MiangRun!=run)return;
                if(run.Loading is {} pending){CancelMiangLoading(pending,"disconnect");return;}
            }
            finally {run.PartyGate.Release();}
        }
        await run.PartyGate.WaitAsync();
        try
        {
            if(s.MiangRun!=run)return;
            s.MiangRun=null;
            var group=run.Participants;
            if(group!=null && s.Selected!=null)group.Active.Remove(s.Selected.Id);
            foreach(var other in _online.Values.Where(m=>m.MiangRun?.PartyGate==run.PartyGate))
                other.MiangFundingPrice=0;
            if(group?.Active.Count>0)return;
            _liveCompassClaims.TryRemove(run.ReturnKey,out _);
            if(run.Cleared || group?.Finished==true)return;
            // Last departure only. A disconnected owner's durable claim is
            // recovered at login, using the existing unique mail receipt.
            var owner=s.Selected?.Id==run.OwnerCharId?s:_online.GetValueOrDefault(run.OwnerCharId);
            if(owner?.Selected?.Id==run.OwnerCharId && owner.Account==run.OwnerAccount)
                await RecoverCompassAsync(owner,run.ReturnKey,run);
        }
        finally {run.PartyGate.Release();}
    }
}

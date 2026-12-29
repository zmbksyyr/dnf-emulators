using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameSession
{
    // The parent map, kills, loot, and encounter clock stay attached to the
    // original battle. A new connection never inherits the personal scene.
    internal OzmaPersonalRoom? OzmaPersonal;
    internal int NextPersonalActor = 402;
}

internal enum OzmaPersonalPhase { Loading, Active, Returning, Complete }

internal sealed record OzmaPersonalRoom(OzmaRun Raid, int Owner, uint Dungeon,
    DateTimeOffset Entered, SpecialDungeons.Room Parent, SpecialDungeons.Room Room,
    byte Slot, uint X, uint Y, DateTimeOffset Deadline, bool Counter, ushort Victim)
{
    internal OzmaPersonalPhase Phase;
    internal readonly HashSet<(GameSession Peer, Guid Visit)> Observers = new();
    internal readonly Guid Visit = Guid.NewGuid();

    internal bool Matches(GameSession s) => s.Ozma == Raid && s.Selected?.Id == Owner &&
        s.SpecialRunKind == 8 && s.DungeonEnteredAt == Entered && s.Phase == "Dungeon" &&
        s.DungeonId == Dungeon && s.MapId == Parent.Id;
}

public sealed partial class OzmaRun
{
    internal bool BeginPersonal(int id, DateTimeOffset entered, DateTimeOffset now, bool special, out bool counter)
    {
        counter = false;
        bool pattern;
        lock (Symbols) pattern = Symbols.GetValueOrDefault(255u) == 1;
        if(Phase==2 && ActivePattern==255)pattern=true;
        lock (_meters)
        {
            RefreshMeters(now);
            if (!_meters.TryGetValue(id, out var m) || entered == default || m.Entry != entered ||
                m.Camp != default || m.Transformed || now < m.Mercy) return false;
            counter = !special && pattern && m.Value > 0;
            if (!counter && m.Value > 0) return false;
            m.Transformed = !counter;
            return true;
        }
    }
}

public sealed partial class GameServer
{
    private bool BattleMember(GameSession p,OzmaRun raid,int port) =>
        p.GamePort==port && p.Ozma==raid && p.SpecialRunKind==8 && p.PartyId!=0 &&
        p.PartyId==p.SpecialRunPartyId && CurrentPlayer(p) && p.Stream!=null &&
        raid.Link.Seats.TryGetValue(p.Selected.Id,out var party) && party==p.PartyId;

    private bool ReadyRaidActor(GameSession p,OzmaRun raid) =>
        BattleMember(p,raid,p.GamePort) && p.Phase=="Dungeon" && !p.SettlementStarted &&
        !raid.Failed && !raid.Finished && !raid.InBreak && LiveRun(raid,DateTimeOffset.UtcNow);

    private static byte[] BuildModernSymbols570(OzmaRun raid)
    {
        var state=new AntonRaid();
        lock(raid.Symbols)
            foreach(var pair in raid.Symbols.OrderBy(x=>x.Key).Take(255))state.Symbols[(int)pair.Key]=pair.Value;
        return AntonPackets.Symbols(state);
    }

    private const uint OzmaSeed = 523124044u;
    private static bool IsOzmaPersonalMap(uint id) => id is >= 100002200 and <= 100002203
        or >= 100003235 and <= 100003238 or >= 100003250 and <= 100003253 or 100002915 or 100002918;

    private static bool InOzmaPersonalRoom(GameSession s) =>
        s.OzmaPersonal is { Phase: not OzmaPersonalPhase.Complete } scene && scene.Matches(s);

    private static bool OzmaParentRoomClearing(GameSession p, byte[] body)
    {
        if (body.Length < 4 || !Packets.IsBossRoom(p.MapId)) return false;
        uint actor = BitConverter.ToUInt32(body);
        if (!Packets.BaseRoomMonsters(p.MapId).Any(m => m.Item1 == actor)) return false;
        var killed = new HashSet<uint>(p.KilledByMap.GetValueOrDefault(p.MapId) ?? []);
        return killed.Add(actor) && Packets.RoomMonsterCount(p.MapId) > 0 &&
            Packets.ClearedEnemyCount(p.MapId, killed) >= Packets.RoomMonsterCount(p.MapId);
    }

    // All transitions, including timeout and peer loading, use the ordinary
    // party gate. A proxy may only move a member of its own current battle.
    private async Task<bool> HandleOzmaPersonalMoveAsync(GameSession sender, OzmaRun raid, byte[] body)
    {
        ushort actor = BitConverter.ToUInt16(body);
        byte gx = body[2], gy = body[3], slot = body[4];
        uint x = BitConverter.ToUInt32(body, 5), y = BitConverter.ToUInt32(body, 9);
        bool returning = x == 0 && y == 0;
        if (slot > (returning ? 7 : 3)) return false;
        await _partyGate.WaitAsync();
        try
        {
            if (!ReadyRaidActor(sender, raid)) return false;
            var target = SpecialMembers(sender).FirstOrDefault(p => p.Selected.Id == actor);
            if (target == null || !ReadyRaidActor(target, raid) || target.Ozma != raid ||
                sender.DungeonId != target.DungeonId || sender.MapId != target.MapId ||
                sender.Room != target.Room || (target != sender && InOzmaPersonalRoom(sender))) return false;
            var now = DateTimeOffset.UtcNow;
            var old = target.OzmaPersonal;
            if (old != null && !old.Matches(target)) old = target.OzmaPersonal = null;
            Task Ack() => SendToSessionAsync(sender, 1, 1900, Packets.Ack(), "ozma-personal-ack1900");
            if (returning)
            {
                // V34 sends a self reset in the staging hubs, which have no ego maps.
                if (old == null)
                {
                    if (sender != target || gx != 0 || gy != 0 || slot != 0 ||
                        target.DungeonId is not (100000592 or 100000597 or 100000602)) return false;
                    await Ack();
                    return true;
                }
                if (gx != old.Parent.X || gy != old.Parent.Y ||
                    old.Phase == OzmaPersonalPhase.Loading && now < old.Deadline) return false;
                await Ack();
                if (old.Phase == OzmaPersonalPhase.Returning)
                    await SendOzmaParentAsync(target, old.Parent);
                else if (old.Phase != OzmaPersonalPhase.Complete)
                    await ReturnOzmaPersonalLockedAsync(target, old, now, old.Phase == OzmaPersonalPhase.Active);
                return true;
            }
            if (old is { Phase: not OzmaPersonalPhase.Complete })
            {
                if (old.Phase == OzmaPersonalPhase.Returning || old.Slot != slot || old.X != x ||
                    old.Y != y || old.Room.X != gx || old.Room.Y != gy) return false;
                await Ack();
                return true;
            }

            // Destination comes from the server's extracted map layout. Pixel
            // positions are a duplicate discriminator, never an actor or map id.
            var rooms = SpecialDungeons.Find(target.DungeonId)?.Rooms;
            var parent = rooms?.FirstOrDefault(r => r.Id == target.MapId);
            var room = rooms?.FirstOrDefault(r => r.X == gx && r.Y == gy && IsOzmaPersonalMap(r.Id));
            if (parent == null || room == null || IsOzmaPersonalMap(parent.Id) ||
                x is 0 or > ushort.MaxValue || y is 0 or > ushort.MaxValue) return false;
            bool special = room.Id is >= 100003250 and <= 100003253 or 100002918;
            int victim = Math.Max(target.NextPersonalActor,
                Packets.BaseRoomMonsters(parent.Id).Select(m => (int)m.Item1).DefaultIfEmpty(401).Max() + 1);
            if (victim > ushort.MaxValue ||
                !raid.BeginPersonal(actor, target.DungeonEnteredAt, now, special, out bool counter)) return false;
            target.NextPersonalActor = victim + 1;
            var scene = new OzmaPersonalRoom(raid, actor, target.DungeonId, target.DungeonEnteredAt,
                parent, room, slot, x, y, now.AddSeconds(special ? 30 : 32), counter, (ushort)victim);
            target.OzmaPersonal = scene;
            await Ack();
            if (!CurrentPlayer(target) || !scene.Matches(target)) return true;
            // The V34 client creates its own victim. Emitting a second actor here
            // would duplicate that monster and leak kills into the parent scene.
            var packet = Packets.StartMap(room.Id, OzmaSeed);
            packet[0] = gx;
            packet[1] = gy;
            await SendToSessionAsync(target, 0, 29, packet, "ozma-personal-enter29");
            await SyncOzmaPersonalPeersAsync(target, scene, room, false);
            await SyncOzmaMeterAsync(target, "ego-sync");
            return true;
        }
        finally { _partyGate.Release(); }
    }

    private Task SendOzmaParentAsync(GameSession target, SpecialDungeons.Room room) =>
        SendToSessionAsync(target, 0, 29, Packets.ResumeStoryRoom(room.X, room.Y, OzmaSeed), "ozma-parent-resume29");

    private async Task ReturnOzmaPersonalLockedAsync(GameSession target, OzmaPersonalRoom scene,
        DateTimeOffset now, bool cleared)
    {
        if (!ReferenceEquals(scene, target.OzmaPersonal) || !scene.Matches(target) || !CurrentPlayer(target) ||
            scene.Phase is OzmaPersonalPhase.Returning or OzmaPersonalPhase.Complete) return;
        scene.Phase = OzmaPersonalPhase.Returning;
        bool success = cleared && now < scene.Deadline && !target.PlayerDead && !target.SettlementStarted;
        await SendOzmaParentAsync(target, scene.Parent);
        await SyncOzmaPersonalPeersAsync(target, scene, scene.Parent, false);
        await SyncOzmaMeterAsync(target, scene.Counter ? "ego-sync" : success ? "ego-clear" : "ego-fail");
    }

    private async Task SyncOzmaPersonalPeersAsync(GameSession target, OzmaPersonalRoom scene,
        SpecialDungeons.Room destination, bool loaded)
    {
        if (!SpecialDungeons.OzmaIndividualRoom(scene.Dungeon)) return;
        var roster = _parties.Members(target.PartyId);
        int moving = roster.FindIndex(m => m.Item1 == target.Account && m.Item2 == scene.Owner);
        if (moving is < 0 or >= 4) return;
        foreach (var peer in SpecialMembers(target))
        {
            if (peer == target || peer.Ozma != scene.Raid || peer.Phase != "Dungeon" ||
                peer.DungeonId != scene.Dungeon || peer.MapId != scene.Parent.Id ||
                peer.SpecialPeerReadyMap != peer.MapId || InOzmaPersonalRoom(peer) ||
                !BattleMember(peer, scene.Raid, target.GamePort)) continue;
            int slot = roster.FindIndex(m => m.Item1 == peer.Account && m.Item2 == peer.Selected.Id);
            if (slot is < 0 or >= 4) continue;
            // A ready observer has no C37 of its own, so finish the slot move
            // immediately. A second return may reach C37 after its partner.
            if (destination != scene.Parent || scene.Observers.Add((peer, peer.OzmaPersonal?.Visit ?? Guid.Empty)))
            {
                var packet = Packets.ResumeStoryRoom(destination.X, destination.Y, OzmaSeed);
                packet[^1] = (byte)moving;
                await SendToSessionAsync(peer, 0, 29, packet, "ozma-personal-peer29");
                await SendToSessionAsync(peer, 0, 30, new byte[5], "ozma-personal-peer30");
            }
            if (loaded)
            {
                var packet = Packets.ResumeStoryRoom(scene.Parent.X, scene.Parent.Y, OzmaSeed);
                packet[^1] = (byte)slot;
                await SendToSessionAsync(target, 0, 29, packet, "ozma-restored-peer29");
            }
        }
    }

    private async Task TickOzmaPersonalAsync(GameSession s, DateTimeOffset now)
    {
        if (s.OzmaPersonal is not { Phase: OzmaPersonalPhase.Loading or OzmaPersonalPhase.Active } scene ||
            now < scene.Deadline || !scene.Matches(s)) return;
        await _partyGate.WaitAsync();
        try { await ReturnOzmaPersonalLockedAsync(s, scene, now, false); }
        finally { _partyGate.Release(); }
    }

    private async Task<bool> RouteOzmaPersonalAsync(GameSession s, ushort op, byte[] body)
    {
        var scene = s.OzmaPersonal;
        if (scene == null) return false;
        // SpecialDispatch already owns the non-reentrant party semaphore.
        // A parent-room kill must never be routed to a personal victim.
        if(_specialDispatch.Value==s && op is 39 or 45)
            return scene.Matches(s) && scene.Phase!=OzmaPersonalPhase.Complete;
        if(scene.Phase==OzmaPersonalPhase.Complete && op!=37)return false;
        if (!scene.Matches(s)) { s.OzmaPersonal = null; return false; }
        var now = DateTimeOffset.UtcNow;
        await TickOzmaPersonalAsync(s, now);
        // C46 already requires a real parent clear and must never receive a
        // standalone ACK. C38 is skill use, valid even in the isolated room.
        if (op is not (37 or 39 or 40 or 41 or 43 or 45 or 653 or 654 or 1741 or 1898)) return false;
        await _partyGate.WaitAsync();
        try
        {
            if (!ReferenceEquals(s.OzmaPersonal, scene) || !scene.Matches(s) || !CurrentPlayer(s)) return true;
            if (scene.Phase == OzmaPersonalPhase.Complete && op != 37) return false;
            if (op == 37)
            {
                await SendToSessionAsync(s, 1, 37, Packets.Ack(), "ozma-personal-loaded37");
                if (scene.Phase == OzmaPersonalPhase.Loading)
                    scene.Phase = OzmaPersonalPhase.Active;
                else if (scene.Phase == OzmaPersonalPhase.Returning)
                {
                    scene.Phase = OzmaPersonalPhase.Complete;
                    await SyncOzmaPersonalPeersAsync(s, scene, scene.Parent, true);
                }
                else return true;
                await SendToSessionAsync(s, 0, 30, new byte[5], "ozma-personal-loaded30");
                // Use the same local skill, fatigue and actor state projections
                // as regular C37 without resetting the parent encounter.
                await SendToSessionAsync(s, 0, 19, SkillInfoFor(s, false, AvailableSp(s, s.Selected.Level),
                    AvailableTp(s)), "ozma-personal-skills19");
                await SendSkillSwitchAsync(s.Stream, s, "ozma-personal-switch");
                await SendToSessionAsync(s, 0, 120, S100LogBytes.TownOp120Noti.ToArray(), "ozma-personal-status120");
                await SendToSessionAsync(s, 0, 36, FatiguePacketFor(s), "ozma-personal-fatigue36");
                var actor = S100LogBytes.DungeonOp3.ToArray();
                actor[1] = (byte)scene.Owner;
                actor[2] = (byte)(scene.Owner >> 8);
                await SendToSessionAsync(s, 0, 3, actor, "ozma-personal-actor3");
                var symbols=BuildModernSymbols570(scene.Raid);
                if (symbols.Length > 1)
                    await SendToSessionAsync(s, 0, 570, symbols, "ozma-personal-symbols570");
                await SyncOzmaMeterAsync(s, "rejoin");
                if (scene.Phase==OzmaPersonalPhase.Complete && s.Ozma is {Phase:2} raid)
                    await SendOzmaStatusAsync(s,raid);
                return true;
            }
            if (op == 39)
            {
                if (scene.Phase == OzmaPersonalPhase.Active && !scene.Counter &&
                    body.Length >= 4 && BitConverter.ToUInt32(body) == scene.Victim &&
                    ReadyRaidActor(s, scene.Raid))
                {
                    await SendToSessionAsync(s, 0, 38, [(byte)scene.Victim, (byte)(scene.Victim >> 8), 0, 0, 0, 0, 255, 0, 0],
                        "ozma-personal-victim38");
                    await ReturnOzmaPersonalLockedAsync(s, scene, now, true);
                }
                return true;
            }
            if (op == 40 && body.Length == 6 && scene.Phase == OzmaPersonalPhase.Active)
                await ReturnOzmaPersonalLockedAsync(s, scene, now, false);
            else if (op != 40)
                await SendToSessionAsync(s, 1, op, op == 41 ? new byte[3] : Packets.Fail(20), "ozma-personal-isolated");
            return true;
        }
        finally { _partyGate.Release(); }
    }
}

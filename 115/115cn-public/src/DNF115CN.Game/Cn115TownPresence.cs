#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

// Public streets share a view. A registered dungeon camp is restricted to its current roster.
public sealed partial class Cn115TownPresence
{
    private sealed class Projection(GameConnectionState connection)
    {
        public GameConnectionState Connection { get; } = connection;
        public object Gate { get; } = new();
        public long Character;
        public long? Account;
        public byte[]? Keys;
        public LogicalSession.IdentityStamp Identity;
        public byte[]? Entity, Stats;
        public byte Server, Channel;
        public uint Town, Area;
        public ushort X, Y;
        public byte Motion;
        public ushort Speed;
        public bool Placed;
        public bool MenuSuspended;
        public long Revision;
        public long ReloadEpoch;
        public Dictionary<long, Seen> Visible { get; } = new();
        public (uint Town, uint Area, byte Server, byte Channel, long ReloadEpoch)? ViewScope;
        public Dictionary<long, SeenCompanion> VisibleCompanions { get; } = new();
        public volatile Street? StreetView;
        public LogicalSession.IdentityStamp CompanionOwner;
        public (uint Town, uint Area, byte Server, byte Channel, long ReloadEpoch)? CompanionViewScope;
    }

    private sealed record Seen(ushort Actor, long Revision, ushort X, ushort Y, byte Motion, ushort Speed);
    private sealed record SeenCompanion(ushort Actor, byte Level, ushort X, ushort Y, byte Motion, ushort Speed, bool Visitor);
    private sealed record Actor(Projection Owner, LogicalSession.IdentityStamp Identity, long Account, ushort Id, byte Server, byte Channel,
        byte[] Entity, byte[] Stats, uint Town, uint Area, ushort X, ushort Y, byte Motion, ushort Speed, long Revision, long Group, long ReloadEpoch);

    private readonly Dictionary<long, Projection> projections = new();
    private readonly object registryGate = new();
    private readonly SemaphoreSlim delivery = new(1, 1);
    private readonly byte[] placement;
    private readonly IProtocolLog log;
    public Cn115PartyDirectory? Parties { get; set; }
    public Cn115RaidDirectory? Raids { get; set; }
    public Cn115AiCompanionService? AiCompanions { get; set; }
    public Cn115Inventory? Inventory { get; set; }
    public ICharacterStore? Characters { get; set; }

    public Cn115TownPresence(byte[] placementTemplate, IProtocolLog log)
    {
        if (placementTemplate.Length != 32) throw new ArgumentException("Expected CN115 32-byte town placement");
        placement = placementTemplate.ToArray();
        this.log = log;
    }

    private readonly long clubMonitorStart = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    private readonly Dictionary<long,long> clubDisconnects = new();

    // A restart discards online history. Wait for a full observation window before kicking.
    public long ClubPresence(long account)
    {
        lock (registryGate)
        {
            bool closing = false;
            foreach (var p in projections.Values)
            {
                var c = p.Connection;
                if (c.Session.ReadIdentity().Account != account && p.Account != account) continue;
                // Reconciliation records a disconnected endpoint before removing it.
                if (!c.Disconnected.IsCancellationRequested && !c.StreamBroken) return -1;
                closing = true;
            }
            if (closing) return DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            return clubDisconnects.TryGetValue(account, out var at) ? at : clubMonitorStart;
        }
    }

    public void Attach(GameConnectionState connection)
    {
        lock (registryGate)
        {
            if (projections.ContainsKey(connection.ConnectionId)) return;
            Projection projection = new(connection);
            projections.Add(connection.ConnectionId, projection);
            connection.TrackTownProjection(frame => Capture(projection, frame));
        }
    }

    private static void Capture(Projection projection, ReadOnlyMemory<byte> frame)
    {
        var c = projection.Connection;
        if (frame.Length < 16 || frame.Span[0] != 0 || c.Cn115KeyMaterial is not { Length: 334 } keys
            || c.Session.SelectedCharacterId is not long selected || selected <= 0 || selected > ushort.MaxValue) return;
        ushort op = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[1..]);
        if (op is not (2 or 23 or 24)) return;
        byte[] plain = Cn115PacketCipher.Transform(keys, op, frame.Span[16..], false);
        if (frame.Span[15] == 1)
        {
            using ZLibStream z = new(new MemoryStream(plain), CompressionMode.Decompress);
            using MemoryStream output = new();
            byte[] buffer = new byte[8192];
            int count;
            while ((count = z.Read(buffer)) > 0)
            {
                if (output.Length + count > 1024 * 1024) return;
                output.Write(buffer, 0, count);
            }
            plain = output.ToArray();
        }
        lock (projection.Gate)
        {
            if (op == 2)
            {
                if (plain.Length < 5 || plain[0] > 1 || BinaryPrimitives.ReadUInt16LittleEndian(plain.AsSpan(1)) != 1
                    || plain[3] != c.Cn115ServerNo || plain[4] != c.Cn115ChannelNo) return;
                int idOffset = plain[0] == 0 ? 169 : 257;
                if (plain.Length < idOffset + 2 || BinaryPrimitives.ReadUInt16LittleEndian(plain.AsSpan(idOffset)) != selected) return;
                var identity = c.Session.ReadIdentity();
                if (projection.Identity != identity || projection.Character != selected || projection.Account != c.Session.AccountId || !ReferenceEquals(projection.Keys, keys)
                    || projection.Server != plain[3] || projection.Channel != plain[4])
                {
                    projection.Identity = identity;
                    projection.Character = selected;
                    projection.Account = c.Session.AccountId;
                    projection.Keys = keys;
                    projection.Server = plain[3];
                    projection.Channel = plain[4];
                    projection.Entity = projection.Stats = null;
                    projection.Placed = false;
                    projection.Motion = 0;
                    projection.Speed = 0;
                    projection.ReloadEpoch = 0;
                    projection.ViewScope = null;
                    projection.StreetView = null;
                }
                ref byte[]? previous = ref (plain[0] == 0 ? ref projection.Entity : ref projection.Stats);
                if (previous is null || !previous.AsSpan().SequenceEqual(plain))
                {
                    previous = plain;
                    projection.Revision++;
                }
            }
            else if (op == 23 && plain.Length == 32 && projection.Character == selected
                && projection.Server == c.Cn115ServerNo && projection.Channel == c.Cn115ChannelNo
                && BinaryPrimitives.ReadUInt16LittleEndian(plain) == selected)
            {
                projection.Town = BinaryPrimitives.ReadUInt32LittleEndian(plain.AsSpan(2));
                projection.Area = BinaryPrimitives.ReadUInt32LittleEndian(plain.AsSpan(6));
                projection.X = BinaryPrimitives.ReadUInt16LittleEndian(plain.AsSpan(10));
                projection.Y = BinaryPrimitives.ReadUInt16LittleEndian(plain.AsSpan(12));
                projection.Placed = true;
            }
            else if (op == 24 && plain.Length >= 17 && projection.Character == selected
                && projection.Server == c.Cn115ServerNo && projection.Channel == c.Cn115ChannelNo
                && BinaryPrimitives.ReadUInt16LittleEndian(plain.AsSpan(10)) == selected)
            {
                // N24 (area local user list) is sent on every full town-area load/reload (e.g. C36 same-area
                // reload when clicking Start Raid in waiting room 228/2). The client clears its rendered actor
                // list on N24, so bumping ReloadEpoch forces ReconcileAsync to re-place all teammates in view.
                projection.Town = BinaryPrimitives.ReadUInt32LittleEndian(plain);
                projection.Area = BinaryPrimitives.ReadUInt32LittleEndian(plain.AsSpan(4));
                projection.X = BinaryPrimitives.ReadUInt16LittleEndian(plain.AsSpan(12));
                projection.Y = BinaryPrimitives.ReadUInt16LittleEndian(plain.AsSpan(14));
                projection.Placed = true;
                projection.ReloadEpoch++;
            }
        }
    }

    // Run after the existing C35 town/quest handler. That handler remains the
    // owner of position validation and quest callbacks; this adds peer motion.
    public void ObserveMotion(GameConnectionState c, ReadOnlySpan<byte> frame)
    {
        if (frame.Length != 21 || frame[0] != 1 || BinaryPrimitives.ReadUInt16LittleEndian(frame[1..]) != 35
            || c.Cn115KeyMaterial is not { Length: 334 } keys
            || c.Disconnected.IsCancellationRequested || c.StreamBroken
            || c.Session.State != SessionState.CharacterSelected
            || c.QuestAdventure != null || c.PendingReturnTownCharacterId.HasValue
            || c.Session.SelectedCharacterId is not long selected || selected <= 0 || selected > ushort.MaxValue
            || c.QuestTownId is not uint townId) return;
        Projection? p;
        lock (registryGate) projections.TryGetValue(c.ConnectionId, out p);
        if (p is null) return;
        byte[] body = Cn115PacketCipher.Transform(keys, 35, frame[13..], false);
        if (!Cn110TownMotion.TryRead(body, out var motion) || c.QuestTownX != motion.X || c.QuestTownY != motion.Y) return;
        lock (p.Gate)
        {
            if (!p.Placed || p.Character != selected || p.Town != townId || p.Area != c.QuestTownArea) return;
            p.X = motion.X;
            p.Y = motion.Y;
            p.Motion = motion.Action;
            p.Speed = motion.Speed;
        }
    }

    public Func<GameConnectionState, uint, uint, long?>? CampGroup { get; set; }

    public Func<uint, uint, bool>? IsPublicTownArea { get; set; }

    private bool IsStreetArea(uint town, uint area) =>
        IsPublicTownArea != null ? IsPublicTownArea(town, area) : (town == 38 && area is 0 or 2);

    private Actor? Snapshot(Projection p)
    {
        var c = p.Connection;
        lock (p.Gate)
        {
            if (c.Disconnected.IsCancellationRequested || c.StreamBroken || c.Cn115KeyMaterial is not { Length: 334 }
                || c.Session.State != SessionState.CharacterSelected || c.Session.AccountId is not long account
                || c.Session.SelectedCharacterId != p.Character || p.Character is not (> 0 and <= ushort.MaxValue)
                || c.QuestAdventure != null || c.SceneEntrySent && !c.TutorialReturnSent
                || p.Server != c.Cn115ServerNo || p.Channel != c.Cn115ChannelNo || !p.Placed
                || c.QuestTownId != p.Town || c.QuestTownArea != p.Area || c.PendingReturnTownCharacterId.HasValue
                || !c.Session.Owns(p.Identity) || p.Account != account || !ReferenceEquals(p.Keys, c.Cn115KeyMaterial)
                || p.Entity == null || p.Stats == null) return null;
            bool street = IsStreetArea(p.Town, p.Area);
            long? group = street ? 0L : CampGroup?.Invoke(c, p.Town, p.Area);
            if (!group.HasValue || (street && c.QuestDungeonMenu)) return null;
            return new(p, p.Identity, account, (ushort)p.Character, p.Server, p.Channel,
                p.Entity, p.Stats, p.Town, p.Area, p.X, p.Y, p.Motion, p.Speed, p.Revision, group.Value, p.ReloadEpoch);
        }
    }

    private bool StillInView(Actor expected)
    {
        var current = Snapshot(expected.Owner);
        return current != null && current.Identity == expected.Identity && current.Server == expected.Server &&
            current.Channel == expected.Channel && current.Town == expected.Town && current.Area == expected.Area &&
            current.Group == expected.Group;
    }

    public long? VisibleAccount(GameConnectionState viewer, ushort character)
    {
        GameConnectionState[] candidates;
        lock (registryGate)
            candidates = projections.Values.Select(p => p.Connection)
                .Where(c => c.Session.SelectedCharacterId == character).ToArray();
        long? visible = null;
        foreach (var candidate in candidates)
        {
            var target = candidate.Session.ReadIdentity();
            if (target.Character == character && CanInspectPeer(viewer, candidate, character) && candidate.Session.Owns(target))
            {
                if (visible.HasValue) return null;
                visible = target.Account;
            }
        }
        return visible;
    }

    public bool CanInspectPeer(GameConnectionState viewer, GameConnectionState target, ushort actor) =>
        CanInteract(viewer, target) || (viewer != target && viewer.Cn115ServerNo == target.Cn115ServerNo
            && viewer.Cn115ChannelNo == target.Cn115ChannelNo && viewer.Session.AccountId != target.Session.AccountId
            && IsLiveTeammate(viewer, target, actor));

    public bool CanInteract(GameConnectionState left, GameConnectionState right)
    {
        Projection? a, b;
        lock (registryGate)
        {
            projections.TryGetValue(left.ConnectionId, out a);
            projections.TryGetValue(right.ConnectionId, out b);
        }
        Actor? one = a is null ? null : Snapshot(a), two = b is null ? null : Snapshot(b);
        return one != null && two != null && one.Owner != two.Owner && one.Account != two.Account
            && one.Server == two.Server && one.Channel == two.Channel && one.Town == two.Town && one.Area == two.Area && one.Group == two.Group;
    }

    public IReadOnlyList<GameConnectionState> GetInteractablePeers(GameConnectionState sender)
    {
        Projection[] endpoints;
        Projection? selfProj;
        lock (registryGate)
        {
            projections.TryGetValue(sender.ConnectionId, out selfProj);
            endpoints = projections.Values.ToArray();
        }
        Actor? self = selfProj is null ? null : Snapshot(selfProj);
        if (self is null) return Array.Empty<GameConnectionState>();
        return endpoints.Select(Snapshot).OfType<Actor>()
            .Where(a => a.Owner != selfProj && a.Account != self.Account
                && a.Server == self.Server && a.Channel == self.Channel
                && a.Town == self.Town && a.Area == self.Area && a.Group == self.Group)
            .Select(a => a.Owner.Connection)
            .ToArray();
    }

    public IReadOnlyList<GameConnectionState> GetChannelPeers(GameConnectionState sender)
    {
        if (sender.Disconnected.IsCancellationRequested || sender.StreamBroken
            || sender.Session.State != SessionState.CharacterSelected
            || sender.Session.AccountId is not long senderAccount)
        {
            return Array.Empty<GameConnectionState>();
        }
        Projection[] endpoints;
        lock (registryGate)
        {
            endpoints = projections.Values.ToArray();
        }
        List<GameConnectionState> peers = new();
        foreach (Projection p in endpoints)
        {
            GameConnectionState c = p.Connection;
            if (c == sender || c.Disconnected.IsCancellationRequested || c.StreamBroken
                || c.Cn115KeyMaterial is not { Length: 334 }
                || c.Session.State != SessionState.CharacterSelected
                || c.Cn115ServerNo != sender.Cn115ServerNo || c.Cn115ChannelNo != sender.Cn115ChannelNo
                || c.Session.AccountId is not long peerAccount || peerAccount == senderAccount
                || c.Session.SelectedCharacterId is not (> 0 and <= ushort.MaxValue))
            {
                continue;
            }
            var stamp = c.Session.ReadIdentity();
            if (stamp.Account == peerAccount && stamp.Character == c.Session.SelectedCharacterId && c.Session.Owns(stamp))
            {
                peers.Add(c);
            }
        }
        return peers;
    }

    public IReadOnlyList<GameConnectionState> GetActiveTownConnections()
    {
        Projection[] endpoints;
        lock (registryGate)
        {
            endpoints = projections.Values.ToArray();
        }
        List<GameConnectionState> active = new();
        foreach (Projection p in endpoints)
        {
            GameConnectionState c = p.Connection;
            if (c.Disconnected.IsCancellationRequested || c.StreamBroken
                || c.Cn115KeyMaterial is not { Length: 334 }
                || c.Session.State != SessionState.CharacterSelected
                || c.QuestAdventure != null || c.QuestDungeonMenu || !c.QuestTownId.HasValue
                || (c.SceneEntrySent && !c.TutorialReturnSent)
                || c.Session.AccountId is not long account
                || c.Session.SelectedCharacterId is not (> 0 and <= ushort.MaxValue))
            {
                continue;
            }
            var stamp = c.Session.ReadIdentity();
            if (stamp.Account == account && stamp.Character == c.Session.SelectedCharacterId && c.Session.Owns(stamp))
            {
                active.Add(c);
            }
        }
        return active;
    }

    /// <summary>
    /// Returns all connected CharacterSelected sessions across town and dungeons
    /// (used by guild chat, guild state broadcasts, and online roster status).
    /// </summary>
    public IReadOnlyList<GameConnectionState> GetAllSelectedCharacterConnections()
    {
        Projection[] endpoints;
        lock (registryGate)
        {
            endpoints = projections.Values.ToArray();
        }
        List<GameConnectionState> active = new();
        foreach (Projection p in endpoints)
        {
            GameConnectionState c = p.Connection;
            if (c.Disconnected.IsCancellationRequested || c.StreamBroken
                || c.Cn115KeyMaterial is not { Length: 334 }
                || c.Session.State != SessionState.CharacterSelected
                || c.Session.AccountId is not long account
                || c.Session.SelectedCharacterId is not (> 0 and <= ushort.MaxValue))
            {
                continue;
            }
            var stamp = c.Session.ReadIdentity();
            if (stamp.Account == account && stamp.Character == c.Session.SelectedCharacterId && c.Session.Owns(stamp))
            {
                active.Add(c);
            }
        }
        return active;
    }

    public Task SendInspectionAsync(GameConnectionState viewer, ushort actor, CancellationToken ct) =>
        SendInspectionAsync(viewer, actor, 3, ct);

    public async Task SendInspectionAsync(GameConnectionState viewer, ushort actor, byte view, CancellationToken ct)
    {
        Projection[] peers;
        lock (registryGate) peers = projections.Values.Where(p => p.Connection.Session.SelectedCharacterId == actor).ToArray();
        if (peers.Length == 0 && Inventory != null && VisibleTownBot(viewer, actor) is { } bot)
        {
            foreach (byte[] frame in Inventory.BuildTownBotFrames(viewer, bot, inspect: view == 3))
                await SendSealedTownPeerAsync(viewer, frame, ct);
            return;
        }
        if (peers.Length != 1) return;
        GameConnectionState targetConn = peers[0].Connection;
        if (!CanInspectPeer(viewer, targetConn, actor)) return;
        byte[]? entity;
        byte[]? stats;
        lock (peers[0].Gate)
        {
            if (peers[0].Character != actor || peers[0].Entity == null || peers[0].Stats == null) return;
            entity = peers[0].Entity;
            stats = peers[0].Stats;
        }
        var who = viewer.Session.ReadIdentity();
        await Send(viewer, 2, entity!, ct);
        if (!viewer.Session.Owns(who) || !CanInspectPeer(viewer, targetConn, actor)) return;
        await Send(viewer, 2, stats!, ct);
        if (view == 3 && viewer.Session.Owns(who) && CanInspectPeer(viewer, targetConn, actor))
        {
            // N2(mode=3) opens native 0x1f5 + 0x21b with both server (+0x31) and channel (+0x30) populated via sub_1438ea800.
            // (N2(mode=7) has a client bug in DNF(1).exe leaving +0x31 uninitialized, crashing sub_146250620.)
            Func<uint, TownEquipmentCn115.Shape>? classify = Inventory != null ? Inventory.Shape : null;
            try
            {
                byte[] mode3 = TownSlayerStatsCn115.ConvertMode1ToMode3(stats!, classify, viewer.Cn115ServerNo, viewer.Cn115ChannelNo);
                await Send(viewer, 2, mode3, ct);
            }
            catch (InvalidDataException) when (Inventory != null && Characters != null
                && targetConn.Session.AccountId is long targetAccount
                && Characters.Find(targetAccount, actor) is { } targetChar
                && viewer.Cn115KeyMaterial is { Length: 334 })
            {
                await SendSealedTownPeerAsync(viewer, Inventory.BuildInspectMode3(viewer, targetChar), ct);
            }
        }
        log.Write(ProtocolLogLevel.Info, "NATIVE-INFO", $"N2 appearance/stats{(view == 3 ? "+inspect(mode=3)" : "")} actor={actor} view={view}", viewer.ConnectionId);
    }

    public async Task ReconcileAsync(CancellationToken ct)
    {
        await delivery.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Projection[] endpoints;
            lock (registryGate) endpoints = projections.Values.ToArray();
            Actor[] actors = endpoints.Select(Snapshot).OfType<Actor>().ToArray();
            foreach (Projection receiver in endpoints)
            {
                var c = receiver.Connection;
                if (c.Disconnected.IsCancellationRequested) { receiver.Visible.Clear(); continue; }
                Actor? self = actors.FirstOrDefault(a => a.Owner == receiver);
                // The actor's own area/scene transition already clears its view.
                // Original 1.1.0 does not send N6 to an actor entering Seria.
                if (self == null)
                {
                    // C15 is an overlay, not a logout. Remember who was on the street
                    // so C132 can retire disconnected actors before restoring survivors.
                    if (c.QuestDungeonMenu && c.QuestAdventure == null && !c.StreamBroken &&
                        receiver.ViewScope is { } previous && IsStreetArea(previous.Town, previous.Area) &&
                        c.Session.Owns(receiver.Identity) && c.Cn115ServerNo == previous.Server &&
                        c.Cn115ChannelNo == previous.Channel && c.QuestTownId == previous.Town &&
                        c.QuestTownArea == previous.Area)
                    {
                        if (!receiver.MenuSuspended)
                        {
                            foreach (var id in receiver.Visible.Keys.ToArray())
                                receiver.Visible[id] = receiver.Visible[id] with { Revision = -1 };
                            receiver.MenuSuspended = true;
                        }
                        continue;
                    }
                    receiver.MenuSuspended = false;
                    // Leaving a group in-place does not unload the camp on the client.
                    if (receiver.ViewScope is { } last && !IsStreetArea(last.Town, last.Area) &&
                        c.Cn115ServerNo == last.Server && c.Cn115ChannelNo == last.Channel &&
                        c.QuestAdventure == null && c.QuestTownId == last.Town && c.QuestTownArea == last.Area &&
                        c.Session.Owns(receiver.Identity))
                    {
                        var identity = receiver.Identity;
                        foreach (var peerEntry in receiver.Visible)
                        {
                            var peer = peerEntry.Value;
                            if (!c.Session.Owns(identity) || c.StreamBroken || c.Disconnected.IsCancellationRequested ||
                                c.Cn115ServerNo != last.Server || c.Cn115ChannelNo != last.Channel ||
                                c.QuestTownId != last.Town || c.QuestTownArea != last.Area || c.QuestAdventure != null) break;
                            var peerConn = endpoints.FirstOrDefault(p => p.Connection.ConnectionId == peerEntry.Key)?.Connection;
                            if (IsLiveTeammate(c, peerConn, peer.Actor)) continue;
                            await RemovePeer(c, peer.Actor, ct).ConfigureAwait(false);
                        }
                    }
                    receiver.Visible.Clear();
                    receiver.ViewScope = null;
                    continue;
                }
                receiver.MenuSuspended = false;
                var scope = (self.Town, self.Area, self.Server, self.Channel, self.ReloadEpoch);
                if (receiver.ViewScope != scope) receiver.Visible.Clear();
                receiver.ViewScope = scope;
                var desired = actors.Where(a => self != null && a.Owner != receiver && a.Account != self.Account
                    && a.Server == self.Server && a.Channel == self.Channel && a.Town == self.Town && a.Area == self.Area && a.Group == self.Group)
                    .ToDictionary(a => a.Owner.Connection.ConnectionId);
                foreach (var old in receiver.Visible.ToArray())
                {
                    if (desired.TryGetValue(old.Key, out Actor? actor) && old.Value.Actor == actor.Id) continue;
                    if (!StillInView(self)) break;
                    // Client N6 (0x145038ea0 -> UserManager::RemoveUser 0x1440a68a0) wipes the removed
                    // actor's party seat to NULL via PartyManager::SetSeatMember(seat, nullptr).
                    // Never send N6 for a live same-party or same-raid teammate; use N23 when they
                    // move to another area/town (e.g. Legion/Raid waiting room or Seria room) so
                    // their town sprite unplaces cleanly without breaking PartyManager state.
                    var absent = endpoints.FirstOrDefault(p => p.Connection.ConnectionId == old.Key)?.Connection;
                    if (IsLiveTeammate(c, absent, old.Value.Actor))
                    {
                        if (absent!.QuestDungeonMenu && absent.QuestAdventure == null &&
                            absent.QuestTownId == self.Town && absent.QuestTownArea == self.Area &&
                            IsStreetArea(self.Town, self.Area))
                        {
                            if (old.Value.Revision != -1)
                                log.Write(ProtocolLogLevel.Info, "TOWN-PEER", $"Retained party actor={old.Value.Actor} during selection", c.ConnectionId);
                            receiver.Visible[old.Key] = old.Value with { Revision = -1 };
                            continue;
                        }
                        if (absent.QuestAdventure == null && !absent.PendingReturnTownCharacterId.HasValue &&
                            (!absent.SceneEntrySent || absent.TutorialReturnSent) &&
                            absent.QuestTownId is uint newTown &&
                            (newTown != self.Town || absent.QuestTownArea != self.Area))
                        {
                            await RelocatePeer(c, old.Value.Actor, newTown, absent.QuestTownArea, absent.QuestTownX, absent.QuestTownY, ct).ConfigureAwait(false);
                            log.Write(ProtocolLogLevel.Info, "TOWN-PEER", $"Relocated teammate actor={old.Value.Actor} to town={newTown}/{absent.QuestTownArea} (suppressed N6)", c.ConnectionId);
                            receiver.Visible.Remove(old.Key);
                            continue;
                        }
                        if (old.Value.Revision != -1)
                            log.Write(ProtocolLogLevel.Info, "TOWN-PEER", $"Retained teammate actor={old.Value.Actor} across scene transition (suppressed N6)", c.ConnectionId);
                        receiver.Visible[old.Key] = old.Value with { Revision = -1 };
                        continue;
                    }
                    await RemovePeer(c, old.Value.Actor, ct).ConfigureAwait(false);
                    receiver.Visible.Remove(old.Key);
                }
                foreach (var pair in desired)
                {
                    Actor actor = pair.Value;
                    bool known = receiver.Visible.TryGetValue(pair.Key, out Seen? old);
                    if (!known || old!.Revision != actor.Revision)
                    {
                        if (!StillInView(self)) break;
                        if (!StillInView(actor)) continue;
                        await Send(c, 2, actor.Entity, ct).ConfigureAwait(false);
                        // One N2 can already introduce an actor. Retain the partial send so the
                        // next pass either finishes the introduction or removes the stale actor.
                        receiver.Visible[pair.Key] = new(actor.Id, -1, actor.X, actor.Y, actor.Motion, actor.Speed);
                        if (!StillInView(self) || !StillInView(actor)) continue;
                        await Send(c, 2, actor.Stats, ct).ConfigureAwait(false);
                        if (!StillInView(self) || !StillInView(actor)) continue;
                        byte[] position = placement.ToArray();
                        BinaryPrimitives.WriteUInt16LittleEndian(position, actor.Id);
                        BinaryPrimitives.WriteUInt32LittleEndian(position.AsSpan(2), actor.Town);
                        BinaryPrimitives.WriteUInt32LittleEndian(position.AsSpan(6), actor.Area);
                        BinaryPrimitives.WriteUInt16LittleEndian(position.AsSpan(10), actor.X);
                        BinaryPrimitives.WriteUInt16LittleEndian(position.AsSpan(12), actor.Y);
                        position[14] = actor.Motion;
                        await Send(c, 23, position, ct).ConfigureAwait(false);
                        log.Write(ProtocolLogLevel.Info, "TOWN-PEER", $"Placed actor={actor.Id} town={actor.Town}/{actor.Area}", c.ConnectionId);
                    }
                    else if (old!.X != actor.X || old.Y != actor.Y || old.Motion != actor.Motion || old.Speed != actor.Speed)
                    {
                        if (!StillInView(self)) break;
                        if (!StillInView(actor)) continue;
                        byte[] move = Cn110TownMotion.Notify(actor.Id, new(actor.X, actor.Y, actor.Motion, actor.Speed));
                        await Send(c, 22, move, ct).ConfigureAwait(false);
                    }
                    receiver.Visible[pair.Key] = new(actor.Id, actor.Revision, actor.X, actor.Y, actor.Motion, actor.Speed);
                }
            }
            // Zero-lag AI companion town character models (N2 appearance + N2 stats + N23 placement + N22 follow + N6 remove).
            // Works in ALL town areas (Seria's room, streets, raid towns) without extra N9 town party overhead.
            if (AiCompanions != null && Inventory != null)
            {
                foreach (Projection receiver in endpoints)
                {
                    await ReconcileTownCompanionsAsync(receiver, ct).ConfigureAwait(false);
                }
            }
            lock (registryGate)
                foreach (var p in endpoints.Where(p => p.Connection.Disconnected.IsCancellationRequested))
                {
                    long? account = p.Connection.Session.ReadIdentity().Account ?? p.Account;
                    if (account.HasValue) clubDisconnects[account.Value] = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    projections.Remove(p.Connection.ConnectionId);
                    if (clubDisconnects.Count > 4096)
                    {
                        var cutoff = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 3L*86400;
                        foreach (var key in clubDisconnects.Where(pair => pair.Value < cutoff).Select(pair => pair.Key).ToArray())
                            clubDisconnects.Remove(key);
                    }
                }
        }
        finally { delivery.Release(); }
    }

    private bool IsLiveTeammate(GameConnectionState viewer, GameConnectionState? peer, ushort peerActor)
    {
        if (peer == null || ReferenceEquals(peer, viewer) || peer.StreamBroken || peer.Disconnected.IsCancellationRequested ||
            peer.Session.State != SessionState.CharacterSelected ||
            peer.Cn115ServerNo != viewer.Cn115ServerNo || peer.Cn115ChannelNo != viewer.Cn115ChannelNo)
        {
            return false;
        }
        if (Parties?.Find(viewer) is { Closing: false } roster &&
            roster.Members.Any(m => m.Current && ReferenceEquals(m.Connection, peer) && m.Character == peerActor))
        {
            return true;
        }
        if (Raids?.Find(viewer) is { } raid &&
            raid.Members.Any(m => m.Current && ReferenceEquals(m.Connection, peer) && m.Character == peerActor))
        {
            return true;
        }
        return false;
    }

    private async Task ReconcileTownCompanionsAsync(Projection receiver, CancellationToken ct)
    {
        GameConnectionState c = receiver.Connection;
        if (c.Disconnected.IsCancellationRequested || c.StreamBroken)
        {
            if (scripts?.Viewer == receiver) scripts = null;
            receiver.VisibleCompanions.Clear();
            receiver.CompanionViewScope = null;
            receiver.StreetView = null;
            return;
        }
        if (c.QuestAdventure != null || c.PendingReturnTownCharacterId.HasValue || (c.SceneEntrySent && !c.TutorialReturnSent))
        {
            // Dungeon entry / town transition unloads town actors on the client automatically.
            receiver.VisibleCompanions.Clear();
            receiver.CompanionViewScope = null;
            receiver.StreetView = null;
            return;
        }
        if (c.QuestDungeonMenu)
        {
            // Keep existing town companion sprites while the dungeon selection overlay is open.
            return;
        }
        if (c.Cn115KeyMaterial is not { Length: 334 }
            || c.Session.State != SessionState.CharacterSelected
            || c.Session.AccountId is not long accountId
            || c.Session.SelectedCharacterId is not long selfCharId
            || selfCharId <= 0 || selfCharId > ushort.MaxValue
            || c.QuestTownId is not uint townId)
        {
            return;
        }
        var owner = c.Session.ReadIdentity();
        if (owner.Account != accountId || owner.Character != selfCharId || !c.Session.Owns(owner))
        {
            return;
        }

        uint areaId = c.QuestTownArea;
        bool placedInArea;
        ushort leaderX;
        ushort leaderY;
        byte leaderMotion;
        ushort leaderSpeed;
        long reloadEpoch;
        lock (receiver.Gate)
        {
            placedInArea = receiver.Placed && receiver.Character == selfCharId
                && receiver.Town == townId && receiver.Area == areaId;
            leaderX = c.QuestTownX > 0 ? c.QuestTownX : receiver.X;
            leaderY = c.QuestTownY > 0 ? c.QuestTownY : receiver.Y;
            leaderMotion = receiver.Motion == 0 ? (byte)5 : receiver.Motion;
            leaderSpeed = receiver.Speed > 0 ? receiver.Speed : (ushort)100;
            reloadEpoch = receiver.ReloadEpoch;
        }
        if (!placedInArea || (leaderX == 0 && leaderY == 0))
        {
            return;
        }

        var scope = (townId, areaId, c.Cn115ServerNo, c.Cn115ChannelNo, reloadEpoch);
        if (receiver.CompanionViewScope != scope || receiver.CompanionOwner != owner)
        {
            receiver.CompanionOwner = owner;
            receiver.VisibleCompanions.Clear();
            receiver.CompanionViewScope = scope;
        }

        IReadOnlyList<CharacterRecord> active = AiCompanions!.GetConfig(accountId).Enabled
            ? AiCompanions.GetActiveCompanions(accountId, selfCharId, EliteCompanionWireCn115.MaxCompanions)
            : Array.Empty<CharacterRecord>();
        var invited = Parties?.Find(c)?.Members.Select(m => m.TownBot).OfType<TownBotLoadout>().ToArray() ?? [];
        Street? street = BuildStreet(receiver, owner, scope, leaderX, leaderY, invited);
        var bots = invited.ToDictionary(b => b.Character.Id);
        var activeById = active.ToDictionary(ch => ch.Id);
        foreach (var bot in invited) activeById.TryAdd(bot.Character.Id, bot.Character);
        // Player commands only move the squad. The street clock handles bystanders.
        long[] followers = activeById.Keys.ToArray();
        bool sameStreet = street != null && ReferenceEquals(street, receiver.StreetView)
            && street.Followers.AsSpan().SequenceEqual(followers);
        var idle = new Dictionary<long, Guest>();
        if (!sameStreet && street != null)
            foreach (Guest guest in street.Guests)
            {
                if (bots.TryAdd(guest.Bot.Character.Id, guest.Bot))
                {
                    idle.Add(guest.Bot.Character.Id, guest);
                    activeById.Add(guest.Bot.Character.Id, guest.Bot.Character);
                }
                else guest.Goal = 0; // Hand an in-flight visitor to formation, no later street stop.
            }
        var models = activeById.Values.ToArray();

        // 1. Remove companions that were toggled off or dismissed from the squad.
        foreach (KeyValuePair<long, SeenCompanion> old in sameStreet ? [] : receiver.VisibleCompanions.ToArray())
        {
            if (activeById.ContainsKey(old.Key))
            {
                continue;
            }
            if (!c.Session.Owns(owner) || c.QuestAdventure != null || c.StreamBroken)
            {
                return;
            }
            await RemovePeer(c, old.Value.Actor, ct).ConfigureAwait(false);
            receiver.VisibleCompanions.Remove(old.Key);
            if (old.Value.Visitor) continue;
            c.ProjectedSocialCompanionIds.Remove(old.Key);
            // Re-register lightweight N2 appearance (no N23 placement) so the alt stays hidden on
            // the street yet immediately clickable again inside L-key Social ("冒险团好友").
            if (Characters?.Find(accountId, old.Key) is { } retiredComp)
            {
                try
                {
                    await SendSealedTownPeerAsync(c, Inventory!.BuildAppearance(c, retiredComp), ct).ConfigureAwait(false);
                    if (Inventory.CanBuildStats)
                    {
                        await SendSealedTownPeerAsync(c, Inventory.BuildStats(c, retiredComp), ct).ConfigureAwait(false);
                    }
                    c.ProjectedSocialCompanionIds.Add(old.Key);
                }
                catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException)
                {
                    log.Write(ProtocolLogLevel.Warn, "AI-TOWN", $"Companion social N2 refresh skipped actor={old.Key}: {ex.Message}", c.ConnectionId);
                }
            }
            log.Write(ProtocolLogLevel.Info, "AI-TOWN", $"Removed companion town model actor={old.Value.Actor}", c.ConnectionId);
        }

        // 2. Place newly active companions beside the leader and follow leader motion via N22.
        for (int idx = 0; idx < models.Length; idx++)
        {
            CharacterRecord comp = models[idx];
            if (!c.Session.Owns(owner) || c.QuestAdventure != null || c.StreamBroken)
            {
                return;
            }
            ushort actorId = checked((ushort)comp.Id);
            bool waiting = idle.TryGetValue(comp.Id, out Guest? guest);
            if (waiting && guest!.Goal != 0) continue; // Another visitor was invited mid-stride.
            (ushort tx, ushort ty) = waiting ? (guest!.X, guest.Y) : ComputeCompanionFormation(leaderX, leaderY, idx);
            bool known = receiver.VisibleCompanions.TryGetValue(comp.Id, out SeenCompanion? prev);
            if (!known || prev!.Level != comp.Level)
            {
                try
                {
                    if (bots.TryGetValue(comp.Id, out TownBotLoadout? bot))
                    {
                        foreach (byte[] frame in Inventory!.BuildTownBotFrames(c, bot))
                            await SendSealedTownPeerAsync(c, frame, ct).ConfigureAwait(false);
                    }
                    else
                    {
                        await SendSealedTownPeerAsync(c, Inventory!.BuildAppearance(c, comp), ct).ConfigureAwait(false);
                        c.ProjectedSocialCompanionIds.Add(comp.Id);
                        await SendSealedTownPeerAsync(c, Inventory.BuildStats(c, comp), ct).ConfigureAwait(false);
                    }
                    byte[] position = placement.ToArray();
                    BinaryPrimitives.WriteUInt16LittleEndian(position, actorId);
                    BinaryPrimitives.WriteUInt32LittleEndian(position.AsSpan(2), townId);
                    BinaryPrimitives.WriteUInt32LittleEndian(position.AsSpan(6), areaId);
                    BinaryPrimitives.WriteUInt16LittleEndian(position.AsSpan(10), tx);
                    BinaryPrimitives.WriteUInt16LittleEndian(position.AsSpan(12), ty);
                    // N23 action 5 alone defaults to facing left. For a right-facing arrival use
                    // the native 6 -> 5 pair at the same coordinates, never an ongoing walk.
                    bool faceRight = waiting && Random.Shared.Next(2) != 0;
                    position[14] = faceRight ? (byte)6 : (byte)5;
                    await Send(c, 23, position, ct).ConfigureAwait(false);
                    if (faceRight)
                        await Send(c, 22, Cn110TownMotion.Notify(actorId, new(tx, ty, 5, 100)), ct).ConfigureAwait(false);
                    receiver.VisibleCompanions[comp.Id] = new SeenCompanion(actorId, comp.Level, tx, ty, 5, 100, bot != null);
                    if (bot?.ScriptKey != null)
                        log.Write(ProtocolLogLevel.Info, "MOD-TOWN", $"N2/N23 sent actor={actorId} job={comp.Job} growth={comp.Growth} level={comp.Level} town={townId}/{areaId}", c.ConnectionId);
                    if (!waiting) log.Write(ProtocolLogLevel.Info, "AI-TOWN", $"Placed companion model actor={actorId}({comp.Name} Lv{comp.Level}) town={townId}/{areaId} pos=({tx},{ty})", c.ConnectionId);
                }
                catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException)
                {
                    log.Write(ProtocolLogLevel.Warn, "AI-TOWN", $"Companion town placement skipped actor={comp.Id}: {ex.Message}", c.ConnectionId);
                }
            }
            else
            {
                int dx = Math.Abs(tx - prev.X);
                int dy = Math.Abs(ty - prev.Y);
                byte motion = waiting ? (byte)5 : leaderMotion;
                ushort speed = waiting ? (ushort)100 : leaderSpeed;
                bool joined = !sameStreet && !waiting && street != null && !street.Followers.Contains(comp.Id);
                if (joined || dx >= 10 || dy >= 10 || prev.Motion != motion || (motion != 5 && prev.Speed != speed))
                    await SendCompanionMotion(receiver, prev, tx, ty, motion, speed, ct).ConfigureAwait(false);
            }
        }
        // Only publish identities after successful N2/N23 placement.
        if (!sameStreet)
        {
            if (street != null)
                street = street with
                {
                    Followers = followers,
                    Guests = street.Guests.Where(g => receiver.VisibleCompanions.ContainsKey(g.Bot.Character.Id)).ToArray()
                };
            receiver.StreetView = street;
            if (street != null && (street.Guests.Length != 0 || scripts?.Viewer == receiver) && OperationGate is { } operations)
            {
                // The clock outlives the request and must not retain its AsyncLocal latency trace.
                using (ExecutionContext.SuppressFlow())
                    _ = WalkStreetAsync(receiver, street, operations);
            }
        }
    }

    private static (ushort X, ushort Y) ComputeCompanionFormation(ushort leaderX, ushort leaderY, int slotIdx)
    {
        // Keep companions closely clustered next to the leader so they stay well inside
        // dungeon-gate proximity radii even when standing at map edges.
        bool nearLeftEdge = leaderX < 140;
        int dx = slotIdx switch
        {
            0 => nearLeftEdge ? 36 : -36,
            1 => nearLeftEdge ? 72 : 36,
            _ => nearLeftEdge ? 104 : -72
        };
        int dy = slotIdx switch
        {
            0 => 8,
            1 => -6,
            _ => -10
        };
        ushort tx = (ushort)Math.Clamp(leaderX + dx, 40, 60000);
        ushort ty = (ushort)Math.Clamp(leaderY + dy, 40, 60000);
        return (tx, ty);
    }

    private async Task SendSealedTownPeerAsync(GameConnectionState recipient, byte[] sealedFrame, CancellationToken ct)
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct, recipient.Disconnected);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(1500));
        try
        {
            await recipient.SendTownPeerAsync(sealedFrame, "CN115 town companion peer", timeout.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or SocketException
            || error is ObjectDisposedException && recipient.Disconnected.IsCancellationRequested
            || error is OperationCanceledException && !ct.IsCancellationRequested)
        {
            log.Write(ProtocolLogLevel.Warn, "AI-TOWN", "Companion town peer delivery failed; closing transport", recipient.ConnectionId);
            recipient.AbortConnection();
        }
    }

    private Task RelocatePeer(GameConnectionState recipient, ushort actor, uint town, uint area, ushort x, ushort y, CancellationToken ct)
    {
        byte[] position = placement.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(position, actor);
        BinaryPrimitives.WriteUInt32LittleEndian(position.AsSpan(2), town);
        BinaryPrimitives.WriteUInt32LittleEndian(position.AsSpan(6), area);
        BinaryPrimitives.WriteUInt16LittleEndian(position.AsSpan(10), x);
        BinaryPrimitives.WriteUInt16LittleEndian(position.AsSpan(12), y);
        position[14] = 0;
        return Send(recipient, 23, position, ct);
    }

    private Task RemovePeer(GameConnectionState recipient, ushort actor, CancellationToken ct)
    {
        byte[] remove = new byte[8];
        BinaryPrimitives.WriteUInt16LittleEndian(remove, actor);
        return Send(recipient, 6, remove, ct);
    }

    private async Task Send(GameConnectionState recipient, ushort op, byte[] plain, CancellationToken ct)
    {
        if (recipient.Cn115KeyMaterial is not { Length: 334 } keys) return;
        byte[] frame = op == 2 ? Cn115PacketCipher.BuildOp2(keys, plain, true)
            : GamePacketCn115.Seal(0, op, Cn115PacketCipher.Transform(keys, op, plain, true));
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct, recipient.Disconnected);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(1500));
        // Peer projections must not advance the recipient's own equipment/buff
        // projection revision, or subsequent reconciliations resend self state.
        try { await recipient.SendTownPeerAsync(frame, "CN115 verified public-town peer", timeout.Token).ConfigureAwait(false); }
        catch (Exception error) when (error is IOException or SocketException
            || error is ObjectDisposedException && recipient.Disconnected.IsCancellationRequested
            || error is OperationCanceledException && !ct.IsCancellationRequested)
        {
            log.Write(ProtocolLogLevel.Warn, "TOWN-PEER", "Recipient delivery failed; closing its transport", recipient.ConnectionId);
            recipient.AbortConnection();
        }
    }
}

public sealed class TownProjectionSink(IPacketSink inner, Action<ReadOnlyMemory<byte>> observe) : IPacketSink
{
    public async Task SendAsync(ReadOnlyMemory<byte> frame, string description, CancellationToken ct)
    {
        await inner.SendAsync(frame, description, ct).ConfigureAwait(false);
        observe(frame);
    }
}

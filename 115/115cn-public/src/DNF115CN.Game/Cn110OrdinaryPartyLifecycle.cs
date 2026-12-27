#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Protocol.Handlers;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol
{
    public sealed partial class Cn115PartyInvitations
    {
        private sealed record OrdinaryLeaveReceipt(Endpoint Actor, DateTimeOffset Expires);
        private sealed class OrdinaryDeparture(Endpoint actor, Cn115PartyDirectory.Snapshot party)
        {
            public Endpoint Actor { get; } = actor;
            public Cn115PartyDirectory.Snapshot Party { get; } = party;
            public int Step { get; set; }
        }

        private readonly Dictionary<(long Connection, ushort Sequence), OrdinaryLeaveReceipt> ordinaryLeaveReceipts = new();
        private readonly Dictionary<long, OrdinaryDeparture> ordinaryDepartures = new();

        // Same empty/8-byte C13 envelope and S13/N9 projection as the recovered
        // recruitment leave paths. Ordinary party handling adaptation.
        public async Task<bool> TryLeaveOrdinaryAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
        {
            if (frame.Length is not (13 or 21) || !Eligible(c)) return false;
            Observe(c);
            if (!online.TryGetValue(c.ConnectionId, out Endpoint? actor)) return false;
            ushort sequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
            var party = parties.Find(c);
            var key = (c.ConnectionId, sequence);
            if (ordinaryLeaveReceipts.TryGetValue(key, out var receipt) && receipt.Actor == actor && receipt.Expires > Clock.GetUtcNow())
            {
                if (ordinaryDepartures.ContainsKey(c.ConnectionId)) await ReconcileOrdinaryLeavesAsync(ct);
                else if (party == null && IsOtherGroup?.Invoke(actor.Account, actor.Character) != true)
                    await Send(c, 1, 13, new byte[] { 1 }, ct);
                return true;
            }
            if (party != null && party.Options.Mode != 0) return false;
            if (ordinaryDepartures.ContainsKey(c.ConnectionId))
            {
                await ReconcileOrdinaryLeavesAsync(ct);
                return true;
            }
            // Only a fresh request is eligible to leave the current roster.
            if (party == null) return false;
            if (party.Closing || party.RunId != null || party.Members.Any(m => m.Connection?.QuestAdventure != null || m.Connection?.QuestDungeonMenu == true)) return true;
            bool wasCompanionOnly = Cn115PartyDirectory.IsCompanionOnlyParty(party);
            parties.Leave(c);
            c.CompanionTownPartySuspended = false;
            ordinaryLeaveReceipts[key] = new(actor, Clock.GetUtcNow().AddMinutes(5));
            ordinaryDepartures[c.ConnectionId] = new(actor, party);
            // Retires invitations from the departing leader immediately; invitations
            // owned by a surviving leader remain usable if only a member departed.
            Observe(c);
            await ReconcileOrdinaryLeavesAsync(ct);
            if (wasCompanionOnly && Current(actor))
            {
                if (AiCompanions != null && party.Members.Any(m => m.Connection == null && m.TownBot == null))
                {
                    int[] cleared = AiCompanions.SyncSelectionFromTownParty(actor.Account, actor.Character, Array.Empty<long>());
                    await Cn115EliteCompanionWire.SendSync522Async(
                        c,
                        EliteCompanionWireCn115.BuildSelection522(EliteCompanionWireCn115.Mode, cleared),
                        "AI-PARTY-L-CLEAR",
                        log,
                        ct);
                }
                if (publish.TownPresence != null)
                {
                    await publish.TownPresence.ReconcileAsync(ct);
                }
                if (publish.NativeFriends != null)
                {
                    await publish.NativeFriends.SyncAsync(c, ct, force: true);
                }
                await Cn115ChatHandler.SendLocalChatNoticeAsync(
                    c,
                    checked((ushort)actor.Character),
                    "[假人陪玩] 已退出队伍，AI 假人编队已清空",
                    ct);
            }
            return true;
        }

        // Native C14 (ENUM_CMDPACKET_WALKOUT_PARTY_MEMBER = 请离队伍/移出队伍):
        // Verified against DNF(1).exe 0x1435accfc (C2S: u8 seat) & 0x144fbfb40 (S2C: err=0, 0 extra bytes).
        public async Task<bool> TryWalkoutOrdinaryAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
        {
            if (frame.Length < 14 || !Eligible(c) || c.Cn115KeyMaterial is not { Length: 334 } keys)
            {
                return false;
            }
            Observe(c);
            if (!online.TryGetValue(c.ConnectionId, out Endpoint? actor))
            {
                return false;
            }
            byte[] body;
            try
            {
                body = Cn115PacketCipher.Transform(keys, 14, frame.Span.Slice(13), encrypt: false);
            }
            catch (ArgumentException)
            {
                return false;
            }
            if (body.Length == 0)
            {
                return false;
            }
            byte seat = body[0];
            if (seat >= 8)
            {
                return false;
            }
            if (!parties.KickCompanionBySeatR121(c, seat, out long removedCharId, out var before, out var remaining))
            {
                return false;
            }
            TownBotLoadout? removedBot = before?.Members.FirstOrDefault(m => m.Character == removedCharId)?.TownBot;
            string removedName = removedBot?.Character.Name ?? characters.Find(actor.Account, removedCharId)?.Name ?? removedCharId.ToString();
            long[] keptCompanions = Cn115PartyDirectory.GetCompanionCharacterIds(remaining);
            log.Write(ProtocolLogLevel.Info, "AI-PARTY",
                $"C14 walkout leader={actor.Character} seat={seat} removed={removedCharId}({removedName}) remaining={keptCompanions.Length}/3",
                c.ConnectionId);

            // 1. S14(1) ack + updated N9 (or N9 disband if last companion was kicked) BEFORE N6 town model removal.
            await Send(c, 1, 14, new byte[] { 1 }, ct);
            if (Current(actor))
            {
                if (remaining != null)
                {
                    await publish.PublishAsync(remaining, ct);
                }
                else if (before != null)
                {
                    c.CompanionTownPartySuspended = false;
                    byte[] disband = new byte[16];
                    PartyCn115.EncodeDisband(before.Id, before.Server, before.Channel).CopyTo(disband, 0);
                    await c.Sink.SendAsync(
                        GamePacketCn115.Seal(0, PartyCn115.Roster, Cn115PacketCipher.Transform(c.Cn115KeyMaterial!, PartyCn115.Roster, disband, encrypt: true)),
                        "CN115 walkout last companion disband N9",
                        ct);
                    await publish.ReconcilePartyInfoListAsync(ct);
                }
            }

            // 2. Sync persistent AI companion selection + N1754, remove town character model, refresh L-key UI, and log concise chat notice.
            if (Current(actor))
            {
                if (AiCompanions != null && removedBot == null)
                {
                    int[] slots = AiCompanions.SyncSelectionFromTownParty(actor.Account, actor.Character, keptCompanions);
                    await Cn115EliteCompanionWire.SendSync522Async(
                        c,
                        EliteCompanionWireCn115.BuildSelection522(EliteCompanionWireCn115.Mode, slots),
                        "AI-PARTY-WALKOUT-SYNC",
                        log,
                        ct);
                }
                if (publish.TownPresence != null)
                {
                    await publish.TownPresence.ReconcileAsync(ct);
                }
                if (publish.NativeFriends != null)
                {
                    await publish.NativeFriends.SyncAsync(c, ct, force: true);
                }
                string msg = keptCompanions.Length == 0
                    ? $"[假人陪玩] 已将 {removedName} 请离队伍，队伍已解散"
                    : $"[假人陪玩] 已将 {removedName} 请离队伍（当前 {keptCompanions.Length}/3）";
                await Cn115ChatHandler.SendLocalChatNoticeAsync(c, checked((ushort)actor.Character), msg, ct);
            }
            return true;
        }

        public async Task ReconcileOrdinaryLeavesAsync(CancellationToken ct)
        {
            foreach (var entry in ordinaryLeaveReceipts.ToArray())
                if (!Current(entry.Value.Actor) || entry.Value.Expires <= Clock.GetUtcNow()) ordinaryLeaveReceipts.Remove(entry.Key);
            foreach (var entry in ordinaryDepartures.ToArray())
            {
                var departure = entry.Value;
                var c = departure.Actor.Connection;
                // Still refresh survivors when the departed connection disappears.
                if (!Current(departure.Actor) || parties.Find(c) != null || IsOtherGroup?.Invoke(departure.Actor.Account, departure.Actor.Character) == true) departure.Step = 2;
                try
                {
                    if (departure.Step == 0)
                    {
                        await Send(c, 1, 13, new byte[] { 1 }, ct);
                        if (!ordinaryDepartures.TryGetValue(entry.Key, out var sentDepartureR1600) ||
                            !ReferenceEquals(sentDepartureR1600, departure)) continue;
                        departure.Step = Current(departure.Actor) ? 1 : 2;
                    }
                    if (departure.Step == 1 && Current(departure.Actor) && parties.Find(c) == null && IsOtherGroup?.Invoke(departure.Actor.Account, departure.Actor.Character) != true)
                    {
                        byte[] body = new byte[16];
                        PartyCn115.EncodeDisband(departure.Party.Id, departure.Party.Server, departure.Party.Channel).CopyTo(body, 0);
                        await c.Sink.SendAsync(GamePacketCn115.Seal(0, 9, Cn115PacketCipher.Transform(c.Cn115KeyMaterial!, 9, body, true)), "CN115 ordinary party leave N9", ct);
                        if (!ordinaryDepartures.TryGetValue(entry.Key, out var disbandDepartureR1600) ||
                            !ReferenceEquals(disbandDepartureR1600, departure)) continue;
                        departure.Step = 2;
                    }
                    await publish.PublishCurrentOrdinaryAsync(departure.Party, ct);
                    if (ordinaryDepartures.TryGetValue(entry.Key, out var publishedDepartureR1600) &&
                        ReferenceEquals(publishedDepartureR1600, departure)) ordinaryDepartures.Remove(entry.Key);
                }
                catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
                {
                    log.Write(ProtocolLogLevel.Warn, "PARTY", "Ordinary departure retained for retry: " + ex.Message, c.ConnectionId);
                }
            }
        }
    }
}

namespace DNF115CN.Game.Protocol.Handlers
{
    public sealed class Cn110OrdinaryPartyLeaveHandler(Cn115PartyInvitations invitations, IGameMessageHandler fallback) : IGameMessageHandler
    {
        public byte Category => 1;
        public ushort OpCode => 13;
        public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
        {
            if (!await invitations.TryLeaveOrdinaryAsync(c, frame, ct)) await fallback.HandleAsync(c, frame, ct);
        }
    }

    public sealed class Cn110OrdinaryPartyWalkoutHandler(Cn115PartyInvitations invitations, IGameMessageHandler? fallback = null) : IGameMessageHandler
    {
        public byte Category => 1;
        public ushort OpCode => 14;
        public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
        {
            if (!await invitations.TryWalkoutOrdinaryAsync(c, frame, ct) && fallback != null)
            {
                await fallback.HandleAsync(c, frame, ct);
            }
        }
    }

    public sealed partial class Cn115PartyCreateHandler
    {
        private readonly Dictionary<ushort, Cn115PartyDirectory.Snapshot> ordinaryRosterRetries = new();

        public async Task PublishCurrentOrdinaryAsync(Cn115PartyDirectory.Snapshot previous, CancellationToken ct)
        {
            // Never replay a captured roster: another member may leave/join while a
            // transport failure is pending. Locate a still-owned session first.
            var current = previous.Members
                .Where(m => m.Connection != null && m.Identity == m.Connection.Session.ReadIdentity())
                .Select(m => parties.Find(m.Connection!))
                .FirstOrDefault(p => p != null && p.Id == previous.Id && p.Server == previous.Server && p.Channel == previous.Channel && p.Options.Mode == 0);
            if (current != null && !current.Closing) await PublishAsync(current, ct);
        }

        private async Task ReconcileOrdinaryRosterAsync(CancellationToken ct)
        {
            foreach (var changed in parties.RemoveStaleRecruitments())
            {
                if (changed.Options.Mode == 0) ordinaryRosterRetries[changed.Id] = changed;
                else await PublishAsync(changed, ct);
            }
            foreach (var entry in ordinaryRosterRetries.ToArray())
            {
                try
                {
                    var retryPartyR1600 = entry.Value;
                    await PublishCurrentOrdinaryAsync(retryPartyR1600, ct);
                    if (ordinaryRosterRetries.TryGetValue(entry.Key, out var publishedPartyR1600) &&
                        ReferenceEquals(publishedPartyR1600, retryPartyR1600)) ordinaryRosterRetries.Remove(entry.Key);
                }
                catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
                {
                    log.Write(ProtocolLogLevel.Warn, "PARTY", "Ordinary roster retained for retry: " + ex.Message);
                }
            }
        }
    }
}

#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115RaidProjection
{
    public byte[][] MichaelaSingleCardsR1732(Cn115RaidAwards.Draw draw)
    {
        if (draw.Raid != Cn110MichaelaSingleAwardsR1730.Raid || draw.Members.Length == 0)
            throw new InvalidDataException("Invalid Michaela card draw");
        // Verified against Transparent 1.1.0 michaelaSingleWire: cardMemberFlag=27, cardNativeIndex=255
        byte[][] cards = new (string Kind, byte Category)[] { ("party_card", 0), ("squad_item", 3) }
            .Select(category => RaidRewardCn115.Encode(category.Category, options.CardNativeValue, draw.Members.Select(m =>
            {
                CharacterRecord rec = characters.Find(m.Owner.Account, m.Owner.Character) ?? throw new InvalidDataException("Missing card owner");
                return new RaidRewardCn115.Member(
                    checked((ushort)m.Owner.Character),
                    27,
                    rec.NameBytes.ToArray(),
                    255,
                    m.Items.Where(i => i.Kind == category.Kind)
                        .Select(i => RaidRewardCn115.FromInstance(i.Item.Item, i.Item.Quantity, i.Item.State,
                            m.Cards.Single(c => c.Kind == category.Kind).Grade > 0 ? (byte)1 : (byte)0,
                            options.CardUpgrade)).ToArray());
            }).ToArray())).ToArray();
        return [cards[0], cards[1], RaidRewardCn115.Encode(
            13, options.CardNativeValue, Array.Empty<RaidRewardCn115.Member>())];
    }
}

public sealed partial class Cn115RaidPreparation
{
    // Verified against DNF(1).exe sub_145e3cb60 -> sub_145e3ebc0 -> sub_1439b3620 -> sub_14367b7c0(dat_1504c9130):
    // MichaelaRaidRewardWindow reads the active raid roster on every scrollbar event and reveal step.
    // Sending S578(Remove) immediately after S587/S574(6,0)/S2952 wipes dat_1504c9130 and freezes the scrollbar
    // at page 1. Defer ONLY the client teardown packets (S9/S578 Remove/S574(0,-1)) while closing server state immediately.
    internal static readonly TimeSpan MichaelaSettlementTeardownDelay = TimeSpan.FromSeconds(45);

    private sealed record PendingMichaelaSettlementTeardown(
        GameConnectionState Connection,
        LogicalSession.IdentityStamp Identity,
        uint RaidKey,
        byte[] Remove578,
        DateTimeOffset DueAt);

    private readonly Dictionary<long, PendingMichaelaSettlementTeardown> pendingMichaelaSettlementTeardowns = new();

    internal async Task<bool> FlushPendingMichaelaSettlementTeardownAsync(
        GameConnectionState c, CancellationToken ct, uint? exceptRaidKey = null)
    {
        if (!pendingMichaelaSettlementTeardowns.TryGetValue(c.ConnectionId, out var pending))
            return false;
        if (exceptRaidKey.HasValue && pending.RaidKey == exceptRaidKey.Value)
            return false;
        pendingMichaelaSettlementTeardowns.Remove(c.ConnectionId);
        if (!c.Session.Owns(pending.Identity) || c.Disconnected.IsCancellationRequested || c.StreamBroken)
            return false;
        if (await TrySend(c, 0, 9, PartyCn115.EncodeDisband(
                unchecked((ushort)pending.RaidKey), c.Cn115ServerNo, c.Cn115ChannelNo), ct) &&
            c.Session.Owns(pending.Identity) && !c.Disconnected.IsCancellationRequested)
        {
            if (await TrySend(c, 0, 578, pending.Remove578, ct) &&
                c.Session.Owns(pending.Identity) && !c.Disconnected.IsCancellationRequested)
            {
                await TrySend(c, 0, 574, RaidCommandCn115.EncodeState8(0, -1), ct);
            }
        }
        return true;
    }

    private async Task FlushDueMichaelaSettlementTeardownsAsync(CancellationToken ct)
    {
        if (pendingMichaelaSettlementTeardowns.Count == 0) return;
        DateTimeOffset now = Clock.GetUtcNow();
        foreach (var pair in pendingMichaelaSettlementTeardowns.ToArray())
        {
            var pending = pair.Value;
            if (!pending.Connection.Session.Owns(pending.Identity) ||
                pending.Connection.Disconnected.IsCancellationRequested ||
                pending.Connection.StreamBroken)
            {
                pendingMichaelaSettlementTeardowns.Remove(pair.Key);
                continue;
            }
            if (now >= pending.DueAt)
            {
                if (michaelaLobbies.TryGetValue(pending.RaidKey, out var activeLobby) && activeLobby.HardAuction != null)
                {
                    continue;
                }
                try
                {
                    await FlushPendingMichaelaSettlementTeardownAsync(pending.Connection, ct);
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException)
                {
                    log.Write(ProtocolLogLevel.Warn, "RAID",
                        "Deferred Michaela settlement teardown skipped: " + ex.Message,
                        pending.Connection.ConnectionId);
                }
            }
        }
    }

    private static byte[] DeliveryIdentityR1732(ushort opcode, byte[] body)
    {
        byte[] identity = new byte[2 + body.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(identity,opcode);
        body.CopyTo(identity,2);
        return identity;
    }

    private async Task<bool> PublishMichaelaStageR1732(
        GameConnectionState c, SpecialDungeonOwner owner, string runId, string phase,
        ushort opcode, byte[] body, LogicalSession.IdentityStamp connectionOwner,
        CancellationToken ct)
    {
        Cn110MichaelaSingleAwardsR1730 awards = MichaelaSingleAwardsR1730 ??
            throw new InvalidOperationException("Michaela single rewards are not attached");
        byte[] identity = DeliveryIdentityR1732(opcode,body);
        if (awards.Delivered(owner,runId,phase,identity)) return true;
        if (!c.Session.Owns(connectionOwner) || c.Disconnected.IsCancellationRequested) return false;
        if (!await TrySend(c,0,opcode,body,ct)) return false;
        if (!c.Session.Owns(connectionOwner) || c.Disconnected.IsCancellationRequested) return false;
        return awards.ConfirmDelivery(owner,runId,phase,identity);
    }

    private async Task<bool> HandleMichaelaSingleMovieR1732(
        GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        Cn115RaidDirectory.Snapshot? roster = raids.Find(c);
        if (roster?.Options.Raid != Cn110MichaelaSingleAwardsR1730.Raid ||
            roster.RunId is not string runId ||
            !michaelaLobbies.TryGetValue(roster.Key,out var lobby) || lobby.Id != runId)
            return false;
        if (frame.Length != 21 || c.Cn115KeyMaterial is not { Length: 334 } keys ||
            c.Session.AccountId is not long account || c.Session.SelectedCharacterId is not long character ||
            c.Disconnected.IsCancellationRequested ||
            !roster.Members.Any(seat => seat.Account == account && seat.Character == character && seat.Connection == c))
            return true;
        try
        {
            byte[] body = Cn115PacketCipher.Transform(keys,651,frame.Span[13..],false);
            if (body.Length != 8) return true;
            if (RaidResultCn115.ParseMovie(body) == 0)
            {
                // Player clicked Skip Cutscene: send S586 StopMovie instead of silently hanging.
                await TrySend(c, 0, 586, Array.Empty<byte>(), ct);
                return true;
            }
            SpecialDungeonOwner owner = new(account,character);
            bool clearedScene = c.QuestAdventure is { Clear: true } clearedAdventure &&
                clearedAdventure.MichaelaLobbyId == runId;
            PartyRunMemberR1725? durableMember = PartyRunStoreR1729?.PartySnapshotR1725(owner, runId)?
                .Members.SingleOrDefault(row => row.Owner == owner);
            if (!clearedScene && durableMember is not { Cleared: true }) return true;
            if (PartyRunStoreR1729 == null ||
                !PartyRunStoreR1729.AcknowledgePartyMemberR1725(
                    owner,runId,"cleared",body,[1])) return true;
            await RetryMichaelaSingleResultR1732(c,runId,ct);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException)
        {
            log.Write(ProtocolLogLevel.Warn,"RAID","Michaela C651 rejected: " + ex.Message,c.ConnectionId);
        }
        return true;
    }

    private async Task RetryMichaelaSingleResultR1732(
        GameConnectionState c, string runId, CancellationToken ct)
    {
        try
        {
            await RetryMichaelaSingleResultCoreR1732(c,runId,ct);
        }
        catch (IOException ex)
        {
            log.Write(ProtocolLogLevel.Warn,"RAID",
                "Michaela settlement interrupted; durable presentation cursor retained: " + ex.Message,
                c.ConnectionId);
        }
        catch (OperationCanceledException ex) when (
            c.Disconnected.IsCancellationRequested || c.StreamBroken || ct.IsCancellationRequested)
        {
            log.Write(ProtocolLogLevel.Warn,"RAID",
                "Michaela settlement cancelled; durable presentation cursor retained: " + ex.Message,
                c.ConnectionId);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException)
        {
            log.Write(ProtocolLogLevel.Warn,"RAID","Michaela settlement rejected: " + ex.Message,
                c.ConnectionId);
        }
    }

    private async Task RetryMichaelaSingleResultCoreR1732(
        GameConnectionState c, string runId, CancellationToken ct)
    {
        Cn110MichaelaSingleAwardsR1730 awards = MichaelaSingleAwardsR1730 ??
            throw new InvalidOperationException("Michaela single rewards are not attached");
        LogicalSession.IdentityStamp connectionOwnerR1766 = c.Session.ReadIdentity();
        if (connectionOwnerR1766.Account is not long account ||
            connectionOwnerR1766.Character is not long character ||
            !c.Session.Owns(connectionOwnerR1766) || c.Disconnected.IsCancellationRequested) return;
        bool CurrentR1766() => c.Session.Owns(connectionOwnerR1766) &&
            connectionOwnerR1766.Account == account && connectionOwnerR1766.Character == character &&
            !c.Disconnected.IsCancellationRequested;
        SpecialDungeonOwner owner = new(account,character);
        uint elapsedSeconds = 1;
        string rewardDifficulty = "normal";
        Lobby31? activeLobby = null;
        Cn115RaidDirectory.Snapshot? activeGroup = raids.Find(c);
        if (activeGroup != null && michaelaLobbies.TryGetValue(activeGroup.Key, out var elapsedLobby))
        {
            activeLobby = elapsedLobby;
            rewardDifficulty = PvfMichaelaCatalog.RewardDifficulty(elapsedLobby.Mode);
            DateTimeOffset origin = elapsedLobby.WorldStartedAt ?? (elapsedLobby.Clock.ReadyAt - Cn110MichaelaLobbyR31.StartDelay);
            elapsedSeconds = (uint)Math.Max(1L, (long)(Clock.GetUtcNow() - origin).TotalSeconds);
        }

        if (activeGroup?.RunId != runId || activeLobby?.Id != runId ||
            !activeGroup.Members.Any(m => m.Connection == c && m.Account == account && m.Character == character) ||
            WaitingForRaidReward(c, runId)) return;
        Cn110MichaelaSingleAwardsR1730.FrozenDraw draw = awards.Freeze(owner, runId, Random.Shared, rewardDifficulty);
        bool rewardless = false;
        if (!awards.Committed(owner, runId))
        {
            rewardless = activeLobby.Mode == MichaelaMode.Match &&
                !Cn110MichelRaidR39.MatchRewardEligible(activeLobby.MemberClearedSites.GetValueOrDefault(character)) &&
                Cn110RaidRewardClaim.Find(PartyRunStoreR1729!, owner, runId) == null;
            if (!rewardless)
            {
                var result = awards.TrySettle(owner, runId, Clock.GetUtcNow(), Random.Shared, rewardDifficulty);
                if (result.Deferred)
                {
                    // Keep the roster attached, but do not re-enter the dungeon while the player makes space.
                    activeLobby.PresentedMembers.Add(character);
                    await DeferRaidRewardAsync(c, owner, runId, ct);
                    return;
                }
                rewardless = result.WeeklyCap;
            }
        }

        if (activeGroup != null && activeLobby != null)
            await BroadcastMichaelaScoresR2Async(activeGroup, activeLobby, ct, targetOnly: c);

        byte[] open = RaidCommandCn115.EncodeState8(4,0);
        if (rewardless)
        {
            // Only an actual cap or insufficient match clears can end without a grant.
            await TrySend(c,0,588,RaidResultCn115.Encode(success: true, 0, elapsedSeconds, 0, 4, 1),ct);
            await TrySend(c,0,574,open,ct);
            await TrySend(c,0,587,RaidRewardCn115.Encode(13, 0, Array.Empty<RaidRewardCn115.Member>()),ct);
            await TrySend(c,0,574,RaidCommandCn115.EncodeState8(6,0),ct);
            await TrySend(c,0,2952,new byte[4],ct);
            log.Write(ProtocolLogLevel.Info, "RAID",
                $"Michaela reward unavailable (weekly limit or match eligibility) [tag={MichaelaParityLogTag}] run={runId} actor={owner.Character}; settled without reward",
                c.ConnectionId);
        }
        else
        {
            byte[] openIdentity = DeliveryIdentityR1732(574,open);
            if (!awards.Delivered(owner,runId,"result-open",openIdentity))
            {
                await TrySend(c,0,588,RaidResultCn115.Encode(success: true, 0, elapsedSeconds, 0, 4, 1),ct);
                await projection.RewardInventory(c,ct);
                if (!CurrentR1766() || !await TrySend(c,0,574,open,ct) || !CurrentR1766()) return;
                if (!awards.ConfirmDelivery(owner,runId,"result-open",openIdentity)) return;
            }

            byte[][] cards = projection.MichaelaSingleCardsR1732(awards.Projection(draw));
            for (int i=0;i<cards.Length;i++)
                if (!await PublishMichaelaStageR1732(c,owner,runId,$"card-{i}",587,cards[i],
                        connectionOwnerR1766,ct) || !CurrentR1766()) return;

            byte[] done = RaidCommandCn115.EncodeState8(6,0);
            if (!await PublishMichaelaStageR1732(c,owner,runId,"result-done",574,done,
                    connectionOwnerR1766,ct) || !CurrentR1766()) return;

            byte[] presentedIdentity = DeliveryIdentityR1732(2952,new byte[4]);
            if (!awards.Delivered(owner,runId,"reward-delivered",presentedIdentity))
            {
                if (!CurrentR1766() || !await TrySend(c,0,2952,new byte[4],ct) || !CurrentR1766()) return;
                if (!awards.Presented(owner,runId,presentedIdentity)) return;
            }
        }

        Cn115RaidDirectory.Snapshot? roster = raids.Find(c);
        if (!CurrentR1766() || roster?.RunId != runId ||
            !roster.Members.Any(m => m.Connection == c && m.Account == account && m.Character == character) ||
            !michaelaLobbies.TryGetValue(roster.Key,out var lobby) || lobby.Id != runId)
            return;
        await adventure!.ExitMichaelaLobby(c,account,character,runId,ct);
        if (!CurrentR1766() || c.QuestAdventure != null) return;
        byte[] remove = RaidCommandCn115.Remove(roster.Key);
        byte[] departure = DeliveryIdentityR1732(578,remove);
        if (PartyRunStoreR1729 == null ||
            !PartyRunStoreR1729.AcknowledgePartyMemberR1725(owner,runId,"departed",departure,[1],rewardlessDeparture: rewardless)) return;
        lobby.DepartedAfterSettlement.Add(character);
        try
        {
            InvokeSeasonRaidClear(account, character, Cn110MichaelaSingleAwardsR1730.Raid, rewardDifficulty, runId);
            await InvokeSeasonRaidNotifyAsync(c, account, character, ct);
            if (CurrentR1766())
            {
                pendingMichaelaSettlementTeardowns[c.ConnectionId] = new PendingMichaelaSettlementTeardown(
                    c,
                    connectionOwnerR1766,
                    roster.Key,
                    remove,
                    Clock.GetUtcNow() + MichaelaSettlementTeardownDelay);
                Schedule(michaelaOnly: true);
            }
        }
        finally
        {
            PartyRunSnapshotR1725? snapAfter = PartyRunStoreR1729?.PartySnapshotR1725(owner, runId);
            if (!rewardless && lobby.Mode == MichaelaMode.Hard && !lobby.HardAuctionOpened && Auction != null && MichaelaHardRules.HardAuctionEnabled)
            {
                lobby.HardAuctionOpened = true;
                // Refunds, winner mail and gold shares belong to the original eligible roster,
                // not to the connections remaining when the clock expires.
                lobby.HardAuctionOwners = roster.Members.Select(m => new SpecialDungeonOwner(m.Account, m.Character)).ToArray();
                long[] bidders = lobby.HardAuctionOwners.Select(m => m.Character).ToArray();
                lobby.HardAuction = Auction.OpenMichaelaHard(bidders, Clock.GetUtcNow(), Random.Shared, MichaelaHardRules.HardAuctionProbabilityBps);
                if (lobby.HardAuction != null)
                {
                    await PublishMichaelaHardAuctionAsync(roster, lobby, ct);
                    Schedule(michaelaOnly: true);
                }
            }
            else if (lobby.HardAuction != null && CurrentR1766())
            {
                await SyncMichaelaHardAuctionToMemberAsync(c, roster, lobby, ct);
            }
            if ((snapAfter == null || snapAfter.Closed) && lobby.HardAuction == null)
                EndMichaela(roster.Key,lobby);
        }
    }

    private async Task PublishMichaelaHardAuctionAsync(Cn115RaidDirectory.Snapshot group, Lobby31 lobby, CancellationToken ct)
    {
        if (lobby.HardAuction is not { } auction || projection == null || Auction == null) return;
        var recipients = group.Members.Where(Current).Select(m => m.Connection!).ToArray();
        if (recipients.Length == 0) return;
        var owners = lobby.HardAuctionOwners;
        DateTimeOffset now = Clock.GetUtcNow();
        byte[]? members2061 = !lobby.HardAuctionModelSent ? projection.AuctionMembers(owners, auction) : null;
        byte[]? preview2060 = !lobby.HardAuctionModelSent ? projection.AuctionPreview(auction, 0) : null;
        byte[]? ready574 = auction.State == RaidAuction.Stage.Ready && lobby.HardAuctionStageSent != RaidAuction.Stage.Ready
            ? RaidCommandCn115.EncodeState8(8, 0) : null;
        bool startingLot = auction.State is RaidAuction.Stage.Bidding or RaidAuction.Stage.Settled
            && auction.Current != null && lobby.HardAuctionStartedIndex != auction.Index;
        byte[]? start574 = startingLot ? RaidCommandCn115.EncodeState8(9, 0) : null;
        byte[]? start2059 = startingLot ? projection.AuctionStart(auction.Current!, Auction.Minimum) : null;
        byte[]? update1902 = auction.State is RaidAuction.Stage.Bidding or RaidAuction.Stage.Settled
            && auction.Current != null && lobby.HardAuctionRevisionSent != auction.Revision
            ? projection.AuctionUpdate(auction, owners, 0, now) : null;
        byte[]? stage574 = auction.State is RaidAuction.Stage.Settled or RaidAuction.Stage.Complete
            && lobby.HardAuctionStageSent != auction.State
            ? RaidCommandCn115.EncodeState8((byte)auction.State, 0) : null;
        foreach (var mc in recipients)
        {
            if (members2061 != null)
                await TrySend(mc, 0, 2061, members2061, ct);
            if (preview2060 != null)
                await TrySend(mc, 0, 2060, preview2060, ct);
            if (ready574 != null)
                await TrySend(mc, 0, 574, ready574, ct);
            if (start574 != null)
                await TrySend(mc, 0, 574, start574, ct);
            if (start2059 != null)
                await TrySend(mc, 0, 2059, start2059, ct);
            if (update1902 != null)
                await TrySend(mc, 1, 1902, update1902, ct);
            if (stage574 != null)
                await TrySend(mc, 0, 574, stage574, ct);
        }
        lobby.HardAuctionModelSent = true;
        if (startingLot)
            lobby.HardAuctionStartedIndex = auction.Index;
        if (update1902 != null)
            lobby.HardAuctionRevisionSent = auction.Revision;
        lobby.HardAuctionStageSent = auction.State;
    }

    private async Task SyncMichaelaHardAuctionToMemberAsync(GameConnectionState c, Cn115RaidDirectory.Snapshot group, Lobby31 lobby, CancellationToken ct)
    {
        if (lobby.HardAuction is not { } auction || projection == null || Auction == null) return;
        if (c.Disconnected.IsCancellationRequested || c.StreamBroken || c.Cn115KeyMaterial is not { Length: 334 }) return;
        var owners = lobby.HardAuctionOwners;
        DateTimeOffset now = Clock.GetUtcNow();
        await TrySend(c, 0, 2061, projection.AuctionMembers(owners, auction), ct);
        await TrySend(c, 0, 2060, projection.AuctionPreview(auction, 0), ct);
        if (auction.State == RaidAuction.Stage.Ready)
        {
            await TrySend(c, 0, 574, RaidCommandCn115.EncodeState8(8, 0), ct);
        }
        else if (auction.State is RaidAuction.Stage.Bidding or RaidAuction.Stage.Settled && auction.Current != null)
        {
            await TrySend(c, 0, 574, RaidCommandCn115.EncodeState8(9, 0), ct);
            await TrySend(c, 0, 2059, projection.AuctionStart(auction.Current, Auction.Minimum), ct);
            await TrySend(c, 1, 1902, projection.AuctionUpdate(auction, owners, 0, now), ct);
            if (auction.State == RaidAuction.Stage.Settled)
            {
                await TrySend(c, 0, 574, RaidCommandCn115.EncodeState8((byte)auction.State, 0), ct);
            }
        }
        else if (auction.State == RaidAuction.Stage.Complete)
        {
            await TrySend(c, 0, 574, RaidCommandCn115.EncodeState8((byte)auction.State, 0), ct);
        }
    }

    private async Task TickMichaelaHardAuctionAsync(uint key, Cn115RaidDirectory.Snapshot group, Lobby31 lobby, DateTimeOffset now, CancellationToken ct)
    {
        if (lobby.HardAuction is not { } auction || Auction == null || PartyRunStoreR1729 == null) return;
        if (auction.State != RaidAuction.Stage.Complete && now >= auction.Due)
        {
            var owners = lobby.HardAuctionOwners;
            try
            {
                if (Auction.AdvanceMichaelaHard(lobby.Owner, lobby.Id, PartyRunStoreR1729, now, auction, owners))
                {
                    foreach (var mc in group.Members.Where(Current).Select(m => m.Connection!))
                        mc.MailPollAt = 0;
                    await PublishMichaelaHardAuctionAsync(group, lobby, ct);
                }
            }
            catch (InvalidDataException ex) when (ex.Message == "Mailbox is full")
            {
                log.Write(ProtocolLogLevel.Warn, "RAID", $"Michaela hard auction settlement deferred (mailbox full) run={lobby.Id}: {ex.Message}");
                return;
            }
        }
        if (auction.State == RaidAuction.Stage.Complete && !lobby.HardAuctionCompleteSent)
        {
            lobby.HardAuctionCompleteSent = true;
            byte[] done574 = RaidCommandCn115.EncodeState8(6, 0);
            foreach (var mc in group.Members.Where(Current).Select(m => m.Connection!))
                await TrySend(mc, 0, 574, done574, ct);
            lobby.HardAuction = null;
            PartyRunSnapshotR1725? snapAfter = PartyRunStoreR1729.PartySnapshotR1725(lobby.Owner, lobby.Id);
            if (snapAfter == null || snapAfter.Closed)
                EndMichaela(key, lobby);
        }
    }

    private async Task<bool> TryHandleMichaelaHardBidAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (Auction == null || PartyRunStoreR1729 == null || frame.Length != 29) return false;
        if (c.Cn115KeyMaterial is not { Length: 334 } keys || c.QuestAdventure != null || c.Disconnected.IsCancellationRequested) return false;
        Cn115RaidDirectory.Snapshot? snap = raids.Find(c);
        if (snap == null || !michaelaLobbies.TryGetValue(snap.Key, out var lobby) || lobby.HardAuction is not { } auction) return false;
        var session = c.Session.ReadIdentity();
        if (session.Account is not long acc || session.Character is not long ch ||
            !snap.Members.Any(m => m.Account == acc && m.Character == ch && m.Connection == c && Current(m))) return true;
        bool accepted = false;
        try
        {
            byte[] plain = Cn115PacketCipher.Transform(keys, 1902, frame.Span.Slice(13), encrypt: false);
            RaidAuctionCn115.Request req = RaidAuctionCn115.ParseBid(plain);
            var actor = new SpecialDungeonOwner(acc, ch);
            var owners = lobby.HardAuctionOwners;
            long previousBidder = auction.Current?.Bidder ?? 0L;
            string reqKey = $"michaela-bid:{process}:{c.ConnectionId}:{ch}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
            bool replay = auction.StandaloneBids.ContainsKey(reqKey);
            if (!Auction.BidMichaelaHard(actor, lobby.Id, PartyRunStoreR1729, reqKey, plain[..5], req.Quick, req.Amount, Clock.GetUtcNow(), auction, owners))
            {
                await TrySend(c, 1, 1902, projection.AuctionFailure(), ct);
            }
            else
            {
                accepted = true;
                await TrySend(c, 1, 1902, new byte[1] { 1 }, ct);
                if (replay && c.Session.Owns(session) && auction.Current != null)
                    await TrySend(c, 1, 1902, projection.AuctionUpdate(auction, owners, 0, Clock.GetUtcNow()), ct);
                if (c.Session.Owns(session)) await projection.RewardInventory(c, ct);
                if (previousBidder != 0 && previousBidder != ch)
                {
                    foreach (var pm in snap.Members.Where(m => m.Character == previousBidder && Current(m)))
                        pm.Connection!.MailPollAt = 0;
                }
                await PublishMichaelaHardAuctionAsync(snap, lobby, ct);
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or System.Data.Common.DbException)
        {
            log.Write(ProtocolLogLevel.Warn, "RAID", accepted ? "Michaela C1902 committed; refresh interrupted" :
                "Michaela C1902 rejected", c.ConnectionId);
            if (!accepted && c.Session.Owns(session)) await TrySend(c, 1, 1902, projection.AuctionFailure(), ct);
        }
        return true;
    }
}

#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Makes the verified Artificial God auction tail restart-safe.  Existing
/// auction and departure opcodes are retained; only delivery ordering,
/// generation binding and durable acknowledgements are added.
/// </summary>
public sealed partial class Cn115RaidPreparation
{
    private readonly Dictionary<(string Run, long Character, long Connection), Cn110NabelLeaveDeliveryR79>
        nabelAuctionFinalDeliveryR125 = new();

    private bool ConfirmNabelAuctionViewR125(
        ModernRaidRun run, string id, Cn115RaidDirectory.Member member,
        GameConnectionState connection)
    {
        RaidAuction? auction = run.Auction;
        if (!run.IsNabel || !run.HasAuction || run.State != ModernRaidRun.RunState.Result ||
            auction?.State != RaidAuction.Stage.Complete ||
            !run.Owns(member.Account, member.Character, connection.ConnectionId))
            return false;

        string auctionDigest = NabelAuctionDigestR125(auction);
        string key = $"nabel-auction-view:{member.Character}:{run.PhaseIndex}:{auction.Revision}:{process}:{connection.ConnectionId}";
        byte[] identity = Encoding.UTF8.GetBytes(
            $"{id}|{member.Account}|{member.Character}|{run.PhaseIndex}|{process}|{connection.ConnectionId}|{auctionDigest}");
        var owner = new SpecialDungeonOwner(member.Account, member.Character);
        try
        {
            SpecialDungeonCommitResult? committed = runs.Execute(
                owner, id, key, identity, Clock.GetUtcNow(), next =>
                {
                    if (!next.IsNabel || next.State != ModernRaidRun.RunState.Result ||
                        next.PhaseIndex != run.PhaseIndex ||
                        !next.Owns(member.Account, member.Character, connection.ConnectionId) ||
                        next.Auction?.State != RaidAuction.Stage.Complete ||
                        !StringComparer.Ordinal.Equals(auctionDigest, NabelAuctionDigestR125(next.Auction)))
                        throw new InvalidDataException("Nabel auction view changed during delivery");
                    return new ModernRaidRunStore.Transition([1], Array.Empty<SpecialDungeonEconomy>());
                });
            return committed is not null;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    private async Task<bool> DeliverNabelAuctionDeparturesR125(
        string id,
        Cn115RaidDirectory.Snapshot snapshot,
        ModernRaidRun run,
        CancellationToken ct)
    {
        RaidAuction? auction = run.Auction;
        if (!run.IsNabel || !run.HasAuction || run.State != ModernRaidRun.RunState.Result ||
            auction?.State != RaidAuction.Stage.Complete)
            return false;

        byte[] disband = PartyCn115.EncodeDisband((ushort)(snapshot.Key & 0xFFFFu), snapshot.Server, snapshot.Channel);
        byte[] remove = RaidCommandCn115.Remove(snapshot.Key);
        bool complete = true;

        foreach (ModernRaidRun.Member saved in run.Members
                     .Where(member => member.ExitAfterAuction && !member.Expired)
                     .OrderBy(member => member.Seat))
        {
            Cn115RaidDirectory.Member? current = snapshot.Members.SingleOrDefault(member =>
                member.Account == saved.Account && member.Character == saved.Character);
            if (current is null || !Current(current) ||
                !run.Owns(saved.Account, saved.Character, current.Connection!.ConnectionId))
            {
                // A delivery confirmed on an older socket remains a valid
                // business completion; otherwise keep the run open for reconnect.
                if (saved.AuctionDepartureProcessR125 is null)
                    complete = false;
                continue;
            }

            long connection = current.Connection.ConnectionId;
            if (saved.AuctionDepartureProcessR125 == process &&
                saved.AuctionDepartureConnectionR125 == connection &&
                saved.AuctionDeparturePhaseR125 == run.PhaseIndex)
                continue;

            var cursorKey = (id, saved.Character, connection);
            if (!nabelAuctionFinalDeliveryR125.TryGetValue(cursorKey, out Cn110NabelLeaveDeliveryR79? cursor))
            {
                cursor = new Cn110NabelLeaveDeliveryR79(Array.Empty<byte>(), snapshot.Key);
                nabelAuctionFinalDeliveryR125.Add(cursorKey, cursor);
            }
            if (!await cursor.PublishAsync(
                    () => TrySend(current.Connection, 0, 9, disband, ct),
                    () => TrySend(current.Connection, 0, 578, remove, ct),
                    () => TrySend(current.Connection, 1, 657, RaidCommandCn115.LeaveResponse(0), ct)))
            {
                complete = false;
                continue;
            }

            string auctionDigest = NabelAuctionDigestR125(auction!);
            string operation = $"nabel-auction-departure:{saved.Character}:{run.PhaseIndex}:{process}:{connection}";
            byte[] identity = Encoding.UTF8.GetBytes(
                $"{id}|{saved.Account}|{saved.Character}|{run.PhaseIndex}|{process}|{connection}|{auctionDigest}");
            var owner = new SpecialDungeonOwner(saved.Account, saved.Character);
            SpecialDungeonCommitResult? committed;
            try
            {
                committed = runs.Execute(owner, id, operation, identity, Clock.GetUtcNow(), next =>
                {
                    if (!StringComparer.Ordinal.Equals(auctionDigest, NabelAuctionDigestR125(next.Auction!)) ||
                        !next.ConfirmNabelAuctionDepartureR125(
                            saved.Account, saved.Character, run.PhaseIndex, process, connection))
                        throw new InvalidDataException("Nabel auction departure generation changed");
                    return new ModernRaidRunStore.Transition([1], Array.Empty<SpecialDungeonEconomy>());
                });
            }
            catch (InvalidDataException)
            {
                committed = null;
            }
            if (committed is null)
                complete = false;
        }

        return complete;
    }

    private void CompleteNabelAuctionDeparturesR125(string id)
    {
        foreach ((string Run, long Character, long Connection) key in
                 nabelAuctionFinalDeliveryR125.Keys.Where(key => key.Run == id).ToArray())
            nabelAuctionFinalDeliveryR125.Remove(key);
    }

    private static string NabelAuctionDigestR125(RaidAuction auction) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(auction.Capture())));
}

#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace DNF115CN.Game.SpecialDungeons;

public sealed record Cn110LegacyAuctionProjectionR174(
    long Account,
    int Phase,
    long ResultStartedUnixMilliseconds,
    long Revision,
    RaidAuction.Stage Stage,
    string Digest,
    string Process,
    long Connection);

public sealed partial class ModernRaidRun
{
    internal static void ValidateAuctionProjectionR174(Checkpoint saved)
    {
        foreach (Member member in saved.Members)
        {
            bool absent = member.AuctionProjectionProcessR174 is null;
            if (absent != (member.AuctionProjectionConnectionR174 == 0) ||
                absent != (member.AuctionProjectionPhaseR174 == -1) ||
                absent != (member.AuctionProjectionRevisionR174 == -1) ||
                absent != (member.AuctionProjectionDigestR174 is null))
                throw new InvalidDataException("Invalid modern raid auction projection checkpoint");

            if (absent) continue;
            if (saved.Auction is null || member.AuctionProjectionProcessR174!.Length != 32 ||
                member.AuctionProjectionProcessR174.Any(ch => !Uri.IsHexDigit(ch)) ||
                member.AuctionProjectionConnectionR174 <= 0 ||
                member.AuctionProjectionPhaseR174 < 0 ||
                member.AuctionProjectionPhaseR174 > saved.PhaseIndex ||
                member.AuctionProjectionRevisionR174 < 0 ||
                member.AuctionProjectionDigestR174!.Length != 64 ||
                member.AuctionProjectionDigestR174.Any(ch => !Uri.IsHexDigit(ch)))
                throw new InvalidDataException("Invalid modern raid auction projection generation");
        }
    }

    internal bool ConfirmAuctionProjectionR174(
        long account, long character, int expectedPhase, long expectedRevision,
        RaidAuction.Stage expectedStage, string expectedDigest,
        string expectedProcess, long expectedConnection)
    {
        if (phaseIndex != expectedPhase || expectedRevision < 0 ||
            expectedProcess.Length != 32 || expectedProcess.Any(ch => !Uri.IsHexDigit(ch)) ||
            expectedConnection <= 0 || expectedDigest.Length != 64 ||
            expectedDigest.Any(ch => !Uri.IsHexDigit(ch)) ||
            !Owns(account, character, expectedConnection) ||
            !members.TryGetValue(character, out Member? member) ||
            Auction is not { } auction || auction.Revision != expectedRevision ||
            auction.State != expectedStage ||
            !StringComparer.Ordinal.Equals(expectedDigest, Cn110RaidAuctionProjectionR174.Digest(auction)))
            return false;

        members[character] = member with
        {
            AuctionProjectionProcessR174 = expectedProcess,
            AuctionProjectionConnectionR174 = expectedConnection,
            AuctionProjectionPhaseR174 = expectedPhase,
            AuctionProjectionRevisionR174 = expectedRevision,
            AuctionProjectionStageR174 = expectedStage,
            AuctionProjectionDigestR174 = expectedDigest
        };
        return true;
    }
}

public sealed partial class RaidRun
{
    private readonly Dictionary<long, Cn110LegacyAuctionProjectionR174> auctionProjectionR174 = new();

    public IReadOnlyDictionary<long, Cn110LegacyAuctionProjectionR174> AuctionProjectionR174 =>
        new Dictionary<long, Cn110LegacyAuctionProjectionR174>(auctionProjectionR174);

    internal static void ValidateAuctionProjectionR174(Checkpoint saved)
    {
        foreach ((long character, Cn110LegacyAuctionProjectionR174 receipt) in saved.AuctionProjectionR174)
        {
            MemberCheckpoint? member = saved.Members.SingleOrDefault(candidate => candidate.Character == character);
            if (member is null || member.Account != receipt.Account || saved.Auction is null ||
                receipt.Phase < 0 || receipt.Phase > saved.PhaseIndex ||
                receipt.ResultStartedUnixMilliseconds <= 0 || receipt.Revision < 0 ||
                receipt.Process.Length != 32 || receipt.Process.Any(ch => !Uri.IsHexDigit(ch)) ||
                receipt.Connection <= 0 || receipt.Digest.Length != 64 ||
                receipt.Digest.Any(ch => !Uri.IsHexDigit(ch)))
                throw new InvalidDataException("Invalid legacy raid auction projection checkpoint");
        }
    }

    internal void RestoreAuctionProjectionR174(
        IReadOnlyDictionary<long, Cn110LegacyAuctionProjectionR174> saved)
    {
        auctionProjectionR174.Clear();
        foreach ((long character, Cn110LegacyAuctionProjectionR174 receipt) in saved)
            auctionProjectionR174.Add(character, receipt);
    }

    internal bool ConfirmAuctionProjectionR174(
        long account, long character, int expectedPhase, DateTimeOffset expectedStarted,
        long expectedRevision, RaidAuction.Stage expectedStage, string expectedDigest,
        string expectedProcess, long expectedConnection)
    {
        Member? member = Find(character);
        if (member is null || member.Account != account || PhaseIndex != expectedPhase ||
            ResultStartedAt != expectedStarted || member.Connection != expectedConnection ||
            member.DisconnectedAt.HasValue || member.Expired || Auction is not { } auction ||
            auction.Revision != expectedRevision || auction.State != expectedStage ||
            expectedProcess.Length != 32 || expectedProcess.Any(ch => !Uri.IsHexDigit(ch)) ||
            expectedConnection <= 0 || expectedDigest.Length != 64 ||
            expectedDigest.Any(ch => !Uri.IsHexDigit(ch)) ||
            !StringComparer.Ordinal.Equals(expectedDigest, Cn110RaidAuctionProjectionR174.Digest(auction)))
            return false;

        auctionProjectionR174[character] = new(
            account, expectedPhase, expectedStarted.ToUnixTimeMilliseconds(),
            expectedRevision, expectedStage, expectedDigest, expectedProcess, expectedConnection);
        return true;
    }
}

public static class Cn110RaidAuctionProjectionR174
{
    public static string Digest(RaidAuction auction) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(auction.Capture())));
}

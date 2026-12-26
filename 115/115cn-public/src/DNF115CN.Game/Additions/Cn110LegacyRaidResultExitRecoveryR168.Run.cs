#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Game.SpecialDungeons;

public sealed record Cn110LegacyRaidMemberDeliveryR168(
    long Account,
    int Phase,
    long ResultStartedUnixMilliseconds,
    string? ResultProcess = null,
    long ResultConnection = 0,
    string? AuctionProcess = null,
    long AuctionConnection = 0,
    string? DepartureProcess = null,
    long DepartureConnection = 0);

public sealed partial class RaidRun
{
    private readonly Dictionary<long, Cn110LegacyRaidMemberDeliveryR168> deliveryR168 = new();

    public IReadOnlyDictionary<long, Cn110LegacyRaidMemberDeliveryR168> DeliveryR168 =>
        new Dictionary<long, Cn110LegacyRaidMemberDeliveryR168>(deliveryR168);

    internal static void ValidateDeliveryR168(Checkpoint saved)
    {
        foreach ((long character, Cn110LegacyRaidMemberDeliveryR168 delivery) in saved.DeliveryR168)
        {
            MemberCheckpoint? member = saved.Members.SingleOrDefault(candidate => candidate.Character == character);
            if (member is null || member.Account != delivery.Account || delivery.Phase < 0 ||
                delivery.Phase > saved.PhaseIndex || delivery.ResultStartedUnixMilliseconds <= 0 ||
                !ValidGeneration(delivery.ResultProcess, delivery.ResultConnection) ||
                !ValidGeneration(delivery.AuctionProcess, delivery.AuctionConnection) ||
                !ValidGeneration(delivery.DepartureProcess, delivery.DepartureConnection) ||
                delivery.AuctionProcess is not null && saved.Auction is null ||
                delivery.DepartureProcess is not null && !saved.Departures.ContainsKey(character))
                throw new InvalidDataException("Invalid legacy raid delivery checkpoint");
        }

        static bool ValidGeneration(string? process, long connection) =>
            process is null
                ? connection == 0
                : process.Length == 32 && process.All(Uri.IsHexDigit) && connection > 0;
    }

    internal void RestoreDeliveryR168(IReadOnlyDictionary<long, Cn110LegacyRaidMemberDeliveryR168> saved)
    {
        deliveryR168.Clear();
        foreach ((long character, Cn110LegacyRaidMemberDeliveryR168 value) in saved)
            deliveryR168.Add(character, value);
    }

    internal bool ConfirmResultDeliveryR168(
        long account, long character, int expectedPhase, DateTimeOffset expectedStarted,
        string expectedProcess, long expectedConnection, bool auction)
    {
        Member? member = Find(character);
        if (member is null || member.Account != account || PhaseIndex != expectedPhase ||
            ResultStartedAt != expectedStarted || expectedProcess.Length != 32 ||
            expectedProcess.Any(ch => !Uri.IsHexDigit(ch)) || expectedConnection <= 0 ||
            member.Connection != expectedConnection || member.DisconnectedAt.HasValue || member.Expired ||
            auction && (State != Status.Succeeded || Auction?.State != RaidAuction.Stage.Complete))
            return false;

        long started = expectedStarted.ToUnixTimeMilliseconds();
        deliveryR168.TryGetValue(character, out Cn110LegacyRaidMemberDeliveryR168? current);
        if (current is not null)
        {
            if (current.Account != account || current.Phase > expectedPhase ||
                (current.Phase == expectedPhase && current.ResultStartedUnixMilliseconds > started))
                return false;
            if (current.Phase < expectedPhase || current.ResultStartedUnixMilliseconds < started)
                current = null;
        }

        current ??= new Cn110LegacyRaidMemberDeliveryR168(account, expectedPhase, started);
        deliveryR168[character] = auction
            ? current with { AuctionProcess = expectedProcess, AuctionConnection = expectedConnection }
            : current with { ResultProcess = expectedProcess, ResultConnection = expectedConnection };
        return true;
    }

    internal bool ConfirmDepartureDeliveryR168(
        long account, long character, int expectedPhase, string expectedProcess, long expectedConnection)
    {
        if (!departures.TryGetValue(character, out Departure? departure) || !departure.Saved ||
            !_members.TryGetValue(character, out Member? member) || member.Account != account ||
            PhaseIndex != expectedPhase || expectedProcess.Length != 32 ||
            expectedProcess.Any(ch => !Uri.IsHexDigit(ch)) || expectedConnection <= 0)
            return false;

        long started = (ResultStartedAt ?? PhaseStartedAt).ToUnixTimeMilliseconds();
        deliveryR168.TryGetValue(character, out Cn110LegacyRaidMemberDeliveryR168? current);
        if (current is not null)
        {
            if (current.Account != account || current.Phase > expectedPhase ||
                (current.Phase == expectedPhase && current.ResultStartedUnixMilliseconds > started))
                return false;
            if (current.Phase < expectedPhase || current.ResultStartedUnixMilliseconds < started)
                current = null;
        }

        current ??= new Cn110LegacyRaidMemberDeliveryR168(account, expectedPhase, started);
        deliveryR168[character] = current with
        {
            DepartureProcess = expectedProcess,
            DepartureConnection = expectedConnection
        };
        return true;
    }

    internal bool ResultDeliveredR168(long character, bool auction)
    {
        if (!ResultStartedAt.HasValue ||
            !deliveryR168.TryGetValue(character, out Cn110LegacyRaidMemberDeliveryR168? marker) ||
            marker.Phase != PhaseIndex || marker.Account != Find(character)?.Account ||
            marker.ResultStartedUnixMilliseconds != ResultStartedAt.Value.ToUnixTimeMilliseconds())
            return false;
        return auction ? marker.AuctionProcess is not null : marker.ResultProcess is not null;
    }

    internal bool DepartureDeliveredR168(long character) =>
        deliveryR168.TryGetValue(character, out Cn110LegacyRaidMemberDeliveryR168? marker) &&
        marker.Phase == PhaseIndex && marker.Account == Find(character)?.Account &&
        marker.ResultStartedUnixMilliseconds == (ResultStartedAt ?? PhaseStartedAt).ToUnixTimeMilliseconds() &&
        marker.DepartureProcess is not null;
}

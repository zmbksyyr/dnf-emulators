#nullable enable
using System;
using System.IO;
using System.Linq;

namespace DNF115CN.Game.SpecialDungeons;

public sealed partial class ModernRaidRun
{
    internal static void ValidateNabelAuctionRecoveryR125(Checkpoint saved)
    {
        foreach (Member member in saved.Members)
        {
            bool absent = member.AuctionDepartureProcessR125 is null;
            if (absent != (member.AuctionDepartureConnectionR125 == 0) ||
                absent != (member.AuctionDeparturePhaseR125 == -1) ||
                !absent && (saved.RaidId != 12 || !member.ExitAfterAuction ||
                    member.AuctionDepartureProcessR125!.Length != 32 ||
                    member.AuctionDepartureProcessR125.Any(ch => !Uri.IsHexDigit(ch)) ||
                    member.AuctionDepartureConnectionR125 <= 0 ||
                    member.AuctionDeparturePhaseR125 < 0 ||
                    member.AuctionDeparturePhaseR125 > saved.PhaseIndex))
                throw new InvalidDataException("Invalid Nabel auction departure delivery checkpoint");
        }
    }

    internal bool ConfirmNabelAuctionDepartureR125(
        long account, long character, int expectedPhase, string expectedProcess, long expectedConnection)
    {
        if (!IsNabel || !HasAuction || State != RunState.Result ||
            Auction?.State != RaidAuction.Stage.Complete || phaseIndex != expectedPhase ||
            expectedProcess.Length != 32 || expectedProcess.Any(ch => !Uri.IsHexDigit(ch)) ||
            !Owns(account, character, expectedConnection) ||
            !members.TryGetValue(character, out Member? member) || !member.ExitAfterAuction)
            return false;

        members[character] = member with
        {
            AuctionDepartureProcessR125 = expectedProcess,
            AuctionDepartureConnectionR125 = expectedConnection,
            AuctionDeparturePhaseR125 = expectedPhase
        };
        return true;
    }
}

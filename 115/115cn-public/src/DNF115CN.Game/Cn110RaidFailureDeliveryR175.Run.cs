#nullable enable
using System;
using System.IO;
using System.Linq;

namespace DNF115CN.Game.SpecialDungeons;

public sealed partial class ModernRaidRun
{
    internal static void ValidateFailureDeliveryR175(Checkpoint saved)
    {
        foreach (Member member in saved.Members)
        {
            bool absent = member.FailureDeliveryProcessR175 is null;
            if (absent != (member.FailureDeliveryConnectionR175 == 0) ||
                absent != (member.FailureDeliveryPhaseR175 == -1) ||
                absent != (member.FailurePhaseStartedR175 == long.MinValue) ||
                absent != (member.FailureDeadlineR175 == long.MinValue))
                throw new InvalidDataException("Invalid modern raid failure delivery checkpoint");

            if (absent) continue;
            if (member.FailureDeliveryProcessR175!.Length != 32 ||
                member.FailureDeliveryProcessR175.Any(ch => !Uri.IsHexDigit(ch)) ||
                member.FailureDeliveryConnectionR175 <= 0 ||
                member.FailureDeliveryPhaseR175 < 0 ||
                member.FailureDeliveryPhaseR175 > saved.PhaseIndex ||
                member.FailurePhaseStartedR175 <= 0)
                throw new InvalidDataException("Invalid modern raid failure delivery generation");
        }
    }

    internal bool ConfirmFailureDeliveryR175(
        long account, long character, int expectedPhase,
        long expectedPhaseStarted, long expectedDeadline,
        string expectedProcess, long expectedConnection)
    {
        Checkpoint checkpoint = Capture();
        long phaseStarted = checkpoint.PhaseStartedAt?.ToUnixTimeMilliseconds() ?? long.MinValue;
        long deadline = Deadline?.ToUnixTimeMilliseconds() ?? long.MinValue;
        if (State != RunState.Failed || phaseIndex != expectedPhase ||
            phaseStarted != expectedPhaseStarted || deadline != expectedDeadline ||
            expectedProcess.Length != 32 || expectedProcess.Any(ch => !Uri.IsHexDigit(ch)) ||
            expectedConnection <= 0 || !Owns(account, character, expectedConnection) ||
            !members.TryGetValue(character, out Member? member))
            return false;

        members[character] = member with
        {
            FailureDeliveryProcessR175 = expectedProcess,
            FailureDeliveryConnectionR175 = expectedConnection,
            FailureDeliveryPhaseR175 = expectedPhase,
            FailurePhaseStartedR175 = expectedPhaseStarted,
            FailureDeadlineR175 = expectedDeadline
        };
        return true;
    }

    internal bool FailureDeliveredR175(long character, string expectedProcess)
    {
        if (!members.TryGetValue(character, out Member? member) || member.Expired ||
            member.Connection <= 0 || member.FailureDeliveryProcessR175 != expectedProcess ||
            member.FailureDeliveryConnectionR175 != member.Connection ||
            member.FailureDeliveryPhaseR175 != phaseIndex)
            return false;
        Checkpoint checkpoint = Capture();
        return member.FailurePhaseStartedR175 ==
                   (checkpoint.PhaseStartedAt?.ToUnixTimeMilliseconds() ?? long.MinValue) &&
               member.FailureDeadlineR175 ==
                   (Deadline?.ToUnixTimeMilliseconds() ?? long.MinValue);
    }
}

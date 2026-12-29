#nullable enable
using System;
using System.IO;
using System.Linq;
using DNF115CN.Game.Protocol;

namespace DNF115CN.Game.SpecialDungeons;

public sealed partial class ModernRaidRun
{
    internal static void ValidateNabelWorldProjectionR176(Checkpoint saved)
    {
        foreach (Member member in saved.Members)
        {
            bool absent = member.NabelWorldProcessR176 is null;
            if (absent != (member.NabelWorldConnectionR176 == 0) ||
                absent != (member.NabelWorldPhaseR176 == -1) ||
                absent != (member.NabelWorldDigestR176 is null))
                throw new InvalidDataException("Invalid Artificial God world projection checkpoint");
            if (absent) continue;
            if (saved.RaidId != 12 || member.NabelWorldProcessR176!.Length != 32 ||
                member.NabelWorldProcessR176.Any(ch => !Uri.IsHexDigit(ch)) ||
                member.NabelWorldConnectionR176 <= 0 || member.NabelWorldPhaseR176 < 0 ||
                member.NabelWorldPhaseR176 > saved.PhaseIndex ||
                member.NabelWorldDigestR176!.Length != 64 ||
                member.NabelWorldDigestR176.Any(ch => !Uri.IsHexDigit(ch)))
                throw new InvalidDataException("Invalid Artificial God world projection generation");
        }
    }

    internal bool NabelWorldProjectedR176(
        long account, long character, int expectedPhase, string expectedDigest,
        string expectedProcess, long expectedConnection) =>
        members.TryGetValue(character, out Member? member) &&
        member.Account == account &&
        member.NabelWorldPhaseR176 == expectedPhase &&
        member.NabelWorldProcessR176 == expectedProcess &&
        member.NabelWorldConnectionR176 == expectedConnection &&
        StringComparer.Ordinal.Equals(member.NabelWorldDigestR176, expectedDigest);

    internal bool ConfirmNabelWorldProjectionR176(
        long account, long character, int expectedPhase, string expectedDigest,
        string expectedProcess, long expectedConnection)
    {
        if (!IsNabel || phaseIndex != expectedPhase || State != RunState.Fighting ||
            expectedProcess.Length != 32 || expectedProcess.Any(ch => !Uri.IsHexDigit(ch)) ||
            expectedConnection <= 0 || expectedDigest.Length != 64 ||
            expectedDigest.Any(ch => !Uri.IsHexDigit(ch)) ||
            !Owns(account, character, expectedConnection) ||
            !members.TryGetValue(character, out Member? member) ||
            !StringComparer.Ordinal.Equals(expectedDigest, Cn110NabelWorldProjectionR176.Digest(this)))
            return false;

        members[character] = member with
        {
            NabelWorldProcessR176 = expectedProcess,
            NabelWorldConnectionR176 = expectedConnection,
            NabelWorldPhaseR176 = expectedPhase,
            NabelWorldDigestR176 = expectedDigest
        };
        return true;
    }
}

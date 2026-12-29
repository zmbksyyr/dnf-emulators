#nullable enable
using System;
using System.IO;
using System.Linq;
using DNF115CN.Game.Protocol;

namespace DNF115CN.Game.SpecialDungeons;

public sealed partial class ModernRaidRun
{
    internal static void ValidateInaeWorldProjectionR177(Checkpoint saved)
    {
        foreach (Member member in saved.Members)
        {
            bool absent = member.InaeWorldProcessR177 is null;
            if (absent != (member.InaeWorldConnectionR177 == 0) ||
                absent != (member.InaeWorldPhaseR177 == -1) ||
                absent != (member.InaeWorldDigestR177 is null))
                throw new InvalidDataException("Invalid Inae world projection checkpoint");
            if (absent) continue;
            if (saved.Phase.Inae is null || member.InaeWorldProcessR177!.Length != 32 ||
                member.InaeWorldProcessR177.Any(ch => !Uri.IsHexDigit(ch)) ||
                member.InaeWorldConnectionR177 <= 0 || member.InaeWorldPhaseR177 < 0 ||
                member.InaeWorldPhaseR177 > saved.PhaseIndex ||
                member.InaeWorldDigestR177!.Length != 64 ||
                member.InaeWorldDigestR177.Any(ch => !Uri.IsHexDigit(ch)))
                throw new InvalidDataException("Invalid Inae world projection generation");
        }
    }

    internal bool InaeWorldProjectedR177(
        long account, long character, int expectedPhase, string expectedDigest,
        string expectedProcess, long expectedConnection) =>
        members.TryGetValue(character, out Member? member) &&
        member.Account == account &&
        member.InaeWorldPhaseR177 == expectedPhase &&
        member.InaeWorldProcessR177 == expectedProcess &&
        member.InaeWorldConnectionR177 == expectedConnection &&
        StringComparer.Ordinal.Equals(member.InaeWorldDigestR177, expectedDigest);

    internal bool ConfirmInaeWorldProjectionR177(
        long account, long character, int expectedPhase, string expectedDigest,
        string expectedProcess, long expectedConnection)
    {
        if (!IsInae || phaseIndex != expectedPhase || State != RunState.Fighting ||
            expectedProcess.Length != 32 || expectedProcess.Any(ch => !Uri.IsHexDigit(ch)) ||
            expectedConnection <= 0 || expectedDigest.Length != 64 ||
            expectedDigest.Any(ch => !Uri.IsHexDigit(ch)) ||
            !Owns(account, character, expectedConnection) ||
            !members.TryGetValue(character, out Member? member) ||
            !StringComparer.Ordinal.Equals(expectedDigest, Cn110InaeWorldProjectionR177.Digest(this)))
            return false;

        members[character] = member with
        {
            InaeWorldProcessR177 = expectedProcess,
            InaeWorldConnectionR177 = expectedConnection,
            InaeWorldPhaseR177 = expectedPhase,
            InaeWorldDigestR177 = expectedDigest
        };
        return true;
    }
}

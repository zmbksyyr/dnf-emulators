#nullable enable
using System;
using System.IO;
using System.Linq;

namespace DNF115CN.Game.SpecialDungeons;

public sealed partial class ModernRaidRun
{
    internal static void ValidateResultCardCursorR390(Checkpoint saved)
    {
        foreach (Member member in saved.Members)
        {
            bool absent = member.ResultCardProcessR390 is null;
            if (absent != (member.ResultCardConnectionR390 == 0) ||
                absent != (member.ResultCardPhaseR390 == -1) ||
                absent != (member.ResultCardDigestR390 is null) ||
                absent != (member.ResultCardCursorR390 == 0) ||
                absent != (member.ResultCardCountR390 == 0) ||
                !absent && (member.ResultCardProcessR390!.Length != 32 ||
                    member.ResultCardProcessR390.Any(ch => !Uri.IsHexDigit(ch)) ||
                    member.ResultCardConnectionR390 <= 0 ||
                    member.ResultCardPhaseR390 < 0 ||
                    member.ResultCardPhaseR390 > saved.PhaseIndex ||
                    member.ResultCardDigestR390!.Length != 64 ||
                    member.ResultCardDigestR390.Any(ch => !Uri.IsHexDigit(ch)) ||
                    member.ResultCardCountR390 <= 0 ||
                    member.ResultCardCursorR390 < 0 ||
                    member.ResultCardCursorR390 > member.ResultCardCountR390))
                throw new InvalidDataException("Invalid modern raid card-delivery cursor");
        }
    }

    internal int ResultCardCursorR390(
        long account, long character, int phase, string process, long connection,
        string digest, int count)
    {
        return members.TryGetValue(character, out Member? member) &&
            member.Account == account && member.ResultCardPhaseR390 == phase &&
            member.ResultCardProcessR390 == process &&
            member.ResultCardConnectionR390 == connection &&
            member.ResultCardDigestR390 == digest && member.ResultCardCountR390 == count
                ? member.ResultCardCursorR390
                : 0;
    }

    internal bool ConfirmResultCardCursorR390(
        long account, long character, int phase, string process, long connection,
        string digest, int count, int cursor)
    {
        if (State != RunState.Result || PhaseIndex != phase ||
            process.Length != 32 || process.Any(ch => !Uri.IsHexDigit(ch)) ||
            connection <= 0 || digest.Length != 64 || digest.Any(ch => !Uri.IsHexDigit(ch)) ||
            count <= 0 || cursor <= 0 || cursor > count ||
            !Owns(account, character, connection) || !participants.Contains(character) ||
            !MovieFinished.Contains(character) ||
            !members.TryGetValue(character, out Member? member))
            return false;

        int current = ResultCardCursorR390(
            account, character, phase, process, connection, digest, count);
        if (current > cursor)
            return false;

        members[character] = member with
        {
            ResultCardProcessR390 = process,
            ResultCardConnectionR390 = connection,
            ResultCardPhaseR390 = phase,
            ResultCardDigestR390 = digest,
            ResultCardCountR390 = count,
            ResultCardCursorR390 = cursor
        };
        return true;
    }
}

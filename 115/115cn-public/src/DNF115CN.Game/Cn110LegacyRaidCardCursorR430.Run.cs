#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Game.SpecialDungeons;

public sealed record Cn110LegacyRaidCardCursorR430(
    long Account,
    int Phase,
    long ResultStartedUnixMilliseconds,
    string Process,
    long Connection,
    string Digest,
    int Count,
    int Cursor);

public sealed partial class RaidRun
{
    private readonly Dictionary<long, Cn110LegacyRaidCardCursorR430> cardCursorR430 = [];

    internal static void ValidateCardCursorR430(Checkpoint saved)
    {
        foreach ((long character, Cn110LegacyRaidCardCursorR430 marker) in saved.CardCursorR430)
        {
            MemberCheckpoint? member = saved.Members.SingleOrDefault(candidate => candidate.Character == character);
            if (member is null || member.Account != marker.Account ||
                marker.Phase < 0 || marker.Phase > saved.PhaseIndex ||
                marker.ResultStartedUnixMilliseconds <= 0 || marker.Process.Length != 32 ||
                marker.Process.Any(ch => !Uri.IsHexDigit(ch)) || marker.Connection <= 0 ||
                marker.Digest.Length != 64 || marker.Digest.Any(ch => !Uri.IsHexDigit(ch)) ||
                marker.Count <= 0 || marker.Cursor <= 0 || marker.Cursor > marker.Count)
                throw new InvalidDataException("Invalid legacy raid card-delivery cursor");
        }
    }

    internal IReadOnlyDictionary<long, Cn110LegacyRaidCardCursorR430> CaptureCardCursorR430() =>
        new Dictionary<long, Cn110LegacyRaidCardCursorR430>(cardCursorR430);

    internal void RestoreCardCursorR430(
        IReadOnlyDictionary<long, Cn110LegacyRaidCardCursorR430> saved)
    {
        cardCursorR430.Clear();
        foreach ((long character, Cn110LegacyRaidCardCursorR430 marker) in saved)
            cardCursorR430.Add(character, marker);
    }

    internal int ResultCardCursorR430(
        long account, long character, int phase, DateTimeOffset started,
        string process, long connection, string digest, int count)
    {
        return cardCursorR430.TryGetValue(character, out Cn110LegacyRaidCardCursorR430? marker) &&
            marker.Account == account && marker.Phase == phase &&
            marker.ResultStartedUnixMilliseconds == started.ToUnixTimeMilliseconds() &&
            marker.Process == process && marker.Connection == connection &&
            marker.Digest == digest && marker.Count == count
                ? marker.Cursor
                : 0;
    }

    internal bool ConfirmResultCardCursorR430(
        long account, long character, int phase, DateTimeOffset started,
        string process, long connection, string digest, int count, int cursor)
    {
        Member? member = Find(character);
        if (!HasResult || State == Status.Failed || PhaseIndex != phase || ResultStartedAt != started ||
            member is null || member.Account != account || member.Connection != connection ||
            member.Expired || member.DisconnectedAt.HasValue || !MovieFinished.Contains(character) ||
            process.Length != 32 || process.Any(ch => !Uri.IsHexDigit(ch)) || connection <= 0 ||
            digest.Length != 64 || digest.Any(ch => !Uri.IsHexDigit(ch)) ||
            count <= 0 || cursor <= 0 || cursor > count || RewardFor(phase)?.Committed != true)
            return false;

        int current = ResultCardCursorR430(
            account, character, phase, started, process, connection, digest, count);
        if (current > cursor)
            return false;

        cardCursorR430[character] = new Cn110LegacyRaidCardCursorR430(
            account, phase, started.ToUnixTimeMilliseconds(), process, connection,
            digest, count, cursor);
        return true;
    }
}

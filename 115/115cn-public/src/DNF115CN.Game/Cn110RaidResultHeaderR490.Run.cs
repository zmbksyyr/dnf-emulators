#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Game.SpecialDungeons;

public sealed record Cn110LegacyRaidResultHeaderR490(
    long Account, int Phase, long ResultStartedUnixMilliseconds,
    string Process, long Connection, string Digest, byte PacketCount, byte Stage);

public sealed partial class ModernRaidRun
{
    internal static void ValidateResultHeaderR490(Checkpoint saved)
    {
        foreach (Member member in saved.Members)
        {
            bool absent = member.ResultHeaderProcessR490 is null;
            if (absent != (member.ResultHeaderConnectionR490 == 0) ||
                absent != (member.ResultHeaderPhaseR490 == -1) ||
                absent != (member.ResultHeaderDigestR490 is null) ||
                absent != (member.ResultHeaderPacketCountR490 == 0) ||
                absent != (member.ResultHeaderStageR490 == 0) ||
                !absent && (member.ResultHeaderProcessR490!.Length != 32 ||
                    member.ResultHeaderProcessR490.Any(ch => !Uri.IsHexDigit(ch)) ||
                    member.ResultHeaderConnectionR490 <= 0 ||
                    member.ResultHeaderPhaseR490 < 0 || member.ResultHeaderPhaseR490 > saved.PhaseIndex ||
                    member.ResultHeaderDigestR490!.Length != 64 ||
                    member.ResultHeaderDigestR490.Any(ch => !Uri.IsHexDigit(ch)) ||
                    member.ResultHeaderPacketCountR490 != 2 ||
                    member.ResultHeaderStageR490 is < 1 or > 2))
                throw new InvalidDataException("Invalid modern raid result-header checkpoint");
        }
    }

    internal byte ResultHeaderStageR490(long account, long character, int phase,
        string process, long connection, string digest, byte packetCount) =>
        members.TryGetValue(character, out Member? member) && member.Account == account &&
        member.ResultHeaderPhaseR490 == phase && member.ResultHeaderProcessR490 == process &&
        member.ResultHeaderConnectionR490 == connection && member.ResultHeaderDigestR490 == digest &&
        member.ResultHeaderPacketCountR490 == packetCount ? member.ResultHeaderStageR490 : (byte)0;

    internal bool ConfirmResultHeaderR490(long account, long character, int phase,
        string process, long connection, string digest, byte packetCount, byte stage)
    {
        if (PhaseIndex != phase || State is not (RunState.PhaseResult or RunState.Succeeded or RunState.Failed or RunState.Result) ||
            MovieFinished.Contains(character) || process.Length != 32 ||
            process.Any(ch => !Uri.IsHexDigit(ch)) || connection <= 0 ||
            digest.Length != 64 || digest.Any(ch => !Uri.IsHexDigit(ch)) ||
            packetCount != 2 || stage is < 1 or > 2 || !Owns(account, character, connection) ||
            !members.TryGetValue(character, out Member? member))
            return false;
        byte current = ResultHeaderStageR490(account, character, phase, process, connection, digest, packetCount);
        if (current > stage) return false;
        members[character] = member with
        {
            ResultHeaderProcessR490 = process,
            ResultHeaderConnectionR490 = connection,
            ResultHeaderPhaseR490 = phase,
            ResultHeaderDigestR490 = digest,
            ResultHeaderPacketCountR490 = packetCount,
            ResultHeaderStageR490 = stage
        };
        return true;
    }
}

public sealed partial class RaidRun
{
    private readonly Dictionary<long, Cn110LegacyRaidResultHeaderR490> resultHeaderR490 = [];

    internal static void ValidateResultHeaderR490(Checkpoint saved)
    {
        foreach ((long character, Cn110LegacyRaidResultHeaderR490 marker) in saved.ResultHeaderR490)
        {
            MemberCheckpoint? member = saved.Members.SingleOrDefault(candidate => candidate.Character == character);
            if (member is null || member.Account != marker.Account || marker.Phase < 0 ||
                marker.Phase > saved.PhaseIndex || marker.ResultStartedUnixMilliseconds <= 0 ||
                marker.Process.Length != 32 || marker.Process.Any(ch => !Uri.IsHexDigit(ch)) ||
                marker.Connection <= 0 || marker.Digest.Length != 64 ||
                marker.Digest.Any(ch => !Uri.IsHexDigit(ch)) || marker.PacketCount is < 2 or > 3 ||
                marker.Stage < 1 || marker.Stage > marker.PacketCount)
                throw new InvalidDataException("Invalid legacy raid result-header checkpoint");
        }
    }

    internal void RestoreResultHeaderR490(IReadOnlyDictionary<long, Cn110LegacyRaidResultHeaderR490> saved)
    {
        resultHeaderR490.Clear();
        foreach ((long character, Cn110LegacyRaidResultHeaderR490 marker) in saved)
            resultHeaderR490.Add(character, marker);
    }

    internal byte ResultHeaderStageR490(long account, long character, int phase, DateTimeOffset started,
        string process, long connection, string digest, byte packetCount) =>
        resultHeaderR490.TryGetValue(character, out Cn110LegacyRaidResultHeaderR490? marker) &&
        marker.Account == account && marker.Phase == phase &&
        marker.ResultStartedUnixMilliseconds == started.ToUnixTimeMilliseconds() &&
        marker.Process == process && marker.Connection == connection && marker.Digest == digest &&
        marker.PacketCount == packetCount ? marker.Stage : (byte)0;

    internal bool ConfirmResultHeaderR490(long account, long character, int phase, DateTimeOffset started,
        string process, long connection, string digest, byte packetCount, byte stage)
    {
        Member? member = Find(character);
        if (!HasResult || PhaseIndex != phase || ResultStartedAt != started ||
            MovieFinished.Contains(character) || member is null || member.Account != account ||
            member.Connection != connection || member.Expired || member.DisconnectedAt.HasValue ||
            process.Length != 32 || process.Any(ch => !Uri.IsHexDigit(ch)) || connection <= 0 ||
            digest.Length != 64 || digest.Any(ch => !Uri.IsHexDigit(ch)) ||
            packetCount is < 2 or > 3 || stage < 1 || stage > packetCount)
            return false;
        byte current = ResultHeaderStageR490(account, character, phase, started, process, connection, digest, packetCount);
        if (current > stage) return false;
        resultHeaderR490[character] = new(account, phase, started.ToUnixTimeMilliseconds(),
            process, connection, digest, packetCount, stage);
        return true;
    }
}

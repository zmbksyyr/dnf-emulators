#nullable enable
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115RaidPreparation
{
    private sealed record ModernResultHeaderR490(ModernRaidRun Run, byte Stage, bool Complete);

    private async Task<ModernResultHeaderR490> PublishModernResultHeaderR490Async(
        ModernRaidRun run, string id, long account, long character, long connection,
        byte[] report, byte[] state, Func<ushort, byte[], Task<bool>> publish)
    {
        byte[][] packets = [report, state];
        ushort[] opcodes = [588, 574];
        string digest = ResultHeaderDigestR490(opcodes, packets);
        byte stage = run.ResultHeaderStageR490(account, character, run.PhaseIndex,
            process, connection, digest, 2);
        while (stage < 2)
        {
            if (!await publish(opcodes[stage], packets[stage]))
                return new(run, stage, false);
            byte nextStage = checked((byte)(stage + 1));
            byte[] identity = Encoding.UTF8.GetBytes(
                $"{id}|{account}|{character}|{run.RaidId}|{run.PhaseIndex}|{process}|{connection}|{digest}|2|{nextStage}");
            string operation = Cn110RaidReceiptKey.Key("mrh490", identity);
            var owner = new SpecialDungeonOwner(account, character);
            SpecialDungeonCommitResult? committed;
            try
            {
                committed = runs.Execute(owner, id, operation, identity, Clock.GetUtcNow(), candidate =>
                {
                    if (!candidate.ConfirmResultHeaderR490(account, character, run.PhaseIndex,
                            process, connection, digest, 2, nextStage))
                        throw new InvalidDataException("Modern raid result-header generation changed");
                    return new ModernRaidRunStore.Transition([1], Array.Empty<SpecialDungeonEconomy>());
                });
            }
            catch (InvalidDataException) { committed = null; }
            if (committed is null) return new(run, stage, false);
            run = runs.Find(owner, id, Clock.GetUtcNow())
                ?? throw new InvalidDataException("Committed modern raid result member disappeared");
            stage = nextStage;
        }
        return new(run, stage, true);
    }

    private static string ResultHeaderDigestR490(ushort[] opcodes, byte[][] packets)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (int i = 0; i < packets.Length; i++)
        {
            hash.AppendData(BitConverter.GetBytes(opcodes[i]));
            hash.AppendData(BitConverter.GetBytes(packets[i].Length));
            hash.AppendData(packets[i]);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}

public sealed partial class Cn115LegacyRaidPreparation
{
    private sealed record LegacyResultHeaderR490(RaidRun Run, byte Stage, bool Complete);

    private async Task<LegacyResultHeaderR490> PublishLegacyResultHeaderR490Async(
        RaidRun run, GameConnectionState connection, byte[] report, byte[] state,
        byte[]? fiend, Func<ushort, byte[], Task<bool>> publish)
    {
        long? account = connection.Session.AccountId;
        long? character = connection.Session.SelectedCharacterId;
        if (!account.HasValue || !character.HasValue || !run.ResultStartedAt.HasValue)
            return new(run, 0, false);
        ushort[] opcodes = fiend is null ? [588, 574] : [588, 574, 1511];
        byte[][] packets = fiend is null ? [report, state] : [report, state, fiend];
        byte count = checked((byte)packets.Length);
        string id = run.Id.ToString("N");
        DateTimeOffset started = run.ResultStartedAt.Value;
        string digest = LegacyResultHeaderDigestR490(opcodes, packets);
        byte stage = run.ResultHeaderStageR490(account.Value, character.Value, run.PhaseIndex,
            started, process, connection.ConnectionId, digest, count);
        while (stage < count)
        {
            if (!await publish(opcodes[stage], packets[stage]))
                return new(run, stage, false);
            byte nextStage = checked((byte)(stage + 1));
            byte[] identity = Encoding.UTF8.GetBytes(
                $"{id}|{account}|{character}|{run.RaidType}|{run.PhaseIndex}|{started.ToUnixTimeMilliseconds()}|{process}|{connection.ConnectionId}|{digest}|{count}|{nextStage}");
            string operation = Cn110RaidReceiptKey.Key("lrh490", identity);
            var owner = new SpecialDungeonOwner(account.Value, character.Value);
            SpecialDungeonCommitResult? committed;
            try
            {
                committed = runs.Execute(owner, id, operation, identity, Clock.GetUtcNow(), candidate =>
                {
                    if (!candidate.ConfirmResultHeaderR490(account.Value, character.Value,
                            run.PhaseIndex, started, process, connection.ConnectionId,
                            digest, count, nextStage))
                        throw new InvalidDataException("Legacy raid result-header generation changed");
                    return new LegacyRaidRunStore.Transition([1], Array.Empty<SpecialDungeonEconomy>());
                });
            }
            catch (InvalidDataException) { committed = null; }
            if (committed is null) return new(run, stage, false);
            run = runs.Find(owner, id, Clock.GetUtcNow())
                ?? throw new InvalidDataException("Committed legacy raid result member disappeared");
            stage = nextStage;
        }
        return new(run, stage, true);
    }

    private static string LegacyResultHeaderDigestR490(ushort[] opcodes, byte[][] packets)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (int i = 0; i < packets.Length; i++)
        {
            hash.AppendData(BitConverter.GetBytes(opcodes[i]));
            hash.AppendData(BitConverter.GetBytes(packets[i].Length));
            hash.AppendData(packets[i]);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}

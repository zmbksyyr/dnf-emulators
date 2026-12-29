#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

internal static class Cn110RaidReceiptKey
{
    internal static string Key(string prefix, byte[] identity) =>
        $"{prefix}:{Convert.ToHexString(SHA256.HashData(identity))}";
}

public sealed partial class Cn115RaidPreparation
{
    private readonly Dictionary<(string RunId, long Character, string Kind), long> modernWireSeqR700 = [];

    private async Task<bool> PublishModernWireR700Async(
        ModernRaidRun run, GameConnectionState connection, string kind,
        ushort opcode, byte[] body, Func<Task<bool>> publish)
    {
        long account = connection.Session.AccountId ?? throw new InvalidDataException("Missing raid account");
        long character = connection.Session.SelectedCharacterId ?? throw new InvalidDataException("Missing raid character");
        string stamp = run.WireIdentityStampR700();
        string digest = WirePayloadDigestR700(kind, opcode, body);
        if (run.WireDeliveredR700(account, character, kind, run.PhaseIndex, process,
                connection.ConnectionId, stamp, opcode, digest)) return true;
        if (!await publish()) return false;
        string id = run.Id.ToString("N");
        // Monotonic per-transition sequence prevents A -> B -> A payload cycles under an unchanged
        // WireIdentityStampR700 from colliding with the earlier receipt for A and skipping ConfirmWireIdentityR700.
        var seqKey = (id, character, kind);
        long seq = modernWireSeqR700.TryGetValue(seqKey, out long prevSeq) ? prevSeq + 1 : 1;
        modernWireSeqR700[seqKey] = seq;
        byte[] identity = Encoding.UTF8.GetBytes($"{id}|{run.RaidId}|{account}|{character}|{run.PhaseIndex}|{kind}|{process}|{connection.ConnectionId}|{stamp}|{opcode}|{digest}|{seq}");
        // Keep the durable operation key bounded cleanly under SqliteSpecialDungeonStore's 128-char limit
        // while preserving full collision-free identity bytes in special_dungeon_receipt.
        string operation = Cn110RaidReceiptKey.Key("mwr700", identity);
        try
        {
            return runs.Execute(new SpecialDungeonOwner(account, character), id, operation, identity,
                Clock.GetUtcNow(), candidate =>
                {
                    if (!candidate.ConfirmWireIdentityR700(account, character, kind, run.PhaseIndex,
                            process, connection.ConnectionId, stamp, opcode, digest))
                        throw new InvalidDataException("Modern raid wire identity changed");
                    return new ModernRaidRunStore.Transition([1], Array.Empty<SpecialDungeonEconomy>());
                }) is not null;
        }
        catch (InvalidDataException) { return false; }
    }

    private static string WirePayloadDigestR700(string kind, ushort opcode, byte[] body)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(kind));
        hash.AppendData(BitConverter.GetBytes(opcode));
        hash.AppendData(BitConverter.GetBytes(body.Length));
        hash.AppendData(body);
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}

public sealed partial class Cn115LegacyRaidPreparation
{
    private readonly Dictionary<(string RunId, long Character, string Kind), long> legacyWireSeqR700 = [];

    private async Task<bool> PublishLegacyWireR700Async(
        RaidRun run, GameConnectionState connection, string kind,
        ushort opcode, byte[] body, Func<Task<bool>> publish)
    {
        long account = connection.Session.AccountId ?? throw new InvalidDataException("Missing raid account");
        long character = connection.Session.SelectedCharacterId ?? throw new InvalidDataException("Missing raid character");
        string stamp = run.WireIdentityStampR700();
        string digest = LegacyWirePayloadDigestR700(kind, opcode, body);
        if (run.WireDeliveredR700(account, character, kind, run.PhaseIndex, process,
                connection.ConnectionId, stamp, opcode, digest)) return true;
        if (!await publish()) return false;
        string id = run.Id.ToString("N");
        var seqKey = (id, character, kind);
        long seq = legacyWireSeqR700.TryGetValue(seqKey, out long prevSeq) ? prevSeq + 1 : 1;
        legacyWireSeqR700[seqKey] = seq;
        byte[] identity = Encoding.UTF8.GetBytes($"{id}|{run.RaidType}|{account}|{character}|{run.PhaseIndex}|{kind}|{process}|{connection.ConnectionId}|{stamp}|{opcode}|{digest}|{seq}");
        string operation = Cn110RaidReceiptKey.Key("lwr700", identity);
        try
        {
            return runs.Execute(new SpecialDungeonOwner(account, character), id, operation, identity,
                Clock.GetUtcNow(), candidate =>
                {
                    if (!candidate.ConfirmWireIdentityR700(account, character, kind, run.PhaseIndex,
                            process, connection.ConnectionId, stamp, opcode, digest))
                        throw new InvalidDataException("Legacy raid wire identity changed");
                    return new LegacyRaidRunStore.Transition([1], Array.Empty<SpecialDungeonEconomy>());
                }) is not null;
        }
        catch (InvalidDataException) { return false; }
    }

    private static string LegacyWirePayloadDigestR700(string kind, ushort opcode, byte[] body)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(kind));
        hash.AppendData(BitConverter.GetBytes(opcode));
        hash.AppendData(BitConverter.GetBytes(body.Length));
        hash.AppendData(body);
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}

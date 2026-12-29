#nullable enable
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed record Cn110RaidAuctionWirePublishR530(byte Cursor, bool Complete);

public sealed partial class Cn115RaidPreparation
{
    private async Task<Cn110RaidAuctionWirePublishR530> PublishModernAuctionWireR530Async(
        ModernRaidRun run, GameConnectionState connection, string kind,
        (ushort Opcode, byte[] Body)[] packets, Func<ushort, byte[], Task<bool>> publish)
    {
        long account = connection.Session.AccountId ?? throw new InvalidDataException("Missing auction account");
        long character = connection.Session.SelectedCharacterId ?? throw new InvalidDataException("Missing auction character");
        RaidAuction auction = run.Auction ?? throw new InvalidDataException("Missing modern auction");
        string digest = AuctionWireDigestR530(kind, packets);
        byte count = checked((byte)packets.Length);
        byte cursor = run.AuctionWireCursorR530(account, character, kind, run.PhaseIndex,
            auction.Revision, auction.Index, auction.State, process, connection.ConnectionId, digest, count);
        string id = run.Id.ToString("N");
        while (cursor < count)
        {
            var packet = packets[cursor];
            if (!await publish(packet.Opcode, packet.Body)) return new(cursor, false);
            byte next = checked((byte)(cursor + 1));
            byte[] identity = Encoding.UTF8.GetBytes($"{id}|{account}|{character}|{run.RaidId}|{run.PhaseIndex}|{auction.Revision}|{auction.Index}|{(int)auction.State}|{kind}|{process}|{connection.ConnectionId}|{digest}|{count}|{next}");
            string operation = Cn110RaidReceiptKey.Key("maw530", identity);
            var owner = new SpecialDungeonOwner(account, character);
            SpecialDungeonCommitResult? committed;
            try
            {
                committed = runs.Execute(owner, id, operation, identity, Clock.GetUtcNow(), candidate =>
                {
                    if (!candidate.ConfirmAuctionWireR530(account, character, kind, run.PhaseIndex,
                            auction.Revision, auction.Index, auction.State, process, connection.ConnectionId,
                            digest, count, next)) throw new InvalidDataException("Modern auction wire changed");
                    return new ModernRaidRunStore.Transition([1], Array.Empty<SpecialDungeonEconomy>());
                });
            }
            catch (InvalidDataException) { committed = null; }
            if (committed is null) return new(cursor, false);
            cursor = next;
        }
        return new(cursor, true);
    }

    private static string AuctionWireDigestR530(string kind, (ushort Opcode, byte[] Body)[] packets)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(kind));
        foreach (var packet in packets)
        {
            hash.AppendData(BitConverter.GetBytes(packet.Opcode));
            hash.AppendData(BitConverter.GetBytes(packet.Body.Length));
            hash.AppendData(packet.Body);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}

public sealed partial class Cn115LegacyRaidPreparation
{
    private async Task<Cn110RaidAuctionWirePublishR530> PublishLegacyAuctionWireR530Async(
        RaidRun run, GameConnectionState connection, string kind,
        (ushort Opcode, byte[] Body)[] packets, Func<ushort, byte[], Task<bool>> publish)
    {
        long account = connection.Session.AccountId ?? throw new InvalidDataException("Missing auction account");
        long character = connection.Session.SelectedCharacterId ?? throw new InvalidDataException("Missing auction character");
        RaidAuction auction = run.Auction ?? throw new InvalidDataException("Missing legacy auction");
        string digest = LegacyAuctionWireDigestR530(kind, packets);
        byte count = checked((byte)packets.Length);
        byte cursor = run.AuctionWireCursorR530(account, character, kind, run.PhaseIndex,
            auction.Revision, auction.Index, auction.State, process, connection.ConnectionId, digest, count);
        string id = run.Id.ToString("N");
        while (cursor < count)
        {
            var packet = packets[cursor];
            if (!await publish(packet.Opcode, packet.Body)) return new(cursor, false);
            byte next = checked((byte)(cursor + 1));
            byte[] identity = Encoding.UTF8.GetBytes($"{id}|{account}|{character}|{run.RaidType}|{run.PhaseIndex}|{auction.Revision}|{auction.Index}|{(int)auction.State}|{kind}|{process}|{connection.ConnectionId}|{digest}|{count}|{next}");
            string operation = Cn110RaidReceiptKey.Key("law530", identity);
            var owner = new SpecialDungeonOwner(account, character);
            SpecialDungeonCommitResult? committed;
            try
            {
                committed = runs.Execute(owner, id, operation, identity, Clock.GetUtcNow(), candidate =>
                {
                    if (!candidate.ConfirmAuctionWireR530(account, character, kind, run.PhaseIndex,
                            auction.Revision, auction.Index, auction.State, process, connection.ConnectionId,
                            digest, count, next)) throw new InvalidDataException("Legacy auction wire changed");
                    return new LegacyRaidRunStore.Transition([1], Array.Empty<SpecialDungeonEconomy>());
                });
            }
            catch (InvalidDataException) { committed = null; }
            if (committed is null) return new(cursor, false);
            cursor = next;
        }
        return new(cursor, true);
    }

    private static string LegacyAuctionWireDigestR530(string kind, (ushort Opcode, byte[] Body)[] packets)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(kind));
        foreach (var packet in packets)
        {
            hash.AppendData(BitConverter.GetBytes(packet.Opcode));
            hash.AppendData(BitConverter.GetBytes(packet.Body.Length));
            hash.AppendData(packet.Body);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}

#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Game.SpecialDungeons;

public sealed record Cn110RaidAuctionWireR530(
    long Account, int Phase, long Revision, int Index, RaidAuction.Stage AuctionStage,
    string Process, long Connection, string Digest, byte PacketCount, byte Cursor);

public sealed partial class ModernRaidRun
{
    internal static void ValidateAuctionWireR530(Checkpoint saved)
    {
        foreach (Member member in saved.Members)
        foreach ((string kind, Cn110RaidAuctionWireR530 marker) in member.AuctionWireR530)
        {
            if (string.IsNullOrWhiteSpace(kind) || kind.Length > 32 || marker.Account != member.Account ||
                saved.Auction is null || marker.Phase < 0 || marker.Phase > saved.PhaseIndex ||
                marker.Revision < 0 || marker.Index < 0 || marker.Process.Length != 32 ||
                marker.Process.Any(ch => !Uri.IsHexDigit(ch)) || marker.Connection <= 0 ||
                marker.Digest.Length != 64 || marker.Digest.Any(ch => !Uri.IsHexDigit(ch)) ||
                marker.PacketCount is < 1 or > 8 || marker.Cursor < 1 || marker.Cursor > marker.PacketCount)
                throw new InvalidDataException("Invalid modern raid auction-wire checkpoint");
        }
    }

    internal byte AuctionWireCursorR530(long account, long character, string kind, int phase,
        long revision, int index, RaidAuction.Stage stage, string process, long connection,
        string digest, byte packetCount) =>
        members.TryGetValue(character, out Member? member) && member.Account == account &&
        member.AuctionWireR530.TryGetValue(kind, out Cn110RaidAuctionWireR530? marker) &&
        marker == new Cn110RaidAuctionWireR530(account, phase, revision, index, stage,
            process, connection, digest, packetCount, marker.Cursor) ? marker.Cursor : (byte)0;

    internal bool ConfirmAuctionWireR530(long account, long character, string kind, int phase,
        long revision, int index, RaidAuction.Stage stage, string process, long connection,
        string digest, byte packetCount, byte cursor)
    {
        if (string.IsNullOrWhiteSpace(kind) || kind.Length > 32 || PhaseIndex != phase ||
            Auction is not { } auction || auction.Revision != revision || auction.Index != index || auction.State != stage ||
            process.Length != 32 || process.Any(ch => !Uri.IsHexDigit(ch)) || connection <= 0 ||
            digest.Length != 64 || digest.Any(ch => !Uri.IsHexDigit(ch)) || packetCount is < 1 or > 8 ||
            cursor < 1 || cursor > packetCount || !Owns(account, character, connection) ||
            !members.TryGetValue(character, out Member? member)) return false;
        byte current = AuctionWireCursorR530(account, character, kind, phase, revision, index,
            stage, process, connection, digest, packetCount);
        if (current > cursor) return false;
        var markers = new Dictionary<string, Cn110RaidAuctionWireR530>(member.AuctionWireR530)
        {
            [kind] = new(account, phase, revision, index, stage, process, connection, digest, packetCount, cursor)
        };
        members[character] = member with { AuctionWireR530 = markers };
        return true;
    }
}

public sealed partial class RaidRun
{
    private readonly Dictionary<long, Dictionary<string, Cn110RaidAuctionWireR530>> auctionWireR530 = [];

    internal static void ValidateAuctionWireR530(Checkpoint saved)
    {
        foreach ((long character, Dictionary<string, Cn110RaidAuctionWireR530> markers) in saved.AuctionWireR530)
        {
            MemberCheckpoint? member = saved.Members.SingleOrDefault(candidate => candidate.Character == character);
            if (member is null) throw new InvalidDataException("Invalid legacy raid auction-wire member");
            foreach ((string kind, Cn110RaidAuctionWireR530 marker) in markers)
                if (string.IsNullOrWhiteSpace(kind) || kind.Length > 32 || marker.Account != member.Account ||
                    saved.Auction is null || marker.Phase < 0 || marker.Phase > saved.PhaseIndex ||
                    marker.Revision < 0 || marker.Index < 0 || marker.Process.Length != 32 ||
                    marker.Process.Any(ch => !Uri.IsHexDigit(ch)) || marker.Connection <= 0 ||
                    marker.Digest.Length != 64 || marker.Digest.Any(ch => !Uri.IsHexDigit(ch)) ||
                    marker.PacketCount is < 1 or > 8 || marker.Cursor < 1 || marker.Cursor > marker.PacketCount)
                    throw new InvalidDataException("Invalid legacy raid auction-wire checkpoint");
        }
    }

    internal void RestoreAuctionWireR530(IReadOnlyDictionary<long, Dictionary<string, Cn110RaidAuctionWireR530>> saved)
    {
        auctionWireR530.Clear();
        foreach ((long character, Dictionary<string, Cn110RaidAuctionWireR530> markers) in saved)
            auctionWireR530.Add(character, new(markers));
    }

    internal byte AuctionWireCursorR530(long account, long character, string kind, int phase,
        long revision, int index, RaidAuction.Stage stage, string process, long connection,
        string digest, byte packetCount) =>
        auctionWireR530.TryGetValue(character, out Dictionary<string, Cn110RaidAuctionWireR530>? markers) &&
        markers.TryGetValue(kind, out Cn110RaidAuctionWireR530? marker) && marker.Account == account &&
        marker.Phase == phase && marker.Revision == revision && marker.Index == index && marker.AuctionStage == stage &&
        marker.Process == process && marker.Connection == connection && marker.Digest == digest &&
        marker.PacketCount == packetCount ? marker.Cursor : (byte)0;

    internal bool ConfirmAuctionWireR530(long account, long character, string kind, int phase,
        long revision, int index, RaidAuction.Stage stage, string process, long connection,
        string digest, byte packetCount, byte cursor)
    {
        Member? member = Find(character);
        if (string.IsNullOrWhiteSpace(kind) || kind.Length > 32 || PhaseIndex != phase ||
            Auction is not { } auction || auction.Revision != revision || auction.Index != index || auction.State != stage ||
            member is null || member.Account != account || member.Connection != connection || member.Expired ||
            member.DisconnectedAt.HasValue || process.Length != 32 || process.Any(ch => !Uri.IsHexDigit(ch)) ||
            connection <= 0 || digest.Length != 64 || digest.Any(ch => !Uri.IsHexDigit(ch)) ||
            packetCount is < 1 or > 8 || cursor < 1 || cursor > packetCount) return false;
        byte current = AuctionWireCursorR530(account, character, kind, phase, revision, index, stage,
            process, connection, digest, packetCount);
        if (current > cursor) return false;
        if (!auctionWireR530.TryGetValue(character, out Dictionary<string, Cn110RaidAuctionWireR530>? markers))
            auctionWireR530.Add(character, markers = []);
        markers[kind] = new(account, phase, revision, index, stage, process, connection, digest, packetCount, cursor);
        return true;
    }
}

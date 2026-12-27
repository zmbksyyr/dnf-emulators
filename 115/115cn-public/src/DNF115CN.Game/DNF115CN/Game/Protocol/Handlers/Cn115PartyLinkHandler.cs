using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Protocol.Game;
using Member = DNF115CN.Game.Protocol.Cn115PartyDirectory.Member;
using Snapshot = DNF115CN.Game.Protocol.Cn115PartyDirectory.Snapshot;

namespace DNF115CN.Game.Protocol.Handlers;

// Only take over C2116 when N11 advertised the relay for this exact human party.
// All direct, companion and raid traffic stays on the original diagnostic path.
public sealed class Cn115PartyLinkHandler(Cn115PartyDirectory parties, IGameMessageHandler fallback,
    Func<Snapshot, bool> usesRelay) : IGameMessageHandler
{
    public byte Category => 1;
    public ushort OpCode => 2116;

    private const byte RelayPath = 2;
    private readonly Lock gate = new();
    private readonly Dictionary<ushort, Reports> byParty = new();

    // Capture() sorts by seat and retains the Member instances. Leaving and
    // joining the same seat, even on the same connection, creates a new Member.
    private sealed class Reports(Snapshot party)
    {
        private readonly WeakReference<Member>[] owners =
            party.Members.Select(m => new WeakReference<Member>(m)).ToArray();
        private readonly byte[] peers = new byte[4];
        private bool sent;

        public bool Matches(Snapshot current)
        {
            if (owners.Length != current.Members.Length) return false;
            for (int i = 0; i < owners.Length; i++)
                if (!owners[i].TryGetTarget(out var owner) || !ReferenceEquals(owner, current.Members[i])) return false;
            return true;
        }

        public bool Confirm(Member[] members, byte from, byte to)
        {
            if (sent) return false;
            peers[from] |= (byte)(1 << to);
            foreach (Member sender in members)
                foreach (Member target in members)
                    if (sender.Seat != target.Seat && (peers[sender.Seat] & (1 << target.Seat)) == 0) return false;
            sent = true;
            return true;
        }
    }

    public void Forget(ushort partyId)
    {
        lock (gate) byParty.Remove(partyId);
    }

    private static bool IsOnline(Snapshot party, Member m) => m.Current &&
        m.Connection!.Cn115ServerNo == party.Server && m.Connection.Cn115ChannelNo == party.Channel;

    // A running ordinary dungeon retains offline seats for reentry. In town
    // a null peer may be a companion and must stay in the original roster.
    internal static Snapshot Online(Snapshot party) => party.RunId == null || party.Options.Mode != 0 ? party :
        party with { Members = party.Members.Where(m => IsOnline(party, m)).ToArray() };

    private Snapshot? Active(Snapshot? roster)
    {
        if (roster == null || roster.Closing || roster.Options.Mode != 0) return null;
        var party = Online(roster);
        return party.Members.Length is >= 2 and <= 4 &&
            party.Members.All(m => m.Seat < 4 && IsOnline(party, m) && m.Connection!.Cn115KeyMaterial is { Length: 334 }) &&
            usesRelay(party) ? party : null;
    }

    public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        var roster = parties.Find(c);
        var party = Active(roster);
        if (party == null)
        {
            if (roster != null) Forget(roster.Id);
            await fallback.HandleAsync(c, frame, ct);
            return;
        }
        Member? sender = party.Members.SingleOrDefault(m => m.Connection == c);
        if (sender == null || frame.Length != 29 || frame.Span[0] != Category ||
            BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[1..]) != OpCode)
        {
            await fallback.HandleAsync(c, frame, ct);
            return;
        }

        byte[] report = Cn115PacketCipher.Transform(c.Cn115KeyMaterial!, OpCode, frame.Span[13..], encrypt: false);
        byte target = report[5];
        // The first path may reach the local client itself. Mask 4 is still probing.
        if (report[7] is not (RelayPath or 3) || target == sender.Seat || !party.Members.Any(m => m.Seat == target))
        {
            await fallback.HandleAsync(c, frame, ct);
            return;
        }

        ct.ThrowIfCancellationRequested();
        Reports? round;
        lock (gate)
        {
            if (!byParty.TryGetValue(party.Id, out round) || !round.Matches(party))
                byParty[party.Id] = round = new Reports(party);
            if (!round.Confirm(party.Members, sender.Seat, target)) return;
        }

        bool delivered = false;
        try
        {
            foreach (Member recipient in party.Members)
            {
                // Recheck after every await. Never notify a replacement connection
                // or release another member using a now-departed peer's reports.
                var current = Active(parties.Find(c));
                if (current == null || current.Id != party.Id || !round.Matches(current)) return;
                lock (gate)
                    if (byParty.GetValueOrDefault(party.Id) != round) return;

                // Human N2373 uses 24 bytes, not the 16-byte padded companion sender.
                byte[] body = new byte[24];
                foreach (Member peer in current.Members)
                {
                    if (peer.Seat == recipient.Seat) continue;
                    body[1 + 2 * peer.Seat] = RelayPath;
                    body[2 + 2 * peer.Seat] = 1;
                }
                GameConnectionState connection = recipient.Connection!;
                var packet = GamePacketCn115.Seal(0, 2373, Cn115PacketCipher.Transform(
                    connection.Cn115KeyMaterial!, 2373, body, encrypt: true));
                await connection.Sink.SendAsync(packet, "CN115 party link N2373", ct);
            }
            delivered = true;
        }
        finally
        {
            if (!delivered)
            {
                lock (gate)
                    if (byParty.GetValueOrDefault(party.Id) == round) byParty.Remove(party.Id);
            }
        }
    }
}

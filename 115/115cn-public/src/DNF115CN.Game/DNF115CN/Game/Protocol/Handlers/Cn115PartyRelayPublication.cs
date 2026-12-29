#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Protocol.Game;
using Member = DNF115CN.Game.Protocol.Cn115PartyDirectory.Member;
using Snapshot = DNF115CN.Game.Protocol.Cn115PartyDirectory.Snapshot;

namespace DNF115CN.Game.Protocol
{
    public sealed partial class Cn115PartyDirectory
    {
        // Recruitment lists intentionally exclude runs. Always re-read the owner
        // of this id rather than looking up a possibly departed leader.
        internal Snapshot? RelayRoster(ushort id)
        {
            using (gate.EnterScope())
                return parties.TryGetValue(id, out var p) && !p.Closing && p.Options.Mode == 0
                    ? p.Capture() : null;
        }
    }
}

namespace DNF115CN.Game.Protocol.Handlers
{
    public sealed partial class Cn115PartyCreateHandler
    {
        private readonly Lock relayGate = new();
        private Cn115PartyLinkHandler? links;
        private IPAddress? advertised;
        public Cn115PeerRelay? PeerRelay { get; private set; }

        public IGameMessageHandler ConfigurePeerRelay(IPAddress bind, IPAddress address, IGameMessageHandler native)
        {
            if (!options.PeerRelayEnabled) return native;
            if (PeerRelay != null) throw new InvalidOperationException("Party relay already configured");
            if (address.AddressFamily != AddressFamily.InterNetwork || address.GetAddressBytes()[0] is 0 or >= 224)
                throw new ArgumentException("Expected a unicast IPv4 advertiseAddress", nameof(address));
            advertised = address;
            PeerRelay = new Cn115PeerRelay(bind, options.PeerRelayFirstPort, options.PeerRelayPortCount);
            return links = new Cn115PartyLinkHandler(parties, native, PeerRelay.Matches);
        }

        // N9 always describes the native roster, including reserved seats. Only
        // live seats exchange datagrams. Never reinterpret a town companion as a peer.
        private static Snapshot Online(Snapshot party) => Cn115PartyLinkHandler.Online(party);

        private static bool SameSeats(Snapshot a, Snapshot b) =>
            a.Server == b.Server && a.Channel == b.Channel && a.RunId == b.RunId && a.Leader == b.Leader &&
            a.SettingsRevision == b.SettingsRevision && a.Members.SequenceEqual(b.Members, ReferenceEqualityComparer.Instance);

        private sealed record RelayUpdate(Snapshot Online, byte[]? Rates, bool Failed);

        private bool CurrentRelayRoster(Snapshot party, RelayUpdate update) =>
            parties.RelayRoster(party.Id) is { } live && SameSeats(live, party) &&
            SameSeats(Online(live), update.Online) &&
            (update.Failed || update.Online.Members.Length < 2 || PeerRelay!.Matches(update.Online));

        private RelayUpdate? PrepareRelay(Snapshot party)
        {
            if (PeerRelay == null || party.Options.Mode != 0 ||
                (party.RunId == null && party.Members.Any(m => m.Connection == null))) return null;
            lock (relayGate)
            {
                var online = Online(party);
                if (parties.RelayRoster(party.Id) is not { } live || !SameSeats(live, party))
                    return new RelayUpdate(online, null, true);
                var players = online.Members;
                if (!PeerRelay.Matches(online)) links!.Forget(party.Id);
                if (players.Length < 2)
                {
                    bool hadPeers = PeerRelay.ActivePartyIds().Contains(party.Id);
                    PeerRelay.Remove(party.Id);
                    return new RelayUpdate(online, hadPeers && players.Length == 1 ? MemberRates(players) : null, false);
                }
                if (!PeerRelay.TryBind(online))
                {
                    log.Write(ProtocolLogLevel.Warn, "PARTY-UDP", $"Relay unavailable for {players.Length} members; no direct fallback");
                    return new RelayUpdate(online, null, true);
                }
                return new RelayUpdate(online, MemberRates(players), false);
            }
        }

        private (byte[] Body, string Summary)? RelayEndpoints(RelayUpdate update, Member recipient)
        {
            Snapshot roster = update.Online;
            if (update.Failed || roster.Members.Length < 2 || !PeerRelay!.Matches(roster)) return null;
            var endpoints = new PartyCn115.UdpEndpoint[roster.Members.Length - 1];
            int i = 0;
            foreach (Member peer in roster.Members)
            {
                if (peer == recipient) continue;
                if (PeerRelay.Port(roster.Id, recipient.Character, peer.Character) is not ushort port) return null;
                endpoints[i++] = new PartyCn115.UdpEndpoint(checked((ushort)peer.Character),
                    advertised!, advertised!, port, NatType: 5, Mtu: 1472);
            }
            return (PartyCn115.EncodeUserUdpEndpoints(endpoints), $"relay x{i}");
        }

        private static byte[] MemberRates(Member[] players)
        {
            byte[] body = new byte[1 + 6 * players.Length];
            body[0] = (byte)players.Length;
            for (int i = 0; i < players.Length; i++)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1 + 6 * i), checked((ushort)players[i].Character));
                BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(3 + 6 * i), 100);
            }
            return body;
        }

        private async Task ReconcilePeerRelayAsync(CancellationToken ct)
        {
            if (PeerRelay == null) return;
            foreach (ushort id in PeerRelay.ActivePartyIds())
            {
                Snapshot? roster;
                lock (relayGate)
                {
                    roster = parties.RelayRoster(id);
                    if (roster != null && PeerRelay.Matches(Online(roster))) continue;
                    links!.Forget(id);
                    if (roster?.RunId == null || Online(roster).Members.Length < 2)
                    {
                        PeerRelay.Remove(id);
                        continue;
                    }
                }
                // Town changes are published by ReconcileOrdinaryRosterAsync.
                // A disconnect in a dungeon keeps the seat but changes peer paths.
                await PublishCurrentOrdinaryAsync(roster, ct);
            }
        }
    }
}

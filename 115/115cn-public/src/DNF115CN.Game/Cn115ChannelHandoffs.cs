#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Accounts;
using DNF115CN.Game.Channels;
using DNF115CN.Game.Sessions;
using DNF115CN.Game.Protocol.Handlers;
using DNF115CN.Persistence.Model;

namespace DNF115CN.Game.Protocol;

// Shared by the game listeners of one server instance. A grant represents an
// authenticated departure, and is never persisted as a new launcher ticket.
public sealed class Cn115ChannelHandoffs(AccountService accounts, TimeProvider? clock = null)
{
    internal sealed record Proof(LoginSessionRecord Session, byte[] MaterialDigest);
    private sealed record Grant(Proof Proof, IPAddress Peer, byte Server, byte Channel, int Port,
        CancellationToken SourceClosed, LogicalSession Source, long Authentication, DateTimeOffset Until);
    private readonly Dictionary<string, Grant> pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly object gate = new();

    public Cn115ChannelHandoffs(AccountService accounts, ChannelScriptCatalog? catalog, TimeProvider? clock = null)
        : this(accounts, clock)
    {
        if (catalog != null)
        {
            SameServerScope = (left, right) => catalog.SameServer(left, right);
        }
    }

    public Func<byte, byte, bool> SameServerScope { get; init; } = (left, right) => left == right;

    internal static Proof Capture(LoginSessionRecord ticket, string material) =>
        new(ticket, SHA256.HashData(Encoding.UTF8.GetBytes(material)));

    internal bool Leave(GameConnectionState source, bool switching)
    {
        var identity = source.Session.ReadIdentity();
        var proof = source.ChannelProof;
        if (proof == null || source.PeerAddress == null || proof.Session.AccountId != identity.Account ||
            proof.Session.Token != source.Session.Token)
            return false;
        lock (gate)
        {
            var now = (clock ?? TimeProvider.System).GetUtcNow();
            foreach (var key in pending.Where(p => p.Value.Until <= now).Select(p => p.Key).ToArray())
                pending.Remove(key);
            if (!switching)
            {
                if (pending.TryGetValue(proof.Session.Token, out var previous) && previous.SourceClosed == source.Disconnected)
                    pending.Remove(proof.Session.Token);
                source.ChannelProof = null;
                return false;
            }
            pending[proof.Session.Token] = new(proof, source.PeerAddress, source.Cn115ServerNo,
                source.Cn115ChannelNo, source.LocalPort, source.Disconnected, source.Session, identity.Authentication, now.AddSeconds(30));
            return true;
        }
    }

    internal async ValueTask<LoginSessionRecord?> TakeAsync(
        GameConnectionState target, string material, CancellationToken cancellationToken)
    {
        // The target socket can finish its handshake a few milliseconds before
        // the source socket's FIN is observed. Leave() has already validated an
        // authenticated channel-exit request, but Take must still wait for the
        // old transport to close instead of weakening the one-time-ticket gate.
        // Real TCP FIN arrival uses wall-clock time; when a deterministic fake TimeProvider
        // is injected in tests, do not spin indefinitely waiting for a frozen clock to advance.
        if (clock != null && !ReferenceEquals(clock, TimeProvider.System))
        {
            return Take(target, material, out _);
        }
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        while (true)
        {
            var result = Take(target, material, out var awaitingSourceClose);
            if (result != null || !awaitingSourceClose)
                return result;
            var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(started);
            if (elapsed >= TimeSpan.FromMilliseconds(500))
                return null;
            var remaining = TimeSpan.FromMilliseconds(500) - elapsed;
            var delay = remaining > TimeSpan.FromMilliseconds(15) ? TimeSpan.FromMilliseconds(15) : remaining;
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
        }
    }

    internal string DescribeRejected(GameConnectionState target, string material)
    {
        var token = RemoteTicketEnvelope.Candidate(material);
        if (token == null) return "material is not a ticket candidate";
        lock (gate)
        {
            if (!pending.TryGetValue(token,out var grant)) return "no authenticated channel-exit grant";
            var now = (clock ?? TimeProvider.System).GetUtcNow();
            if (grant.Until <= now) return "channel-exit grant expired";
            if (grant.Source.ReadIdentity().Authentication != grant.Authentication)
                return "source authentication generation changed";
            if (target.PeerAddress == null || !grant.Peer.Equals(target.PeerAddress))
                return "target peer does not own the channel-exit grant";
            if (!SameServerScope(grant.Server, target.Cn115ServerNo))
                return "target server does not own the channel-exit grant";
            if ((grant.Server == target.Cn115ServerNo && grant.Channel == target.Cn115ChannelNo) ||
                grant.Port == target.LocalPort)
                return "target replays the source endpoint";
            if (!grant.SourceClosed.IsCancellationRequested)
                return "source game connection did not close within the handoff window";
            if (!CryptographicOperations.FixedTimeEquals(grant.Proof.MaterialDigest,
                    SHA256.HashData(Encoding.UTF8.GetBytes(material))) &&
                !RemoteTicketEnvelope.SignedFor(material,grant.Proof.Session,now))
                return "target material does not match the authenticated departure";
            if (!accounts.ChannelLoginStillCurrent(grant.Proof.Session))
                return "login session is no longer current";
            return "handoff state changed before acceptance";
        }
    }

    private LoginSessionRecord? Take(GameConnectionState target, string material, out bool awaitingSourceClose)
    {
        awaitingSourceClose = false;
        if (target.PeerAddress == null || target.Session.AccountId != null)
            return null;
        var token = RemoteTicketEnvelope.Candidate(material);
        if (token == null)
            return null;
        lock (gate)
        {
            if (!pending.TryGetValue(token, out var grant))
                return null;
            var now = (clock ?? TimeProvider.System).GetUtcNow();
            if (grant.Until <= now || grant.Source.ReadIdentity().Authentication != grant.Authentication)
            {
                pending.Remove(token);
                return null;
            }
            // The published channel directory contains more than one logical
            // server group (currently 13 and 10).  A native channel change may
            // therefore cross server ids even though it is still the same
            // authenticated process and the same loopback endpoint.  Reject an
            // exact endpoint replay, not a legitimate cross-group destination.
            // The one-use ticket remains protected by the captured proof,
            // source authentication generation, source-close gate and material
            // signature/digest checks below.
            if (!grant.Peer.Equals(target.PeerAddress) ||
                !SameServerScope(grant.Server, target.Cn115ServerNo) ||
                (grant.Server == target.Cn115ServerNo && grant.Channel == target.Cn115ChannelNo) ||
                grant.Port == target.LocalPort)
                return null;
            if (!grant.SourceClosed.IsCancellationRequested)
            {
                awaitingSourceClose = true;
                return null;
            }
            var session = grant.Proof.Session;
            // The native client may retain its originally authenticated blob or
            // sign a fresh envelope. A different envelope must verify in full.
            if (!CryptographicOperations.FixedTimeEquals(grant.Proof.MaterialDigest, SHA256.HashData(Encoding.UTF8.GetBytes(material))) &&
                !RemoteTicketEnvelope.SignedFor(material, session, now))
                return null;
            pending.Remove(token);
            return accounts.ChannelLoginStillCurrent(session) ? session : null;
        }
    }
}

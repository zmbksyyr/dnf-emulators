using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>Authority comes from configured realm repositories, not C733 display text.</summary>
public interface IGuildCreateCharacters
{
    bool Supports(byte realm);
    IReadOnlyList<CharacterRecord> FindExact(byte realm, string normalizedName);
    CharacterRecord? Find(byte realm, long account, long character);
}

/// <summary>Session-local certification. It neither encodes N672 nor creates/charges a guild.</summary>
public sealed class Cn115GuildCreatePending(IGuildCreateCharacters characters, TimeProvider clock, TimeSpan lifetime)
{
    public enum Status { Ok, Invalid, StaleSession, MissingSnapshot, Unavailable, Conflict, NotPending, NotAccepted, Expired, Invalidated, Consumed }
    public enum State { Pending, Accepted, Rejected, Reserved, Consumed, Cancelled }
    public readonly record struct Actor(long Account, long Character, byte Realm, long Connection, long SelectionGeneration, long AuthorizationGeneration);
    public sealed record Certification(Guid RequestId, Actor Creator, Actor Target, string GuildName, string Promotion, long Version, DateTimeOffset CreatedAt, DateTimeOffset Deadline, State State);
    public readonly record struct Outcome(Status Status, Certification? Certification, bool Created = false)
    { public bool Ok => Status == Status.Ok; }
    public sealed record Reservation(Guid RequestId, Guid LeaseId, Certification Certification);

    private sealed class Endpoint(GameConnectionState connection, Actor actor, string token, byte[] keys, Cn115TitleSync.SelectionToken selection)
    {
        public readonly GameConnectionState Connection = connection;
        public readonly Actor Actor = actor;
        public readonly string Token = token;
        public readonly byte[] Keys = keys;
        public readonly Cn115TitleSync.SelectionToken Selection = selection;
        public bool Current() => !Cn115GuildConnectionLifetime.IsInvalid(Connection) && !Connection.Disconnected.IsCancellationRequested
            && Connection.Session.State == SessionState.CharacterSelected
            && Connection.Session.AccountId == Actor.Account && Connection.Session.SelectedCharacterId == Actor.Character
            && ReferenceEquals(Connection.Session.Token, Token) && ReferenceEquals(Connection.Cn115KeyMaterial, Keys)
            && Connection.Cn115ServerNo == Actor.Realm
            && Cn115TitleSync.IsCurrentSelection(Connection, Actor.Account, Actor.Character, Selection);
    }
    private sealed class Draft(Endpoint endpoint)
    {
        public readonly Endpoint Endpoint = endpoint;
        public string? Name;
        public string? Promotion;
        public long Version;
        public Entry? Entry;
    }
    private sealed class Entry(Draft draft, Endpoint target, Certification value)
    {
        public readonly Draft Draft = draft;
        public readonly Endpoint Target = target;
        public Certification Value = value;
        public Guid? Lease;
    }
    private readonly object gate = new();
    private long nextAuthorizationGeneration;
    private readonly Dictionary<GameConnectionState, Endpoint> online = new();
    private readonly Dictionary<GameConnectionState, Draft> drafts = new();
    // Deliberately retain the answered target slot for this selection. C734 has no
    // request id, so reusing it would let an old accept certify a later invitation.
    private readonly Dictionary<Actor, Entry> targetSlots = new();
    private readonly TimeSpan lifetime = lifetime > TimeSpan.Zero && lifetime <= TimeSpan.FromMinutes(10)
        ? lifetime : throw new ArgumentOutOfRangeException(nameof(lifetime));

    private Endpoint? Capture(GameConnectionState connection)
    {
        if (Cn115GuildConnectionLifetime.IsInvalid(connection) || connection.Disconnected.IsCancellationRequested || connection.Session.State != SessionState.CharacterSelected
            || connection.Session.AccountId is not long account || connection.Session.SelectedCharacterId is not long character
            || connection.Cn115KeyMaterial is not { Length: 334 } keys || string.IsNullOrEmpty(connection.Session.Token)
            || !characters.Supports(connection.Cn115ServerNo)) return null;
        var selection = Cn115TitleSync.CaptureSelection(connection);
        var actor = new Actor(account, character, connection.Cn115ServerNo, connection.ConnectionId, selection.Epoch,
            Interlocked.Increment(ref nextAuthorizationGeneration));
        var endpoint = new Endpoint(connection, actor, connection.Session.Token, keys, selection);
        return endpoint.Current() && characters.Find(actor.Realm, account, character) is not null ? endpoint : null;
    }
    private Endpoint? ObserveCore(GameConnectionState connection)
    {
        PruneCore();
        if (online.TryGetValue(connection, out var existing) && existing.Current()) return existing;
        var endpoint = Capture(connection);
        if (endpoint is null) return null;
        online[connection] = endpoint;
        return endpoint;
    }
    public bool Observe(GameConnectionState connection) { lock (gate) return ObserveCore(connection) is not null; }
    private void PruneCore()
    {
        foreach (var pair in online.ToArray())
            if (!pair.Value.Current()) online.Remove(pair.Key);
        foreach (var pair in drafts.ToArray())
            if (!pair.Value.Endpoint.Current())
            { Cancel(pair.Value.Entry); drafts.Remove(pair.Key); }
        foreach (var pair in targetSlots.ToArray())
        {
            var entry = pair.Value;
            if (!entry.Target.Current()) { Cancel(entry); targetSlots.Remove(pair.Key); }
            else if (!entry.Draft.Endpoint.Current() || entry.Value.Deadline <= clock.GetUtcNow()) Cancel(entry);
        }
    }
    private static void Cancel(Entry? entry)
    {
        if (entry is not null && entry.Value.State is State.Pending or State.Accepted or State.Reserved)
        { entry.Value = entry.Value with { State = State.Cancelled }; entry.Lease = null; }
    }
    public void Disconnect(GameConnectionState connection)
    {
        lock (gate)
        {
            if (drafts.Remove(connection, out var draft)) Cancel(draft.Entry);
            foreach (var entry in targetSlots.Values.Where(e => ReferenceEquals(e.Target.Connection, connection))) Cancel(entry);
            online.Remove(connection);
        }
    }
    private Outcome Update(GameConnectionState connection, string value, bool name)
    {
        lock (gate)
        {
            var endpoint = ObserveCore(connection);
            if (endpoint is null) return new(Status.StaleSession, null);
            // Limits are explicit server policy. The native C731 byte bound must
            // still be applied by its parser; no original-server policy is implied.
            if (!drafts.TryGetValue(connection, out var draft)) drafts[connection] = draft = new(endpoint);
            if (string.IsNullOrWhiteSpace(value) || value.Length > (name ? 40 : 4096)
                || value.Any(c => char.IsControl(c) && (name || c is not ('\r' or '\n'))))
            {
                Invalidate(draft, name);
                return new(Status.Invalid, draft.Entry?.Value);
            }
            string? previous = name ? draft.Name : draft.Promotion;
            if (previous == value) return new(Status.Ok, draft.Entry?.Value);
            Cancel(draft.Entry);
            if (name) draft.Name = value; else draft.Promotion = value;
            draft.Version = checked(draft.Version + 1);
            return new(Status.Ok, draft.Entry?.Value);
        }
    }
    // Called only AFTER the corresponding native precheck succeeds.
    public Outcome SetGuildName(GameConnectionState connection, string name) => Update(connection, name, true);
    public Outcome SetPromotion(GameConnectionState connection, string promotion) => Update(connection, promotion, false);

    private static void Invalidate(Draft draft, bool name)
    {
        Cancel(draft.Entry);
        if (name) draft.Name = null; else draft.Promotion = null;
        draft.Version = checked(draft.Version + 1);
    }
    private void RejectPrecheck(GameConnectionState connection, bool name)
    {
        lock (gate)
        {
            PruneCore();
            if (drafts.TryGetValue(connection, out var draft)) Invalidate(draft, name);
        }
    }
    // A rejected or malformed NEW input must not leave an older successful
    // snapshot available for C68. Invoke on all failed C156/C731 prechecks.
    public void RejectGuildNamePrecheck(GameConnectionState connection) => RejectPrecheck(connection, true);
    public void RejectPromotionPrecheck(GameConnectionState connection) => RejectPrecheck(connection, false);

    public Outcome Request(GameConnectionState connection, byte targetRealm, string targetName)
    {
        lock (gate)
        {
            var creator = ObserveCore(connection);
            if (creator is null) return new(Status.StaleSession, null);
            if (!drafts.TryGetValue(connection, out var draft) || draft.Name is null || draft.Promotion is null) return new(Status.MissingSnapshot, null);
            if (!characters.Supports(targetRealm) || string.IsNullOrWhiteSpace(targetName)
                || targetName.Length > 12 || targetName.Any(char.IsControl)) return new(Status.Invalid, null);
            // Identity normalization is exact Form-C only: no fuzzy/case folding.
            var found = characters.FindExact(targetRealm, targetName.Normalize(System.Text.NormalizationForm.FormC));
            if (found.Count != 1) return new(Status.Unavailable, null);
            var record = found[0];
            var targets = online.Values.Where(e => e.Actor.Realm == targetRealm && e.Actor.Account == record.AccountId
                && e.Actor.Character == record.Id && e.Current()).ToArray();
            if (targets.Length != 1 || (targets[0].Actor.Realm == creator.Actor.Realm
                && targets[0].Actor.Account == creator.Actor.Account)) return new(Status.Unavailable, null);
            var target = targets[0];
            if (draft.Entry is { } prior && prior.Value.Version == draft.Version && prior.Target.Actor == target.Actor
                && prior.Value.State is State.Pending or State.Accepted) return new(Status.Ok, prior.Value);
            if (targetSlots.ContainsKey(target.Actor) || draft.Entry is { Value.State: State.Pending or State.Accepted or State.Reserved })
                return new(Status.Conflict, null);
            var now = clock.GetUtcNow();
            var value = new Certification(Guid.NewGuid(), creator.Actor, target.Actor, draft.Name, draft.Promotion, draft.Version, now, now + lifetime, State.Pending);
            var entry = new Entry(draft, target, value);
            draft.Entry = entry; targetSlots.Add(target.Actor, entry);
            return new(Status.Ok, value, Created: true);
        }
    }
    public Outcome Answer(GameConnectionState connection, byte accepted)
    {
        lock (gate)
        {
            var target = ObserveCore(connection);
            if (target is null) return new(Status.StaleSession, null);
            if (accepted > 1) return new(Status.Invalid, null);
            if (!targetSlots.TryGetValue(target.Actor, out var entry)) return new(Status.NotPending, null);
            if (entry.Value.State != State.Pending) return new(Status.NotPending, entry.Value);
            entry.Value = entry.Value with { State = accepted == 1 ? State.Accepted : State.Rejected };
            // 创建者侧的 draft 持有 Entry 的副本；Answer 只改 targetSlots 会让 Reserve 一直看到 Pending。
            foreach (var draft in drafts.Values)
            {
                if (draft.Entry is { } held && held.Value.RequestId == entry.Value.RequestId)
                {
                    draft.Entry = entry;
                }
            }
            targetSlots[target.Actor] = entry;
            return new(Status.Ok, entry.Value);
        }
    }
    /// <summary>诊断：返回创建者 draft 与 targetSlots 的关联状态，用于定位 NotAccepted。</summary>
    public string Describe(GameConnectionState connection)
    {
        lock (gate)
        {
            if (!drafts.TryGetValue(connection, out var draft)) return "no-draft";
            var held = draft.Entry;
            string slot = "none";
            if (held is { } h && targetSlots.TryGetValue(h.Value.Target, out var e))
                slot = $"slotState={e.Value.State} slotReq={e.Value.RequestId.ToString()[..8]}";
            return held is null
                ? "draft.Entry=null"
                : $"draftState={held.Value.State} draftReq={held.Value.RequestId.ToString()[..8]} {slot}";
        }
    }

    /// <summary>诊断：C11 时目标 actor 与已有键的对比。</summary>
    public string DescribeAnswer(GameConnectionState connection)
    {
        lock (gate)
        {
            var target = ObserveCore(connection);
            if (target is null) return "no-target";
            var keys = string.Join("|", targetSlots.Keys.Select(k => k.ToString()));
            return $"actor=({target.Actor.Account},{target.Actor.Character},{target.Actor.Realm}) keys=[{keys}]";
        }
    }

    public Outcome Reserve(GameConnectionState connection, out Reservation? reservation)
    {
        lock (gate)
        {
            reservation = null;
            if (ObserveCore(connection) is null) return new(Status.StaleSession, null);
            if (!drafts.TryGetValue(connection, out var draft) || draft.Entry is not { } entry) return new(Status.NotAccepted, null);
            if (entry.Value.State != State.Accepted) return new(entry.Value.State == State.Consumed ? Status.Consumed : Status.NotAccepted, entry.Value);
            entry.Lease = Guid.NewGuid();
            entry.Value = entry.Value with { State = State.Reserved };
            reservation = new(entry.Value.RequestId, entry.Lease.Value, entry.Value);
            return new(Status.Ok, entry.Value);
        }
    }
    /// <summary>Non-consuming lease proof for the durable transaction. The exact
    /// immutable certification must match; a copied lease with edited snapshots
    /// cannot authorize writes. Receipted replays need only current actor checks.</summary>
    public bool IsReservationCurrent(GameConnectionState connection, Reservation reservation)
    {
        lock (gate)
        {
            PruneCore();
            return TryLease(connection, reservation, out var entry) && entry!.Value == reservation.Certification;
        }
    }
    public Outcome Rollback(GameConnectionState connection, Reservation reservation)
    {
        lock (gate)
        {
            PruneCore();
            if (!TryLease(connection, reservation, out var entry)) return new(Status.Invalidated, null);
            entry!.Value = entry.Value with { State = State.Accepted }; entry.Lease = null;
            return new(Status.Ok, entry.Value);
        }
    }
    /// <summary>Consumes the IN-MEMORY lease only. This is not a cross-database
    /// transaction. Production C68 must still atomically persist debit, guild,
    /// membership and a request-id receipt; a DB commit followed by this method
    /// alone is insufficient for crash/restart safety.</summary>
    public Outcome Commit(GameConnectionState connection, Reservation reservation)
    {
        lock (gate)
        {
            PruneCore();
            if (!TryLease(connection, reservation, out var entry)) return new(Status.Invalidated, null);
            entry!.Value = entry.Value with { State = State.Consumed }; entry.Lease = null;
            return new(Status.Ok, entry.Value);
        }
    }
    /// <summary>Returns only the exact still-authenticated endpoint held by this pending.
    /// No routing by request display names and no fallback to another session.</summary>
    public bool TryEndpoint(Certification certification, Actor actor, out GameConnectionState? connection)
    {
        lock (gate)
        {
            PruneCore(); connection = null;
            if (!targetSlots.TryGetValue(certification.Target, out var entry)
                || entry.Value.RequestId != certification.RequestId || entry.Value.Version != certification.Version
                || entry.Value.State is State.Cancelled or State.Consumed) return false;
            var endpoint = actor == entry.Value.Creator ? entry.Draft.Endpoint : actor == entry.Value.Target ? entry.Target : null;
            if (endpoint is null || !endpoint.Current()) return false;
            connection = endpoint.Connection; return true;
        }
    }
    /// <summary>Durable transaction callback: revalidate BOTH captured actors and the exact active lease.</summary>
    public void EnsureReservation(GameConnectionState creator, Reservation reservation)
    {
        lock (gate)
        {
            PruneCore();
            if (!TryLease(creator, reservation, out _))
                throw new InvalidOperationException("Guild creation selection/reservation changed");
        }
    }

    private bool TryLease(GameConnectionState connection, Reservation lease, out Entry? entry)
    {
        entry = drafts.TryGetValue(connection, out var draft) ? draft.Entry : null;
        return entry is not null && entry.Value.RequestId == lease.RequestId && entry.Lease == lease.LeaseId
            && entry.Value.State == State.Reserved && entry.Draft.Endpoint.Current() && entry.Target.Current();
    }
}

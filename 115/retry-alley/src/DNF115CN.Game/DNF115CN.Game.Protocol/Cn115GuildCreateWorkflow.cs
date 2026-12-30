using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Protocol.Game;
using static DNF115CN.Game.Protocol.Cn115GuildCreatePending;

namespace DNF115CN.Game.Protocol;

/// <summary>Creation wire only. Durable commit and actual state projection are injected;
/// no unknown guild-manager bootstrap packet or successful fake ACK is generated.</summary>
public sealed class Cn115GuildCreateWorkflow(Cn115GuildCreateRegistration.Dependencies dependencies, IProtocolLog log)
{
    private readonly Cn115GuildCreatePending pending = dependencies.Pending;
    private sealed class Serial { public readonly SemaphoreSlim Gate = new(1, 1); public Completed? LastCreate; }
    private sealed record Completed(long Epoch, string Token, byte[] Keys, ushort Sequence, long Guild);
    private readonly ConditionalWeakTable<GameConnectionState, Serial> serials = new();
    private sealed record Selection(GameConnectionState Connection, long Account, long Character, byte Realm,
        string Token, byte[] Keys, Cn115TitleSync.SelectionToken Epoch)
    {
        public bool Current() => !Connection.Disconnected.IsCancellationRequested
            && Connection.Session.State == SessionState.CharacterSelected
            && Connection.Session.AccountId == Account && Connection.Session.SelectedCharacterId == Character
            && ReferenceEquals(Connection.Session.Token, Token) && ReferenceEquals(Connection.Cn115KeyMaterial, Keys)
            && Connection.Cn115ServerNo == Realm
            && Cn115TitleSync.IsCurrentSelection(Connection, Account, Character, Epoch);
        public void Ensure() { if (!Current()) throw new OperationCanceledException("Guild creation selection changed"); }
    }
    private static Selection? Capture(GameConnectionState c) =>
        c.Session.State == SessionState.CharacterSelected && c.Session.AccountId is long a
        && c.Session.SelectedCharacterId is long id && c.Cn115KeyMaterial is { Length: 334 } k
        && !string.IsNullOrEmpty(c.Session.Token)
        ? new(c, a, id, c.Cn115ServerNo, c.Session.Token, k, Cn115TitleSync.CaptureSelection(c)) : null;

    public async Task HandleAsync(GameConnectionState connection, ushort opcode, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (opcode is not (156 or 731 or 733 or 734 or 68)) return;
        var actor = Capture(connection); if (actor is null || !actor.Current()) return;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, actor.Epoch.Cancellation, connection.Disconnected);
        ct = linked.Token;
        var serial = serials.GetValue(connection, _ => new Serial());
        await serial.Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            actor.Ensure();
            if (!TryDecrypt(actor.Keys, opcode, frame.Span, out byte[] body))
            { RejectPrecheck(connection, opcode); return; }
            ushort sequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11, 2));
            if (opcode is 156 or 731) { await Precheck(actor, opcode, body, ct).ConfigureAwait(false); return; }
            if (opcode == 733) { await Invite(actor, body, ct).ConfigureAwait(false); return; }
            if (opcode == 734) { await Answer(actor, body, ct).ConfigureAwait(false); return; }
            await Create(actor, body, sequence, serial, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested || !actor.Current()) { }
        catch (Exception ex)
        {
            RejectPrecheck(connection, opcode);
            log.Write(ProtocolLogLevel.Warn, "GUILD-CREATE", $"C{opcode} failed {ex.GetType().Name}; no synthetic success", connection.ConnectionId);
        }
        finally { serial.Gate.Release(); }
    }
    private void RejectPrecheck(GameConnectionState c, ushort op)
    { if (op == 156) pending.RejectGuildNamePrecheck(c); else if (op == 731) pending.RejectPromotionPrecheck(c); }
    private static bool TryDecrypt(byte[] keys, ushort op, ReadOnlySpan<byte> frame, out byte[] body)
    {
        body = [];
        int block = Cn115CipherDispatch.Slots[op % 14].BlockSize;
        if (frame.Length <= 13 || frame[0] != 1 || BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) != op
            || BinaryPrimitives.ReadInt32LittleEndian(frame.Slice(3, 4)) != frame.Length
            || (frame.Length - 13) % block != 0 || frame.Length > 13 + 1024) return false;
        try { body = Cn115PacketCipher.Transform(keys, op, frame.Slice(13), encrypt: false); return true; }
        catch (ArgumentException) { return false; }
    }
    private static bool Tail(ReadOnlySpan<byte> body, int logical, ushort op)
    {
        int block = Cn115CipherDispatch.Slots[op % 14].BlockSize;
        return logical <= body.Length && (body.Length == logical || body.Length == (logical + block - 1) / block * block)
            && body.Slice(logical).IndexOfAnyExcept((byte)0) < 0;
    }
    private static bool Text(ReadOnlySpan<byte> body, int offset, int maxBytes, int maxCharacters, bool multiline,
        out string text, out int end)
    {
        text = ""; end = offset;
        if (offset < 0 || body.Length - offset < 4) return false;
        uint len = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(offset, 4));
        if (len is 0 || len > maxBytes || len > body.Length - offset - 4) return false;
        end = offset + 4 + (int)len;
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            var cp = Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            var raw = body.Slice(offset + 4, (int)len); text = cp.GetString(raw);
            return text.Length <= maxCharacters && !string.IsNullOrWhiteSpace(text)
                && !text.Any(c => char.IsControl(c) && !(multiline && c is '\r' or '\n'))
                && cp.GetBytes(text).AsSpan().SequenceEqual(raw);
        }
        catch (ArgumentException) { return false; }
    }
    private async Task Precheck(Selection actor, ushort op, byte[] body, CancellationToken ct)
    {
        int max = op == 156 ? 14 : 510, chars = op == 156 ? 14 : 255;
        if (!Text(body, 0, max, chars, op == 731, out string text, out int end) || !Tail(body, end, op))
        {
            RejectPrecheck(actor.Connection, op);
            ushort error = op == 156 && body.Length >= 4 && BinaryPrimitives.ReadUInt32LittleEndian(body) > 14 ? (ushort)106 : (ushort)108;
            await Send(actor, 1, op, Failure(error), ct).ConfigureAwait(false); return;
        }
        actor.Ensure();
        if (!pending.Observe(actor.Connection) || dependencies.HasMembership(actor.Realm, actor.Character))
        {
            RejectPrecheck(actor.Connection, op);
            log.Write(ProtocolLogLevel.Warn, "GUILD-CREATE", $"C{op} ineligible creator; no unproved native error code", actor.Connection.ConnectionId);
            return;
        }
        if (op == 156 && dependencies.NameTaken(text))
        { pending.RejectGuildNamePrecheck(actor.Connection); await Send(actor, 1, op, Failure(107), ct).ConfigureAwait(false); return; }
        var result = op == 156 ? pending.SetGuildName(actor.Connection, text) : pending.SetPromotion(actor.Connection, text);
        await Send(actor, 1, op, result.Ok ? [1] : Failure(108), ct).ConfigureAwait(false);
    }
    private async Task Invite(Selection actor, byte[] body, CancellationToken ct)
    {
        if (body.Length < 5 || !Text(body, 1, 24, 12, false, out string targetName, out int end) || !Tail(body, end, 733))
        { await Send(actor, 1, 733, Failure(3), ct).ConfigureAwait(false); return; }
        byte realm = body[0]; actor.Ensure();
        if (dependencies.HasMembership(actor.Realm, actor.Character))
        { await Send(actor, 1, 733, Failure(34), ct).ConfigureAwait(false); return; }
        var result = pending.Request(actor.Connection, realm, targetName);
        log.Write(ProtocolLogLevel.Info, "GUILD-CREATE",
            $"C733 request realm={realm} target={targetName} status={result.Status} cert={(result.Certification is null ? "null" : "ok")}",
            actor.Connection.ConnectionId);
        if (!result.Ok || result.Certification is not { } certification)
        {
            ushort error = result.Status switch
            { Status.Conflict => 45, Status.Invalid or Status.Unavailable => 3, _ => 34 };
            await Send(actor, 1, 733, Failure(error), ct).ConfigureAwait(false); return;
        }
        if (!pending.TryEndpoint(certification, certification.Target, out var target) || target is null)
        { pending.Disconnect(actor.Connection); await Send(actor, 1, 733, Failure(3), ct).ConfigureAwait(false); return; }
        if (dependencies.HasMembership(certification.Target.Realm, certification.Target.Character))
        { pending.Disconnect(actor.Connection); await Send(actor, 1, 733, Failure(39), ct).ConfigureAwait(false); return; }
        var targetSelection = Capture(target);
        var creatorRecord = dependencies.Characters.Find(actor.Realm, actor.Account, actor.Character);
        if (targetSelection is null || creatorRecord is null)
        { pending.Disconnect(actor.Connection); await Send(actor, 1, 733, Failure(3), ct).ConfigureAwait(false); return; }
        if (result.Created)
        {
            try
            {
                byte[] invitation = Cn115GuildCreationNotification.Encode(certification.GuildName, certification.Creator.Realm, creatorRecord.Name, certification.Promotion);
                await Send(targetSelection, 0, 672, invitation, ct,
                    () => actor.Current() && pending.TryEndpoint(certification, certification.Target, out var current) && ReferenceEquals(current, target)).ConfigureAwait(false);
            }
            catch { pending.Disconnect(actor.Connection); throw; }
        }
        await Send(actor, 1, 733, [1], ct).ConfigureAwait(false);
    }
    private async Task Answer(Selection actor, byte[] body, CancellationToken ct)
    {
        if (body.Length < 1 || body[0] > 1 || !Tail(body, 1, 734)) return;
        var result = pending.Answer(actor.Connection, body[0]);
        log.Write(ProtocolLogLevel.Info, "GUILD-CREATE",
            $"C734 answer value={body[0]} status={result.Status} cert={(result.Certification is null ? "null" : "ok")} {pending.DescribeAnswer(actor.Connection)}",
            actor.Connection.ConnectionId);
        if (!result.Ok || result.Certification is not { } certification)
        { await Send(actor, 1, 734, Failure(103), ct).ConfigureAwait(false); return; }
        if (dependencies.HasMembership(actor.Realm, actor.Character))
        { pending.Disconnect(actor.Connection); await Send(actor, 1, 734, Failure(39), ct).ConfigureAwait(false); return; }
        if (pending.TryEndpoint(certification, certification.Creator, out var creator) && creator is not null && Capture(creator) is { } selected)
            await Send(selected, 0, 673, [body[0]], ct,
                () => pending.TryEndpoint(certification, certification.Creator, out var current) && ReferenceEquals(current, creator)).ConfigureAwait(false);
        // C734 success says approval complete. A rejection only sends N673=0 to
        // creator, never the misleading approval-success popup to the target.
        if (body[0] == 1) await Send(actor, 1, 734, [1], ct).ConfigureAwait(false);
    }
    private async Task Create(Selection actor, byte[] body, ushort sequence, Serial serial, CancellationToken ct)
    {
        if (body.Length < 4 || BinaryPrimitives.ReadUInt32LittleEndian(body) != 1 || !Tail(body, 4, 68)) return;
        if (dependencies.Commit is null || dependencies.Refresh is null)
        { log.Write(ProtocolLogLevel.Warn, "GUILD-CREATE", "C68 gated: durable creation or actual projection dependency absent", actor.Connection.ConnectionId); return; }
        if (serial.LastCreate is { } last && last.Epoch == actor.Epoch.Epoch && ReferenceEquals(last.Token, actor.Token)
            && ReferenceEquals(last.Keys, actor.Keys))
        {
            if (last.Sequence == sequence)
            { await dependencies.Refresh(actor.Connection, last.Guild, ct).ConfigureAwait(false); await Send(actor, 1, 68, [1], ct).ConfigureAwait(false); }
            return;
        }
        var outcome = pending.Reserve(actor.Connection, out var reservation);
        log.Write(ProtocolLogLevel.Info, "GUILD-CREATE",
            $"C68 reserve status={outcome.Status} reservation={(reservation is null ? "null" : "ok")} {pending.Describe(actor.Connection)}",
            actor.Connection.ConnectionId);
        if (!outcome.Ok || reservation is null) return;
        bool durable = false;
        try
        {
            void Ensure() { ct.ThrowIfCancellationRequested(); actor.Ensure(); pending.EnsureReservation(actor.Connection, reservation); }
            Ensure();
            GuildResult result = dependencies.Commit(reservation, Ensure);
            if (!result.Ok || result.Value <= 0)
            { log.Write(ProtocolLogLevel.Warn, "GUILD-CREATE", $"C68 transaction result={result.Status}; no unknown native error mapping", actor.Connection.ConnectionId); return; }
            durable = true;
            serial.LastCreate = new(actor.Epoch.Epoch, actor.Token, actor.Keys, sequence, result.Value);
            var consumed = pending.Commit(actor.Connection, reservation);
            if (!consumed.Ok)
            { log.Write(ProtocolLogLevel.Warn, "GUILD-CREATE", "durable create committed after selection invalidation; login recovery required", actor.Connection.ConnectionId); return; }
            await dependencies.Refresh(actor.Connection, result.Value, ct).ConfigureAwait(false);
            await Send(actor, 1, 68, [1], ct).ConfigureAwait(false);
        }
        finally { if (!durable) pending.Rollback(actor.Connection, reservation); }
    }
    private static byte[] Failure(ushort code) => [0, (byte)code, (byte)(code >> 8)];
    private static async Task Send(Selection target, byte category, ushort op, byte[] body, CancellationToken ct, Func<bool>? extra = null)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct, target.Epoch.Cancellation, target.Connection.Disconnected);
        deadline.CancelAfter(TimeSpan.FromSeconds(2)); var token = deadline.Token;
        bool Current() => !token.IsCancellationRequested && target.Current() && (extra?.Invoke() ?? true);
        if (!Current()) throw new OperationCanceledException("Guild notification target expired");
        byte[] packet = GamePacketCn115.Seal(category, op, Cn115PacketCipher.Transform(target.Keys, op, body, encrypt: true));
        if (target.Connection.Sink is IGuardedPacketSink guarded)
        { if (!await guarded.SendGuardedAsync(packet, $"guild create {category}:{op}", Current, token).ConfigureAwait(false)) throw new OperationCanceledException("Guild notification queued selection changed"); }
        else { if (!Current()) throw new OperationCanceledException(); await target.Connection.Sink.SendAsync(packet, $"guild create {category}:{op}", token).ConfigureAwait(false); }
    }
}

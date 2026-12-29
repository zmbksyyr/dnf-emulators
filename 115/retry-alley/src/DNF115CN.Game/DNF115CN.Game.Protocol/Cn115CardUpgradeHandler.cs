using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115CardUpgradeHandler(Cn115CardUpgradeStore store, ICharacterStore characters,
    Cn115Inventory inventory, IProtocolLog log) : IGameMessageHandler
{
    private sealed record Cached(byte[] Hash, byte[] Response);
    private sealed class Requests
    {
        internal readonly SemaphoreSlim Gate = new(1, 1);
        internal readonly string Id = Guid.NewGuid().ToString("N");
        internal readonly Dictionary<(long, long, long, long), Cached> Results = new();
    }
    private readonly ConditionalWeakTable<GameConnectionState, Requests> requests = new();
    public byte Category => 1;
    public ushort OpCode => CardUpgrade595Cn115.OpCode;

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!CardUpgrade595Cn115.IsValidRequestFrame(frame.Span)
            || connection.Cn115KeyMaterial is not { Length: 334 } keys
            || connection.Session.State != SessionState.CharacterSelected || connection.Disconnected.IsCancellationRequested
            || connection.Session.AccountId is not long account || connection.Session.SelectedCharacterId is not long character
            || characters.Find(account, character) is not { } owned || !Cn115ExpertShopLifecycle.InTown(connection)) return;
        var selection = Cn115TitleSync.CaptureSelection(connection); string? token = connection.Session.Token;
        var caller = ct;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, selection.Cancellation, connection.Disconnected);
        ct = lifetime.Token;
        var state = requests.GetValue(connection, static _ => new Requests()); bool acquired = false;
        try
        {
            await state.Gate.WaitAsync(ct).ConfigureAwait(false); acquired = true;
            if (!Current()) return;
            byte[] plain;
            try { plain = Cn115PacketCipher.Transform(keys, OpCode, frame.Span[13..], false); }
            catch (Exception ex) when (ex is ArgumentException or InvalidDataException or OverflowException) { return; }
            if (!CardUpgrade595Cn115.TryRead(plain, out var request) || request == null) return;
            byte[] hash = SHA256.HashData(plain);
            long sequence = GameDispatcher.ObserveRequestSequence(connection, Cn115AvatarFamilyWire.Sequence(frame.Span));
            var id = (account, character, selection.Epoch, sequence);
            byte[] response; bool replay = false;
            if (state.Results.TryGetValue(id, out var cached))
            {
                bool same = cached.Hash.AsSpan().SequenceEqual(hash);
                response = same ? cached.Response : CardUpgrade595Cn115.Failure(); replay = same;
            }
            else
            {
                bool cache = true;
                try
                {
                    string key = "card-upgrade:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                        $"{state.Id}:{account}:{character}:{selection.Epoch}:{sequence}")));
                    BeforeCommit();
                    var result = store.Execute(account, character, key, plain, request, BeforeCommit);
                    response = result?.Response ?? CardUpgrade595Cn115.Failure(); replay = result?.Replayed ?? false;
                }
                catch (Exception ex) when (ex is SqliteException or InvalidDataException or ArgumentException or OverflowException)
                {
                    cache = ex is not SqliteException; response = CardUpgrade595Cn115.Failure();
                    log.Write(ProtocolLogLevel.Warn, "CARD-UPGRADE", $"C595 gate={ex.GetType().Name} target={request.TargetSlot}", connection.ConnectionId);
                }
                if (!Current()) return;
                if (cache) state.Results[id] = new(hash, response);
            }
            log.Write(ProtocolLogLevel.Info, "CARD-UPGRADE", $"C595 status={(response[0] == 1 ? "committed" : "rejected")} target={request.TargetSlot} materials={request.Count} replay={replay} policy=deterministic-next-tier", connection.ConnectionId);
            if (!await Send(GamePacketCn115.Seal(Category, OpCode,
                Cn115PacketCipher.Transform(keys, OpCode, response, true)), "CN115 monster-card upgrade result")) return;
            if (response[0] == 1 && Current())
                foreach (byte[] packet in inventory.BuildBags(connection, owned))
                    if (!await Send(packet, "CN115 monster-card current inventory")) return;
        }
        catch (OperationCanceledException) when (!caller.IsCancellationRequested && !Current()) { }
        finally { if (acquired) state.Gate.Release(); }

        void BeforeCommit()
        {
            ct.ThrowIfCancellationRequested();
            if (!Current()) throw new OperationCanceledException("Monster-card upgrade selection changed");
        }
        bool Current() => !ct.IsCancellationRequested && Cn115TitleSync.IsCurrentSelection(connection, account, character, selection)
            && connection.Session.State == SessionState.CharacterSelected && Cn115ExpertShopLifecycle.InTown(connection)
            && ReferenceEquals(connection.Session.Token, token) && ReferenceEquals(connection.Cn115KeyMaterial, keys);
        async Task<bool> Send(byte[] packet, string description)
        {
            if (!Current()) return false;
            if (connection.Sink is IGuardedPacketSink guarded)
                return await guarded.SendGuardedAsync(packet, description, Current, ct).ConfigureAwait(false);
            if (!Current()) return false;
            await connection.Sink.SendAsync(packet, description, ct).ConfigureAwait(false); return true;
        }
    }
}

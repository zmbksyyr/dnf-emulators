using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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

/// <summary>C240 machine upgrade. The persisted receipt binds each selected-session request.</summary>
public sealed class Cn115ExpertUpgradeHandler : IGameMessageHandler
{
    private sealed class Requests
    {
        internal readonly SemaphoreSlim Gate = new(1, 1);
        internal readonly string Id = Guid.NewGuid().ToString("N");
        internal readonly Dictionary<(long Account, long Character, long Epoch, long Sequence), byte[]> Results = new();
    }
    private readonly ConditionalWeakTable<GameConnectionState, Requests> requests = new();
    private readonly Cn115ExpertUpgradeStore store;
    private readonly ICharacterStore characters;
    private readonly IProtocolLog log;
    private readonly Cn115Inventory? inventory;
    public byte Category => 1;
    public ushort OpCode => Cn115ExpertUpgradeWire.OpCode;
    public Cn115ExpertUpgradeHandler(Cn115ExpertUpgradeStore store, ICharacterStore characters,
        IProtocolLog log, Cn115Inventory? inventory = null)
    { this.store = store; this.characters = characters; this.log = log; this.inventory = inventory; }

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (connection.Cn115KeyMaterial is not { Length: 334 } keys || frame.Length is not (13 or 29)
            || frame.Span[0] != Category || System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[1..]) != OpCode
            || System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(frame.Span[3..]) != frame.Length
            || connection.Session.State != SessionState.CharacterSelected
            || connection.Session.AccountId is not long account || connection.Session.SelectedCharacterId is not long character)
            return;
        CharacterRecord? owned = characters.Find(account, character);
        if (owned == null) return;
        string? sessionToken = connection.Session.Token;
        var selection = Cn115TitleSync.CaptureSelection(connection);
        CancellationToken requestCancellation = ct;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, selection.Cancellation, connection.Disconnected);
        ct = lifetime.Token;
        var state = requests.GetValue(connection, static _ => new Requests());
        bool acquired = false;
        try
        {
            await state.Gate.WaitAsync(ct).ConfigureAwait(false); acquired = true;
            if (!Current()) return;
            byte[] body = Cn115PacketCipher.Transform(keys, OpCode, frame.Span[13..], false);
            if (!Cn115ExpertUpgradeWire.IsEmptyRequest(body))
            {
                log.Write(ProtocolLogLevel.Warn, "EXPERT", "C240 malformed request; no response or mutation", connection.ConnectionId);
                return;
            }
            long sequence = GameDispatcher.ObserveRequestSequence(connection, Cn115AvatarFamilyWire.Sequence(frame.Span));
            var identity = (account, character, selection.Epoch, sequence);
            if (!state.Results.TryGetValue(identity, out byte[]? response))
            {
                bool cacheResponse = true;
                try
                {
                    string key = "expert-upgrade:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                        $"{state.Id}:{OpCode}:{account}:{character}:{selection.Epoch}:{sequence}")));
                    var result = store.Upgrade(account, character, key, BeforeCommit);
                    response = result.Status == "upgraded"
                        ? Cn115ExpertUpgradeWire.Success(result.Gold, result.MachineLevel, result.Durability)
                        : Cn115ExpertUpgradeWire.Failure(result.Error ?? Cn115ExpertUpgradeWire.Rejected);
                    log.Write(ProtocolLogLevel.Info, "EXPERT", $"C240 status={result.Status} machineLevel={result.MachineLevel} durability={result.Durability} cost={result.Cost} gold={result.Gold} replay={result.Replayed}", connection.ConnectionId);
                }
                catch (Exception ex) when (ex is SqliteException or InvalidDataException or ArgumentException or OverflowException)
                {
                    cacheResponse = ex is not SqliteException;
                    response = Cn115ExpertUpgradeWire.Failure(Cn115ExpertUpgradeWire.Rejected);
                    log.Write(ProtocolLogLevel.Warn, "EXPERT", $"C240 unavailable ({ex.GetType().Name})", connection.ConnectionId);
                }
                if (!Current()) return;
                if (cacheResponse) state.Results[identity] = response;
            }
            if (!await Send(GamePacketCn115.Seal(Category, OpCode,
                Cn115PacketCipher.Transform(keys, OpCode, response, true)), "CN115 machine upgrade result").ConfigureAwait(false)) return;
            if (response[0] == 1 && Current())
            {
                // An older receipt keeps its exact ACK. Reconcile the native machine
                // from current persistence so replay cannot roll a later upgrade back.
                var current = store.Evaluate(account, character);
                if (current.Job is ExpertJobCn115 currentJob && current.MachineLevel > 0)
                {
                    byte[] projection = Cn115ExpertJobInfoWire.BuildDirect((byte)currentJob,
                        current.MachineLevel, current.Durability);
                    await Send(GamePacketCn115.Seal(0, Cn115ExpertJobInfoWire.OpCode,
                        Cn115PacketCipher.Transform(keys, Cn115ExpertJobInfoWire.OpCode, projection, true)),
                        "CN115 machine upgrade current machine").ConfigureAwait(false);
                }
                if (inventory != null && Current())
                    await Send(inventory.BuildBags(connection, owned).First(), "CN115 machine upgrade current wallet").ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!requestCancellation.IsCancellationRequested && !Current()) { }
        finally { if (acquired) state.Gate.Release(); }

        void BeforeCommit()
        {
            ct.ThrowIfCancellationRequested();
            if (!Current()) throw new OperationCanceledException("Expert upgrade selection changed inside transaction");
        }
        async Task<bool> Send(byte[] packet, string description)
        {
            if (!Current()) return false;
            if (connection.Sink is IGuardedPacketSink guarded)
                return await guarded.SendGuardedAsync(packet, description, Current, ct).ConfigureAwait(false);
            await connection.Sink.SendAsync(packet, description, ct).ConfigureAwait(false);
            return true;
        }
        bool Current() => !ct.IsCancellationRequested && Cn115TitleSync.IsCurrentSelection(connection, account, character, selection)
            && connection.Session.State == SessionState.CharacterSelected
            && ReferenceEquals(connection.Session.Token, sessionToken)
            && ReferenceEquals(connection.Cn115KeyMaterial, keys);
    }
}

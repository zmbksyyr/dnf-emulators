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

/// <summary>Native no-field C236/C603 repair. Replays retain the original durable receipt.</summary>
public sealed class Cn115ExpertRepairHandler : IGameMessageHandler
{
    private sealed class Requests
    {
        internal readonly SemaphoreSlim Gate = new(1, 1);
        internal readonly string Id = Guid.NewGuid().ToString("N");
        internal readonly Dictionary<(long Account, long Character, long Epoch, long Sequence), byte[]> Results = new();
    }

    private readonly ConditionalWeakTable<GameConnectionState, Requests> requests = new();
    private readonly Cn115ExpertStores stores;
    private readonly ICharacterStore characters;
    private readonly Cn115Inventory inventory;
    private readonly IProtocolLog log;
    public byte Category => 1;
    public ushort OpCode { get; }
    public Cn115ExpertRepairHandler(ushort opcode, Cn115ExpertStores stores,
        ICharacterStore characters, Cn115Inventory inventory, IProtocolLog log)
    {
        _ = Cn115ExpertRepairWire.Job(opcode);
        OpCode = opcode; this.stores = stores; this.characters = characters;
        this.inventory = inventory; this.log = log;
    }

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (connection.Cn115KeyMaterial is not { Length: 334 } keys || frame.Length != 13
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
        void BeforeCommit()
        {
            ct.ThrowIfCancellationRequested();
            if (!Current()) throw new OperationCanceledException("Expert repair selection changed inside transaction");
        }
        var state = requests.GetValue(connection, static _ => new Requests());
        bool acquired = false;
        try
        {
            await state.Gate.WaitAsync(ct).ConfigureAwait(false);
            acquired = true;
            if (!Current()) return;
            long sequence = GameDispatcher.ObserveRequestSequence(connection, Cn115AvatarFamilyWire.Sequence(frame.Span));
            var identity = (account, character, selection.Epoch, sequence);
            if (!state.Results.TryGetValue(identity, out byte[]? response))
            {
                bool cacheResponse = true;
                try
                {
                    string operationKey = "expert-wire:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                        $"{state.Id}:{OpCode}:{account}:{character}:{selection.Epoch}:{sequence}")));
                    ExpertStoreOutcome outcome = stores.Repair(account, character, Cn115ExpertRepairWire.Job(OpCode),
                        operationKey, BeforeCommit);
                    response = outcome.Ok && outcome.Machine != null
                        ? Cn115ExpertRepairWire.Success(OpCode, outcome.Gold, outcome.Machine.Durability)
                        : Cn115ExpertRepairWire.Failure(outcome.Status == ExpertStoreStatus.InsufficientGold
                            ? Cn115ExpertRepairWire.InsufficientGold : Cn115ExpertRepairWire.Rejected);
                }
                catch (Exception ex) when (ex is SqliteException or InvalidDataException or OverflowException or ArgumentException)
                {
                    // Do not freeze a database-failure response. The same operation
                    // key retries or recovers a durable receipt before any mutation;
                    // committed successes remain cached across transport retries.
                    if (ex is SqliteException) cacheResponse = false;
                    log.Write(ProtocolLogLevel.Warn, "EXPERT-REPAIR", "Repair not committed: " + ex.Message, connection.ConnectionId);
                    response = Cn115ExpertRepairWire.Failure(Cn115ExpertRepairWire.Rejected);
                }
                // Freeze accepted results before sending, but retry uncommitted SQLite faults.
                if (cacheResponse) state.Results.Add(identity, response);
            }
            if (!Current()) return;
            if (!await Send(GamePacketCn115.Seal(1, OpCode,
                Cn115PacketCipher.Transform(keys, OpCode, response, true)), "CN115 expert repair").ConfigureAwait(false)) return;
            if (!Current()) return;
            // C603 carries no wallet; a replayed C236 can contain an older balance.
            // Always finish successful commands with the established inventory gold row,
            // read from the current persistent wallet rather than the receipt snapshot.
            if (response[0] == 1)
            {
                byte[] bag = inventory.BuildBags(connection, owned).First();
                if (Current()) await Send(bag, "CN115 expert repair current gold bag").ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!requestCancellation.IsCancellationRequested && !Current())
        {
            // Selection/disconnect invalidation is local to this request. A durable
            // receipt, if already committed, remains available for a valid replay.
        }
        finally { if (acquired) state.Gate.Release(); }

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

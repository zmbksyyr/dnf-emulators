using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Protocol.Game;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>C409 queries only. Event words never authorize progress or reward writes.</summary>
public sealed class Cn115TitleProgressHandler : IGameMessageHandler
{
    private readonly Func<long, long, uint, TitleProgressCn115.State?> read;
    private readonly IProtocolLog log;

    public Cn115TitleProgressHandler(Cn115TitleUseRuntime runtime, IProtocolLog log)
    {
        ArgumentNullException.ThrowIfNull(runtime); ArgumentNullException.ThrowIfNull(log);
        read = runtime.Read; this.log = log;
    }

    /// <summary>Production completion queries do not depend on the opt-in consumable counter profile.</summary>
    public Cn115TitleProgressHandler(SqliteConnectionFactory factory, PvfContentStore quests,
        PvfTitleCollectionCatalog catalog, IProtocolLog log)
    {
        ArgumentNullException.ThrowIfNull(factory); ArgumentNullException.ThrowIfNull(quests);
        ArgumentNullException.ThrowIfNull(catalog); ArgumentNullException.ThrowIfNull(log);
        read = (account, character, key) => Cn115TitleGrantedProgress.Read(factory, quests, catalog, account, character, key);
        this.log = log;
    }
    public byte Category => 1;
    public ushort OpCode => TitleProgressCn115.ProgressOpCode;
    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (connection.Session.State < SessionState.CharacterSelected
            || connection.Session.AccountId is not long account || connection.Session.SelectedCharacterId is not long character
            || connection.Cn115KeyMaterial is not { Length: 334 } keys) return;
        var operation = Cn115TitleOperationSelection.Capture(connection, account, character);
        var selection = operation.Selection;
        try
        {
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, selection.Cancellation, connection.Disconnected);
            if (frame.Length != 29) throw new InvalidDataException("C409 requires one encrypted16-byte body");
            var request = TitleProgressCn115.ParseRequest(Cn115PacketCipher.Transform(keys, OpCode, frame.Span[13..], encrypt: false));
            var state = read(account, character, request.Key);
            if (state is null) { log.Write(ProtocolLogLevel.Warn, "TITLE-USE", $"C409 key={request.Key} unknown-or-locked; no reply", connection.ConnectionId); return; }
            if (!operation.IsCurrent()) return;
            await Cn115TitleReplies.TrySendAsync(connection, OpCode, TitleProgressCn115.BuildSuccess(state),
                "TITLE-USE-QUERY", log, lifetime.Token, 1, operation.IsCurrent).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.Write(ProtocolLogLevel.Warn, "TITLE-USE", $"C409 no reply: {ex.GetType().Name}: {ex.Message}", connection.ConnectionId);
        }
    }
}

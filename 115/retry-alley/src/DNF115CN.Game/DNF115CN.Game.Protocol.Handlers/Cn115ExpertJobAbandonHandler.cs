using System;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

/// <summary>
/// C239 has an empty body at pinned sender 14365E940. Command reply 144F992B0
/// consumes success, u32 wallet and u8 profession. The category-zero item
/// notification at 14503A040 does not update the player's profession.
/// </summary>
public sealed class Cn115ExpertJobAbandonHandler(Persistence.SqliteCharacterStore store, IProtocolLog log,
    PvfExpertJobCatalog? rules = null, Cn115Inventory? inventory = null, Cn115Skills? skills = null, Cn115Progression? progression = null) : IGameMessageHandler
{
    public byte Category => 1;
    public ushort OpCode => 239;

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (!ExpertJobAbandonRequestCn115.TryReadFrame(frame.Span))
        {
            log.Write(ProtocolLogLevel.Warn, "EXPERT", $"C239 invalid empty-request frame len={frame.Length}", connection.ConnectionId);
            return;
        }
        if (connection.Session.State != SessionState.CharacterSelected
            || connection.Session.AccountId is not long account
            || connection.Session.SelectedCharacterId is not long character
            || connection.LiveCn115KeyMaterial is not { Length: 334 } keys)
            return;

        long revision = connection.Session.SelectionRevision;
        bool Current() => !ct.IsCancellationRequested
            && !Cn115GuildConnectionLifetime.IsInvalid(connection)
            && connection.Session.State == SessionState.CharacterSelected
            && connection.Session.AccountId == account
            && connection.Session.SelectedCharacterId == character
            && connection.Session.SelectionRevision == revision
            && ReferenceEquals(connection.LiveCn115KeyMaterial, keys);
        void EnsureCurrent()
        {
            ct.ThrowIfCancellationRequested();
            if (!Current()) throw new OperationCanceledException("C239 selection changed before commit");
        }
        using var projection = connection.GuardRequestProjection(keys, Current);
        Persistence.ExpertJobAbandonRules? Resolve(byte job)
        {
            if (rules is null || !rules.Definitions.TryGetValue((ExpertJobCn115)job, out var definition)
                || definition.GiveUpCost is not uint cost || cost == 0) return null;
            return new(cost, definition.ClearQuestIds, definition.GiveUpDeleteItemIds, definition.ProfessionSkillIds);
        }
        var result = Cn115GuildConnectionLifetime.Commit(connection, connection,
            () => store.AbandonExpertJobWithBalance(account, character, Resolve, EnsureCurrent));
        if (!Current()) return;
        if (!result.Success)
        {
            log.Write(ProtocolLogLevel.Warn, "EXPERT", $"C239 rejected character={character} reason={result.Status}", connection.ConnectionId);
            return;
        }
        log.Write(ProtocolLogLevel.Info, "EXPERT", $"C239 abandoned character={character} gold={result.Gold} cost={result.Cost} status={result.Status}", connection.ConnectionId);
        await connection.Sink.SendAsync(
            GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode,
                Cn115ExpertJobAbandonWire.Success(result.Gold), encrypt: true)),
            "CN115 expert profession abandoned", ct).ConfigureAwait(false);
        if (result.Status != Persistence.ExpertJobAbandonStatus.Applied || !Current()) return;
        var selected = store.Find(account, character);
        if (selected is null || !Current()) return;
        if (inventory is not null)
            await inventory.SendBagsAsync(connection, selected, ct, Current, includeAncillary: false).ConfigureAwait(false);
        if (skills is not null && Current())
            await skills.SendAsync(connection, selected, "CN115 profession skills after abandon", ct, Current).ConfigureAwait(false);
        if (progression is not null && Current())
        {
            await progression.SendCompletedQuestsAsync(connection, selected, ct).ConfigureAwait(false);
            if (!Current()) return;
            await progression.SendQuestsAsync(connection, selected, ct).ConfigureAwait(false);
            if (!Current()) return;
            await progression.SendProgressAsync(connection, selected, ct, Current).ConfigureAwait(false);
        }
    }
}
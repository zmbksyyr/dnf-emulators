using System;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Protocol;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115SeasonStageHandler : IGameMessageHandler
{
    private readonly ICharacterStore _characters;
    private readonly Cn115Season _season;
    private readonly IProtocolLog _log;

    public byte Category => 1;

    public ushort OpCode => Cn115Season.StageRewardOpCode;

    public Cn115SeasonStageHandler(ICharacterStore characters, Cn115Season season, IProtocolLog log)
    {
        _characters = characters;
        _season = season;
        _log = log;
    }

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (connection.Session.State != SessionState.CharacterSelected || frame.Length < 13) return;
        long? account = connection.Session.AccountId;
        long? characterId = connection.Session.SelectedCharacterId;
        if (!account.HasValue || !characterId.HasValue) return;
        CharacterRecord? character = _characters.Find(account.Value, characterId.Value);
        if (character == null) return;
        var stamp = connection.Session.ReadIdentity();
        if (stamp.Account != character.AccountId || stamp.Character != character.Id || !connection.Session.Owns(stamp)) return;
        try
        {
            await _season.HandleStageRewardAsync(connection, character, frame, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.Write(ProtocolLogLevel.Warn, "CN115-SEASON", "2416 handler error: " + ex.Message, connection.ConnectionId);
        }
    }
}

public sealed class Cn115SeasonOathHandler : IGameMessageHandler
{
    private readonly ICharacterStore _characters;
    private readonly Cn115Season _season;
    private readonly IProtocolLog _log;

    public byte Category => 1;

    public ushort OpCode => Cn115Season.AcquireOathOpCode;

    public Cn115SeasonOathHandler(ICharacterStore characters, Cn115Season season, IProtocolLog log)
    {
        _characters = characters;
        _season = season;
        _log = log;
    }

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (connection.Session.State != SessionState.CharacterSelected || frame.Length < 13) return;
        long? account = connection.Session.AccountId;
        long? characterId = connection.Session.SelectedCharacterId;
        if (!account.HasValue || !characterId.HasValue) return;
        CharacterRecord? character = _characters.Find(account.Value, characterId.Value);
        if (character == null) return;
        var stamp = connection.Session.ReadIdentity();
        if (stamp.Account != character.AccountId || stamp.Character != character.Id || !connection.Session.Owns(stamp)) return;
        try
        {
            await _season.HandleAcquireOathAsync(connection, character, frame, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.Write(ProtocolLogLevel.Warn, "CN115-SEASON", "2405 handler error: " + ex.Message, connection.ConnectionId);
        }
    }
}

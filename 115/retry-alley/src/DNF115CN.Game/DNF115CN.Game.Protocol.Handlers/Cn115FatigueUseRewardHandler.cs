using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115FatigueUseRewardHandler(ICharacterStore characters, Cn115FatigueUseReward rewards, IProtocolLog log) : IGameMessageHandler
{
    public byte Category => 1;
    public ushort OpCode => FatigueUseRewardCn115.ClaimOpCode;

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (connection.Session.State != SessionState.CharacterSelected || frame.Length < 13
            || connection.Session.AccountId is not long account || connection.Session.SelectedCharacterId is not long id
            || connection.Cn115KeyMaterial is not { Length: 334 } keys) return;
        var character = characters.Find(account, id);
        if (character is null) return;
        bool success = false;
        try
        {
            var request = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
            var result = rewards.Claim(character, request);
            success = result.Success;
            log.Write(ProtocolLogLevel.Info, "FATIGUE-REWARD", $"C632 status={result.Status} used={result.State.Used} claimed={result.State.Claimed}", connection.ConnectionId);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn, "FATIGUE-REWARD", "C632 rejected " + ex.Message, connection.ConnectionId);
        }
        await connection.Sink.SendAsync(GamePacketCn115.Seal(Category, OpCode,
            Cn115PacketCipher.Transform(keys, OpCode, FatigueUseRewardCn115.Result(success), encrypt: true)),
            "CN115 account fatigue reward claim", ct);
        await rewards.NotifyAsync(connection, ct);
    }
}

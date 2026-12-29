#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

/// <summary>Account display choices. No influence on roster order, items, fame or rewards.</summary>
public sealed class Cn115ProfilePreferencesHandler(ushort code, ICharacterStore characters,
    SqliteProfilePreferenceStore preferences, IProtocolLog log) : IGameMessageHandler
{
    public byte Category => 1;
    public ushort OpCode { get; } = code is 2332 or 2387 ? code : throw new ArgumentOutOfRangeException(nameof(code));

    private int? Parse(ReadOnlySpan<byte> body)
    {
        if (OpCode == 2332)
        {
            // 140A0A4A0 initializes 0,0,0,unused,0,2. No character ID is sent.
            if (!BestHonorCharacterSettingRequestCn115.TryRead(body, out var honor) || honor == null
                || honor.Raw0 != 0 || honor.Raw1 != 0 || honor.Raw2 != 0 || honor.Raw4 != 0 || honor.Raw8 != 2)
                throw new InvalidDataException("Unknown honor selection");
            return null;
        }
        // 146AF2EF0 checks twelve parts from an indexed set, or the live appearance.
        // [SERVER_POLICY] Use the current role, with one-based choice -> local preset.
        if (!RepresentCharacterSettingCn115.TryRead(body, out var choice) || choice is null)
            throw new InvalidDataException("Invalid appearance layout");
        return (choice.RawByte1, choice.RawByte2) switch
        {
            (0, 0) => null,
            (1, >= 1 and <= 10) => choice.RawByte2 - 1,
            _ => throw new InvalidDataException("Inconsistent representative appearance")
        };
    }

    public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (c.Session.State != SessionState.CharacterSelected || c.Cn115KeyMaterial is not { Length: 334 } keys
            || c.Session.AccountId is not long account || c.Session.SelectedCharacterId is not long id
            || characters.Find(account,id) is not { } role) return;
        byte[] reply;
        try
        {
            bool valid = OpCode == 2332 ? BestHonorCharacterSettingRequestCn115.IsValidRequestFrame(frame.Span)
                : RepresentCharacterSettingCn115.IsValidRequestFrame(frame.Span);
            if (!valid || !role.TutorialCompleted || !c.QuestTownId.HasValue || c.QuestAdventure != null
                || c.QuestDungeonMenu || (c.SceneEntrySent && !c.TutorialReturnSent)) throw new InvalidDataException("Town required");
            int? preset = Parse(Cn115PacketCipher.Transform(keys, OpCode, frame.Span[13..], encrypt: false));
            ct.ThrowIfCancellationRequested();
            bool changed = preferences.Save(account, id, OpCode == 2332, preset);
            log.Write(ProtocolLogLevel.Info, "PROFILE", $"[SERVER_POLICY] op={OpCode} role={id} changed={changed}", c.ConnectionId);
            reply = [1];
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn, "PROFILE", $"op={OpCode} not applied: {ex.GetType().Name}", c.ConnectionId);
            reply = [0, 0, 0];
        }
        await c.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, reply, encrypt: true)), "CN115 profile preference", ct);
    }
}

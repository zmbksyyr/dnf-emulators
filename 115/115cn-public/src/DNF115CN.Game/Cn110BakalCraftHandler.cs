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

public sealed class Cn110BakalCraftHandler(ICharacterStore characters, Cn110BakalCraft craft,
    Cn115Inventory inventory, Cn115Storage? storage, IProtocolLog log) : IGameMessageHandler
{
    readonly string epoch = Guid.NewGuid().ToString("N");
    public byte Category => 1;
    public ushort OpCode => 2075;

    public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        var stamp = c.Session.ReadIdentity();
        if (c.Session.State != SessionState.CharacterSelected || c.Cn115KeyMaterial is not { Length: 334 } keys ||
            stamp.Account is not long account || stamp.Character is not long id || characters.Find(account, id) is not { } character) return;
        byte[] response; bool committed = false;
        try
        {
            if (frame.Length != 29) throw new InvalidDataException("Invalid encrypted Bakal craft extent");
            if (c.QuestTownId == null || c.QuestDungeonMenu || c.QuestAdventure != null || c.SceneEntrySent && !c.TutorialReturnSent)
                throw new InvalidDataException("Bakal weapon craft requires town");
            byte[] body = Cn115PacketCipher.Transform(keys, OpCode, frame.Span[13..], false);
            ushort sequenceR400 = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[11..]);
            string key = Cn110GeneralDurableWireReplayR400.BakalCraft(account, id, sequenceR400, body);
            var receipt = craft.Use(character, key, body); response = receipt.Response; committed = true;
            log.Write(ProtocolLogLevel.Info, "BAKAL-FORGE", $"Craft committed replay={receipt.Replayed}", c.ConnectionId);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn, "BAKAL-FORGE", ex.Message, c.ConnectionId);
            // Generic operation failure; native failure-code mapping remains pending live regression.
            response = SkillLearningCn115.Pad(Cn110ExpertMachineHandler.Failure(19), 8);
        }
        if (!c.Session.Owns(stamp)) return;
        if (committed)
        {
            await inventory.SendBagsAsync(c, character, ct);
            if (!c.Session.Owns(stamp)) return;
            if (storage != null) await storage.SendAsync(c, character, ct);
            if (!c.Session.Owns(stamp)) return;
            await inventory.RefreshAsync(c, character, ct);
        }
        if (c.Session.Owns(stamp))
            await c.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, response, true)), "CN115 Bakal weapon craft result", ct);
    }
}

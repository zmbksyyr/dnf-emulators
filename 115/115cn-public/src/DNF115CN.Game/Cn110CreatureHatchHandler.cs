#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn110CreatureHatchHandler(ICharacterStore characters, SqliteInventoryStore items, Cn115Inventory inventory,
    Func<uint,PvfCreatureGrowthCatalog.Rule?> rule, IProtocolLog log) : IGameMessageHandler
{
    public byte Category => 1;
    public ushort OpCode => 102;

    public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        var stamp = c.Session.ReadIdentity();
        if (stamp.Account is not long account || stamp.Character is not long id || !c.Session.Owns(stamp) ||
            c.Cn115KeyMaterial is not { Length: 334 } keys || characters.Find(account,id) is not { } character) return;
        byte[] response;
        try
        {
            if (frame.Length != 29 || c.QuestAdventure != null || c.QuestDungeonMenu || c.SceneEntrySent && !c.TutorialReturnSent)
                throw new InvalidDataException("Creature hatch requires town and a complete request");
            var body = Cn115PacketCipher.Transform(keys, OpCode, frame.Span[13..], false);
            if (body.Length != 16 || body[0] != 7 || body.AsSpan(3).IndexOfAnyExcept((byte)0) >= 0)
                throw new InvalidDataException("Invalid creature hatch request");
            ushort slot = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(1));
            if (slot > 319) throw new InvalidDataException("Invalid creature instance slot");
            ushort sequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[11..]);
            string key = Cn110CreatureWireReplayR137.HatchKey(account, id, sequence, body);
            var receipt = items.FindUse(account, id, key, body);
            if (receipt == null)
            {
                var egg = inventory.Items(character).SingleOrDefault(i => i.Address == new ItemAddress(7, (short)slot));
                if (egg == null || rule(egg.Item) is not { Egg: true } eggRule ||
                    rule(eggRule.Output) is not { Egg: false } grown || !inventory.CanPlace(character, egg, egg.Address) ||
                    Cn115ItemExpiration.IsExpired(egg.State, null, items.Clock.GetUtcNow(), inventory.ItemsNeverExpire))
                    throw new InvalidDataException("Missing, expired or unsupported creature egg");
                byte[] core = (byte[])egg.State.Clone();
                BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2), grown.Item);
                if (!inventory.CanPlace(character, egg with { Item = grown.Item, State = core }, egg.Address) ||
                    !c.Session.Owns(stamp) || !items.HatchInPlace(account, id, key, body, egg, grown.Item, grown.InitialExperience))
                    throw new InvalidDataException("Creature slot changed before hatch");
            }
            response = [1];
        }
        catch (Exception e) when (e is InvalidDataException or ArgumentException or OverflowException or SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn, "CREATURE-HATCH", e.Message, c.ConnectionId);
            response = [0,0,0];
        }
        if (!c.Session.Owns(stamp)) return;
        await c.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, response, true)),
            "CN115 creature hatch", ct);
        if (response[0] == 1 && c.Session.Owns(stamp)) await inventory.SendBagsAsync(c, character, ct);
    }
}

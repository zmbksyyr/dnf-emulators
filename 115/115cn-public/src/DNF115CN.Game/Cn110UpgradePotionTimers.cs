#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115Inventory
{
    public Task SendUpgradePotionTimersAsync(GameConnectionState connection, CharacterRecord character,
        LogicalSession.IdentityStamp owner, uint requestedItem, IProtocolLog log, CancellationToken ct)
    {
        if (stackables == null || owner.Account != character.AccountId || owner.Character != character.Id ||
            !connection.Session.Owns(owner) || connection.Cn115KeyMaterial is not { Length: 334 } keys)
            return Task.CompletedTask;

        long now = (time ?? TimeProvider.System).GetUtcNow().ToUnixTimeMilliseconds();
        var entries = new List<(uint Item, int Seconds)>(3);
        try
        {
            for (byte mode = 0; mode <= 1; mode++)
            {
                var effect = Cn110UpgradePotions.Snapshot(store, stackables, character, mode, now, ItemsNeverExpire).Effect;
                if (effect != null)
                    entries.Add((effect.Item, checked((int)((effect.Until - now + 999) / 1000))));
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or OverflowException or ArgumentException or SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn, "SHOP", $"Invalid upgrade potion timer for character={character.Id}: {ex.Message}", connection.ConnectionId);
            return Task.CompletedTask;
        }
        if (requestedItem != 0 && !entries.Exists(entry => entry.Item == requestedItem))
            entries.Add((requestedItem, 0));
        if (entries.Count == 0 || !connection.Session.Owns(owner)) return Task.CompletedTask;

        // Native 0x1777de0: one count byte followed by item/seconds pairs; 0x113b7a3 pads to eight.
        byte[] body = new byte[1 + entries.Count * 8];
        body[0] = (byte)entries.Count;
        for (int i = 0; i < entries.Count; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(1 + 8 * i), entries[i].Item);
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(5 + 8 * i), entries[i].Seconds);
        }
        byte[] cipher = Cn115PacketCipher.Transform(keys, 257, SkillLearningCn115.Pad(body, 8), true);
        return connection.Sink.SendAsync(GamePacketCn115.Seal(0, 257, cipher), "CN110 upgrade potion timers", ct);
    }
}

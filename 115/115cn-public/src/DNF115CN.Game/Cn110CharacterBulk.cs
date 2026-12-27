using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

internal static class Cn110CharacterBulk
{
    internal static bool InTown(GameConnectionState connection) => connection.QuestAdventure == null && !connection.QuestDungeonMenu && (!connection.SceneEntrySent || connection.TutorialReturnSent);

    internal static uint QuestExperience(long current, uint reward, long maximum) =>
        current >= maximum ? 0 : (uint)Math.Min((long)reward, maximum - Math.Max(0L, current));

    // 1.1.0 image RVAs 14D79C0 (projection), 1724C80 (writer), 14D7F01 (C637).
    internal static Task SendHiddenAsync(GameConnectionState connection, IReadOnlyList<CharacterRecord> hidden, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        int count = Math.Min(hidden.Count, byte.MaxValue);
        writer.Write((byte)1);
        writer.Write((byte)count);
        for (int index = 0; index < count; index++)
        {
            var character = hidden[index];
            int length = Math.Min(character.NameBytes.Length, 70);
            writer.Write((ushort)character.Job);
            writer.Write(length);
            writer.Write(character.NameBytes, 0, length);
            writer.Write(character.Level);
            writer.Write(AwakeningCn115.PackGrowth(character.Growth, character.Awakening));
        }
        var encrypted = Cn115PacketCipher.Transform(connection.Cn115KeyMaterial!, 637, buffer.ToArray(), encrypt: true);
        return connection.Sink.SendAsync(GamePacketCn115.Seal(1, 637, encrypted), $"CN115 hidden characters count={count}", ct);
    }
}

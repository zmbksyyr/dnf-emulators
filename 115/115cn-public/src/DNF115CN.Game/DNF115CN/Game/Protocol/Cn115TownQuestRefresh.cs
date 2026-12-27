using System;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

// Review source for the existing town projection helper.  The packet layouts
// remain unchanged; R740 only prevents a superseded connection from completing
// the remainder of a location projection.
public static class Cn115TownQuestRefresh
{
    private static readonly ConditionalWeakTable<GameConnectionState, Func<GameConnectionState, long, CancellationToken, Task>> RestoreTownOathSelections = new();

    internal static void BindTownOathSelection(GameConnectionState connection, Func<GameConnectionState, long, CancellationToken, Task> restore)
    {
        RestoreTownOathSelections.AddOrUpdate(connection, restore);
    }
    public static Task RestoreSceneAfterGrowthAsync(GameConnectionState connection, long character, CancellationToken ct) =>
        connection.QuestAdventure is not { Loaded: true, Clear: false, Settled: false } ? Task.CompletedTask :
        connection.Sink.SendAsync(GamePacketCn115.Seal(0, 3, Cn115PacketCipher.Transform(connection.Cn115KeyMaterial, 3,
            UserStateCn115.Scene(checked((ushort)character)), encrypt: true)), "CN115 restore scene state after level growth", ct);

    public static async Task RestoreUserStateAsync(GameConnectionState connection, long character, CancellationToken ct)
    {
        var identity = connection.Session.ReadIdentity();
        if (identity.Character != character || connection.StreamBroken || connection.Disconnected.IsCancellationRequested ||
            !connection.Session.Owns(identity)) return;
        await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 3,
            Cn115PacketCipher.Transform(connection.Cn115KeyMaterial, 3,
                UserStateCn115.Town(checked((ushort)character)), encrypt: true)),
            "CN115 restore town user state after dungeon", ct);
        if (identity.Character != character || connection.StreamBroken || connection.Disconnected.IsCancellationRequested ||
            !connection.Session.Owns(identity)) return;
        if (connection.RestoreTownBuffBindings != null)
            await connection.RestoreTownBuffBindings(connection, character, ct);
        if (RestoreTownOathSelections.TryGetValue(connection, out var restoreOath))
        {
            if (identity.Character != character || connection.StreamBroken || connection.Disconnected.IsCancellationRequested ||
                !connection.Session.Owns(identity)) return;
            await restoreOath(connection, character, ct);
        }
        if (identity.Character != character || connection.StreamBroken || connection.Disconnected.IsCancellationRequested ||
            !connection.Session.Owns(identity)) return;
        if (connection.RestoreTownCompanionSelection != null && identity.Account is long restoreAcc)
            await connection.RestoreTownCompanionSelection(connection, restoreAcc, character, ct);
    }

    public static async Task SendAsync(GameConnectionState connection, long character, byte direction,
        Cn115BootstrapOptions options, CancellationToken ct)
    {
        var identity = connection.Session.ReadIdentity();
        if (identity.Character != character || connection.StreamBroken || connection.Disconnected.IsCancellationRequested ||
            !connection.Session.Owns(identity)) return;
        uint? questTownId = connection.QuestTownId;
        if (!questTownId.HasValue) return;

        uint town = questTownId.Value;
        byte[] area = Convert.FromHexString(options.TutorialAreaHex);
        byte[] users = Convert.FromHexString(options.TutorialAreaUsersHex);
        if (area.Length < 15 || users.Length < 17) throw new InvalidDataException("Invalid town refresh templates");
        BinaryPrimitives.WriteUInt16LittleEndian(area, checked((ushort)character));
        BinaryPrimitives.WriteUInt32LittleEndian(area.AsSpan(2), town);
        BinaryPrimitives.WriteUInt32LittleEndian(area.AsSpan(6), connection.QuestTownArea);
        BinaryPrimitives.WriteUInt16LittleEndian(area.AsSpan(10), connection.QuestTownX);
        BinaryPrimitives.WriteUInt16LittleEndian(area.AsSpan(12), connection.QuestTownY);
        area[14] = direction;
        BinaryPrimitives.WriteUInt32LittleEndian(users, town);
        BinaryPrimitives.WriteUInt32LittleEndian(users.AsSpan(4), connection.QuestTownArea);
        BinaryPrimitives.WriteUInt16LittleEndian(users.AsSpan(10), checked((ushort)character));
        BinaryPrimitives.WriteUInt16LittleEndian(users.AsSpan(12), connection.QuestTownX);
        BinaryPrimitives.WriteUInt16LittleEndian(users.AsSpan(14), connection.QuestTownY);
        users[16] = direction;

        foreach ((ushort op, byte[] body) in new (ushort, byte[])[] { (23, area), (24, users) })
        {
            if (identity.Character != character || connection.StreamBroken || connection.Disconnected.IsCancellationRequested ||
                !connection.Session.Owns(identity)) return;
            int block = op == 23 ? 16 : 8;
            byte[] padded = new byte[(body.Length + block - 1) / block * block];
            body.CopyTo(padded, 0);
            await connection.Sink.SendAsync(GamePacketCn115.Seal(0, op,
                Cn115PacketCipher.Transform(connection.Cn115KeyMaterial, op, padded, encrypt: true)),
                "CN115 quest town gate refresh", ct);
            if (identity.Character != character || connection.StreamBroken || connection.Disconnected.IsCancellationRequested ||
                !connection.Session.Owns(identity)) return;
        }
    }
}

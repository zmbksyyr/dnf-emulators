#nullable enable
using System;
using System.IO;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class QuestAdventureState
{
    internal sealed record OrdinarySoloIdentityR302(
        long Account, long Character, Cn115DungeonEntry Selection,
        string PvfFingerprint, string RulesHash);

    private sealed record OrdinarySoloPayloadR302(
        int Version, string Kind, long Account, long Character,
        Cn115DungeonEntry Selection, string PvfFingerprint, string RulesHash, byte[] State);

    internal byte[] CaptureOrdinarySoloR302(
        long account, long character, Cn115DungeonEntry selection,
        string pvfFingerprint, string rulesHash)
        => JsonSerializer.SerializeToUtf8Bytes(new OrdinarySoloPayloadR302(
            1, "cn110-ordinary-solo-r302", account, character, selection,
            pvfFingerprint, rulesHash,
            CapturePaidDungeonR159(account, character, selection.Mode, selection.Practice, rulesHash)));

    internal static OrdinarySoloIdentityR302 InspectOrdinarySoloR302(byte[] bytes)
    {
        OrdinarySoloPayloadR302 payload = ReadOrdinarySoloR302(bytes);
        return new(payload.Account, payload.Character, payload.Selection,
            payload.PvfFingerprint, payload.RulesHash);
    }

    internal static QuestAdventureState RestoreOrdinarySoloR302(
        SavedAdventure saved, long account, long character, Cn115DungeonEntry selection,
        string pvfFingerprint, string rulesHash)
    {
        OrdinarySoloPayloadR302 payload = ReadOrdinarySoloR302(saved.Payload);
        if (payload.Account != account || payload.Character != character ||
            payload.Selection != selection || payload.PvfFingerprint != pvfFingerprint ||
            payload.RulesHash != rulesHash)
            throw new InvalidDataException("R302 ordinary solo identity changed");
        return RestorePaidDungeonR159(
            new SavedAdventure(saved.RunId, saved.Revision, payload.State, saved.Closed),
            account, character, selection, rulesHash);
    }

    internal static bool IsOrdinarySoloR302(byte[] bytes)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(bytes);
            return document.RootElement.TryGetProperty("Version", out JsonElement version) && version.GetInt32() == 1 &&
                document.RootElement.TryGetProperty("Kind", out JsonElement kind) &&
                kind.GetString() == "cn110-ordinary-solo-r302";
        }
        catch (JsonException) { return false; }
    }

    private static OrdinarySoloPayloadR302 ReadOrdinarySoloR302(byte[] bytes)
    {
        OrdinarySoloPayloadR302 payload;
        try
        {
            payload = JsonSerializer.Deserialize<OrdinarySoloPayloadR302>(bytes)
                ?? throw new InvalidDataException("Missing R302 ordinary solo snapshot");
        }
        catch (JsonException ex) { throw new InvalidDataException("Invalid R302 ordinary solo snapshot", ex); }
        if (payload.Version != 1 || payload.Kind != "cn110-ordinary-solo-r302" ||
            payload.PvfFingerprint.Length != 64 || payload.RulesHash.Length != 64 ||
            payload.State == null || payload.State.Length == 0)
            throw new InvalidDataException("Unsupported R302 ordinary solo snapshot");
        return payload;
    }
}

#nullable enable
using System;
using System.IO;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class QuestAdventureState
{
    internal sealed record Cn110BoostUpIdentityR246(
        long Account, long Character, Cn115DungeonEntry Selection,
        string TrainingRun, string TrainingFingerprint, string RulesHash);

    private sealed record Cn110BoostUpPayloadR246(
        int Version, string Kind, long Account, long Character,
        Cn115DungeonEntry Selection, string TrainingRun,
        string TrainingFingerprint, string RulesHash, byte[] State);

    internal byte[] CaptureBoostUpR246(
        long account, long character, Cn115DungeonEntry selection,
        BoostUpTrainingState training, string rulesHash) =>
        JsonSerializer.SerializeToUtf8Bytes(new Cn110BoostUpPayloadR246(
            1, "cn110-boost-up-r246", account, character, selection,
            training.Run, training.Fingerprint, rulesHash,
            CapturePaidDungeonR159(account, character, selection.Mode, selection.Practice, rulesHash)));

    internal static Cn110BoostUpIdentityR246 InspectBoostUpR246(byte[] bytes)
    {
        Cn110BoostUpPayloadR246 payload = ReadBoostUpR246(bytes);
        return new(payload.Account, payload.Character, payload.Selection,
            payload.TrainingRun, payload.TrainingFingerprint, payload.RulesHash);
    }

    internal static QuestAdventureState RestoreBoostUpR246(
        SavedAdventure saved, long account, long character,
        Cn115DungeonEntry selection, string trainingRun,
        string trainingFingerprint, string rulesHash)
    {
        Cn110BoostUpPayloadR246 payload = ReadBoostUpR246(saved.Payload);
        if (payload.Account != account || payload.Character != character ||
            payload.Selection != selection || payload.TrainingRun != trainingRun ||
            payload.TrainingFingerprint != trainingFingerprint || payload.RulesHash != rulesHash)
            throw new InvalidDataException("R246 BoostUp snapshot identity changed");

        return RestorePaidDungeonR159(
            new SavedAdventure(saved.RunId, saved.Revision, payload.State, saved.Closed),
            account, character, selection, rulesHash);
    }

    internal static bool IsBoostUpR246(byte[] bytes)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(bytes);
            return document.RootElement.TryGetProperty("Version", out JsonElement version) && version.GetInt32() == 1 &&
                document.RootElement.TryGetProperty("Kind", out JsonElement kind) && kind.GetString() == "cn110-boost-up-r246";
        }
        catch (JsonException) { return false; }
    }

    private static Cn110BoostUpPayloadR246 ReadBoostUpR246(byte[] bytes)
    {
        try
        {
            Cn110BoostUpPayloadR246 payload = JsonSerializer.Deserialize<Cn110BoostUpPayloadR246>(bytes)
                ?? throw new InvalidDataException("Missing R246 BoostUp snapshot");
            if (payload.Version != 1 || payload.Kind != "cn110-boost-up-r246" ||
                payload.State == null || payload.State.Length == 0)
                throw new InvalidDataException("Unsupported R246 BoostUp snapshot");
            return payload;
        }
        catch (JsonException ex) { throw new InvalidDataException("Invalid R246 BoostUp snapshot", ex); }
    }
}

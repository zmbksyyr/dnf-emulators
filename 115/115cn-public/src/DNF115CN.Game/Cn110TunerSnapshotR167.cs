#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class QuestAdventureState
{
    internal sealed record Cn110TunerOwnerR167(long Account, long Character, byte Seat);
    internal sealed record Cn110TunerDeathR167(int Room, int Layer, ushort Actor, byte[] Body);
    internal sealed record Cn110TunerIdentityR167(
        long Account,
        long Character,
        byte Seat,
        uint Dungeon,
        byte Difficulty,
        string PvfFingerprint,
        string RulesHash,
        byte[] Selection,
        Cn110TunerOwnerR167[] Roster,
        DateTimeOffset? TouchedAt = null);

    private sealed record Cn110TunerPayloadR167(
        int Version,
        string Kind,
        long Account,
        long Character,
        byte Seat,
        uint Dungeon,
        byte Difficulty,
        string PvfFingerprint,
        string RulesHash,
        byte[] Selection,
        Cn110TunerOwnerR167[] Roster,
        Cn110TunerDeathR167[] TeamDeaths,
        byte[] State,
        long? TouchedUnixMilliseconds = null,
        Cn115EndkeeperOmen.OmenDecision? EndkeeperOmen = null,
        bool EndkeeperOmenCommitted = false,
        bool BoundaryHiddenSelected = false,
        int BoundaryHiddenPart = -1,
        int BoundaryHiddenSet = -1);

    internal byte[] CaptureTunerR167(
        long account,
        long character,
        byte seat,
        string pvfFingerprint,
        string rulesHash,
        byte[] selection,
        IReadOnlyList<Cn110TunerOwnerR167> roster,
        IReadOnlyList<Cn110TunerDeathR167> teamDeaths,
        long? touchedUnixMilliseconds = null)
    {
        byte[] state = CapturePaidDungeonR159(account, character, 0, false, rulesHash);
        return JsonSerializer.SerializeToUtf8Bytes(new Cn110TunerPayloadR167(
            1,
            "cn110-tuner-r167",
            account,
            character,
            seat,
            Profile.Id,
            Profile.Difficulty,
            pvfFingerprint,
            rulesHash,
            (byte[])selection.Clone(),
            roster.OrderBy(owner => owner.Seat).ThenBy(owner => owner.Character).ToArray(),
            teamDeaths.OrderBy(death => death.Room).ThenBy(death => death.Layer)
                .ThenBy(death => death.Actor).ToArray(),
            state,
            touchedUnixMilliseconds,
            EndkeeperOmen,
            EndkeeperOmenCommitted,
            BoundaryHiddenSelected,
            BoundaryHiddenPart,
            BoundaryHiddenSet));
    }

    internal static QuestAdventureState RestoreTunerR167(
        SavedAdventure saved,
        long account,
        long character,
        Cn115DungeonEntry selection,
        string pvfFingerprint,
        string rulesHash,
        out Cn110TunerIdentityR167 identity,
        out Cn110TunerDeathR167[] teamDeaths)
    {
        Cn110TunerPayloadR167 payload = ReadTunerR167(saved.Payload);
        if (payload.Account != account || payload.Character != character ||
            payload.Dungeon != selection.Dungeon || payload.Difficulty != selection.Difficulty ||
            payload.PvfFingerprint != pvfFingerprint || payload.RulesHash != rulesHash ||
            payload.Seat > 3 || payload.Selection.Length == 0 ||
            payload.Roster.Length is < 1 or > 4 ||
            payload.Roster.Select(owner => owner.Seat).Distinct().Count() != payload.Roster.Length ||
            payload.Roster.Select(owner => (owner.Account, owner.Character)).Distinct().Count() != payload.Roster.Length ||
            !payload.Roster.Any(owner => owner.Account == account && owner.Character == character && owner.Seat == payload.Seat) ||
            payload.TeamDeaths.Any(death => death.Room < 0 || death.Layer < -1 ||
                death.Actor == 0 || death.Body == null || death.Body.Length == 0 || death.Body.Length > 65536))
            throw new InvalidDataException("R167 tuner snapshot does not match this admission");

        identity = new(account, character, payload.Seat, payload.Dungeon, payload.Difficulty,
            payload.PvfFingerprint, payload.RulesHash, payload.Selection, payload.Roster,
            payload.TouchedUnixMilliseconds is long touchedMs ? DateTimeOffset.FromUnixTimeMilliseconds(touchedMs) : null);
        teamDeaths = payload.TeamDeaths;
        QuestAdventureState restored = RestorePaidDungeonR159(
            new SavedAdventure(saved.RunId, saved.Revision, payload.State, saved.Closed),
            account,
            character,
            selection,
            rulesHash);
        restored.EndkeeperOmen = payload.EndkeeperOmen;
        restored.EndkeeperOmenCommitted = payload.EndkeeperOmenCommitted;
        restored.BoundaryHiddenSelected = payload.BoundaryHiddenSelected;
        restored.BoundaryHiddenPart = payload.BoundaryHiddenPart;
        restored.BoundaryHiddenSet = payload.BoundaryHiddenSet;
        return restored;
    }

    internal static bool IsTunerR167(byte[] payload)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(payload);
            return document.RootElement.TryGetProperty("Version", out JsonElement version) && version.GetInt32() == 1 &&
                document.RootElement.TryGetProperty("Kind", out JsonElement kind) && kind.GetString() == "cn110-tuner-r167";
        }
        catch (JsonException) { return false; }
    }

    internal static Cn110TunerIdentityR167 InspectTunerR167(byte[] bytes)
    {
        Cn110TunerPayloadR167 payload = ReadTunerR167(bytes);
        return new(payload.Account, payload.Character, payload.Seat, payload.Dungeon, payload.Difficulty,
            payload.PvfFingerprint, payload.RulesHash, payload.Selection, payload.Roster,
            payload.TouchedUnixMilliseconds is long touchedMs ? DateTimeOffset.FromUnixTimeMilliseconds(touchedMs) : null);
    }

    private static Cn110TunerPayloadR167 ReadTunerR167(byte[] bytes)
    {
        Cn110TunerPayloadR167 payload;
        try { payload = JsonSerializer.Deserialize<Cn110TunerPayloadR167>(bytes)
            ?? throw new InvalidDataException("Missing R167 tuner snapshot"); }
        catch (JsonException ex) { throw new InvalidDataException("Invalid R167 tuner snapshot", ex); }
        if (payload.Version != 1 || payload.Kind != "cn110-tuner-r167" || payload.Roster == null ||
            payload.TeamDeaths == null || payload.Selection == null || payload.State == null)
            throw new InvalidDataException("Unsupported R167 tuner snapshot");
        return payload;
    }
}

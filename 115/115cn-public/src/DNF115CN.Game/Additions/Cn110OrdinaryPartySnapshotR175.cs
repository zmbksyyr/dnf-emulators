#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class QuestAdventureState
{
    internal sealed record Cn110OrdinaryPartyOwnerR175(long Account, long Character, byte Seat);
    internal sealed record Cn110OrdinaryPartyDeathR175(int Room, int Layer, ushort Actor, byte[] Body);
    internal sealed record Cn110OrdinaryPartyIdentityR175(
        long Account, long Character, byte Seat, uint Dungeon, ushort Quest, byte Difficulty,
        byte Server, byte Channel, long Leader, PartyCn115.CreateRequest Options,
        string PvfFingerprint, string RulesHash, byte[] Selection,
        Cn110OrdinaryPartyOwnerR175[] Roster);

    private sealed record Cn110OrdinaryPartyPayloadR175(
        int Version, string Kind, long Account, long Character, byte Seat,
        uint Dungeon, ushort Quest, byte Difficulty, byte Server, byte Channel, long Leader,
        PartyCn115.CreateRequest Options, string PvfFingerprint, string RulesHash,
        byte[] Selection, Cn110OrdinaryPartyOwnerR175[] Roster,
        Cn110OrdinaryPartyDeathR175[] TeamDeaths, byte[] State,
        byte[]? StoryOverlayR327 = null);

    internal byte[] CaptureOrdinaryPartyR175(
        long account, long character, byte seat, byte server, byte channel, long leader,
        PartyCn115.CreateRequest options, string pvfFingerprint, string rulesHash, byte[] selection,
        Cn110OrdinaryPartyOwnerR175[] roster, Cn110OrdinaryPartyDeathR175[] deaths,
        byte[]? storyOverlayR327)
        => JsonSerializer.SerializeToUtf8Bytes(new Cn110OrdinaryPartyPayloadR175(
            1, "cn110-ordinary-party-r175", account, character, seat,
            Profile.Id, Profile.Quest, Profile.Difficulty, server, channel, leader, options,
            pvfFingerprint, rulesHash, (byte[])selection.Clone(), roster, deaths,
            CapturePaidDungeonR159(account, character, 0, Profile.IsPractice, rulesHash),
            storyOverlayR327));

    internal static Cn110OrdinaryPartyIdentityR175 InspectOrdinaryPartyR175(byte[] bytes)
    {
        Cn110OrdinaryPartyPayloadR175 payload = ReadOrdinaryPartyR175(bytes);
        return new(payload.Account, payload.Character, payload.Seat, payload.Dungeon, payload.Quest,
            payload.Difficulty, payload.Server, payload.Channel, payload.Leader, payload.Options,
            payload.PvfFingerprint, payload.RulesHash, payload.Selection, payload.Roster);
    }

    internal static QuestAdventureState RestoreOrdinaryPartyR175(
        SavedAdventure saved, long account, long character, Cn115DungeonEntry selection,
        string pvfFingerprint, string rulesHash,
        out Cn110OrdinaryPartyIdentityR175 identity,
        out Cn110OrdinaryPartyDeathR175[] deaths,
        out byte[]? storyOverlayR327)
    {
        Cn110OrdinaryPartyPayloadR175 payload = ReadOrdinaryPartyR175(saved.Payload);
        if (payload.Account != account || payload.Character != character || payload.Seat > 3 ||
            payload.Dungeon != selection.Dungeon || payload.Quest != selection.Quest ||
            payload.Difficulty != selection.Difficulty || payload.PvfFingerprint != pvfFingerprint ||
            payload.RulesHash != rulesHash || payload.Options.Capacity is < 2 or > 4 ||
            payload.Options.SlotFilters.Length != 8 || payload.Roster.Length is < 2 or > 4 ||
            payload.Roster.Select(owner => owner.Seat).Distinct().Count() != payload.Roster.Length ||
            payload.Roster.Select(owner => (owner.Account, owner.Character)).Distinct().Count() != payload.Roster.Length ||
            !payload.Roster.Any(owner => owner.Account == account && owner.Character == character && owner.Seat == payload.Seat) ||
            !payload.Roster.Any(owner => owner.Character == payload.Leader) ||
            payload.TeamDeaths.Any(death => death.Room < 0 || death.Layer < -1 || death.Actor == 0 ||
                death.Body == null || death.Body.Length == 0 || death.Body.Length > 65536))
            throw new InvalidDataException("R175 ordinary party snapshot does not match this entry");
        identity = new(payload.Account, payload.Character, payload.Seat, payload.Dungeon, payload.Quest,
            payload.Difficulty, payload.Server, payload.Channel, payload.Leader, payload.Options,
            payload.PvfFingerprint, payload.RulesHash, payload.Selection, payload.Roster);
        deaths = payload.TeamDeaths;
        storyOverlayR327 = payload.StoryOverlayR327;
        return RestorePaidDungeonR159(new SavedAdventure(saved.RunId, saved.Revision, payload.State, saved.Closed),
            account, character, selection, rulesHash);
    }

    internal static bool IsOrdinaryPartyR175(byte[] bytes)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(bytes);
            return document.RootElement.TryGetProperty("Version", out JsonElement version) && version.GetInt32() == 1 &&
                document.RootElement.TryGetProperty("Kind", out JsonElement kind) && kind.GetString() == "cn110-ordinary-party-r175";
        }
        catch (JsonException) { return false; }
    }

    private static Cn110OrdinaryPartyPayloadR175 ReadOrdinaryPartyR175(byte[] bytes)
    {
        Cn110OrdinaryPartyPayloadR175 payload;
        try { payload = JsonSerializer.Deserialize<Cn110OrdinaryPartyPayloadR175>(bytes)
            ?? throw new InvalidDataException("Missing R175 ordinary party snapshot"); }
        catch (JsonException ex) { throw new InvalidDataException("Invalid R175 ordinary party snapshot", ex); }
        if (payload.Version != 1 || payload.Kind != "cn110-ordinary-party-r175" || payload.Options == null ||
            payload.Selection == null || payload.Roster == null || payload.TeamDeaths == null || payload.State == null ||
            payload.StoryOverlayR327 is { Length: > 1048576 })
            throw new InvalidDataException("Unsupported R175 ordinary party snapshot");
        return payload;
    }
}

#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class QuestTournamentRun
{
    internal sealed record SnapshotR254(
        TournamentParticipant[][] Rounds, TournamentCard[][] Cards, uint Seed,
        int CompletedRounds, uint RewardExperience, bool CardsOpened, int[] Selected);

    private QuestTournamentRun(SnapshotR254 saved)
    {
        if (saved.Rounds.Length != 4 || saved.Rounds.Select(r => r.Length).ToArray() is not [16, 8, 4, 2] ||
            saved.Cards.Length != 2 || saved.Cards.Any(cards => cards.Length != 2) ||
            saved.CompletedRounds is < 0 or > 4 || saved.Selected.Length != 2 ||
            saved.Selected.Any(index => index is < -1 or > 1))
            throw new InvalidDataException("Invalid R254 tournament snapshot");
        Rounds = saved.Rounds.Select(round => round.ToArray()).ToArray();
        Cards = saved.Cards.Select(cards => cards.ToArray()).ToArray();
        Seed = saved.Seed;
        CompletedRounds = saved.CompletedRounds;
        RewardExperience = saved.RewardExperience;
        CardsOpened = saved.CardsOpened;
        Array.Copy(saved.Selected, Selected, 2);
    }

    internal SnapshotR254 CaptureR254() => new(
        Rounds.Select(round => round.ToArray()).ToArray(),
        Cards.Select(cards => cards.ToArray()).ToArray(), Seed, CompletedRounds,
        RewardExperience, CardsOpened, Selected.ToArray());

    internal static QuestTournamentRun RestoreR254(SnapshotR254 saved) => new(saved);
}

public sealed partial class QuestAdventureState
{
    internal sealed record TournamentIdentityR254(
        long Account, long Character, Cn115DungeonEntry Selection, string RulesHash);
    private sealed record TournamentPayloadR254(
        int Version, string Kind, long Account, long Character,
        Cn115DungeonEntry Selection, string RulesHash,
        QuestTournamentRun.SnapshotR254 Tournament, byte[] State);

    internal byte[] CaptureTournamentR254(long account, long character,
        Cn115DungeonEntry selection, string rulesHash)
    {
        QuestTournamentRun tournament = Tournament
            ?? throw new InvalidDataException("Missing tournament runtime");
        return JsonSerializer.SerializeToUtf8Bytes(new TournamentPayloadR254(
            1, "cn110-tournament-r254", account, character, selection, rulesHash,
            tournament.CaptureR254(),
            CapturePaidDungeonR159(account, character, selection.Mode, selection.Practice, rulesHash)));
    }

    internal static TournamentIdentityR254 InspectTournamentR254(byte[] bytes)
    {
        TournamentPayloadR254 payload = ReadTournamentR254(bytes);
        return new(payload.Account, payload.Character, payload.Selection, payload.RulesHash);
    }

    internal static QuestAdventureState RestoreTournamentR254(SavedAdventure saved,
        long account, long character, Cn115DungeonEntry selection, string rulesHash)
    {
        TournamentPayloadR254 payload = ReadTournamentR254(saved.Payload);
        if (payload.Account != account || payload.Character != character ||
            payload.Selection != selection || payload.RulesHash != rulesHash)
            throw new InvalidDataException("R254 tournament identity changed");
        QuestAdventureState run = RestorePaidDungeonR159(
            new SavedAdventure(saved.RunId, saved.Revision, payload.State, saved.Closed),
            account, character, selection, rulesHash);
        run.Tournament = QuestTournamentRun.RestoreR254(payload.Tournament);
        return run;
    }

    internal static bool IsTournamentR254(byte[] bytes)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(bytes);
            return document.RootElement.TryGetProperty("Version", out JsonElement version) && version.GetInt32() == 1 &&
                document.RootElement.TryGetProperty("Kind", out JsonElement kind) && kind.GetString() == "cn110-tournament-r254";
        }
        catch (JsonException) { return false; }
    }

    private static TournamentPayloadR254 ReadTournamentR254(byte[] bytes)
    {
        try
        {
            TournamentPayloadR254 payload = JsonSerializer.Deserialize<TournamentPayloadR254>(bytes)
                ?? throw new InvalidDataException("Missing R254 tournament snapshot");
            if (payload.Version != 1 || payload.Kind != "cn110-tournament-r254" ||
                payload.Tournament == null || payload.State == null || payload.State.Length == 0)
                throw new InvalidDataException("Unsupported R254 tournament snapshot");
            return payload;
        }
        catch (JsonException ex) { throw new InvalidDataException("Invalid R254 tournament snapshot", ex); }
    }
}

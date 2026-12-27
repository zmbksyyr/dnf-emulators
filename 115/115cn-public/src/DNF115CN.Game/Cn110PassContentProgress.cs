using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115PassEvents
{
    private const int ContentPassLedgerEvent = 65534;
    private const string ContentPassLedgerEdition = "cn110-pass-content-v1";

    public const int ConquestMission = 109;
    public const int Legion115Mission = 112;
    public const int Raid115Mission = 113;

    private static bool IsConquestContent(string content) => content is
        "subjugation" or "moon-lake" or "apostate-castle" or "final-trial" or
        "azure-main" or "temple-of-death" or "grand-turtle-library" or "unshackled-nightmare";

    private static bool IsLegion115Content(string content) => content is
        "legion" or Cn110LegionTerminalCompletionR57.Venus or Cn110LegionTerminalCompletionR57.Apocalypse;

    private static bool IsLegacyLegionContent(string content) => content is
        Cn110LegionTerminalCompletionR57.Ispins or Cn110LegionTerminalCompletionR57.DimensionCloister or
        Cn110LegionTerminalCompletionR57.DuskyIsland or Cn110LegionTerminalCompletionR57.ForestNormal or
        Cn110LegionTerminalCompletionR57.ForestHard;

    private static bool IsRaid115Content(string content) => content == "raid";

    private static bool PassContent(string content) =>
        content == Cn110PassOrdinaryReceiptR69.Content || content is
            "deep-abyss" or "watcher" or "arbitrator" ||
        IsConquestContent(content) || IsLegion115Content(content) ||
        IsLegacyLegionContent(content) || IsRaid115Content(content);

    public Task RecordDungeonAsync(GameConnectionState connection, CharacterRecord character,
        QuestAdventureState state, CancellationToken ct)
    {
        if (state.Subjugation is not null)
            return RecordContentAsync(connection, character, "subjugation", state.RunId, ct);
        if (state.Abyss is not null || state.Wisdom is not null)
            return RecordContentAsync(connection, character, "deep-abyss", state.RunId, ct);
        if (Cn110PassOrdinaryReceiptR69.Eligible(state.Profile, RecommendedMinimumLevel))
            return RecordContentAsync(connection, character, Cn110PassOrdinaryReceiptR69.Content, state.RunId, ct);
        return Task.CompletedTask;
    }

    public async Task RecordContentAsync(GameConnectionState connection, CharacterRecord character,
        string content, string run, CancellationToken ct)
    {
        if (!PassContent(content)) return;
        PvfPassEvent? pass = ActivePass();
        if (pass is null) return;
        if (string.IsNullOrWhiteSpace(run) || run.Length > 128)
            throw new ArgumentException("Invalid pass content receipt", nameof(run));

        string key = $"{content}:{character.Id}:{run}";
        string fingerprint = $"{character.AccountId}:{character.Id}:{content}:{run}";
        long before = Load(character.AccountId, pass).State.Exp;
        bool counted = false;
        var grant = new ActivityStateGrant(pass.Event, pass.Edition, json =>
        {
            State state = json is null
                ? new State()
                : JsonSerializer.Deserialize<State>(json, Json) ?? new State();
            Roll(state, pass);
            counted = Advance(state, pass, DungeonMission, 1L);
            if (IsConquestContent(content))
                counted |= Advance(state, pass, ConquestMission, 1L);
            if (IsLegion115Content(content))
                counted |= Advance(state, pass, Legion115Mission, 1L);
            if (IsRaid115Content(content))
                counted |= Advance(state, pass, Raid115Mission, 1L);
            counted |= Observe(state, pass, character.AccountId, character.Id).Advanced;
            return JsonSerializer.Serialize(state, Json);
        });

        long nowR840 = Clock.GetUtcNow().ToUnixTimeSeconds();
        ActivityClaimStatus receipt = store.ClaimAndApply(
            character.AccountId, character.Id,
            ContentPassLedgerEvent, ContentPassLedgerEdition,
            key, fingerprint, grant, nowR840);
        if (receipt is not (ActivityClaimStatus.Applied or ActivityClaimStatus.Replayed)) return;

        if (receipt == ActivityClaimStatus.Applied && counted)
            log.Write(ProtocolLogLevel.Info, "ACTIVITY",
                $"event{pass.Event} {content} completion counted", connection.ConnectionId);

        int projectionStageR840 = store.ProjectionStageR440(character.AccountId, character.Id,
            pass.Event, pass.Edition, key);
        State savedR840 = Load(character.AccountId, pass).State;
        if (projectionStageR840 < 1)
        {
            await SendStateAsync(connection, pass, savedR840, ct);
            store.AdvanceProjectionR820(character.AccountId, character.Id,
                pass.Event, pass.Edition, key, 1, nowR840);
        }
        if (projectionStageR840 < 2)
        {
            await SendMissionsAsync(connection, pass, savedR840, ct);
            store.AdvanceProjectionR820(character.AccountId, character.Id,
                pass.Event, pass.Edition, key, 2, nowR840);
        }
        if (projectionStageR840 < 3)
        {
            await SendRewardsAsync(connection, pass, savedR840, ct);
            store.AdvanceProjectionR820(character.AccountId, character.Id,
                pass.Event, pass.Edition, key, 3, nowR840);
        }
        store.CompleteProjectionR440(character.AccountId, character.Id,
            pass.Event, pass.Edition, key, 3);
    }
}

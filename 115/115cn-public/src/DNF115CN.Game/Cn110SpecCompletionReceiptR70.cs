using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115SpecEvents
{
    private const int SpecCompletionLedgerEvent = 65533;
    private const string SpecCompletionLedgerEdition = "cn110-spec-completion-v1";

    public async Task RecordCompletionAsync(
        GameConnectionState connection,
        CharacterRecord character,
        string mission,
        int[] values,
        string content,
        string run,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(content) || content.Length > 48 ||
            string.IsNullOrWhiteSpace(run) || run.Length > 128)
            throw new ArgumentException("Invalid spec completion receipt");

        foreach (PvfSpecEventScript script in Active())
        {
            if (character.Level < script.LevelLimit ||
                !script.Specs.Any(spec => spec.Mission == mission))
                continue;

            long now = Now;
            string key = $"{script.Event}:{content}:{character.Id}:{run}";
            string fingerprint = Convert.ToHexString(SHA256.HashData(
                JsonSerializer.SerializeToUtf8Bytes(new
                {
                    character.AccountId,
                    character.Id,
                    script.Event,
                    script.Edition,
                    mission,
                    values,
                    content,
                    run
                })));
            bool advanced = false;
            var grant = new ActivityStateGrant(script.Event, script.Edition, json =>
            {
                State state = json is null
                    ? new State()
                    : JsonSerializer.Deserialize<State>(json, Json) ?? new State();
                advanced = Advance(script, state, character, mission, values, now);
                return advanced ? JsonSerializer.Serialize(state, Json) : null;
            });

            ActivityClaimStatus status = store.ClaimAndApply(
                character.AccountId, character.Id,
                SpecCompletionLedgerEvent, SpecCompletionLedgerEdition,
                key, fingerprint, grant, now);
            if (status is not (ActivityClaimStatus.Applied or ActivityClaimStatus.Replayed))
                continue;

            if (status == ActivityClaimStatus.Applied && advanced)
                log.Write(ProtocolLogLevel.Info, "ACTIVITY",
                    $"event{script.Event} {mission} completion {content}:{run} advanced",
                    connection.ConnectionId);

            int projectionStageR840 = store.ProjectionStageR440(character.AccountId, character.Id,
                script.Event, script.Edition, key);
            State saved = Load(character.AccountId, script).State;
            if (projectionStageR840 < 1)
            {
                await SendListsAsync(connection, character, script, saved, account: true, ct);
                store.AdvanceProjectionR820(character.AccountId, character.Id,
                    script.Event, script.Edition, key, 1, now);
            }
            bool characterProjectionR840 = script.Window != PvfSpecWindow.Light &&
                script.Specs.Any(spec => spec.Character);
            if (characterProjectionR840 && projectionStageR840 < 2)
            {
                await SendListsAsync(connection, character, script, saved, account: false, ct);
                store.AdvanceProjectionR820(character.AccountId, character.Id,
                    script.Event, script.Edition, key, 2, now);
            }
            store.CompleteProjectionR440(character.AccountId, character.Id,
                script.Event, script.Edition, key, characterProjectionR840 ? 2 : 1);
        }
    }
}

using System;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115ActivityEvents
{
    internal static string CompletionProjectionKeyR840(CharacterRecord character, string content, string run)
        => $"{content}:{character.Id}:{run}";

    internal int CompletionProjectionStageR840(CharacterRecord character, string content, string run)
        => store.ProjectionStageR440(character.AccountId, character.Id,
            ContentCompletionLedgerEvent, ContentCompletionLedgerEdition,
            CompletionProjectionKeyR840(character, content, run));

    internal void AdvanceCompletionProjectionR840(CharacterRecord character, string content, string run,
        int stage)
        => store.AdvanceProjectionR820(character.AccountId, character.Id,
            ContentCompletionLedgerEvent, ContentCompletionLedgerEdition,
            CompletionProjectionKeyR840(character, content, run), stage, Now);

    internal bool CompleteCompletionProjectionR840(CharacterRecord character, string content, string run,
        int requiredStage)
        => store.CompleteProjectionR440(character.AccountId, character.Id,
            ContentCompletionLedgerEvent, ContentCompletionLedgerEdition,
            CompletionProjectionKeyR840(character, content, run), requiredStage);
}

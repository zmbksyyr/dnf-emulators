using System;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115ActivityEvents
{
    private const int ContentCompletionLedgerEvent = 65535;
    private const string ContentCompletionLedgerEdition = "cn110-content-completion-v1";

    public ActivityClaimStatus ClaimContentCompletion(CharacterRecord character, string content, string run)
    {
        if (string.IsNullOrWhiteSpace(content) || content.Length > 48 || string.IsNullOrWhiteSpace(run) || run.Length > 128)
            throw new ArgumentException("Invalid content completion receipt");
        string key = CompletionProjectionKeyR840(character, content, run);
        string fingerprint = $"{character.AccountId}:{character.Id}:{content}:{run}";
        for (int attempt = 0; attempt < 3; attempt++)
        {
            ActivityEventRecord? current = store.Find(character.AccountId, ContentCompletionLedgerEvent);
            long revision = current?.Edition == ContentCompletionLedgerEdition ? current.Revision : 0;
            ActivityClaimStatus status = store.Claim(character.AccountId, character.Id,
                ContentCompletionLedgerEvent, ContentCompletionLedgerEdition, revision, "{}", key, fingerprint,
                mail: null, Now);
            if (status != ActivityClaimStatus.Stale) return status;
        }
        return ActivityClaimStatus.Stale;
    }
}

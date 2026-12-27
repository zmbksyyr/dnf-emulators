#nullable enable
using System;
using System.IO;
using System.Text;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115LegacyRaidPreparation
{
    private bool ConfirmLegacyProgressCommitR310(RaidRun run, GameConnectionState connection)
    {
        if (connection.Session.AccountId is not long account ||
            connection.Session.SelectedCharacterId is not long character)
            return false;
        int phase = run.PhaseIndex;
        string digest = run.ProgressRewardDigestR310(phase);
        if (digest.Length == 0) return false;
        if (run.ProgressCommittedR310(account, character, phase, digest)) return true;
        string id = run.Id.ToString("N");
        string key = $"legacy-progress-r310:{character}:{phase}:{digest}";
        byte[] identity = Encoding.UTF8.GetBytes($"{id}|{run.RaidType}|{account}|{character}|{phase}|{digest}");
        try
        {
            bool committed = runs.Execute(new SpecialDungeonOwner(account, character), id,
                key, identity, Clock.GetUtcNow(), next =>
                {
                    if (!next.ConfirmProgressCommitR310(account, character, phase, digest))
                        throw new InvalidDataException("Legacy raid progress settlement changed");
                    return new LegacyRaidRunStore.Transition([1], Array.Empty<SpecialDungeonEconomy>());
                }) is not null;
            if (committed) run.ConfirmProgressCommitR310(account, character, phase, digest);
            return committed;
        }
        catch (InvalidDataException) { return false; }
    }
}

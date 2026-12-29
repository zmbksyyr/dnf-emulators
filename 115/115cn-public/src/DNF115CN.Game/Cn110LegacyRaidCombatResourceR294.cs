#nullable enable
using System;
using System.IO;
using System.Text;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115LegacyRaidPreparation
{
    private bool ConfirmLegacyCombatResourceR294(RaidRun run, GameConnectionState connection)
    {
        long? account = connection.Session.AccountId;
        long? character = connection.Session.SelectedCharacterId;
        if (!account.HasValue || !character.HasValue ||
            run.State is not (RaidRun.Status.Fighting or RaidRun.Status.Intermission) ||
            run.Find(character.Value) is not { } member || member.Account != account ||
            member.Connection != connection.ConnectionId || member.Expired || member.DisconnectedAt.HasValue)
            return false;
        string digest = run.CombatResourceDigestR294(character.Value);
        if (run.CombatResourceDeliveredR294(account.Value, character.Value, run.PhaseIndex,
                process, connection.ConnectionId, digest)) return true;
        string id = run.Id.ToString("N");
        byte[] identity = Encoding.UTF8.GetBytes($"{id}|{account}|{character}|{run.RaidType}|{run.PhaseIndex}|{process}|{connection.ConnectionId}|{digest}");
        string operation = Cn110RaidReceiptKey.Key("lcr294", identity);
        var owner = new SpecialDungeonOwner(account.Value, character.Value);
        try
        {
            bool committed = runs.Execute(owner, id, operation, identity, Clock.GetUtcNow(), next =>
            {
                if (!next.ConfirmCombatResourceR294(account.Value, character.Value, run.PhaseIndex,
                        process, connection.ConnectionId, digest))
                    throw new InvalidDataException("Legacy combat-resource generation changed");
                return new LegacyRaidRunStore.Transition([1], Array.Empty<SpecialDungeonEconomy>());
            }) is not null;
            if (committed)
                run.ConfirmCombatResourceR294(account.Value, character.Value, run.PhaseIndex,
                    process, connection.ConnectionId, digest);
            return committed;
        }
        catch (InvalidDataException) { return false; }
    }
}

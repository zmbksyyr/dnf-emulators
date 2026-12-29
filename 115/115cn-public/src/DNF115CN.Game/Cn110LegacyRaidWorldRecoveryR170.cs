#nullable enable
using System;
using System.IO;
using System.Text;
using DNF115CN.Game.Sessions;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Commits a restart-safe, per-recipient confirmation only after the existing
/// PVF-selected legacy raid projection has completed.  It adds no wire shape.
/// </summary>
public sealed partial class Cn115LegacyRaidPreparation
{
    private bool ConfirmLegacyWorldR170(RaidRun run, GameConnectionState connection)
    {
        long? account = connection.Session.AccountId;
        long? character = connection.Session.SelectedCharacterId;
        if (!account.HasValue || !character.HasValue || run.Phase is null ||
            run.State is not (RaidRun.Status.Fighting or RaidRun.Status.Intermission))
            return false;

        string id = run.Id.ToString("N");
        string digest = run.WorldDigestR170();
        if (run.WorldDeliveryDeliveredR170(account.Value, character.Value, run.PhaseIndex,
                process, connection.ConnectionId, digest))
            return true;
        byte[] identity = Encoding.UTF8.GetBytes(
            $"{id}|{account}|{character}|{run.PhaseIndex}|{process}|{connection.ConnectionId}|{digest}");
        string operation = Cn110RaidReceiptKey.Key("lwr170", identity);
        var owner = new SpecialDungeonOwner(account.Value, character.Value);
        try
        {
            return runs.Execute(owner, id, operation, identity, Clock.GetUtcNow(), next =>
            {
                if (!next.ConfirmWorldDeliveryR170(account.Value, character.Value, run.PhaseIndex,
                        process, connection.ConnectionId, digest))
                    throw new InvalidDataException("Legacy world delivery generation changed");
                return new LegacyRaidRunStore.Transition([1], Array.Empty<SpecialDungeonEconomy>());
            }) is not null;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }
}

#nullable enable
using System;
using System.IO;
using System.Text;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Persists completion of the existing life/revive/potion projection for one
/// member and one socket generation. No new packet layout is introduced.
/// </summary>
public sealed partial class Cn115RaidPreparation
{
    private bool ConfirmCombatResourcesR172(
        ModernRaidRun run, string id, GameConnectionState connection)
    {
        long? account = connection.Session.AccountId;
        long? character = connection.Session.SelectedCharacterId;
        if (!account.HasValue || !character.HasValue ||
            run.State is not (ModernRaidRun.RunState.Fighting or ModernRaidRun.RunState.Intermission) ||
            !run.Owns(account.Value, character.Value, connection.ConnectionId))
            return false;

        string digest = run.CombatResourceDigestR172(character.Value);
        if (run.CombatResourceDeliveredR172(account.Value, character.Value, run.PhaseIndex,
                process, connection.ConnectionId, digest))
            return true;

        byte[] identity = Encoding.UTF8.GetBytes(
            $"{id}|{account}|{character}|{run.RaidId}|{run.PhaseIndex}|{process}|{connection.ConnectionId}|{digest}");
        string operation = Cn110RaidReceiptKey.Key("rcr172", identity);
        var owner = new SpecialDungeonOwner(account.Value, character.Value);
        try
        {
            return runs.Execute(owner, id, operation, identity, Clock.GetUtcNow(), next =>
            {
                if (!next.ConfirmCombatResourceDeliveryR172(account.Value, character.Value,
                        run.PhaseIndex, process, connection.ConnectionId, digest))
                    throw new InvalidDataException("Raid combat-resource delivery generation changed");
                return new ModernRaidRunStore.Transition([1], Array.Empty<SpecialDungeonEconomy>());
            }) is not null;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }
}

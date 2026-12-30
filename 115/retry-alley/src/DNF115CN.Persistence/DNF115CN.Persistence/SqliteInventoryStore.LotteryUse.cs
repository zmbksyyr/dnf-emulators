using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class SqliteInventoryStore
{
    /// <summary>A lottery source, its costs, rewards, receipt and successful-use participant commit together.</summary>
    public InventoryUseResult? UseLotteryOnceValidated(Action validateNewUse, long account, long character,
        string key, byte[] identity, InventoryItemRecord source,
        IReadOnlyList<EquipmentMaterialConsumption> materials, uint expectedGold, uint goldCost,
        IReadOnlyList<EquipmentSharedConsumption> shared, byte[] response,
        InventoryUseCooldown? cooldown, IReadOnlyList<CashShopDelivery> deliveries,
        IReadOnlyList<EquipmentReplacement> replacements, DevilContractUse? devilUse,
        Action ensureCurrentSelection, InventoryUseOptIn? successfulUse)
    {
        IInventoryUseCommitParticipant? participant = UseCommitParticipant;
        if (successfulUse is not null)
        {
            successfulUse.Validate();
            var paid = materials.Where(m => m.Item.Instance == source.Instance).ToArray();
            if (participant is null || paid.Length != 1 || paid[0].Count != 1
                || paid[0].Item.Item != source.Item || paid[0].Item.Address != source.Address
                || !paid[0].Item.State.AsSpan().SequenceEqual(source.State)
                || !paid[0].Item.Sockets.AsSpan().SequenceEqual(source.Sockets)
                || !paid[0].Item.Auxiliary.AsSpan().SequenceEqual(source.Auxiliary))
                throw new InvalidDataException("Lottery title requires one verified consuming source and a bound participant");
        }
        try
        {
        return EnhanceOnceValidatedProjected(validateNewUse,account,character,key,identity,null,null,
            materials,expectedGold,goldCost,shared,response,cooldown:cooldown,deliveries:deliveries,
            replacements:replacements,devilUse:devilUse,ensureCurrentSelection:ensureCurrentSelection,
            consumeProjectedCommon:true,commitDomain:successfulUse is null?null:(db,tx)=>
            {
                // Lottery changes inventory and wallet only, so this remains the pre-effect actor level/town.
                var fact=ReadUseCommitFact(db,tx,account,character,key,SHA256.HashData(identity),source,successfulUse);
                ApplyUseCommitParticipant(participant!,db,tx,fact);
                return true;
            });
        }
        catch (SqliteException ex)
        {
            throw new InvalidDataException("Lottery transaction failed and did not produce a success receipt", ex);
        }
    }
}

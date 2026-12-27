using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    private static async Task SaveAssetRows(SqliteConnection db,SqliteTransaction tx,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next,CancellationToken token,bool identitiesChecked=false)
    {
        if(before.Items!=next.Items||before.Weapons!=next.Weapons)
            await WriteAssetChanges(db,tx,before,next,token);
        await ValidateStoredAssets(db,tx,token,identitiesChecked);
        RemoveInactiveNativeProtection(db,tx,next);
    }
    private static async Task WriteAssetChanges(SqliteConnection db,SqliteTransaction tx,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next,CancellationToken token)
    {
        var previous=LocalItemRules.All(before).ToDictionary(x=>x.InstanceId);var after=LocalItemRules.All(next).ToDictionary(x=>x.InstanceId);
        int temporary=0;
        foreach(var row in previous.Values)
        {
            string table=AssetTable(row);
            if(!after.TryGetValue(row.InstanceId,out var target) || table!=AssetTable(target))
            {
                // A character/shared owner conversion retains this UID in the destination
                // table below. Both operations remain in the same prepared transaction.
                using var remove=db.StoreCommand();remove.Transaction=tx;
                remove.CommandText=$"DELETE FROM {table} WHERE instance_id=$uid";remove.Parameters.AddWithValue("$uid",row.InstanceId.ToString("N"));
                if(await remove.ExecuteNonQueryAsync(token)!=1)throw new LocalEntryLeaseException();
            }
            else if(after[row.InstanceId].Location!=row.Location || after[row.InstanceId].Slot!=row.Slot)
            {
                if(LocalSharedMaterialRules.IsShared(row))throw new InvalidDataException("Shared material template cannot change its fixed slot");
                // Unique positions are staged only inside this transaction. Rows retain UID/core/detail.
                // No committed/read snapshot permits the internal255 location; a failed stage rolls back.
                using var stage=db.StoreCommand();stage.Transaction=tx;
                stage.CommandText=$"UPDATE {table} SET location=255,slot=$slot WHERE instance_id=$uid";
                stage.Parameters.AddWithValue("$slot",temporary++);stage.Parameters.AddWithValue("$uid",row.InstanceId.ToString("N"));
                if(await stage.ExecuteNonQueryAsync(token)!=1)throw new LocalEntryLeaseException();
            }
        }
        foreach(var row in after.Values)
        {
            if(previous.TryGetValue(row.InstanceId,out var old)&&LocalItemRules.Same(row,old))continue;
            bool weapon=row.Template.Kind==LocalItemKind.Weapon,shared=LocalSharedMaterialRules.IsShared(row);
            string table=AssetTable(row);bool update=old is not null && AssetTable(old)==table;
            using var command=db.StoreCommand();command.Transaction=tx;
            // UPDATE retains the primary identity and any external references; only consumed identities are deleted.
            command.CommandText=shared
                ? update?"""
                    UPDATE local_shared_material_assets SET template_json=$templateJson,count=$count,slot=$slot,
                        attributes_json=$attributes,raw119=$raw,detail=$detail WHERE instance_id=$uid;
                    """:"""
                    INSERT INTO local_shared_material_assets(account,instance_id,template_json,count,slot,attributes_json,raw119,detail)
                    VALUES($account,$uid,$templateJson,$count,$slot,$attributes,$raw,$detail);
                    """
                : weapon
                ? update?"""
                    UPDATE local_weapon_assets SET character_id=$owner,template_id=$template,quality_seed=$quality,durability=$durability,
                        maximum_durability=$maximum,minimum_level=$level,usable_jobs=$jobs,resource_hash=$hash,location=$location,
                        slot=$slot,raw119=$raw,attributes_json=$attributes,detail=$detail,
                        weapon_qualification_json=$qualification WHERE instance_id=$uid;
                    """:"""
                    INSERT INTO local_weapon_assets(account,character_id,instance_id,template_id,quality_seed,durability,maximum_durability,
                        minimum_level,usable_jobs,resource_hash,location,slot,raw119,attributes_json,detail,weapon_qualification_json)
                    VALUES($account,$owner,$uid,$template,$quality,$durability,$maximum,$level,$jobs,$hash,$location,$slot,$raw,$attributes,$detail,$qualification);
                    """
                : update?"""
                    UPDATE local_item_assets SET character_id=$owner,template_json=$templateJson,count=$count,location=$location,slot=$slot,
                        attributes_json=$attributes,raw119=$raw,detail=$detail WHERE instance_id=$uid;
                    """:"""
                    INSERT INTO local_item_assets(account,character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
                    VALUES($account,$owner,$uid,$templateJson,$count,$location,$slot,$attributes,$raw,$detail);
                    """;
            // 资产表的 account 列默认 'local'，新行必须写当前账号（账号共享仓库/共用背包/命运收藏按 account 分区）。
            if(command.CommandText.Contains("$account"))BindAccount(command);
            if(!shared)
            {
                command.Parameters.AddWithValue("$owner",LocalItemRules.SharedLocation(row.Location)?DBNull.Value:next.CharacterId);
                command.Parameters.AddWithValue("$location",row.Location);
            }
            command.Parameters.AddWithValue("$uid",row.InstanceId.ToString("N"));command.Parameters.AddWithValue("$slot",row.Slot);
            // A protection row is authoritative in its own table. Do not turn
            // its transient effective lock into a second cargo_locked flag.
            var stored=row.Attributes.NativeLockOverlay?row with {Attributes=row.Attributes with {Locked=false}}:row;
            command.Parameters.AddWithValue("$attributes",weapon?SerializeWeaponAttributes(stored):JsonSerializer.Serialize(stored.Attributes));command.Parameters.AddWithValue("$raw",row.Raw119.ToArray());
            command.Parameters.AddWithValue("$detail",row.Detail.ToArray());
            if(weapon)
            {
                command.Parameters.AddWithValue("$template",(long)row.Template.TemplateId);command.Parameters.AddWithValue("$quality",(long)row.Attributes.QualitySeed);
                command.Parameters.AddWithValue("$durability",row.Attributes.Durability);command.Parameters.AddWithValue("$maximum",row.Template.MaximumDurability);
                command.Parameters.AddWithValue("$level",row.Template.MinimumLevel);command.Parameters.AddWithValue("$jobs",row.Template.UsableJobs);
                command.Parameters.AddWithValue("$hash",row.Template.ResourceHash);
                command.Parameters.AddWithValue("$qualification",row.Template.WeaponQualification.Verified
                    ?JsonSerializer.Serialize(row.Template.WeaponQualification):"null");
            }
            else{command.Parameters.AddWithValue("$templateJson",JsonSerializer.Serialize(row.Template));command.Parameters.AddWithValue("$count",(long)row.Count);}
            if(await command.ExecuteNonQueryAsync(token)!=1)throw new LocalEntryLeaseException();
        }
    }
    private static async Task ValidateStoredAssets(SqliteConnection db,SqliteTransaction tx,CancellationToken token,bool identitiesChecked=false)
    {
        using var validate=db.StoreCommand();validate.Transaction=tx;
        // This save only writes the current account, so check its rows alone: a full scan grows with every registered player.
        // instance_id is UNIQUE per table; the indexed lookups still find a copy that any account holds in another table.
        BindAccount(validate);
        const string identities="""
                OR EXISTS(SELECT 1 FROM local_weapon_assets w WHERE w.account=$account AND (
                    EXISTS(SELECT 1 FROM local_item_assets i WHERE i.instance_id=w.instance_id)
                    OR EXISTS(SELECT 1 FROM local_shared_material_assets s WHERE s.instance_id=w.instance_id)))
                OR EXISTS(SELECT 1 FROM local_item_assets i WHERE i.account=$account AND (
                    EXISTS(SELECT 1 FROM local_weapon_assets w WHERE w.instance_id=i.instance_id)
                    OR EXISTS(SELECT 1 FROM local_shared_material_assets s WHERE s.instance_id=i.instance_id)))
                OR EXISTS(SELECT 1 FROM local_shared_material_assets s WHERE s.account=$account AND (
                    EXISTS(SELECT 1 FROM local_weapon_assets w WHERE w.instance_id=s.instance_id)
                    OR EXISTS(SELECT 1 FROM local_item_assets i WHERE i.instance_id=s.instance_id)))
            """;
        const string positions="""
            SELECT EXISTS(SELECT 1 FROM local_weapon_assets WHERE account=$account AND location=255)
                OR EXISTS(SELECT 1 FROM local_item_assets WHERE account=$account AND location=255)
                OR EXISTS(
                    SELECT location,slot,COUNT(*) AS count FROM (
                        SELECT location,slot FROM local_weapon_assets WHERE account=$account AND location=12
                        UNION ALL SELECT location,slot FROM local_item_assets WHERE account=$account AND location IN (12,44,45))
                    GROUP BY location,slot HAVING count>1)
            """;
        validate.CommandText=identitiesChecked?positions:positions+" "+identities;
        if(Convert.ToInt64(await validate.ExecuteScalarAsync(token))!=0)throw new InvalidDataException("Stored asset UID/container uniqueness or stage completion failed");
    }
    private static string AssetTable(LocalItemAsset row)=>LocalSharedMaterialRules.IsShared(row)?"local_shared_material_assets":
        row.Template.Kind==LocalItemKind.Weapon?"local_weapon_assets":"local_item_assets";
}

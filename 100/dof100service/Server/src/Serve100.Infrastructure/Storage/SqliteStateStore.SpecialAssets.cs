using Microsoft.Data.Sqlite;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    // Special assets and mail share the character aggregate. Fence this account's identities against each other and,
    // through the unique instance_id indexes, against every table row. Never load the whole server's items here:
    // this runs several times per write while holding the only writer lock.
    private static async Task<(HashSet<Guid> Identities,HashSet<uint> Serials)> ReadAccountAssetIdentities(
        SqliteConnection db,SqliteTransaction tx,LocalAccountSnapshot account,CancellationToken token)
    {
        var identities=new HashSet<Guid>();var serials=new HashSet<uint>();
        List<Guid>? unbacked=null;
        using(var command=db.StoreCommand())
        {
            command.Transaction=tx;command.CommandText="""
                SELECT instance_id FROM local_weapon_assets WHERE account=$account
                UNION ALL SELECT instance_id FROM local_item_assets WHERE account=$account
                UNION ALL SELECT instance_id FROM local_shared_material_assets WHERE account=$account
                """;
            BindAccount(command);
            using var reader=await command.ExecuteReaderAsync(token);
            while(await reader.ReadAsync(token))Identity(Guid.ParseExact(reader.GetString(0),"N"));
        }
        // Only identities added after the table scan need a cross-account lookup.
        unbacked=[];
        // Each table is unique by itself; the same UID in two tables may belong to two accounts.
        using(var command=db.StoreCommand())
        {
            command.Transaction=tx;command.CommandText="""
                SELECT EXISTS(SELECT 1 FROM local_weapon_assets w WHERE w.account=$account
                        AND (EXISTS(SELECT 1 FROM local_item_assets i WHERE i.instance_id=w.instance_id)
                            OR EXISTS(SELECT 1 FROM local_shared_material_assets s WHERE s.instance_id=w.instance_id)))
                    OR EXISTS(SELECT 1 FROM local_item_assets i WHERE i.account=$account
                        AND (EXISTS(SELECT 1 FROM local_weapon_assets w WHERE w.instance_id=i.instance_id)
                            OR EXISTS(SELECT 1 FROM local_shared_material_assets s WHERE s.instance_id=i.instance_id)))
                    OR EXISTS(SELECT 1 FROM local_shared_material_assets s WHERE s.account=$account
                        AND (EXISTS(SELECT 1 FROM local_weapon_assets w WHERE w.instance_id=s.instance_id)
                            OR EXISTS(SELECT 1 FROM local_item_assets i WHERE i.instance_id=s.instance_id)))
                """;
            BindAccount(command);
            if(Convert.ToInt64(await command.ExecuteScalarAsync(token))!=0)throw Duplicate();
        }
        var granted=new List<Guid>();
        using(var command=db.StoreCommand())
        {
            command.Transaction=tx;command.CommandText="SELECT receipt_grants_json FROM local_fate_exchange_purchases WHERE account=$account";
            BindAccount(command);
            using var reader=await command.ExecuteReaderAsync(token);
            while(await reader.ReadAsync(token))
            {
                var grants=JsonSerializer.Deserialize<LocalAssetGrantResult[]>(reader.GetString(0))
                    ??throw new InvalidDataException("Fate exchange grant history is absent");
                granted.AddRange(grants.Select(grant=>grant.InstanceId));
            }
        }
        // A granted item that still exists (here or traded away) is already fenced by its table row.
        var existing=await StoredIdentities(db,tx,granted,token);
        foreach(var id in granted)if(!existing.Contains(id))Identity(id);
        foreach(var character in account.Characters)
        {
            foreach(var reserved in character.Gameplay.ReservedAssets())Identity(reserved.InstanceId);
            LocalSpecialAssetsRules.Validate(character.Gameplay.SpecialAssets);
            foreach(var row in character.Gameplay.SpecialAssets.Items)
            {
                Identity(row.InstanceId);Identity(LocalSpecialAssetsRules.DetailIdentity(row));
                if(row.Pet is {} pet && !serials.Add(pet.NativeSerial))throw new InvalidDataException("Native pet serial is duplicated across characters");
                if(row.Location==3 && (row.Template.MinimumLevel>character.Level || (row.Template.UsableJobs&(1<<character.Job))==0))
                    throw new InvalidDataException("Saved special wearer does not meet frozen template requirements");
            }
        }
        foreach(var receipt in account.Characters.SelectMany(c=>c.Gameplay.Mailbox.ClaimTransfers.Values)
            .Where(r=>r.Targets.All(t=>t.InstanceId!=r.Source.InstanceId)))
            Identity(receipt.Source.InstanceId);
        foreach(var import in account.Characters.SelectMany(c=>c.Gameplay.SharedMaterialImports.Values)
            .Where(r=>r.Source.InstanceId!=r.Target))
            Identity(import.Source.InstanceId);
        // Reserved, mailed and special identities have no row of their own; none may match a row of any account.
        if(unbacked.Count!=0&&(await StoredIdentities(db,tx,unbacked,token)).Count!=0)throw Duplicate();
        return(identities,serials);
        void Identity(Guid id)
        {
            if(id==Guid.Empty || !identities.Add(id))throw Duplicate();
            unbacked?.Add(id);
        }
        static InvalidDataException Duplicate()=>new("Asset or detail identity is empty or duplicated across owners");
    }
    private static async Task<HashSet<Guid>> StoredIdentities(SqliteConnection db,SqliteTransaction tx,
        IReadOnlyCollection<Guid> ids,CancellationToken token)
    {
        var found=new HashSet<Guid>();if(ids.Count==0)return found;
        using var command=db.StoreCommand();command.Transaction=tx;command.CommandText="""
            SELECT value FROM json_each($ids) WHERE EXISTS(SELECT 1 FROM local_weapon_assets WHERE instance_id=value)
                OR EXISTS(SELECT 1 FROM local_item_assets WHERE instance_id=value)
                OR EXISTS(SELECT 1 FROM local_shared_material_assets WHERE instance_id=value)
            """;
        command.Parameters.AddWithValue("$ids",JsonSerializer.Serialize(ids.Select(id=>id.ToString("N"))));
        using var reader=await command.ExecuteReaderAsync(token);
        while(await reader.ReadAsync(token))found.Add(Guid.ParseExact(reader.GetString(0),"N"));
        return found;
    }
}

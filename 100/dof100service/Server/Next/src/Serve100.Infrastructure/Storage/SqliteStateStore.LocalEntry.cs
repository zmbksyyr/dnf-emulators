using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    public async Task InitializeLocalEntryAsync(CancellationToken token)
    {
        using var db=await OpenLocal(token);using var transaction=db.BeginTransaction();using var command=db.CreateCommand();
        command.Transaction=transaction;
        command.CommandText="""
            CREATE TABLE IF NOT EXISTS local_entry_accounts (
                account TEXT PRIMARY KEY CHECK(account='local'), owner TEXT NULL,
                epoch INTEGER NOT NULL DEFAULT 0 CHECK(epoch>=0), phase INTEGER NOT NULL CHECK(phase BETWEEN 0 AND 5),
                selected_id INTEGER NULL, cera INTEGER NOT NULL DEFAULT 0 CHECK(cera>=0));
            CREATE TABLE IF NOT EXISTS local_entry_characters (
                id INTEGER PRIMARY KEY AUTOINCREMENT CHECK(id BETWEEN 1 AND 65535),
                account TEXT NOT NULL REFERENCES local_entry_accounts(account),
                storage_slot INTEGER NOT NULL CHECK(storage_slot BETWEEN 0 AND 31),
                name TEXT NOT NULL CHECK(length(name) BETWEEN 2 AND 30), name_key TEXT NOT NULL,
                job INTEGER NOT NULL CHECK(job BETWEEN 0 AND 15), level INTEGER NOT NULL CHECK(level BETWEEN 1 AND 255),
                created INTEGER NOT NULL CHECK(created BETWEEN 0 AND 4294967295), revision INTEGER NOT NULL CHECK(revision>=0),
                stats_json TEXT NOT NULL, resource_hash TEXT NOT NULL CHECK(length(resource_hash)=64 AND resource_hash NOT GLOB '*[^0-9a-fA-F]*'),
                town INTEGER NOT NULL CHECK(town BETWEEN 0 AND 65535), area INTEGER NOT NULL CHECK(area BETWEEN 0 AND 65535),
                x INTEGER NOT NULL CHECK(x BETWEEN 0 AND 65535), y INTEGER NOT NULL CHECK(y BETWEEN 0 AND 65535),
                direction INTEGER NOT NULL CHECK(direction BETWEEN 0 AND 7), state INTEGER NOT NULL CHECK(state BETWEEN 0 AND 255),
                wire_tail INTEGER NOT NULL CHECK(wire_tail BETWEEN 0 AND 65535),
                UNIQUE(account,storage_slot), UNIQUE(account,name_key));
            CREATE TABLE IF NOT EXISTS local_equipped_weapons (
                character_id INTEGER PRIMARY KEY REFERENCES local_entry_characters(id),
                instance_id TEXT NOT NULL UNIQUE CHECK(length(instance_id)=32 AND instance_id NOT GLOB '*[^0-9a-fA-F]*'
                    AND instance_id<>'00000000000000000000000000000000'),
                template_id INTEGER NOT NULL CHECK(template_id BETWEEN 1 AND 4294967294),
                quality_seed INTEGER NOT NULL CHECK(quality_seed BETWEEN 1 AND 999999998),
                durability INTEGER NOT NULL CHECK(durability>=0 AND durability<=maximum_durability),
                maximum_durability INTEGER NOT NULL CHECK(maximum_durability BETWEEN 1 AND 65535),
                minimum_level INTEGER NOT NULL CHECK(minimum_level BETWEEN 1 AND 255),
                usable_jobs INTEGER NOT NULL CHECK(usable_jobs BETWEEN 1 AND 65535),
                resource_hash TEXT NOT NULL CHECK(length(resource_hash)=64 AND resource_hash NOT GLOB '*[^0-9a-fA-F]*'));
            INSERT INTO local_entry_accounts(account,owner,epoch,phase,selected_id,cera)
                VALUES('local',NULL,0,5,NULL,0) ON CONFLICT(account) DO NOTHING;
            """;
        await command.ExecuteNonQueryAsync(token);
        // Existing Next databases retain their characters. All five saved room-return
        // fields are added in the same schema transaction; no legacy database is opened.
        var columns=new HashSet<string>(StringComparer.Ordinal);
        command.CommandText="PRAGMA table_info(local_entry_characters)";
        using(var reader=await command.ExecuteReaderAsync(token))
            while(await reader.ReadAsync(token))columns.Add(reader.GetString(1));
        foreach(string field in new[]{"return_town","return_area","return_x","return_y","return_direction"})
        {
            if(columns.Contains(field))continue;
            int maximum=field=="return_direction"?7:65535;
            command.CommandText=$"ALTER TABLE local_entry_characters ADD COLUMN {field} INTEGER NULL CHECK({field} BETWEEN 0 AND {maximum})";
            await command.ExecuteNonQueryAsync(token);
        }
        token.ThrowIfCancellationRequested();await transaction.CommitAsync(token);
    }
    public async Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner,long epoch,CancellationToken token)
    {
        try
        {
            using var db=await OpenLocal(token);using var transaction=db.BeginTransaction(deferred:true);
            var snapshot=await ReadLocalSnapshot(db,transaction,token);Fence(snapshot,owner,epoch);
            token.ThrowIfCancellationRequested();transaction.Commit();return snapshot;
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("Query",ex);}
    }
    public async ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner,CancellationToken token)
    {
        if(owner==Guid.Empty)throw new ArgumentException("Local account ownership requires an actual session identity",nameof(owner));
        SqliteConnection? db=null;SqliteTransaction? transaction=null;
        try
        {
            db=await OpenLocal(token);transaction=db.BeginTransaction();
            var before=await ReadLocalSnapshot(db,transaction,token);long epoch=checked(before.Epoch+1);
            using var command=db.CreateCommand();command.Transaction=transaction;
            command.CommandText="""
                UPDATE local_entry_accounts SET owner=$owner,epoch=$epoch,phase=$phase,selected_id=NULL
                WHERE account='local' AND epoch=$oldEpoch AND (owner=$oldOwner OR (owner IS NULL AND $oldOwner IS NULL));
                """;
            command.Parameters.AddWithValue("$owner",owner.ToString("N"));command.Parameters.AddWithValue("$epoch",epoch);
            command.Parameters.AddWithValue("$phase",(int)LocalEntryPhase.Authenticated);command.Parameters.AddWithValue("$oldEpoch",before.Epoch);
            command.Parameters.AddWithValue("$oldOwner",before.OwnerGuid==Guid.Empty?DBNull.Value:before.OwnerGuid.ToString("N"));
            if(await command.ExecuteNonQueryAsync(token)!=1)throw new LocalEntryLeaseException();
            var proposed=await ReadLocalSnapshot(db,transaction,token);token.ThrowIfCancellationRequested();
            return new LocalWrite(db,transaction,proposed);
        }
        catch(Exception ex)
        {
            try{transaction?.Dispose();}finally{db?.Dispose();}
            if(ex is SqliteException)throw new LocalEntryPersistenceException("Prepare",ex);
            throw;
        }
    }
    public async ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected,string name,
        LocalCharacterTemplate template,uint created,CancellationToken token)
    {
        if(!LocalEntryRules.ValidName(name) || template.Job>15)throw new ArgumentException("Invalid local character input");
        SqliteConnection? db=null;SqliteTransaction? transaction=null;
        try
        {
            db=await OpenLocal(token);transaction=db.BeginTransaction();var current=await ReadLocalSnapshot(db,transaction,token);Fence(current,expected);
            if(current.Phase!=LocalEntryPhase.CharacterList)throw new LocalEntryLeaseException();
            if(current.Characters.Length>=LocalEntryRules.MaximumCharacters)throw new LocalEntryCapacityException();
            string key=LocalEntryRules.NameKey(name);
            if(current.Characters.Any(c=>LocalEntryRules.NameKey(c.Name)==key))throw new LocalEntryNameTakenException();
            int slot=Enumerable.Range(0,LocalEntryRules.MaximumCharacters).First(index=>current.Characters.All(c=>c.StorageSlot!=index));
            using var command=db.CreateCommand();command.Transaction=transaction;
            // Initial town policy deliberately skips the old tutorial. No old skills,
            // inventory, quest progress or later business implementation is copied.
            command.CommandText="""
                INSERT INTO local_entry_characters(account,storage_slot,name,name_key,job,level,created,revision,
                    stats_json,resource_hash,town,area,x,y,direction,state,wire_tail)
                SELECT 'local',$slot,$name,$nameKey,$job,1,$created,0,$stats,$hash,38,1,450,234,5,3,100
                WHERE EXISTS(SELECT 1 FROM local_entry_accounts WHERE account='local' AND owner=$owner AND epoch=$epoch AND phase=$phase);
                """;
            command.Parameters.AddWithValue("$slot",slot);command.Parameters.AddWithValue("$name",name);command.Parameters.AddWithValue("$nameKey",key);
            command.Parameters.AddWithValue("$job",template.Job);command.Parameters.AddWithValue("$created",(long)created);
            command.Parameters.AddWithValue("$stats",JsonSerializer.Serialize(template.Stats));command.Parameters.AddWithValue("$hash",template.SourceHash);
            LocalExpected(command,expected);
            if(await command.ExecuteNonQueryAsync(token)!=1)throw new LocalEntryLeaseException();
            var proposed=await ReadLocalSnapshot(db,transaction,token);token.ThrowIfCancellationRequested();
            return new LocalWrite(db,transaction,proposed);
        }
        catch(Exception ex)
        {
            try{transaction?.Dispose();}finally{db?.Dispose();}
            if(ex is SqliteException)throw new LocalEntryPersistenceException("Prepare",ex);
            throw;
        }
    }
    public async ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected,LocalAccountSnapshot next,
        bool releaseOwner,CancellationToken token)
    {
        if(next.Account!=LocalAccountSnapshot.LocalAccount || next.Epoch!=expected.Epoch
            || (!releaseOwner && next.OwnerGuid!=expected.OwnerGuid)
            || (releaseOwner && (next.OwnerGuid!=Guid.Empty || next.Phase!=LocalEntryPhase.Exited || next.Selected!=null)))
            throw new ArgumentException("Invalid local ownership transition");
        SqliteConnection? db=null;SqliteTransaction? transaction=null;
        try
        {
            db=await OpenLocal(token);transaction=db.BeginTransaction();var current=await ReadLocalSnapshot(db,transaction,token);Fence(current,expected);
            if(expected.Selected is { } previous)
            {
                var persisted=current.Characters.SingleOrDefault(c=>c.Id==previous.Id);
                if(persisted==null || persisted.Revision!=previous.Revision)throw new LocalEntryLeaseException();
            }
            if(next.Selected is { } selected)
            {
                var persisted=current.Characters.SingleOrDefault(c=>c.Id==selected.Id);
                if(persisted==null)throw new LocalEntryLeaseException();
                if(expected.Selected!=null && selected.Id!=expected.Selected.Id)throw new ArgumentException("Changing an already selected character requires returning to the roster");
                if(selected.Revision!=persisted.Revision)
                {
                    if(expected.Selected==null || expected.Phase!=LocalEntryPhase.TownReady || next.Phase!=LocalEntryPhase.TownReady
                        || selected.Revision!=checked(persisted.Revision+1) || selected.Direction>7)
                        throw new LocalEntryLeaseException();
                    using var position=db.CreateCommand();position.Transaction=transaction;
                    position.CommandText="""
                        UPDATE local_entry_characters SET town=$town,area=$area,x=$x,y=$y,direction=$direction,state=$state,
                            wire_tail=$wireTail,revision=$nextRevision,
                            return_town=$returnTown,return_area=$returnArea,return_x=$returnX,return_y=$returnY,return_direction=$returnDirection
                        WHERE account='local' AND id=$id AND revision=$revision
                        AND EXISTS(SELECT 1 FROM local_entry_accounts WHERE account='local' AND owner=$owner AND epoch=$epoch AND phase=$phase);
                        """;
                    position.Parameters.AddWithValue("$x",selected.X);position.Parameters.AddWithValue("$y",selected.Y);
                    position.Parameters.AddWithValue("$town",selected.Town);position.Parameters.AddWithValue("$area",selected.Area);
                    position.Parameters.AddWithValue("$state",selected.State);
                    position.Parameters.AddWithValue("$direction",selected.Direction);position.Parameters.AddWithValue("$wireTail",selected.WireTail);
                    position.Parameters.AddWithValue("$returnTown",selected.RoomReturnPoint is {} r1?(object)r1.Town:DBNull.Value);
                    position.Parameters.AddWithValue("$returnArea",selected.RoomReturnPoint is {} r2?(object)r2.Area:DBNull.Value);
                    position.Parameters.AddWithValue("$returnX",selected.RoomReturnPoint is {} r3?(object)r3.X:DBNull.Value);
                    position.Parameters.AddWithValue("$returnY",selected.RoomReturnPoint is {} r4?(object)r4.Y:DBNull.Value);
                    position.Parameters.AddWithValue("$returnDirection",selected.RoomReturnPoint is {} r5?(object)r5.Direction:DBNull.Value);
                    position.Parameters.AddWithValue("$nextRevision",selected.Revision);position.Parameters.AddWithValue("$id",(long)selected.Id);
                    position.Parameters.AddWithValue("$revision",persisted.Revision);LocalExpected(position,expected);
                    if(await position.ExecuteNonQueryAsync(token)!=1)throw new LocalEntryLeaseException();
                }
            }
            using var account=db.CreateCommand();account.Transaction=transaction;
            account.CommandText="""
                UPDATE local_entry_accounts SET phase=$nextPhase,selected_id=$selected,owner=$nextOwner
                WHERE account='local' AND owner=$owner AND epoch=$epoch AND phase=$phase
                AND (selected_id=$beforeSelected OR (selected_id IS NULL AND $beforeSelected IS NULL));
                """;
            account.Parameters.AddWithValue("$nextPhase",(int)next.Phase);account.Parameters.AddWithValue("$selected",next.Selected is { } value?(object)(long)value.Id:DBNull.Value);
            account.Parameters.AddWithValue("$nextOwner",releaseOwner?DBNull.Value:expected.OwnerGuid.ToString("N"));
            account.Parameters.AddWithValue("$beforeSelected",expected.Selected is { } old?(object)(long)old.Id:DBNull.Value);LocalExpected(account,expected);
            if(await account.ExecuteNonQueryAsync(token)!=1)throw new LocalEntryLeaseException();
            var proposed=await ReadLocalSnapshot(db,transaction,token);token.ThrowIfCancellationRequested();
            return new LocalWrite(db,transaction,proposed);
        }
        catch(Exception ex)
        {
            try{transaction?.Dispose();}finally{db?.Dispose();}
            if(ex is SqliteException)throw new LocalEntryPersistenceException("Prepare",ex);
            throw;
        }
    }
    public async Task ReleaseOwnerAsync(Guid owner,CancellationToken token)
    {
        if(owner==Guid.Empty)return;
        using var db=await OpenLocal(token);using var command=db.CreateCommand();
        command.CommandText="UPDATE local_entry_accounts SET owner=NULL,phase=$phase,selected_id=NULL WHERE account='local' AND owner=$owner";
        command.Parameters.AddWithValue("$phase",(int)LocalEntryPhase.Exited);command.Parameters.AddWithValue("$owner",owner.ToString("N"));
        await command.ExecuteNonQueryAsync(token);
    }
    private async Task<SqliteConnection> OpenLocal(CancellationToken token)
    {
        var db=new SqliteConnection(_connectionString){DefaultTimeout=2};
        try{await db.OpenAsync(token);return db;}catch{db.Dispose();throw;}
    }
    private static void LocalExpected(SqliteCommand command,LocalAccountSnapshot expected)
    {
        command.Parameters.AddWithValue("$owner",expected.OwnerGuid.ToString("N"));command.Parameters.AddWithValue("$epoch",expected.Epoch);
        command.Parameters.AddWithValue("$phase",(int)expected.Phase);
    }
    private static void Fence(LocalAccountSnapshot actual,Guid owner,long epoch)
    {if(!LocalEntryRules.Owns(actual,owner) || actual.Epoch!=epoch)throw new LocalEntryLeaseException();}
    private static void Fence(LocalAccountSnapshot actual,LocalAccountSnapshot expected)
    {
        Fence(actual,expected.OwnerGuid,expected.Epoch);
        if(actual.Phase!=expected.Phase || actual.Selected?.Id!=expected.Selected?.Id)throw new LocalEntryLeaseException();
    }
    private static async Task<LocalAccountSnapshot> ReadLocalSnapshot(SqliteConnection db,SqliteTransaction transaction,CancellationToken token)
    {
        Guid owner;long epoch,cera;LocalEntryPhase phase;ushort? selectedId;
        using(var account=db.CreateCommand())
        {
            account.Transaction=transaction;account.CommandText="SELECT owner,epoch,phase,selected_id,cera FROM local_entry_accounts WHERE account='local'";
            using var reader=await account.ExecuteReaderAsync(token);if(!await reader.ReadAsync(token))throw new LocalEntryLeaseException();
            owner=reader.IsDBNull(0)?Guid.Empty:Guid.ParseExact(reader.GetString(0),"N");epoch=reader.GetInt64(1);phase=(LocalEntryPhase)reader.GetInt32(2);
            selectedId=reader.IsDBNull(3)?null:checked((ushort)reader.GetInt64(3));cera=reader.GetInt64(4);
        }
        var characters=ImmutableArray.CreateBuilder<LocalCharacter>();
        using(var command=db.CreateCommand())
        {
            command.Transaction=transaction;command.CommandText="""
                SELECT id,storage_slot,name,job,level,created,revision,stats_json,resource_hash,town,area,x,y,direction,state,wire_tail,
                    return_town,return_area,return_x,return_y,return_direction
                FROM local_entry_characters WHERE account='local' ORDER BY storage_slot,id;
                """;
            using var reader=await command.ExecuteReaderAsync(token);
            while(await reader.ReadAsync(token))
            {
                var stats=JsonSerializer.Deserialize<LocalCharacterStats>(reader.GetString(7)) ?? throw new InvalidDataException("Local character stats are absent");
                int absent=Enumerable.Range(16,5).Count(reader.IsDBNull);
                if(absent is not (0 or 5))throw new InvalidDataException("Local room return point is incomplete");
                LocalTownPoint? returnPoint=absent==5?null:new(checked((ushort)reader.GetInt32(16)),checked((ushort)reader.GetInt32(17)),
                    checked((ushort)reader.GetInt32(18)),checked((ushort)reader.GetInt32(19)),checked((byte)reader.GetInt32(20)));
                characters.Add(new(checked((ushort)reader.GetInt64(0)),checked((byte)reader.GetInt32(1)),reader.GetString(2),checked((byte)reader.GetInt32(3)),
                    checked((byte)reader.GetInt32(4)),checked((uint)reader.GetInt64(5)),reader.GetInt64(6),stats,
                    checked((ushort)reader.GetInt32(9)),checked((ushort)reader.GetInt32(10)),checked((ushort)reader.GetInt32(11)),checked((ushort)reader.GetInt32(12)),
                    checked((byte)reader.GetInt32(13)),checked((byte)reader.GetInt32(14)),reader.GetString(8),checked((ushort)reader.GetInt32(15)),returnPoint));
            }
        }
        // The weapon and character are read under the same transaction and become
        // one immutable character snapshot; ordinary position writes never replace it.
        using(var command=db.CreateCommand())
        {
            command.Transaction=transaction;command.CommandText="""
                SELECT w.character_id,w.instance_id,w.template_id,w.quality_seed,w.durability,w.maximum_durability,
                    w.minimum_level,w.usable_jobs,w.resource_hash
                FROM local_equipped_weapons w JOIN local_entry_characters c ON c.id=w.character_id
                WHERE c.account='local';
                """;
            using var reader=await command.ExecuteReaderAsync(token);
            while(await reader.ReadAsync(token))
            {
                ushort weaponCharacterId=checked((ushort)reader.GetInt64(0));int index=-1;
                for(int i=0;i<characters.Count;i++)if(characters[i].Id==weaponCharacterId){index=i;break;}
                if(index<0)throw new InvalidDataException("Weapon owner is absent");
                var weapon=new LocalEquippedWeapon(Guid.ParseExact(reader.GetString(1),"N"),checked((uint)reader.GetInt64(2)),
                    checked((uint)reader.GetInt64(3)),checked((ushort)reader.GetInt32(4)),checked((ushort)reader.GetInt32(5)),
                    checked((byte)reader.GetInt32(6)),checked((ushort)reader.GetInt32(7)),reader.GetString(8));
                var character=characters[index];
                if(!weapon.IsValidFor(character.Job,character.Level))throw new InvalidDataException("Saved weapon is incompatible with its character");
                characters[index]=character with {Weapon=weapon};
            }
        }
        var entries=characters.ToImmutable();LocalCharacter? selected=selectedId is { } id?entries.Single(c=>c.Id==id):null;
        return new(LocalAccountSnapshot.LocalAccount,owner,epoch,phase,entries,selected,cera);
    }
    private sealed class LocalWrite(SqliteConnection db,SqliteTransaction transaction,LocalAccountSnapshot proposed) : IPreparedLocalEntryWrite
    {
        private bool _finished;
        private int _disposed;
        public LocalAccountSnapshot Proposed=>proposed;
        public void Commit()
        {
            try{transaction.Commit();_finished=true;}
            catch(SqliteException ex) when(ex.SqliteErrorCode is 5 or 6 or 19)
            {
                // These errors leave COMMIT unapplied. Only claim failure after an
                // actual rollback; otherwise preserve the original commit exception.
                bool rolledBack=false;try{transaction.Rollback();rolledBack=true;}catch(Exception){ }
                if(!rolledBack)throw;
                _finished=true;throw new LocalEntryPersistenceException("Commit",ex);
            }
        }
        public void Dispose()
        {
            if(Interlocked.Exchange(ref _disposed,1)!=0)return;
            try{if(!_finished)transaction.Rollback();}
            finally{try{transaction.Dispose();}finally{db.Dispose();}}
        }
    }
}

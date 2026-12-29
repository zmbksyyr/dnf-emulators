#nullable enable
using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

// [SERVER_POLICY] Each character can reserve one local solo aura trip. Only an accepted
// town transition may consume it. The same write transaction saves the town and the receipt.
public sealed record AuraTrip(long Character, long Instance, uint Item, uint Town, uint Area,
    int Seconds, long ArmedAt, long ExpiresAt, long LandedAt, long Revision)
{
    public bool Active(long now) => LandedAt == 0 && ArmedAt <= now && now < ExpiresAt;
    public long ReadyAt => LandedAt == 0 ? 0 : checked(LandedAt + Seconds);
}

public sealed partial class SqliteCharacterStore
{
    // [SERVER_POLICY] A group journey spends only the leader's worn aura, once. No pending
    // consent survives a party/session change. All locations and the 600s cooldown commit together.
    public sealed record PartyArrival(long Account,long Character,CharacterLocation Origin,CharacterLocation Destination,long Now=0);
    public bool LandAuraParty(long owner,AuraTrip trip,PartyArrival[] members,long now,Func<bool> current)
    {
        if(members.Length is <2 or >4 || trip.Seconds!=600 || !trip.Active(now) || trip.Town>0x7fffff || trip.Area>255 ||
           trip.Instance<=0 || trip.Item==0 || trip.LandedAt!=0 || now<=0) return false;
        var distinct=new System.Collections.Generic.HashSet<long>();bool includesLeader=false;
        using var db=factory.Open();using var tx=db.BeginTransaction(deferred:false);
        foreach(var m in members)
        {
            if(m.Now<=0 || !distinct.Add(m.Character) || m.Destination.TownId!=trip.Town || m.Destination.AreaId!=trip.Area ||
               m.Origin==m.Destination || m.Destination.State!=m.Origin.State)return false;
            if(m.Character==trip.Character && m.Account==owner) includesLeader=true;
            using var check=db.CreateCommand();check.Transaction=tx;
            check.CommandText="""
                SELECT count(*) FROM character c WHERE c.account_id=$owner AND c.character_id=$role AND
                 c.town_id=$town AND c.area_id=$area AND c.town_x=$x AND c.town_y=$y AND c.town_state=$state AND
                 NOT EXISTS(SELECT 1 FROM character_aura_trip t WHERE t.character_id=c.character_id AND
                  ((t.landed_at=0 AND t.expires_at>$now) OR (t.landed_at>0 AND t.landed_at+t.seconds>$now)))
                """;
            check.Parameters.AddWithValue("$owner",m.Account);check.Parameters.AddWithValue("$role",m.Character);
            check.Parameters.AddWithValue("$town",m.Origin.TownId);check.Parameters.AddWithValue("$area",m.Origin.AreaId);
            check.Parameters.AddWithValue("$x",m.Origin.X);check.Parameters.AddWithValue("$y",m.Origin.Y);
            check.Parameters.AddWithValue("$state",m.Origin.State);check.Parameters.AddWithValue("$now",m.Now);
            if(Convert.ToInt32(check.ExecuteScalar())!=1 || !WriteLocation(db,tx,m.Account,m.Character,m.Destination,null))return false;
        }
        if(!includesLeader || !current())return false;
        using var cmd=db.CreateCommand();cmd.Transaction=tx;BindAura(cmd,owner,trip);
        cmd.Parameters.AddWithValue("$start",trip.ArmedAt);cmd.Parameters.AddWithValue("$expires",trip.ExpiresAt);
        cmd.Parameters.AddWithValue("$now",now);cmd.Parameters.AddWithValue("$point",checked((int)((trip.Town<<8)|trip.Area)));
        cmd.CommandText=$"""
            INSERT INTO character_aura_trip(character_id,instance_id,item_id,town_id,area_id,seconds,armed_at,expires_at,landed_at,revision)
            SELECT $c,$i,$item,$town,$area,$seconds,$start,$expires,$now,1 WHERE {WornAura}
            ON CONFLICT(character_id) DO UPDATE SET instance_id=$i,item_id=$item,town_id=$town,area_id=$area,
                seconds=$seconds,armed_at=$start,expires_at=$expires,landed_at=$now,revision=revision+1
              WHERE (landed_at=0 AND expires_at<=$now) OR (landed_at>0 AND landed_at+seconds<=$now)
            """;
        if(cmd.ExecuteNonQuery()!=1)return false;
        cmd.CommandText="""
            INSERT INTO cn115_aura_teleport(character_id,point,unlocked_at,source) VALUES($c,$point,$now,$item)
              ON CONFLICT(character_id,point) DO NOTHING;
            INSERT INTO cn115_aura_teleport_use(character_id,point,used_at) VALUES($c,$point,$now)
              ON CONFLICT(character_id,point) DO UPDATE SET used_at=excluded.used_at;
            """;
        cmd.ExecuteNonQuery();if(!current())return false;tx.Commit();return true;
    }

    public void EnsureAuraTripSchema()
    {
        using var db = factory.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS character_aura_trip(
                character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,
                instance_id INTEGER NOT NULL,item_id INTEGER NOT NULL,town_id INTEGER NOT NULL,area_id INTEGER NOT NULL,
                seconds INTEGER NOT NULL CHECK(seconds>0),armed_at INTEGER NOT NULL,expires_at INTEGER NOT NULL,
                landed_at INTEGER NOT NULL DEFAULT 0,revision INTEGER NOT NULL);
            """;
        cmd.ExecuteNonQuery();
    }

    public AuraTrip? ReadAuraTrip(long owner,long character)
    {
        using var db = factory.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT t.instance_id,t.item_id,t.town_id,t.area_id,t.seconds,t.armed_at,t.expires_at,t.landed_at,t.revision
            FROM character_aura_trip t JOIN character c ON c.character_id=t.character_id
            WHERE t.character_id=$c AND c.account_id=$a
            """;
        cmd.Parameters.AddWithValue("$a",owner);cmd.Parameters.AddWithValue("$c",character);
        using var row=cmd.ExecuteReader();
        return row.Read() ? new AuraTrip(character,row.GetInt64(0),checked((uint)row.GetInt64(1)),
            checked((uint)row.GetInt64(2)),checked((uint)row.GetInt64(3)),row.GetInt32(4),row.GetInt64(5),
            row.GetInt64(6),row.GetInt64(7),row.GetInt64(8)) : null;
    }

    private static void BindAura(SqliteCommand cmd,long owner,AuraTrip trip)
    {
        cmd.Parameters.AddWithValue("$a",owner);cmd.Parameters.AddWithValue("$c",trip.Character);
        cmd.Parameters.AddWithValue("$i",trip.Instance);cmd.Parameters.AddWithValue("$item",trip.Item);
        cmd.Parameters.AddWithValue("$town",trip.Town);cmd.Parameters.AddWithValue("$area",trip.Area);
        cmd.Parameters.AddWithValue("$seconds",trip.Seconds);
    }

    private const string WornAura = """
        EXISTS (SELECT 1 FROM character c JOIN character_item i ON i.character_id=c.character_id
            WHERE c.account_id=$a AND c.character_id=$c AND i.space=3 AND i.slot=9
                AND i.instance_id=$i AND i.item_id=$item)
        """;

    public bool ReserveAuraTrip(long owner,AuraTrip trip)
    {
        if (trip.Seconds <= 0 || trip.ArmedAt <= 0 || trip.ExpiresAt <= trip.ArmedAt || trip.LandedAt != 0) return false;
        using var db=factory.Open();using var cmd=db.CreateCommand();
        cmd.CommandText = $"""
            INSERT INTO character_aura_trip(character_id,instance_id,item_id,town_id,area_id,seconds,armed_at,expires_at,landed_at,revision)
            SELECT $c,$i,$item,$town,$area,$seconds,$now,$expiry,0,1 WHERE {WornAura}
            ON CONFLICT(character_id) DO UPDATE SET instance_id=$i,item_id=$item,town_id=$town,area_id=$area,
                seconds=$seconds,armed_at=$now,expires_at=$expiry,landed_at=0,revision=revision+1
            WHERE (landed_at>0 AND landed_at+seconds<=$now) OR (landed_at=0 AND expires_at<=$now)
            """;
        BindAura(cmd,owner,trip);cmd.Parameters.AddWithValue("$now",trip.ArmedAt);cmd.Parameters.AddWithValue("$expiry",trip.ExpiresAt);
        return cmd.ExecuteNonQuery()==1;
    }

    public bool CancelAuraTrip(long owner,long character,long revision)
    {
        using var db=factory.Open();using var cmd=db.CreateCommand();
        cmd.CommandText="""
            UPDATE character_aura_trip SET expires_at=armed_at,revision=revision+1
            WHERE character_id=$c AND revision=$revision AND landed_at=0 AND expires_at>armed_at
              AND EXISTS(SELECT 1 FROM character WHERE account_id=$a AND character_id=$c)
            """;
        cmd.Parameters.AddWithValue("$c",character);cmd.Parameters.AddWithValue("$a",owner);cmd.Parameters.AddWithValue("$revision",revision);
        return cmd.ExecuteNonQuery()==1;
    }

    public bool TryLandAuraTrip(long owner,AuraTrip trip,CharacterLocation location,CharacterLocation? previous,long now)
    {
        if (!trip.Active(now) || location.TownId!=trip.Town || location.AreaId!=trip.Area || location.State!=5 ||
            trip.Area>255 || trip.Town>0x7fffff) return false;
        using var db=factory.Open();using var tx=db.BeginTransaction(deferred:false);
        using var cmd=db.CreateCommand();cmd.Transaction=tx;
        cmd.CommandText=$"""
            UPDATE character_aura_trip SET landed_at=$now
            WHERE character_id=$c AND instance_id=$i AND item_id=$item AND town_id=$town AND area_id=$area
                AND seconds=$seconds AND revision=$revision AND landed_at=0 AND armed_at<=$now AND expires_at>$now
                AND {WornAura}
            """;
        BindAura(cmd,owner,trip);cmd.Parameters.AddWithValue("$revision",trip.Revision);cmd.Parameters.AddWithValue("$now",now);
        if (cmd.ExecuteNonQuery()!=1 || !WriteLocation(db,tx,owner,trip.Character,location,previous)) return false;
        // The point is a local database key, not a client field. Preserve the first unlock.
        cmd.Parameters.AddWithValue("$point",checked((int)((trip.Town<<8)|trip.Area)));
        cmd.CommandText="""
            INSERT INTO cn115_aura_teleport(character_id,point,unlocked_at,source) VALUES($c,$point,$now,$item)
              ON CONFLICT(character_id,point) DO NOTHING;
            INSERT INTO cn115_aura_teleport_use(character_id,point,used_at) VALUES($c,$point,$now)
              ON CONFLICT(character_id,point) DO UPDATE SET used_at=excluded.used_at;
            """;
        cmd.ExecuteNonQuery();tx.Commit();return true;
    }
}

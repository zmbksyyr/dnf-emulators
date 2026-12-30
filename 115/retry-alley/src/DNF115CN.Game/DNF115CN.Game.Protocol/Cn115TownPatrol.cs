#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// [SERVER_POLICY] Built-in, non-combat town scouts. No executable extension or outbound service.
/// Each deployed scout keeps a distinct-places journal; recall seals one immutable report per duty.
/// </summary>
public sealed class Cn115TownPatrol
{
    private const string Component="town-atlas";
    private readonly SqliteConnectionFactory database;
    private readonly SqliteCharacterStore characters;
    private readonly Cn115ServerMods mods;
    private readonly Cn115RobotHandl robots;
    private readonly string fingerprint;
    private readonly object gate=new();

    public Cn115TownPatrol(SqliteConnectionFactory database,string fingerprint,IProtocolLog log)
    {
        this.database=database;this.fingerprint=fingerprint;characters=new SqliteCharacterStore(database);
        var registry=new Cn115ServerModStore(database);registry.EnsureSchema();
        mods=new Cn115ServerMods(registry,log){SupportedApiVersions=new[]{1},OwnerAllowsAi=false,FingerprintValid=f=>f==fingerprint};
        var bodies=new Cn115RobotStore(database);bodies.EnsureSchema();robots=new Cn115RobotHandl(bodies,log);
        using var connection=database.Open();using var cmd=connection.CreateCommand();
        cmd.CommandText="""
            CREATE TABLE IF NOT EXISTS cn115_town_duty(
                robot_id INTEGER NOT NULL, duty INTEGER NOT NULL CHECK(duty>0),
                character_id INTEGER NOT NULL, slot INTEGER NOT NULL CHECK(slot BETWEEN 0 AND 3),
                started INTEGER NOT NULL, closed INTEGER, places INTEGER,
                PRIMARY KEY(robot_id,duty), UNIQUE(character_id,slot,duty));
            CREATE UNIQUE INDEX IF NOT EXISTS ix_town_duty_active ON cn115_town_duty(robot_id) WHERE closed IS NULL;
            CREATE INDEX IF NOT EXISTS ix_town_duty_character ON cn115_town_duty(character_id,closed);
            CREATE TABLE IF NOT EXISTS cn115_town_atlas(
                robot_id INTEGER NOT NULL,duty INTEGER NOT NULL,town INTEGER NOT NULL,area INTEGER NOT NULL,
                x INTEGER NOT NULL,y INTEGER NOT NULL,visited INTEGER NOT NULL,
                PRIMARY KEY(robot_id,duty,town,area),
                FOREIGN KEY(robot_id,duty) REFERENCES cn115_town_duty(robot_id,duty));
            """;
        cmd.ExecuteNonQuery();
    }

    private static string Key(long hero)=>"local.atlas."+hero.ToString(System.Globalization.CultureInfo.InvariantCulture);
    private static long Id(long hero,int slot)=>checked((1L<<48)+hero*4+slot);
    private bool Known(ServerModCn115? mod) => mod is {ApiVersion:1,SpawnAreaId:0} && mod.LibraryFingerprint==fingerprint &&
        mod.Components.SequenceEqual(new[]{Component}) && mod.Dependencies.Count==0 && mod.Permissions.Count==0;
    private bool Owns(long owner,long hero)=>owner>0 && hero>0 && hero<=(long.MaxValue-(1L<<48)-3)/4 && characters.Find(owner,hero) is not null;
    public sealed record Entry(int Slot,long Duty,long Started,long? Closed,int? Places);
    public sealed record Place(int Slot,long Duty,uint Town,uint Area,ushort X,ushort Y);
    public sealed record Body(int Slot,bool Deployed,uint Area,string TownAction);
    public sealed record Snapshot(string Key,bool Installed,bool Authorized,bool Enabled,string Ai,string Stall,
        IReadOnlyList<Body> Robots,IReadOnlyList<Entry> Duties,IReadOnlyList<Place> Atlas);
    public Snapshot? Inspect(long owner,long hero)
    {
        lock(gate)
        {
            if(!Owns(owner,hero))return null;
            var key=Key(hero);var mod=mods.Find(key);var bodies=new List<Body>();var duties=new List<Entry>();var atlas=new List<Place>();
            for(int slot=0;slot<4;slot++)
            {
                var id=Id(hero,slot);var body=robots.Find(id);
                if(body?.OwnerAccount==owner && body.Behavior==key)
                    bodies.Add(new(slot,body.Deployed,body.AreaId,robots.TownAction(id).Status.ToString()));
            }
            using var db=database.Open();using var tx=db.BeginTransaction(deferred:true);using var cmd=db.CreateCommand();cmd.Transaction=tx;
            cmd.Parameters.AddWithValue("$hero",hero);cmd.Parameters.AddWithValue("$owner",owner);cmd.Parameters.AddWithValue("$key",key);
            cmd.CommandText="""
                SELECT d.slot,d.duty,d.started,d.closed,d.places FROM cn115_town_duty d JOIN cn115_robot_body b USING(robot_id)
                WHERE d.character_id=$hero AND b.owner_account=$owner AND b.behavior=$key ORDER BY d.duty DESC,d.slot LIMIT 128
                """;
            using(var r=cmd.ExecuteReader())while(r.Read())duties.Add(new(r.GetInt32(0),r.GetInt64(1),r.GetInt64(2),r.IsDBNull(3)?null:r.GetInt64(3),r.IsDBNull(4)?null:r.GetInt32(4)));
            cmd.CommandText="""
                SELECT d.slot,t.duty,t.town,t.area,t.x,t.y FROM cn115_town_atlas t JOIN cn115_town_duty d USING(robot_id,duty)
                JOIN cn115_robot_body b USING(robot_id) WHERE d.character_id=$hero AND b.owner_account=$owner AND b.behavior=$key
                ORDER BY t.duty DESC,d.slot,t.town,t.area LIMIT 512
                """;
            using(var r=cmd.ExecuteReader())while(r.Read())atlas.Add(new(r.GetInt32(0),r.GetInt64(1),checked((uint)r.GetInt64(2)),checked((uint)r.GetInt64(3)),checked((ushort)r.GetInt32(4)),checked((ushort)r.GetInt32(5))));
            tx.Commit();return new(key,Known(mod),mod?.Authorized==true,mod?.Enabled==true,mods.CheckAi(key).Status.ToString(),mods.CheckStall(key).Status.ToString(),bodies,duties,atlas);
        }
    }

    public string Configure(long owner,long hero,string action)
    {
        lock(gate)
        {
            if(!Owns(owner,hero))return "WrongOwner";
            string key=Key(hero);var mod=mods.Find(key);
            if(mod!=null && !Known(mod))return "ConflictingModule";
            if(action=="install")
            {
                if(mod!=null)return "Unchanged";
                var result=mods.Register(new ServerModCn115(key,"Atlas-"+hero,1,new[]{Component},Array.Empty<string>(),Array.Empty<string>(),fingerprint,false,false,0,0));
                return result.Ok?"Installed":result.Status.ToString();
            }
            if(mod==null)return "NotInstalled";
            if(action is not ("authorize" or "enable" or "disable" or "revoke"))return "InvalidAction";
            if(action=="enable" && !mod.Authorized)return "NotAuthorized";
            bool authorized=action=="authorize" || (action!="revoke" && mod.Authorized);
            bool enabled=action=="enable" || (action=="authorize" && mod.Enabled);
            if(authorized==mod.Authorized && enabled==mod.Enabled)return "Unchanged";
            var updated=mods.Authorize(key,authorized,enabled);return updated.Ok?"Configured":updated.Status.ToString();
        }
    }

    public string Assign(long owner,long hero,int slot,string action,long duty)
    {
        lock(gate)
        {
            if(!Owns(owner,hero))return "WrongOwner";
            if(slot is <0 or >3)return "InvalidSlot";
            var me=characters.Find(owner,hero)!;string key=Key(hero);var mod=mods.Find(key);
            if(action!="recall" && (!Known(mod) || mod is not {Authorized:true,Enabled:true}))return "Inactive";
            long robot=Id(hero,slot);var body=robots.Find(robot);
            if(body!=null && (body.OwnerAccount!=owner || body.Behavior!=key))return "ConflictingRobot";
            if(action=="register")
            {
                if(duty!=0)return "InvalidDuty";
                if(body!=null)return "Unchanged";
                var response=robots.Register(owner,robot,Encoding.ASCII.GetBytes("Scout"+(char)('A'+slot)),key,me.AreaId);
                return response.Ok?"Registered":response.Status.ToString();
            }
            if(body==null)return "UnknownRobot";
            if(action is not ("deploy" or "recall"))return "InvalidAction";
            if(duty<=0 || duty>int.MaxValue)return "InvalidDuty";
            using var db=database.Open();using var tx=db.BeginTransaction(deferred:false);using var cmd=db.CreateCommand();cmd.Transaction=tx;
            cmd.Parameters.AddWithValue("$id",robot);cmd.Parameters.AddWithValue("$d",duty);cmd.Parameters.AddWithValue("$owner",owner);
            cmd.Parameters.AddWithValue("$hero",hero);cmd.Parameters.AddWithValue("$slot",slot);cmd.Parameters.AddWithValue("$key",key);
            cmd.CommandText="SELECT coalesce(max(duty),0) FROM cn115_town_duty WHERE robot_id=$id AND character_id=$hero";
            long prior=Convert.ToInt64(cmd.ExecuteScalar());bool deploy=action=="deploy";
            if(deploy)
            {
                if(body.Deployed)return duty==prior?"Unchanged":"Busy";
                if(duty!=prior+1)return "InvalidDuty";
                cmd.CommandText="SELECT count(*) FROM cn115_robot_body WHERE owner_account=$owner AND deployed=1";
                if(Convert.ToInt64(cmd.ExecuteScalar())>=Cn115RobotHandl.MaxDeployed)return "TeamFull";
                cmd.CommandText="INSERT INTO cn115_town_duty(robot_id,duty,character_id,slot,started) VALUES($id,$d,$hero,$slot,unixepoch())";
            }
            else
            {
                if(prior!=duty)return "InvalidDuty";
                if(!body.Deployed)return "Unchanged";
                cmd.CommandText="""
                    UPDATE cn115_town_duty SET closed=unixepoch(),places=(SELECT count(*) FROM cn115_town_atlas WHERE robot_id=$id AND duty=$d)
                    WHERE robot_id=$id AND duty=$d AND character_id=$hero AND closed IS NULL
                    """;
            }
            if(cmd.ExecuteNonQuery()!=1)return "Changed";
            cmd.Parameters.AddWithValue("$out",deploy?1:0);
            cmd.CommandText="UPDATE cn115_robot_body SET deployed=$out WHERE robot_id=$id AND owner_account=$owner AND behavior=$key AND deployed<>$out";
            if(cmd.ExecuteNonQuery()!=1)return "Changed";
            tx.Commit();return deploy?"Deployed":"Recalled";
        }
    }

    // Called only for a normal, saved town trip, never for a raid, training or elite combat entry.
    public void Arrive(SqliteConnection db,SqliteTransaction tx,long owner,long hero,CharacterLocation place)
    {
        using var cmd=db.CreateCommand();cmd.Transaction=tx;
        cmd.Parameters.AddWithValue("$owner",owner);cmd.Parameters.AddWithValue("$hero",hero);cmd.Parameters.AddWithValue("$key",Key(hero));
        cmd.Parameters.AddWithValue("$town",place.TownId);cmd.Parameters.AddWithValue("$area",place.AreaId);cmd.Parameters.AddWithValue("$x",place.X);cmd.Parameters.AddWithValue("$y",place.Y);
        cmd.Parameters.AddWithValue("$fp",fingerprint);cmd.Parameters.AddWithValue("$component",Component);
        const string active="""
            FROM cn115_town_duty d JOIN cn115_robot_body b USING(robot_id) JOIN cn115_server_mod m ON b.behavior=m.stable_id
            WHERE d.character_id=$hero AND d.closed IS NULL AND b.owner_account=$owner AND b.deployed=1 AND b.behavior=$key
            AND m.enabled=1 AND m.authorized=1 AND m.fingerprint=$fp AND m.api_version=1 AND m.components=$component
            AND m.permissions='' AND m.dependencies='' AND m.spawn_area=0
            """;
        cmd.CommandText=$"""
            INSERT INTO cn115_town_atlas(robot_id,duty,town,area,x,y,visited)
                SELECT d.robot_id,d.duty,$town,$area,$x,$y,unixepoch() {active}
                ON CONFLICT(robot_id,duty,town,area) DO NOTHING;
            UPDATE cn115_robot_body SET area_id=$area WHERE robot_id IN (SELECT d.robot_id {active}) AND area_id<>$area;
            """;
        cmd.ExecuteNonQuery();
    }
}

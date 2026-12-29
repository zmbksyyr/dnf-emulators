using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Persistence;
using DNF115CN.Pvf;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public interface IGuildCreationRules { bool TryGetCost(out long cost); }

/// <summary>Live positive PVF cost, not a build-time copied number or fallback.</summary>
public sealed class Cn115LiveGuildCreationRules : IGuildCreationRules
{
    public static long Parse(System.Collections.Generic.IReadOnlyList<PvfToken> tokens)
    {
        int found=-1;
        for(int i=0;i<tokens.Count;i++)if(tokens[i].Label=="guild create cost") {
            if(found>=0)throw new InvalidDataException("Duplicate guild creation cost");found=i;
        }
        if(found<0 || found+1>=tokens.Count || !tokens[found+1].IsInteger || tokens[found+1].Bits<=0)
            throw new InvalidDataException("Missing positive PVF guild creation cost");
        return tokens[found+1].Bits;
    }
    public bool TryGetCost(out long cost)
    {
        cost=0;var current=PvfGameContent.Current;if(current is null)return false;
        try {cost=Parse(current.Source.Read("etc/guild.etc"));return true;}
        catch(Exception ex) when(ex is IOException or InvalidDataException or PvfFormatException or ArgumentException or OverflowException) {return false;}
    }
}

/// <summary>Guild creation and wallet deduction share the SAME main connection,
/// transaction and FULL-synchronous WAL commit. The caller's guard must validate
/// both current actor selections AND the R91 reservation lease before each write
/// boundary. The caller must serialize actor selection/disconnect transitions
/// with the entire Commit call. An in-memory pending.Commit is only
/// notification-side bookkeeping, not the durable authority.</summary>
public sealed class Cn115GuildCreateDurable
{
    private readonly SqliteConnectionFactory main;
    private readonly IGuildCreationRules rules;
    private readonly TimeProvider clock;
    private readonly Action<string>? boundary;
    private readonly Func<Cn115GuildCreatePending.Reservation,bool> validateLease;
    private readonly byte creatorRealm;
    private static readonly Encoding Cp936=StrictEncoding();
    private static Encoding StrictEncoding() {Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);return Encoding.GetEncoding(936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);}
    public Cn115GuildCreateDurable(SqliteConnectionFactory main,Cn115GuildSchema schema,
        IGuildCreationRules rules,Func<Cn115GuildCreatePending.Reservation,bool> validateLease,byte creatorRealm,TimeProvider? clock=null,Action<string>? boundary=null)
    {
        if(!string.Equals(Path.GetFullPath(main.DatabasePath),Path.GetFullPath(schema.Path),StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Guild creation requires co-located main wallet and guild storage");
        ArgumentNullException.ThrowIfNull(validateLease);
        if(creatorRealm is 0 or >249)throw new ArgumentOutOfRangeException(nameof(creatorRealm));
        this.main=main;this.rules=rules;this.validateLease=validateLease;this.creatorRealm=creatorRealm;this.clock=clock??TimeProvider.System;this.boundary=boundary;
    }
    private static byte[] Fingerprint(Cn115GuildCreatePending.Certification c)
    {
        using var m=new MemoryStream();using(var w=new BinaryWriter(m,Encoding.UTF8,true)) {
            w.Write(c.Creator.Realm);w.Write(c.Creator.Account);w.Write(c.Creator.Character);
            w.Write(c.Target.Realm);w.Write(c.Target.Account);w.Write(c.Target.Character);
            w.Write(c.GuildName);w.Write(c.Promotion);w.Write(c.Version);
        }
        return SHA256.HashData(m.ToArray());
    }
    public GuildResult Commit(Cn115GuildCreatePending.Reservation reservation,Action ensureCurrentSelection)
    {
        ArgumentNullException.ThrowIfNull(reservation);ArgumentNullException.ThrowIfNull(ensureCurrentSelection);
        var c=reservation.Certification;var actor=c.Creator;
        if(reservation.RequestId==Guid.Empty || reservation.LeaseId==Guid.Empty || c.RequestId!=reservation.RequestId
            || actor.Realm!=creatorRealm || actor.Account<=0 || actor.Character<=0
            || c.Target.Realm!=creatorRealm || c.Target.Account<=0 || c.Target.Character<=0
            || string.IsNullOrWhiteSpace(c.GuildName) || string.IsNullOrWhiteSpace(c.Promotion)
            || c.GuildName.Any(char.IsControl) || c.Promotion.Any(x=>char.IsControl(x)&&x is not ('\r' or '\n')))
            return GuildResult.Fail(GuildStatus.Invalid);
        byte[] name,promotion;
        try {name=Cp936.GetBytes(c.GuildName);promotion=Cp936.GetBytes(c.Promotion);}
        catch(EncoderFallbackException){return GuildResult.Fail(GuildStatus.Invalid);}
        if(name.Length is <1 or >14 || c.Promotion.Length>255 || promotion.Length>510
            || Cp936.GetString(name)!=c.GuildName || Cp936.GetString(promotion)!=c.Promotion)
            return GuildResult.Fail(GuildStatus.Invalid);
        byte[] fingerprint=Fingerprint(c);string request=c.RequestId.ToString("N");
        ensureCurrentSelection();
        using var connection=main.Open();
        using(var p=connection.CreateCommand()){p.CommandText="PRAGMA synchronous=FULL;";p.ExecuteNonQuery();}
        using var tx=connection.BeginTransaction(deferred:false);
        boundary?.Invoke("create-begin");ensureCurrentSelection();
        using var q=connection.CreateCommand();q.Transaction=tx;
        q.Parameters.AddWithValue("$request",request);
        q.Parameters.AddWithValue("$account",actor.Account);q.Parameters.AddWithValue("$character",actor.Character);
        q.Parameters.AddWithValue("$targetAccount",c.Target.Account);q.Parameters.AddWithValue("$targetCharacter",c.Target.Character);
        q.CommandText="SELECT COUNT(*) FROM character WHERE character_id=$character AND account_id=$account;";
        if(Convert.ToInt64(q.ExecuteScalar(),CultureInfo.InvariantCulture)!=1)return GuildResult.Fail(GuildStatus.Invalid);
        q.CommandText="SELECT COUNT(*) FROM character WHERE character_id=$targetCharacter AND account_id=$targetAccount;";
        if(Convert.ToInt64(q.ExecuteScalar(),CultureInfo.InvariantCulture)!=1)return GuildResult.Fail(GuildStatus.Invalid);
        q.CommandText="SELECT fingerprint,creator_realm,creator_account,creator_character,guild_id FROM guild_create_receipt WHERE request_id=$request;";
        using(var r=q.ExecuteReader())if(r.Read()) {
            if(!CryptographicOperations.FixedTimeEquals((byte[])r[0],fingerprint) || r.GetInt64(1)!=actor.Realm || r.GetInt64(2)!=actor.Account || r.GetInt64(3)!=actor.Character)
                return GuildResult.Fail(GuildStatus.Conflict);
            long guild=r.GetInt64(4);ensureCurrentSelection();return GuildResult.Success(guild);
        }
        if(c.State!=Cn115GuildCreatePending.State.Reserved || c.Deadline<=clock.GetUtcNow() || c.CreatedAt>clock.GetUtcNow() || !validateLease(reservation))
            return GuildResult.Fail(GuildStatus.Invalid);
        if(!rules.TryGetCost(out long cost) || cost<=0 || cost>uint.MaxValue)return GuildResult.Fail(GuildStatus.RulesUnavailable);
        q.CommandText="SELECT EXISTS(SELECT 1 FROM guild_member WHERE character_id IN ($character,$targetCharacter));";
        if(Convert.ToInt64(q.ExecuteScalar(),CultureInfo.InvariantCulture)!=0)return GuildResult.Fail(GuildStatus.AlreadyInGuild);
        q.Parameters.AddWithValue("$name",c.GuildName);q.Parameters.AddWithValue("$bytes",name);
        q.CommandText="SELECT EXISTS(SELECT 1 FROM guild WHERE name=$name OR name_bytes=$bytes);";
        if(Convert.ToInt64(q.ExecuteScalar(),CultureInfo.InvariantCulture)!=0)return GuildResult.Fail(GuildStatus.NameTaken);
        q.Parameters.AddWithValue("$cost",cost);
        ensureCurrentSelection();if(!validateLease(reservation))return GuildResult.Fail(GuildStatus.Conflict);
        q.CommandText="UPDATE character_wallet SET gold=gold-$cost WHERE character_id=$character AND gold>=$cost AND EXISTS(SELECT 1 FROM character WHERE character_id=$character AND account_id=$account);";
        if(q.ExecuteNonQuery()!=1)return GuildResult.Fail(GuildStatus.InsufficientResources);
        boundary?.Invoke("create-after-debit");
        // C731 promotion is not the C154 notice. Unknown metadata remains NULL.
        q.Parameters.AddWithValue("$promotion",promotion);q.Parameters.AddWithValue("$at",clock.GetUtcNow().ToString("O",CultureInfo.InvariantCulture));
        q.CommandText="INSERT INTO guild(name,name_bytes,introduction,created_at,promotion_text) VALUES($name,$bytes,X'',$at,$promotion) RETURNING guild_id;";
        long guildId=Convert.ToInt64(q.ExecuteScalar(),CultureInfo.InvariantCulture);
        q.Parameters.AddWithValue("$guild",guildId);
        q.CommandText="INSERT INTO guild_member(character_id,guild_id,rank,joined_at,memo) VALUES($character,$guild,1,$at,X''); INSERT INTO guild_hall(guild_id,experience,fund,crystal) VALUES($guild,0,0,0); INSERT INTO guild_point(guild_id,points) VALUES($guild,0);";
        q.ExecuteNonQuery();boundary?.Invoke("create-after-guild");
        q.Parameters.AddWithValue("$fingerprint",fingerprint);q.Parameters.AddWithValue("$realm",actor.Realm);
        q.CommandText="INSERT INTO guild_create_receipt(request_id,fingerprint,creator_realm,creator_account,creator_character,guild_id,cost,committed_at) VALUES($request,$fingerprint,$realm,$account,$character,$guild,$cost,$at);";
        q.ExecuteNonQuery();boundary?.Invoke("create-after-receipt");
        ensureCurrentSelection();if(!validateLease(reservation))return GuildResult.Fail(GuildStatus.Conflict);boundary?.Invoke("create-before-commit");
        tx.Commit();boundary?.Invoke("create-after-commit");
        return GuildResult.Success(guildId);
    }
}

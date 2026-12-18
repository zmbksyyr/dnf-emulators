using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Dnf100.Multiplayer;

internal readonly record struct NativeTradeSelection(uint Mid,long Account,ushort Actor,ushort Slot)
{
    internal bool Valid=>Mid!=0&&Account>0&&Actor!=0;
    internal string ExistsSql=>FormattableString.Invariant($"""
        exists(select 1 from dfo_identity.dfo_accounts a join dfo_identity.dfo_characters d using(account_id)
               where a.m_id='{Mid}' and d.account_id={Account} and d.character_id={Actor} and d.slot_index={Slot} and d.delete_flag=0)
        """);
}

internal sealed record NativeReleasedSelection(JsonElement Owner,long AccountRevision,long CharacterRevision);

// Runs beside the native server. No database credentials or SQL are accepted from a game packet.
// 普通物品已接入保留账号；生产账号仍等待原生所有权及客户端验收。
internal sealed class NativeGoldTradeStore(Func<string,CancellationToken,Task<string>> execute,bool allowAuthenticatedOrdinaryAccounts=false)
{
    private sealed record Owner(long Account,Guid Instance,Guid Session,long Generation,long Epoch);
    private sealed record Lease(uint Mid,Owner Owner,LauncherLoginBinding? Launcher);
    private readonly ConcurrentDictionary<Guid,Lease> leases=new();
    private const string Action="compat_reserved_trade_gold_v45";
    internal bool AllowsOrdinaryAccounts=>allowAuthenticatedOrdinaryAccounts;

    internal static NativeGoldTradeStore FromNativeConfig(string configPath)=>new(new NativePostgres(configPath).Execute);

    internal async Task Authenticate(Guid connection,uint mid,CancellationToken token,LauncherLoginBinding? launcher=null)
    {
        long? reservedAccount=ReservedAccount(mid);
        if(reservedAccount is null&&(!allowAuthenticatedOrdinaryAccounts||launcher is null))return;
        if(launcher is not null&&(!launcher.Established||launcher.Mid!=mid))
            throw new InvalidDataException("Native trade identity differs from the launcher");
        if(leases.ContainsKey(connection))throw new InvalidOperationException("Native trade connection already authenticated");
        string accountFilter=reservedAccount is {} account?FormattableString.Invariant($"p.account_id={account} and "):"";
        var rows=await Query(FormattableString.Invariant($"select json_build_object('account',p.account_id,'epoch',p.owner_epoch,'owner',to_jsonb(o)) from dfo_platform.persistence_accounts p join dfo_identity.dfo_accounts a using(account_id) join dfo_identity.account_lifecycle_owners o using(account_id) where {accountFilter}a.m_id='{mid}';"),token);
        if(rows.Length!=1)throw new InvalidDataException("Original native account owner unavailable");
        var owner=ReadOwner(rows[0]);
        if(reservedAccount.HasValue&&owner.Account!=reservedAccount.Value||!leases.TryAdd(connection,new(mid,owner,launcher)))
            throw new InvalidDataException("Original native account binding differs");
    }

    internal void Forget(Guid connection)=>leases.TryRemove(connection,out _);

    // Call after the original character's release acknowledgement and while
    // its selection is held. A newer owner or revoked launcher cannot submit.
    internal async Task<NativeReleasedSelection?> CaptureReleasedSelection(Guid connection,NativeTradeSelection selection,CancellationToken token)
    {
        if(!selection.Valid||!OwnsConnection(connection,selection.Mid,selection.Actor,out var lease)||
           lease.Owner.Account!=selection.Account||lease.Launcher is null)return null;
        var rows=await Query($"""
            select json_build_object('account',p.account_id,'epoch',p.owner_epoch,'owner',to_jsonb(o),
                'accountRevision',p.revision,'characterRevision',c.revision)
              from dfo_platform.persistence_accounts p join dfo_identity.account_lifecycle_owners o using(account_id)
              join dfo_identity.dfo_characters d using(account_id)
              join dfo_platform.persistence_characters c using(character_id)
             where p.account_id={selection.Account} and c.character_id={selection.Actor} and {selection.ExistsSql};
            """,token);
        if(rows.Length!=1)return null;
        var row=rows[0];var observed=ReadOwner(row);var original=lease.Owner;
        if(observed.Account!=original.Account||observed.Instance!=original.Instance||observed.Session!=original.Session||
           observed.Generation!=original.Generation||observed.Epoch<=original.Epoch||!await lease.Launcher.CheckCurrent(token)||
           !leases.TryGetValue(connection,out var latest)||!ReferenceEquals(latest,lease))return null;
        return new(row.GetProperty("owner"),row.GetProperty("accountRevision").GetInt64(),row.GetProperty("characterRevision").GetInt64());
    }

    internal async Task<NativeTradeOfferBook> OpenItems(MirrorPeer first,MirrorPeer second,NativeTradeItemCatalog catalog,CancellationToken token)
    {
        var firstOwner=SelectedOwner(first);
        var secondOwner=SelectedOwner(second);
        if(firstOwner.Account==secondOwner.Account||firstOwner.Actor==secondOwner.Actor)
            throw new InvalidDataException("An item trade requires two different owners");
        var (a,b)=await NativeItemTransaction.CapturePair(firstOwner,first.TradeInventory.Expansion,
            secondOwner,second.TradeInventory.Expansion,execute,token);
        return new(a,b,first.TradeInventory,second.TradeInventory,catalog.Resolve,catalog.MainRow,(x,y)=>new(a,b,x,y,catalog));
    }

    internal NativeTradeSelection SelectedOwner(MirrorPeer peer)
    {
        if(peer.SelectionSlot is not {} slot||!OwnsConnection(peer.Id,peer.NativeRoutingKey,peer.Actor,out var lease))
            throw new InvalidDataException("Native item window lacks the authenticated inventory owner");
        if(!peer.TradeInventory.Ready)throw new InvalidDataException("Native item window lacks its main inventory: "+peer.TradeInventory.InvalidReason);
        return new(lease.Mid,lease.Owner.Account,peer.Actor,slot);
    }

    internal Task<bool> Commit(ReservedGoldTradeTicket ticket,CancellationToken token)=>Commit(ticket,token,ticket.Items);

    internal async Task<bool> Commit(ReservedGoldTradeTicket ticket,CancellationToken token,NativeItemTransaction? items)
    {
        if(ticket.Operation==Guid.Empty||ticket.First.Connection==ticket.Second.Connection||ticket.First.Actor==ticket.Second.Actor)
            throw new InvalidDataException("Trade identities overlap");
        var participants=new[]{ticket.First,ticket.Second}.Select(side=>(Side:side,Lease:Bind(side))).OrderBy(p=>p.Lease.Owner.Account).ToArray();
        if(participants[0].Lease.Owner.Account==participants[1].Lease.Owner.Account)
            throw new InvalidDataException("A trade requires two different accounts");
        var sides=participants.Select(p=>p.Side).ToArray();
        var bound=participants.Select(p=>p.Lease).ToArray();
        var owners=participants.ToDictionary(p=>p.Side.Actor,p=>new NativeTradeSelection(p.Side.Mid,p.Lease.Owner.Account,p.Side.Actor,p.Side.Slot));
        for(int i=0;i<2;i++)if(sides[i].Before>int.MaxValue||sides[i].Offered>sides[i].Before||(ulong)sides[i].Before-sides[i].Offered+sides[1-i].Offered>int.MaxValue)
            throw new InvalidDataException("Trade quote exceeds native gold range");
        string operation=ticket.Operation.ToString("D");
        byte[] intent=items is null?JsonSerializer.SerializeToUtf8Bytes(new{operation,sides}):JsonSerializer.SerializeToUtf8Bytes(new{operation,sides,items=items.Intent});
        string intentHash=Convert.ToHexStringLower(SHA256.HashData(intent));
        var receipt=await Receipt(operation,intentHash,token);
        if(receipt){if(items is not null)await items.VerifyReceipt(owners,operation,intentHash,execute,token);return true;}
        var plan=new List<object>();
        var walletReads=await Task.WhenAll(sides.Select((side,i)=>ReadWallet(side,bound[i].Owner.Account,token)));
        for(int i=0;i<2;i++)
        {
            var side=sides[i];long account=bound[i].Owner.Account;
            var rows=walletReads[i];
            if(rows.Length!=1)return false;
            var row=rows[0];var owner=ReadOwner(row);var original=bound[i].Owner;
            if(owner.Account!=original.Account||owner.Instance!=original.Instance||owner.Session!=original.Session||owner.Generation!=original.Generation||owner.Epoch<=original.Epoch)return false;
            byte[] before=Convert.FromHexString(row.GetProperty("core").GetString()!);
            if(before.Length!=99||!before.AsSpan(0,5).SequenceEqual(new byte[]{11,0,0,0,0})||BinaryPrimitives.ReadUInt32LittleEndian(before.AsSpan(5))!=side.Before)return false;
            long accountRevision=row.GetProperty("accountRevision").GetInt64(),characterRevision=row.GetProperty("characterRevision").GetInt64(),uid=row.GetProperty("uid").GetInt64();
            if(accountRevision<0||characterRevision<0||uid<=0)throw new InvalidDataException("Native persistence revision invalid");
            uint afterValue=checked(side.Before-side.Offered+sides[1-i].Offered);byte[] after=before.ToArray();BinaryPrimitives.WriteUInt32LittleEndian(after.AsSpan(5),afterValue);
            plan.Add(new{account,actor=side.Actor,slot=side.Slot,mid=side.Mid.ToString(CultureInfo.InvariantCulture),owner=row.GetProperty("owner"),accountRevision,characterRevision,uid,
                before=Convert.ToHexStringLower(before),after=Convert.ToHexStringLower(after),old=side.Before,@new=afterValue,
                beforeHash=Convert.ToHexStringLower(SHA256.HashData(before)),afterHash=Convert.ToHexStringLower(SHA256.HashData(after))});
        }
        NativeItemSql? itemSql=items is null?null:await items.Prepare(owners,operation,intentHash,execute,token);
        string sql=CommitSql(operation,intentHash,JsonSerializer.Serialize(plan),itemSql);
        var allowed=await Task.WhenAll(bound.Select(lease=>lease.Launcher?.CheckCurrent(token)??Task.FromResult(true)));
        token.ThrowIfCancellationRequested();
        if(allowed.Any(value=>!value))return false;
        for(int i=0;i<2;i++)if(!leases.TryGetValue(sides[i].Connection,out var current)||!ReferenceEquals(current,bound[i]))return false;
        // A transport exception is UNKNOWN, never a known rejection. The caller disconnects both native owners.
        var result=await Query(sql,token);
        if(result.Length!=1||!result[0].TryGetProperty("committed",out var committed))throw new InvalidDataException("Native atomic trade result missing");
        bool ok=committed.GetBoolean();
        if(await Receipt(operation,intentHash,token)!=ok)throw new InvalidDataException("Native atomic trade receipt disagrees");
        if(ok&&items is not null)await items.VerifyReceipt(owners,operation,intentHash,execute,token);
        return ok;

        Lease Bind(ReservedGoldTradeSide side)
        {
            if(!OwnsConnection(side.Connection,side.Mid,side.Actor,out var lease))
                throw new InvalidDataException("Trade lacks its original native connection");
            return lease;
        }
    }

    private Task<JsonElement[]> ReadWallet(ReservedGoldTradeSide side,long account,CancellationToken token)=>Query($"select json_build_object('account',p.account_id,'epoch',p.owner_epoch,'owner',to_jsonb(o),'accountRevision',p.revision,'characterRevision',c.revision,'uid',g.item_uid,'core',encode(g.item_core,'hex')) from dfo_platform.persistence_accounts p join dfo_identity.dfo_accounts a using(account_id) join dfo_identity.account_lifecycle_owners o using(account_id) join dfo_identity.dfo_characters d on d.account_id=p.account_id join dfo_platform.persistence_characters c on c.character_id=d.character_id join dfo_inventory.dfo_character_inventory g on g.character_id=d.character_id and g.list_type=0 and g.slot_index=0 where p.account_id={account} and a.m_id='{side.Mid}' and d.character_id={side.Actor} and d.slot_index={side.Slot} and d.delete_flag=0;",token);

    private async Task<bool> Receipt(string operation,string hash,CancellationToken token)
    {
        var rows=await Query($"select json_build_object('total',count(*),'matched',count(*) filter(where payload_json::jsonb->>'intentHash'='{hash}'),'delta',coalesce(sum(count_delta),0)) from dfo_inventory.inventory_audit_log where action_name='{Action}' and session_id='{operation}';",token);
        if(rows.Length!=1)throw new InvalidDataException("Native receipt unavailable");
        long total=rows[0].GetProperty("total").GetInt64();if(total==0)return false;
        if(total!=2||rows[0].GetProperty("matched").GetInt64()!=2||rows[0].GetProperty("delta").GetInt64()!=0)throw new InvalidDataException("Conflicting native trade receipt");
        return true;
    }

    private async Task<JsonElement[]> Query(string sql,CancellationToken token)
    {
        string output=await execute(sql,token);
        return output.Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).Select(line=>{using var doc=JsonDocument.Parse(line);return doc.RootElement.Clone();}).ToArray();
    }
    private static long? ReservedAccount(uint mid)=>mid==1906110601?3:mid==1906110602?5:null;
    private bool OwnsConnection(Guid connection,uint mid,ushort actor,out Lease lease)
    {
        if(actor!=0&&leases.TryGetValue(connection,out var current)&&current.Mid==mid&&
           (ReservedAccount(mid) is {} reserved?actor==reserved:allowAuthenticatedOrdinaryAccounts&&current.Launcher is not null))
        {
            lease=current;
            return true;
        }
        lease=null!;
        return false;
    }

    internal static async Task<bool> SelectionBelongsToAccount(Func<string,CancellationToken,Task<string>> read,uint mid,long account,ushort actor,ushort slot,CancellationToken token)
    {
        var selection=new NativeTradeSelection(mid,account,actor,slot);
        if(!selection.Valid)return false;
        using var result=JsonDocument.Parse(await read($"select to_json({selection.ExistsSql});",token));
        return result.RootElement.GetBoolean();
    }
    private static Owner ReadOwner(JsonElement row)
    {
        var native=row.GetProperty("owner");
        var owner=new Owner(native.GetProperty("account_id").GetInt64(),native.GetProperty("gameplay_instance_id").GetGuid(),native.GetProperty("session_id").GetGuid(),native.GetProperty("generation").GetInt64(),native.GetProperty("epoch").GetInt64());
        if(owner.Account<=0||owner.Account!=row.GetProperty("account").GetInt64()||owner.Epoch!=row.GetProperty("epoch").GetInt64()||owner.Instance==Guid.Empty||owner.Session==Guid.Empty||owner.Generation<=0||owner.Epoch<=0)throw new InvalidDataException("Native owner stamp invalid");
        return owner;
    }

    private static string CommitSql(string operation,string hash,string plan,NativeItemSql? items)
    {
        string delimiter;
        do{delimiter="$native_trade_"+Guid.NewGuid().ToString("N")+"$";}
        while(plan.Contains(delimiter,StringComparison.Ordinal)||items is not null&&(items.Variables+items.Validate+items.Apply).Contains(delimiter,StringComparison.Ordinal));
        return $$"""
        BEGIN READ WRITE;
        SET LOCAL statement_timeout='5s';
        SET LOCAL lock_timeout='1s';
        SET LOCAL standard_conforming_strings=on;
        CREATE TEMP TABLE compat_trade_result(committed boolean) ON COMMIT PRESERVE ROWS;
        {{items?.Setup??""}}
        CREATE FUNCTION pg_temp.compat_gold_commit() RETURNS boolean LANGUAGE plpgsql AS {{delimiter}}
        DECLARE plan jsonb := '{{plan.Replace("'","''")}}'; row jsonb; n integer; actual bytea; account_ids bigint[]; character_ids bigint[];
        {{items?.Variables??""}}
        BEGIN
          PERFORM pg_advisory_xact_lock(100100,45);
          SELECT count(*) INTO n FROM dfo_inventory.inventory_audit_log WHERE action_name='{{Action}}' AND session_id='{{operation}}' AND payload_json::jsonb->>'intentHash'='{{hash}}';
          IF n=2 THEN RETURN true; END IF;
          IF n<>0 OR EXISTS(SELECT 1 FROM dfo_inventory.inventory_audit_log WHERE action_name='{{Action}}' AND session_id='{{operation}}') THEN RAISE EXCEPTION 'Conflicting trade receipt'; END IF;
          SELECT array_agg((value->>'account')::bigint),array_agg((value->>'actor')::bigint)
            INTO account_ids,character_ids FROM jsonb_array_elements(plan);
          PERFORM 1 FROM dfo_platform.persistence_accounts WHERE account_id=ANY(account_ids) ORDER BY account_id FOR UPDATE;
          PERFORM 1 FROM dfo_platform.persistence_characters WHERE character_id=ANY(character_ids) ORDER BY character_id FOR UPDATE;
          PERFORM 1 FROM dfo_identity.account_lifecycle_owners WHERE account_id=ANY(account_ids) ORDER BY account_id FOR UPDATE;
          IF EXISTS(SELECT 1 FROM dfo_identity.dfo_account_lifecycle_operations WHERE account_id=ANY(account_ids) AND NOT settled)
             OR EXISTS(SELECT 1 FROM dfo_inventory.dfo_asset_operations WHERE account_id=ANY(account_ids) AND NOT is_settled)
             OR EXISTS(SELECT 1 FROM dfo_inventory.dfo_inventory_operations WHERE account_id=ANY(account_ids) AND NOT is_settled)
             OR EXISTS(SELECT 1 FROM dfo_inventory.item_processing_account_slots WHERE account_id=ANY(account_ids) AND NOT is_settled)
             THEN RAISE EXCEPTION USING ERRCODE='P1045', MESSAGE='Pending native work'; END IF;
          FOR row IN SELECT value FROM jsonb_array_elements(plan) LOOP
            PERFORM 1 FROM dfo_identity.dfo_characters
              WHERE character_id=(row->>'actor')::bigint AND account_id=(row->>'account')::bigint
                AND slot_index=(row->>'slot')::integer AND delete_flag=0 FOR UPDATE;
            IF NOT FOUND THEN RAISE EXCEPTION USING ERRCODE='P1045', MESSAGE='Native character selection changed'; END IF;
            IF NOT EXISTS(SELECT 1 FROM dfo_identity.dfo_accounts WHERE account_id=(row->>'account')::bigint AND m_id=row->>'mid')
              OR NOT EXISTS(SELECT 1 FROM dfo_identity.account_lifecycle_owners o WHERE account_id=(row->>'account')::bigint AND to_jsonb(o)=row->'owner')
              OR NOT EXISTS(SELECT 1 FROM dfo_platform.persistence_accounts WHERE account_id=(row->>'account')::bigint AND revision=(row->>'accountRevision')::bigint AND owner_epoch=(row->'owner'->>'epoch')::bigint)
              OR NOT EXISTS(SELECT 1 FROM dfo_platform.persistence_characters WHERE character_id=(row->>'actor')::bigint AND revision=(row->>'characterRevision')::bigint)
              THEN RAISE EXCEPTION USING ERRCODE='P1045', MESSAGE='Native owner or revision changed'; END IF;
            SELECT item_core INTO actual FROM dfo_inventory.dfo_character_inventory WHERE character_id=(row->>'actor')::bigint AND list_type=0 AND slot_index=0 AND item_uid=(row->>'uid')::bigint FOR UPDATE;
            IF actual IS NULL OR actual<>decode(row->>'before','hex') THEN RAISE EXCEPTION USING ERRCODE='P1045', MESSAGE='Native gold core changed'; END IF;
          END LOOP;
          {{items?.Validate??""}}
          FOR row IN SELECT value FROM jsonb_array_elements(plan) LOOP
            UPDATE dfo_inventory.dfo_character_inventory SET item_core=decode(row->>'after','hex'),updated_at=to_char(statement_timestamp() AT TIME ZONE 'UTC','YYYY-MM-DD HH24:MI:SS') WHERE item_uid=(row->>'uid')::bigint AND character_id=(row->>'actor')::bigint AND list_type=0 AND slot_index=0 AND item_core=decode(row->>'before','hex');
            GET DIAGNOSTICS n=ROW_COUNT; IF n<>1 THEN RAISE EXCEPTION USING ERRCODE='P1045', MESSAGE='Native gold compare-and-swap failed'; END IF;
            UPDATE dfo_platform.persistence_accounts SET revision=revision+1 WHERE account_id=(row->>'account')::bigint;
            UPDATE dfo_platform.persistence_characters SET revision=revision+1 WHERE character_id=(row->>'actor')::bigint;
            INSERT INTO dfo_inventory.inventory_audit_log(session_id,owner_scope,owner_id,character_id,account_id,action_name,list_type,slot_index,item_id,item_kind,value_before,value_after,count_before,count_after,count_delta,before_core_hash,after_core_hash,payload_json)
              VALUES('{{operation}}','character',(row->>'actor')::bigint,(row->>'actor')::bigint,(row->>'account')::bigint,'{{Action}}',0,0,0,11,(row->>'old')::bigint,(row->>'new')::bigint,(row->>'old')::bigint,(row->>'new')::bigint,(row->>'new')::bigint-(row->>'old')::bigint,row->>'beforeHash',row->>'afterHash','{"operationId":"{{operation}}","intentHash":"{{hash}}","reservedDiagnostic":true}');
            -- native-gold-participant-written
          END LOOP;
          {{items?.Apply??""}}
          RETURN true;
        EXCEPTION WHEN SQLSTATE 'P1045' THEN RETURN false;
        END {{delimiter}};
        INSERT INTO compat_trade_result SELECT pg_temp.compat_gold_commit();
        COMMIT;
        SELECT json_build_object('committed',committed) FROM compat_trade_result;
        """;
    }
}

internal sealed class NativePostgres
{
    private readonly string executable,host,port,user,database,password;
    internal NativePostgres(string configPath)
    {
        if(!Path.IsPathFullyQualified(configPath))throw new ArgumentException("Absolute native server config path required");
        using var config=JsonDocument.Parse(File.ReadAllText(configPath));var c=config.RootElement;
        var connection=new DbConnectionStringBuilder{ConnectionString=c.GetProperty("PostgresConnectionString").GetString()!};
        executable=Path.Combine(c.GetProperty("PostgresBinDirectory").GetString()!,"psql.exe");
        host=c.GetProperty("PostgresHost").GetString()!;port=c.GetProperty("PostgresPort").ToString();
        if(!System.Net.IPAddress.TryParse(host,out var address)||!System.Net.IPAddress.IsLoopback(address)||!Path.IsPathFullyQualified(executable)||!File.Exists(executable))throw new InvalidOperationException("Native trade store requires local PostgreSQL");
        user=Convert.ToString(connection.TryGetValue("Username",out var username)?username:connection["User ID"])!;
        database=Convert.ToString(connection["Database"])!;password=Convert.ToString(connection["Password"])!;
    }
    internal async Task<string> Execute(string sql,CancellationToken token)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(7));
        var start=new ProcessStartInfo(executable){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardInputEncoding=new UTF8Encoding(false),StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8};
        foreach(string argument in new[]{"-X","-w","-q","-A","-t","-v","ON_ERROR_STOP=1","-h",host,"-p",port,"-U",user,"-d",database})start.ArgumentList.Add(argument);
        start.Environment["PGPASSWORD"]=password;start.Environment["PGCLIENTENCODING"]="UTF8";
        start.Environment["PGOPTIONS"]="-c default_transaction_read_only=on -c statement_timeout=5000 -c lock_timeout=1000";
        using var process=Process.Start(start)??throw new IOException("Native PostgreSQL client did not start");
        var output=process.StandardOutput.ReadToEndAsync(deadline.Token);var error=process.StandardError.ReadToEndAsync(deadline.Token);
        try
        {
            await process.StandardInput.WriteAsync(sql.AsMemory(),deadline.Token);process.StandardInput.Close();
            await process.WaitForExitAsync(deadline.Token);await error;
            if(process.ExitCode!=0)throw new IOException($"Native PostgreSQL command failed with exit code {process.ExitCode}; outcome requires receipt verification");
            return await output;
        }
        catch{if(!process.HasExited)process.Kill(entireProcessTree:true);throw;}
    }
}

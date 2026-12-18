using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Dnf100.Multiplayer;

internal static class NativeGoldTradeStoreTests
{
    internal static async Task Run()
    {
        bool remoteRejected=false;
        try{using var invalid=new ShadowGateway(new("127.0.0.1",27121,"82.157.201.19",10011,"unused-native-store-test.jsonl"),nativeTradeStore:new((_,_)=>throw new Exception("Foreign backend reached database")));}
        catch(ArgumentException){remoteRejected=true;}
        if(!remoteRejected)throw new Exception("Native owner binding accepted a foreign backend");
        foreach(string mode in new[]{"commit","foreign-session","foreign-generation","old-epoch","changed-gold","changed-slot","known-reject","unknown","forgotten","native-gold-overflow",
            "launcher-current","launcher-revoked","launcher-expired","launcher-changed-mid","launcher-unavailable","launcher-detached-during-check"})
        {
            var instance=Guid.NewGuid();var sessions=new Dictionary<int,Guid>{{3,Guid.NewGuid()},{5,Guid.NewGuid()}};
            bool receipt=false;int writes=0,launcherChecks=0;var store=new NativeGoldTradeStore(Execute);
            var a=new ReservedGoldTradeSide(Guid.NewGuid(),1906110601,3,0,100,7);var b=new ReservedGoldTradeSide(Guid.NewGuid(),1906110602,5,1,200,2);
            var ticket=new ReservedGoldTradeTicket(Guid.NewGuid(),a,b);
            bool authenticated=mode.StartsWith("launcher-",StringComparison.Ordinal);
            using var launcherA=authenticated?BindLauncher(a.Mid,true):null;
            using var launcherB=authenticated?BindLauncher(b.Mid,false):null;
            await store.Authenticate(a.Connection,a.Mid,default,launcherA);await store.Authenticate(b.Connection,b.Mid,default,launcherB);
            if(mode=="forgotten")store.Forget(b.Connection);
            if(mode=="native-gold-overflow")ticket=ticket with{First=a with{Before=int.MaxValue,Offered=0}};
            bool success=false,unknown=false;
            try{success=await store.Commit(ticket,default);}catch(IOException){unknown=true;}catch(InvalidDataException)when(mode is "forgotten" or "native-gold-overflow"){unknown=true;}
            if(mode is "commit" or "launcher-current")
            {
                if(!success||writes!=1||!await store.Commit(ticket,default)||writes!=1)throw new Exception("Atomic trade receipt was not idempotent");
            }
            else if(mode=="unknown") {if(!unknown||writes!=1)throw new Exception("Unknown commit became a known cancellation");}
            else if(mode is "forgotten" or "native-gold-overflow") {if(!unknown||writes!=0)throw new Exception("Disconnected binding or out-of-range native gold committed");}
            else if(success||unknown||writes!=(mode=="known-reject"?1:0))throw new Exception("Native owner or asset mismatch reached a transaction");
            if(authenticated&&launcherChecks!=(mode=="launcher-unavailable"?4:2))throw new Exception("Each new commit must verify both launcher sessions once");

            LauncherLoginBinding BindLauncher(uint mid,bool changes)
            {
                var binding=new LauncherLoginBinding(mid,new byte[32],(_,_)=>{
                    Interlocked.Increment(ref launcherChecks);
                    if(changes&&mode=="launcher-unavailable")throw new HttpRequestException("Injected unavailable account service");
                    if(changes&&mode=="launcher-revoked")return Task.FromResult<LauncherSession?>(null);
                    if(changes&&mode=="launcher-detached-during-check")store.Forget(a.Connection);
                    return Task.FromResult<LauncherSession?>(new(changes&&mode=="launcher-changed-mid"?mid+1:mid,
                        DateTimeOffset.UtcNow.AddMinutes(changes&&mode=="launcher-expired"?-1:1)));
                });
                byte[] digits=Encoding.ASCII.GetBytes(mid.ToString(CultureInfo.InvariantCulture));
                byte[] login=new byte[4+digits.Length];BinaryPrimitives.WriteInt32LittleEndian(login,digits.Length);digits.CopyTo(login,4);
                binding.CheckClientIdentity(1,login);
                byte[] ack=new byte[13];ack[0]=1;BinaryPrimitives.WriteUInt32LittleEndian(ack.AsSpan(5),mid);
                binding.CheckNativeLogin(ack);
                return binding;
            }

            Task<string> Execute(string sql,CancellationToken token)
            {
                if(sql.StartsWith("select json_build_object('total'",StringComparison.Ordinal))return Task.FromResult(JsonSerializer.Serialize(new{total=receipt?2:0,matched=receipt?2:0,delta=0}));
                if(sql.StartsWith("BEGIN",StringComparison.Ordinal))
                {
                    if(!sql.Contains("slot_index=(row->>'slot')::integer",StringComparison.Ordinal))
                        throw new Exception("The atomic transaction omitted native character slot validation");
                    writes++;if(mode=="unknown")throw new IOException("Injected lost transaction result");
                    receipt=mode!="known-reject";return Task.FromResult(JsonSerializer.Serialize(new{committed=receipt}));
                }
                int actor=sql.Contains("p.account_id=3")?3:5;bool snapshot=sql.Contains("'core'");long epoch=snapshot&&mode!="old-epoch"?12:10;
                if(snapshot&&!sql.Contains($"d.slot_index={(actor==3?0:1)}",StringComparison.Ordinal))
                    throw new Exception("The participant snapshot omitted the frozen native slot");
                if(snapshot&&mode=="changed-slot"&&actor==5)return Task.FromResult(string.Empty);
                var core=new byte[99];core[0]=11;BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(5),(uint)(actor==3?100:200)+(snapshot&&mode=="changed-gold"?1u:0u));
                object owner=new{account_id=actor,gameplay_instance_id=instance,session_id=snapshot&&mode=="foreign-session"?Guid.NewGuid():sessions[actor],generation=snapshot&&mode=="foreign-generation"?2:1,epoch};
                return Task.FromResult(JsonSerializer.Serialize(new{account=actor,epoch,owner,accountRevision=100,characterRevision=100,uid=actor+100,core=Convert.ToHexStringLower(core)}));
            }
        }
        Console.WriteLine(JsonSerializer.Serialize(new{nativeGoldStorePassed=true,originalSessionBound=true,foreignGenerationRejected=true,epochAdvanceRequired=true,frozenNativeBalanceChecked=true,changedSlotBlocksWrite=true,disconnectRevokesBinding=true,durableReceiptIdempotent=true,unknownResultNotCancelled=true,staleLauncherSessionBlocksWrite=true,publicEnabled=false}));
    }
}

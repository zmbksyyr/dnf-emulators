using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed record LocalGmOperatorReply(string Status,Guid OperationId,string? Reason=null,long CurrentCera=0,
    LocalGmCeraAuditResult? Grant=null,long CharacterRevision=0,long AccountRevision=0,bool ReadBack=false,
    long CurrentGold=0,LocalGmWalletAuditResult? WalletGrant=null,LocalGmWisdomSupplyResult? WisdomSupply=null,ushort CurrentFatigue=0,
    LocalGmMailAuditResult? MailGrant=null);
public sealed record LocalGmProgressionReply(string Status,Guid OperationId,string? Reason=null,byte Level=0,ulong Experience=0,
    ushort Sp=0,ushort Tp=0,long CharacterRevision=0,bool ReadBack=false,ushort CurrentFatigue=0);

/// <summary>Same-OS-user operator IPC submits to existing serial owners; it never opens or modifies player databases.</summary>
public sealed partial class LocalGmOperatorService(string root,LocalGmPolicy policy,ILogger<LocalGmOperatorService> log,
    LocalPvfItemTemplates? items=null,Func<ICommandExecutor>? webExecutor=null,Func<GameSession,RouteContext?>? route=null,
    LocalEquipmentCraftCatalog? craft=null) : BackgroundService
{
    private const int MaximumFrame=4096;
    private static readonly JsonSerializerOptions Json=new(){MaxDepth=8,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow};
    private readonly ConcurrentDictionary<Guid,GameSession> _sessions=new();
    public static string PipeName(string root)=>"Serve100.CeraOps."+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar).ToUpperInvariant())))[..24];
    public GameSession Register(GameSession session)
    {
        if(!_sessions.TryAdd(session.Id,session))throw new InvalidOperationException("Operator owner is already registered");
        WatchClears(session);
        session.Published+=QueueProgressNotices;
        _=session.Completion.ContinueWith(_=>_sessions.TryRemove(session.Id,out var removed),CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
        return session;
    }
    private static Task<SessionResult> SubmitWebAsync(GameSession session,SessionCommand command,CancellationToken token)
        =>session.SubmitAsync(new LocalGmWebCommand(command),token);
    internal async Task<LocalGmProgressionReply> ChangeProgressionAsync(LocalGmProgressionCommand intent,CancellationToken token)
    {
        var (first,read)=await RunWebValueAsync(intent,token);
        if(first.Result is not (LocalGmStatus.Granted or LocalGmStatus.Replay or LocalGmStatus.Unchanged))
            return new(first.Status,intent.OperationId,first.Reason);
        var confirmed=read??first;
        var character=confirmed.Account.Selected??throw new InvalidDataException("成长调整未返回目标角色。");
        if(first is {Result:LocalGmStatus.Granted,Apply:true})
            await NotifyValueChangeAsync(confirmed.Account,intent);
        var state=character.Gameplay.Progression;
        return new(first.Status,intent.OperationId,first.Reason,character.Level,state.Experience,state.Sp,state.Tp,
            character.Revision,read!=null,state.Fatigue);
    }
    public async Task<LocalGmOperatorReply> GrantAsync(LocalGmCeraGrantCommand intent,CancellationToken token)
    {
        if(!policy.CanUse(intent.Account))return new("Forbidden",intent.OperationId,"Account is not authorized for operator CERA grants");
        var (first,read)=await RunWebValueAsync(intent,token,webOperator:false);
        if(first.Result is not (LocalGmStatus.Granted or LocalGmStatus.Replay))return new(first.Status,intent.OperationId,first.Reason);
        if(first.Result==LocalGmStatus.Granted)await NotifyWalletChangeAsync(intent.Account,intent.Character,true,false);
        if(read?.Assets is not {} assets)return new(first.Status,intent.OperationId,"未能确认点券余额，请刷新核对。");
        string key=$"gm-cera:{intent.OperationId:N}";
        if(!assets.Receipts.TryGetValue(key,out var receipt))throw new InvalidDataException("Committed CERA receipt is absent from cold readback");
        var result=JsonSerializer.Deserialize<LocalGmCeraAuditResult>(receipt.Result)
            ??throw new InvalidDataException("Committed CERA result is absent");
        log.LogInformation("OperatorCeraResult {OperationId} {Account} {Character} {Amount} {Status} {Before} {After} {Current} {CharacterRevision} {AccountRevision}",
            intent.OperationId,intent.Account,intent.Character,intent.Amount,first.Status,result.Before,result.After,assets.Cera,assets.Revision,assets.AccountRevision);
        return new(first.Status,intent.OperationId,CurrentCera:assets.Cera,Grant:result,
            CharacterRevision:assets.Revision,AccountRevision:assets.AccountRevision,ReadBack:true);
    }
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var pipe = RunPipeAsync(lifetime.Token);
        var mail = Task.WhenAll(PumpMailAsync(lifetime.Token),PumpProgressNoticesAsync(lifetime.Token));
        if (Operations is not null) mail = Task.WhenAll(mail, PumpGiftsAsync(lifetime.Token), PumpClearsAsync(lifetime.Token));
        // The Windows pipe is unavailable on Linux and returns immediately; the mail pump must keep running.
        try { await Task.WhenAll(pipe, mail); }
        finally
        {
            await lifetime.CancelAsync();
            try { await Task.WhenAll(pipe, mail); }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        }
    }
    private async Task RunPipeAsync(CancellationToken stoppingToken)
    {
        if(!OperatingSystem.IsWindows()){log.LogWarning("Operator CERA pipe is supported only on Windows");return;}
        string name=PipeName(root);
        log.LogInformation("OperatorCeraPipeReady {PipeName} Access=CurrentWindowsUser GMPolicyRequired=true",name);
        while(!stoppingToken.IsCancellationRequested)
        {
            using var pipe=new NamedPipeServerStream(name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
            try {await pipe.WaitForConnectionAsync(stoppingToken);}
            catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested){break;}
            using var requestTimeout=CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            requestTimeout.CancelAfter(TimeSpan.FromSeconds(15));
            var requestToken=requestTimeout.Token;
            Guid operationId=Guid.Empty;
            try
            {
                byte[] body=await ReadFrameAsync(pipe,requestToken);
                using var document=JsonDocument.Parse(body,new JsonDocumentOptions{MaxDepth=8});
                LocalGmOperatorReply reply;
                if(document.RootElement.TryGetProperty("StoneCount",out _))
                {
                    var intent=JsonSerializer.Deserialize<LocalGmWisdomSupplyCommand>(body,Json)??throw new InvalidDataException("Supply intent is absent");
                    operationId=intent.OperationId;reply=await SupplyWisdomAsync(intent,requestToken);
                }
                else if(document.RootElement.TryGetProperty("CeraAmount",out _))
                {
                    var intent=JsonSerializer.Deserialize<LocalGmWalletGrantCommand>(body,Json)??throw new InvalidDataException("Wallet intent is absent");
                    operationId=intent.OperationId;reply=await GrantWalletAsync(intent,requestToken);
                }
                else if(document.RootElement.TryGetProperty("TemplateId",out _))
                {
                    var intent=JsonSerializer.Deserialize<LocalGmMailGrantCommand>(body,Json)??throw new InvalidDataException("Mail intent is absent");
                    operationId=intent.OperationId;reply=await GrantMailAsync(intent,requestToken);
                }
                else
                {
                    var intent=JsonSerializer.Deserialize<LocalGmCeraGrantCommand>(body,Json)??throw new InvalidDataException("Operator request is absent");
                    operationId=intent.OperationId;reply=await GrantAsync(intent,requestToken);
                }
                await WriteFrameAsync(pipe,JsonSerializer.SerializeToUtf8Bytes(reply,Json),requestToken);
            }
            catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested){break;}
            catch(Exception error)
            {
                // Unknown COMMIT is preserved by GameSession retirement. Never substitute a new operation ID or retry automatically.
                log.LogWarning(error,"OperatorCeraRequestFailed {OperationId}",operationId);
                if(pipe.IsConnected)
                    try
                    {
                        using var replyTimeout=new CancellationTokenSource(TimeSpan.FromSeconds(2));
                        string status=error is JsonException or InvalidDataException?"Rejected":"Unconfirmed";
                        string reason=error.Message.Length<=512?error.Message:error.Message[..512];
                        await WriteFrameAsync(pipe,JsonSerializer.SerializeToUtf8Bytes(new LocalGmOperatorReply(status,operationId,reason),Json),replyTimeout.Token);
                    }
                    catch(Exception replyFailure) when(replyFailure is IOException or OperationCanceledException or ObjectDisposedException){ }
            }
        }
    }
    public override async Task StopAsync(CancellationToken token)
    {try{await base.StopAsync(token);}finally{_sessions.Clear();}}

    public static async Task<LocalGmOperatorReply> CallAsync(string root,LocalGmCeraGrantCommand intent,CancellationToken token)
    {
        using var pipe=new NamedPipeClientStream(".",PipeName(root),PipeDirection.InOut,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(5000,token);
        await WriteFrameAsync(pipe,JsonSerializer.SerializeToUtf8Bytes(intent,Json),token);
        return JsonSerializer.Deserialize<LocalGmOperatorReply>(await ReadFrameAsync(pipe,token),Json)
            ??throw new InvalidDataException("Operator response is absent");
    }
    public static async Task<int> RunClientAsync(string[] args)
    {
        var values=new Dictionary<string,string>(StringComparer.Ordinal);
        for(int at=0;at<args.Length;at+=2)
            if(at+1>=args.Length||args[at] is not ("--root" or "--gm-cera" or "--account" or "--character" or "--operation-id" or "--reason")
                ||!values.TryAdd(args[at],args[at+1]))throw new ArgumentException("Operator arguments require unique --gm-cera --account --character --operation-id --reason and optional --root");
        string Value(string name)=>values.TryGetValue(name,out string? value)?value:throw new ArgumentException("Missing "+name);
        if(!long.TryParse(Value("--gm-cera"),NumberStyles.None,CultureInfo.InvariantCulture,out long amount)||amount is <=0 or >int.MaxValue
            ||!ushort.TryParse(Value("--character"),NumberStyles.None,CultureInfo.InvariantCulture,out ushort character)||character==0
            ||!Guid.TryParse(Value("--operation-id"),out Guid operationId)||operationId==Guid.Empty)throw new ArgumentException("Invalid operator grant quantity, character or stable operation ID");
        var intent=new LocalGmCeraGrantCommand(Value("--account"),character,amount,operationId,Value("--reason"));
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var result=await CallAsync(values.GetValueOrDefault("--root",Directory.GetCurrentDirectory()),intent,timeout.Token);
        Console.WriteLine(JsonSerializer.Serialize(result));
        return (result.Status is "Granted" or "Replay")&&result.ReadBack?0:1;
    }
    public Task<LocalGmOperatorReply> GrantWalletAsync(LocalGmWalletGrantCommand intent,CancellationToken token)
        =>policy.CanUse(intent.Account)?ChangeWalletAsync(intent,token,webOperator:false)
            :Task.FromResult(new LocalGmOperatorReply("Forbidden",intent.OperationId,"Account is not authorized for operator wallet grants"));

    internal async Task<LocalGmOperatorReply> ChangeWalletAsync(LocalGmWalletCommand intent,CancellationToken token,bool webOperator=true)
    {
        var (first,read)=await RunWebValueAsync(intent,token,webOperator);
        if(first.Result is not (LocalGmStatus.Granted or LocalGmStatus.Replay))return new(first.Status,intent.OperationId,first.Reason);
        if(first.Result==LocalGmStatus.Granted)
            await NotifyWalletChangeAsync(intent.Account,intent.Character,intent.CeraAmount!=0,intent.GoldAmount!=0);
        if(read?.Assets is not {} assets)return new(first.Status,intent.OperationId,"未能确认钱包余额，请刷新核对。");
        var key=intent is LocalGmWalletDecreaseCommand?"gm-wallet-decrease":"gm-wallet";
        var receipt=assets.Receipts[$"{key}:{intent.OperationId:N}"];
        var result=JsonSerializer.Deserialize<LocalGmWalletAuditResult>(receipt.Result)??throw new InvalidDataException("Committed wallet result is absent");
        log.LogInformation("OperatorWalletResult {OperationId} {Account} {Character} {Status} {Cera} {Gold}",
            intent.OperationId,intent.Account,intent.Character,first.Status,assets.Cera,assets.Gold);
        return new(first.Status,intent.OperationId,CurrentCera:assets.Cera,CharacterRevision:assets.Revision,
            AccountRevision:assets.AccountRevision,ReadBack:true,CurrentGold:assets.Gold,WalletGrant:result);
    }
    public static async Task<LocalGmOperatorReply> CallWalletAsync(string root,LocalGmWalletGrantCommand intent,CancellationToken token)
    {
        using var pipe=new NamedPipeClientStream(".",PipeName(root),PipeDirection.InOut,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(5000,token);
        await WriteFrameAsync(pipe,JsonSerializer.SerializeToUtf8Bytes(intent,Json),token);
        return JsonSerializer.Deserialize<LocalGmOperatorReply>(await ReadFrameAsync(pipe,token),Json)??throw new InvalidDataException("Wallet response is absent");
    }
    public static async Task<int> RunWalletClientAsync(string[] args)
    {
        var values=new Dictionary<string,string>(StringComparer.Ordinal);
        for(int at=0;at<args.Length;at+=2)
            if(at+1>=args.Length||args[at] is not ("--root" or "--gm-wallet" or "--cera" or "--gold" or "--account" or "--character" or "--reason")
                ||!values.TryAdd(args[at],args[at+1]))throw new ArgumentException("Wallet arguments require unique --gm-wallet <character-bound GUID> --cera --gold --account --character --reason and optional --root");
        string Value(string key)=>values.TryGetValue(key,out var value)?value:throw new ArgumentException("Missing "+key);
        if(!long.TryParse(Value("--cera"),NumberStyles.None,CultureInfo.InvariantCulture,out long cera)
            ||!long.TryParse(Value("--gold"),NumberStyles.None,CultureInfo.InvariantCulture,out long gold)
            ||!ushort.TryParse(Value("--character"),NumberStyles.None,CultureInfo.InvariantCulture,out ushort character)
            ||!Guid.TryParse(Value("--gm-wallet"),out var operation))throw new ArgumentException("Invalid wallet arguments");
        var intent=new LocalGmWalletGrantCommand(Value("--account"),character,cera,gold,operation,Value("--reason"));
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var result=await CallWalletAsync(values.GetValueOrDefault("--root",Directory.GetCurrentDirectory()),intent,timeout.Token);
        Console.WriteLine(JsonSerializer.Serialize(result));
        return (result.Status is "Granted" or "Replay")&&result.ReadBack?0:1;
    }
    private static async Task<byte[]> ReadFrameAsync(Stream stream,CancellationToken token)
    {
        byte[] header=new byte[4];await stream.ReadExactlyAsync(header,token);
        int length=BinaryPrimitives.ReadInt32LittleEndian(header);
        if(length is <=0 or >MaximumFrame)throw new InvalidDataException("Operator IPC frame exceeds its bounded size");
        byte[] body=new byte[length];await stream.ReadExactlyAsync(body,token);return body;
    }
    private static async Task WriteFrameAsync(Stream stream,byte[] body,CancellationToken token)
    {
        if(body.Length is <=0 or >MaximumFrame)throw new InvalidDataException("Operator IPC result exceeds its bounded size");
        byte[] header=new byte[4];BinaryPrimitives.WriteInt32LittleEndian(header,body.Length);
        await stream.WriteAsync(header,token);await stream.WriteAsync(body,token);await stream.FlushAsync(token);
    }
}

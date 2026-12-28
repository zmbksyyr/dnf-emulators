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
    public bool IsCharacterOnline(string account,ushort character)
        =>_sessions.Values.Any(session=>session.Snapshot.Active
            &&session.Snapshot.Get<LocalAccountSnapshot>() is { } current
            &&LocalEntryRules.Owns(current,session.Id,account)
            &&current.Account==account&&current.Selected?.Id==character);
    internal bool CanEditQuests(string account,ushort character)=>webExecutor!=null||IsCharacterOnline(account,character);
    internal async Task<(int Success,string? Error,bool Notified)> EditOfflineQuestsAsync(string account,ushort character,
        LocalGmWebQuestAction action,ushort[] ids,Guid request,CancellationToken token)
    {
        var command=new LocalGmOfflineQuestCommand(account,character,action,[..ids],request);
        var (result,_)=await RunWebValueAsync(account,character,command,token);
        // 非当前角色无需向客户端推送；同账号已登录时，角色列表已随提交更新。
        return result.Result is LocalGmStatus.Granted or LocalGmStatus.Replay or LocalGmStatus.Unchanged
            ?(checked((int)result.Count),result.Reason,true):(0,result.Reason??result.Status,false);
    }
    internal async Task<(int Success,string? Error,bool Notified)> EditWebQuestsAsync(string account,ushort character,
        LocalGmWebQuestAction action,IEnumerable<(ushort QuestId,Guid OperationId)> requests,ILocalQuestCatalog quests,CancellationToken token)
    {
        var candidates=_sessions.Values.Select(owner=>(Owner:owner,Snapshot:owner.Snapshot))
            .Where(pair=>pair.Snapshot.Active&&pair.Snapshot.Get<LocalAccountSnapshot>() is {} current
                &&LocalEntryRules.Owns(current,pair.Owner.Id,account)&&current.Selected?.Id==character).ToArray();
        if(candidates.Length!=1)return (0,"请先使用目标角色进入游戏。",false);
        var (owner,initial)=candidates[0];
        var target=new LocalGmSelection(owner.Id,account,character,initial.Get<LocalAccountSnapshot>()!.Epoch,
            initial.Get<LocalChannelState>()?.SelectionGeneration);
        int success=0;
        string? firstError=null;
        bool notified=false;
        bool refreshSlots=false;
        try
        {
            foreach(var (id,operation) in requests)
            {
                var result=await SubmitWebAsync(owner,new LocalGmWebQuestCommand(target,action,id,operation),token);
                switch(result.Outcome)
                {
                    case LocalGmOutcome {Result:LocalGmStatus.QuestAccepted or LocalGmStatus.QuestCleared
                        or LocalGmStatus.Granted or LocalGmStatus.Replay or LocalGmStatus.Unchanged}:
                    case LocalGameplayOutcome {Result:LocalGameplayStatus.Abandoned}:
                    case LocalGameplayOutcome {Result:LocalGameplayStatus.Rejected,Account.Selected:{} selected}
                        when action==LocalGmWebQuestAction.Abandon&&!selected.Gameplay.Quests.Active.ContainsKey(id)
                            &&!selected.Gameplay.Quests.Cleared.ContainsKey(id):
                        success++;
                        if(action is LocalGmWebQuestAction.Complete or LocalGmWebQuestAction.Uncomplete
                            &&LocalEquipmentSlotRules.IsTerminal(id))refreshSlots=true;
                        break;
                    case LocalGmOutcome gm:firstError??=gm.Reason??gm.Status;break;
                    case LocalGameplayOutcome gameplay:firstError??=gameplay.Reason??gameplay.Status;break;
                    default:firstError??="未收到任务处理结果。";break;
                }
                if(!target.Matches(owner.Id,owner.Snapshot))
                {
                    firstError??="目标角色会话已变化，请刷新角色列表。";
                    break;
                }
            }
        }
        finally
        {
            // Even a cancelled web batch may already have committed some operations.
            if(success>0)notified=await NotifyQuestsAsync(owner,target,quests,refreshSlots);
        }
        return (success,firstError,notified);
    }
    private ValueTask<bool> NotifyQuestsAsync(GameSession owner,LocalGmSelection target,ILocalQuestCatalog quests,bool refreshSlots)
    {
        var snapshot=owner.Snapshot;
        if(!target.Matches(owner.Id,snapshot)||snapshot.Get<LocalAccountSnapshot>() is not {Selected:{} character} account
            ||snapshot.Get<LocalAssetsSnapshot>() is not {} assets||!assets.Current(account))return ValueTask.FromResult(false);
        bool inDungeon=snapshot.Get<LocalDungeonState>() is {Phase:LocalDungeonPhase.Loading or LocalDungeonPhase.Ready};
        return NotifyCommittedAsync(account,async (context,ct)=>
        {
            foreach(var packet in LocalQuestsModule.ProjectionPackets(character,assets,quests,inDungeon))
            {
                if(!target.Matches(owner.Id,owner.Snapshot))throw new LocalEntryLeaseException();
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,packet.Opcode,0,packet.Body,
                    compressed:packet.Opcode==356),ct);
            }
            if(refreshSlots)
            {
                if(!target.Matches(owner.Id,owner.Snapshot))throw new LocalEntryLeaseException();
                await LocalQuestsModule.ProjectEquipmentSlotsAsync(context,0,character,ct);
            }
        },CancellationToken.None);
    }
    public async Task<LocalGmOperatorReply> ResetSkillsAsync(string account,ushort character,long revision,CancellationToken token)
    {
        var candidates=_sessions.Values.Where(session=>session.Snapshot.Active
            &&session.Snapshot.Get<LocalAccountSnapshot>() is { } current&&LocalEntryRules.Owns(current,session.Id,account)
            &&current.Account==account&&current.Selected?.Id==character).ToArray();
        if(candidates.Length!=1)
            return new("Rejected",Guid.Empty,"Exactly one selected online owner is required for the target");
        var effect=await SubmitWebAsync(candidates[0],new LocalGmResetSkillsCommand(account,character,revision),token);
        if(effect.Outcome is LocalGameplayOutcome {Result:LocalGameplayStatus.SkillsReset} reset)
            await NotifySkillChangeAsync(reset.Account);
        return effect.Outcome switch
        {
            LocalGmOutcome rejected=>new(rejected.Status,Guid.Empty,rejected.Reason),
            LocalGameplayOutcome result=>new(result.Status,Guid.Empty,result.Reason),
            _=>throw new InvalidDataException("网页 GM 未收到技能重置结果。")
        };
    }
    public Task<LocalGmProgressionReply> GrantLevelAsync(string account,ushort character,byte level,Guid operationId,string reason,
        CancellationToken token)
        =>RunProgressionAsync(account,character,operationId,
            new LocalGmLevelGrantCommand(account,character,level,operationId,reason),token);
    public Task<LocalGmProgressionReply> GrantExperienceAsync(string account,ushort character,ulong experience,Guid operationId,
        string reason,CancellationToken token)
        =>RunProgressionAsync(account,character,operationId,
            new LocalGmExperienceGrantCommand(account,character,experience,operationId,reason),token);
    public Task<LocalGmProgressionReply> GrantSpAsync(string account,ushort character,ushort sp,Guid operationId,string reason,
        CancellationToken token)
        =>RunProgressionAsync(account,character,operationId,
            new LocalGmSetSpCommand(account,character,sp,operationId,reason),token);
    public Task<LocalGmProgressionReply> GrantTpAsync(string account,ushort character,ushort tp,Guid operationId,string reason,
        CancellationToken token)
        =>RunProgressionAsync(account,character,operationId,
            new LocalGmSetTpCommand(account,character,tp,operationId,reason),token);
    public Task<LocalGmProgressionReply> ResetFatigueAsync(string account,ushort character,Guid operationId,string reason,
        CancellationToken token)
        =>RunProgressionAsync(account,character,operationId,
            new LocalGmResetFatigueCommand(account,character,operationId,reason),token);
    private async Task<LocalGmProgressionReply> RunProgressionAsync(string account,ushort character,Guid operationId,
        SessionCommand command,CancellationToken token)
    {
        var candidates=_sessions.Values.Where(session=>session.Snapshot.Active
            &&session.Snapshot.Get<LocalAccountSnapshot>() is { } current&&LocalEntryRules.Owns(current,session.Id,account)
            &&current.Account==account&&current.Selected?.Id==character).ToArray();
        if(candidates.Length!=1)
            return new("Rejected",operationId,"Exactly one selected online owner is required for the target");
        var session=candidates[0];
        var before=session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
        var first=(await SubmitWebAsync(session,command,token)).Outcome as LocalGmOutcome
            ??throw new InvalidDataException("Unexpected GM progression owner result");
        if(first.Result is not (LocalGmStatus.Granted or LocalGmStatus.Replay or LocalGmStatus.Unchanged))
            return new(first.Status,operationId,first.Reason);
        if(first.Result==LocalGmStatus.Unchanged)return ProgressionReply(first,operationId,false);
        var read=(await SubmitWebAsync(session,command,token)).Outcome as LocalGmOutcome
            ??throw new InvalidDataException("Unexpected GM progression readback result");
        if(read.Result is not (LocalGmStatus.Replay or LocalGmStatus.Unchanged))
            return new(first.Status,operationId,"GM progression completed but cold readback was not confirmed");
        if(first.Result==LocalGmStatus.Granted&&before?.Id==character)
        {
            bool levelChanged=command is (LocalGmLevelGrantCommand or LocalGmExperienceGrantCommand)
                &&first.Account.Selected?.Level!=before.Level;
            if(levelChanged||command is LocalGmSetSpCommand or LocalGmSetTpCommand)
                await NotifySkillChangeAsync(first.Account,levelChanged);
        }
        return ProgressionReply(read,operationId,true);
    }
    private static LocalGmProgressionReply ProgressionReply(LocalGmOutcome outcome,Guid operationId,bool readBack)
    {
        var character=outcome.Account.Selected??throw new InvalidDataException("Selected character is absent from GM progression readback");
        var state=character.Gameplay.Progression;
        return new(outcome.Result.ToString(),operationId,outcome.Reason,character.Level,state.Experience,state.Sp,state.Tp,
            character.Revision,readBack,state.Fatigue);
    }
    public async Task<LocalGmOperatorReply> GrantAsync(LocalGmCeraGrantCommand intent,CancellationToken token)
    {
        if(!policy.CanUse(intent.Account))return new("Forbidden",intent.OperationId,"Account is not authorized for operator CERA grants");
        var candidates=_sessions.Values.Select(session=>(Session:session,Snapshot:session.Snapshot))
            .Where(row=>row.Snapshot.Active&&row.Snapshot.Get<LocalAccountSnapshot>() is {} account
                &&LocalEntryRules.Owns(account,row.Session.Id,intent.Account)&&account.Account==intent.Account&&account.Selected?.Id==intent.Character)
            .OrderByDescending(row=>row.Snapshot.Get<LocalAccountSnapshot>()!.Epoch).ToArray();
        if(candidates.Length==0)return new("Rejected",intent.OperationId,"No current selected online owner for the requested account and character");
        if(candidates.Length>1&&candidates[0].Snapshot.Get<LocalAccountSnapshot>()!.Epoch==candidates[1].Snapshot.Get<LocalAccountSnapshot>()!.Epoch)
            return new("Rejected",intent.OperationId,"Selected operator owner is ambiguous");
        var session=candidates[0].Session;
        var first=(await session.SubmitAsync(intent,token)).Outcome as LocalGmOutcome
            ??throw new InvalidDataException("Operator command has an unexpected owner result");
        if(first.Result is not (LocalGmStatus.Granted or LocalGmStatus.Replay))return new(first.Status,intent.OperationId,first.Reason);
        // A second execution of the SAME stable operation is a cold SQL read and verified receipt replay, never a second grant.
        var read=(await session.SubmitAsync(intent,token)).Outcome as LocalGmOutcome
            ??throw new InvalidDataException("Operator readback has an unexpected owner result");
        if(read.Result!=LocalGmStatus.Replay||read.Assets is not {} assets)
            return new(first.Status,intent.OperationId,"Grant completed; readback was not confirmed: "+read.Status,ReadBack:false);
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
        =>policy.CanUse(intent.Account)?GrantWalletCoreAsync(intent,intent,token)
            :Task.FromResult(new LocalGmOperatorReply("Forbidden",intent.OperationId,"Account is not authorized for operator wallet grants"));
    internal Task<LocalGmOperatorReply> GrantWebWalletAsync(LocalGmWalletGrantCommand intent,CancellationToken token)
        =>GrantWalletCoreAsync(intent,new LocalGmWebCommand(intent),token);
    private async Task<LocalGmOperatorReply> GrantWalletCoreAsync(LocalGmWalletGrantCommand intent,SessionCommand command,CancellationToken token)
    {
        var candidates=_sessions.Values.Where(session=>session.Snapshot.Active
            &&session.Snapshot.Get<LocalAccountSnapshot>() is {} account&&LocalEntryRules.Owns(account,session.Id,intent.Account)
            &&account.Account==intent.Account&&account.Selected?.Id==intent.Character).ToArray();
        if(candidates.Length!=1)return new("Rejected",intent.OperationId,"Exactly one selected online owner is required for the target");
        var session=candidates[0];
        var first=(await session.SubmitAsync(command,token)).Outcome as LocalGmOutcome??throw new InvalidDataException("Unexpected wallet owner result");
        if(first.Result is not (LocalGmStatus.Granted or LocalGmStatus.Replay))return new(first.Status,intent.OperationId,first.Reason);
        var read=(await session.SubmitAsync(command,token)).Outcome as LocalGmOutcome??throw new InvalidDataException("Unexpected wallet readback result");
        if(read.Result!=LocalGmStatus.Replay||read.Assets is not {} assets)
            return new(first.Status,intent.OperationId,"Wallet grant completed but cold readback was not confirmed");
        return ConfirmedWallet(intent,first.Status,assets);
    }
    private LocalGmOperatorReply ConfirmedWallet(LocalGmWalletGrantCommand intent,string status,LocalAssetsSnapshot assets)
    {
        var receipt=assets.Receipts[$"gm-wallet:{intent.OperationId:N}"];
        var result=JsonSerializer.Deserialize<LocalGmWalletAuditResult>(receipt.Result)??throw new InvalidDataException("Committed wallet result is absent");
        log.LogInformation("OperatorWalletResult {OperationId} {Account} {Character} {CeraAmount} {GoldAmount} {Status} {Cera} {Gold}",
            intent.OperationId,intent.Account,intent.Character,intent.CeraAmount,intent.GoldAmount,status,assets.Cera,assets.Gold);
        return new(status,intent.OperationId,CurrentCera:assets.Cera,CharacterRevision:assets.Revision,
            AccountRevision:assets.AccountRevision,ReadBack:true,CurrentGold:assets.Gold,WalletGrant:result);
    }
    public async Task<LocalGmOperatorReply> DecreaseWalletAsync(LocalGmWalletDecreaseCommand intent,CancellationToken token)
    {
        var command=new LocalGmWebCommand(intent);
        var candidates=_sessions.Values.Where(session=>session.Snapshot.Active
            &&session.Snapshot.Get<LocalAccountSnapshot>() is {} account&&LocalEntryRules.Owns(account,session.Id,intent.Account)
            &&account.Account==intent.Account&&account.Selected?.Id==intent.Character).ToArray();
        if(candidates.Length!=1)return new("Rejected",intent.OperationId,"Exactly one selected online owner is required for the target");
        var session=candidates[0];
        var first=(await session.SubmitAsync(command,token)).Outcome as LocalGmOutcome??throw new InvalidDataException("Unexpected wallet owner result");
        if(first.Result is not (LocalGmStatus.Granted or LocalGmStatus.Replay))return new(first.Status,intent.OperationId,first.Reason);
        var read=(await session.SubmitAsync(command,token)).Outcome as LocalGmOutcome??throw new InvalidDataException("Unexpected wallet readback result");
        if(read.Result!=LocalGmStatus.Replay||read.Assets is not {} assets)
            return new(first.Status,intent.OperationId,"Wallet decrease completed but cold readback was not confirmed");
        var receipt=assets.Receipts[$"gm-wallet-decrease:{intent.OperationId:N}"];
        var result=JsonSerializer.Deserialize<LocalGmWalletAuditResult>(receipt.Result)??throw new InvalidDataException("Committed wallet decrease result is absent");
        log.LogInformation("OperatorWalletDecreaseResult {OperationId} {Account} {Character} {CeraAmount} {GoldAmount} {Status} {Cera} {Gold}",
            intent.OperationId,intent.Account,intent.Character,intent.CeraAmount,intent.GoldAmount,first.Status,assets.Cera,assets.Gold);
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

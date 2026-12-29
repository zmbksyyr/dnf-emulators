using System.Collections.Immutable;

namespace Serve100.Game;

public enum LocalAvatarPresetStatus { Saved,Trimmed,Replay,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalAvatarPresetReplay(Guid Owner,long Epoch,int Character,long Selection,
    ImmutableArray<LocalAvatarPresetCommand> Recent):IModuleState;
public sealed record LocalAvatarPresetOutcome(LocalAvatarPresetStatus Result,LocalAccountSnapshot Account,
    LocalAssetsSnapshot? Assets,string? Reason=null,LocalAvatarPresetReplay? Replay=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Replay is not null&&Assets is not null?[Account,Assets,Replay]:[];
}

public sealed class LocalAvatarPresetExecutor(ILocalAssetsStore store,Func<uint,LocalAvatarPresetTicket?> ticket,
    ICommandExecutor inner,Func<long>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalAvatarPresetCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var before=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Fail(LocalAvatarPresetStatus status,string? reason=null)=>new("LocalAvatarPreset",
            new LocalAvatarPresetOutcome(status,account,before,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Fail(LocalAvatarPresetStatus.LeaseLost);
        var channel=context.Snapshot.Get<LocalChannelState>();
        if(channel?.Kind is LocalChannelKind.FreeDuel or LocalChannelKind.RankedDuel
            ||!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
            return Fail(LocalAvatarPresetStatus.Rejected,"请回到非决斗场频道的城镇使用装扮预设。");
        try
        {
            before=await store.ReadAssetsAsync(account,token);
            token.ThrowIfCancellationRequested();
            LocalAssetsRules.Validate(before,account);
            var history=context.Snapshot.Get<LocalAvatarPresetReplay>();
            long selection=channel?.SelectionGeneration??0;
            int character=account.Selected!.Id;
            ImmutableArray<LocalAvatarPresetCommand> recent=history?.Owner==account.OwnerGuid&&history.Epoch==account.Epoch
                &&history.Character==character&&history.Selection==selection?history.Recent:[];
            if(recent.Contains(request))return Fail(LocalAvatarPresetStatus.Replay);
            var plan=LocalAvatarPresetRules.Plan(account,before,request,clock?.Invoke()??DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                channel is null or {Kind:LocalChannelKind.Town},ticket);
            var write=await store.PrepareAvatarPresetAsync(account,before,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,before,plan.Character,plan.Assets);
                if(recent.Length>=16)recent=recent.RemoveAt(0);
                var replay=new LocalAvatarPresetReplay(account.OwnerGuid,account.Epoch,character,selection,recent.Add(request));
                var saved=new CommandEffect("LocalAvatarPreset",new LocalAvatarPresetOutcome(
                    plan.Trimmed?LocalAvatarPresetStatus.Trimmed:LocalAvatarPresetStatus.Saved,write.ProposedAccount,
                    write.ProposedAssets,plan.Trimmed?"预设里的部分装扮已变更或过期，已更新预览，请确认后再应用。":null,replay));
                return new("LocalAvatarPreset",Prepared:new LocalDungeonPreparedEffect(write,saved,Fail(LocalAvatarPresetStatus.PersistenceFailure)));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Fail(LocalAvatarPresetStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Fail(LocalAvatarPresetStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Fail(LocalAvatarPresetStatus.Rejected,ex.Message);}
    }
}

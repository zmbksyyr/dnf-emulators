using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed partial class LocalPartyWorld
{
    // C1395 仅能访问已同步的同屏角色或队友。不能用查询包把一个任意编号登记为可见角色。
    private async ValueTask<GameSession?> AdventureTargetAsync(GameSession viewer,ushort actor,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(viewer.Id,out var source)||source.Session!=viewer||!Usable(source)
                ||FindActor(actor) is not {} target||source==target||!Usable(target)||source.ChannelId!=target.ChannelId
                ||!source.Known.TryGetValue(target.Id,out var known)||known.Actor!=actor
                ||!(known.Placed&&SameScene(source,target)||SameParty(source,target)))return null;
            return target.Session;
        }
        finally{_gate.Release();}
    }

    internal async ValueTask<LocalAdventureView?> VisitAdventureAsync(GameSession viewer,ushort actor,
        ILocalProficiencyCatalog? proficiency,CancellationToken token)
    {
        if(viewer.Snapshot.Get<LocalAccountSnapshot>() is not {Selected:{} owner} before
            ||!LocalEntryRules.Owns(before,viewer.Id,viewer.Account)
            ||await AdventureTargetAsync(viewer,actor,token) is not {} target)return null;
        // 在目标会话的账号上下文读取，不能持有世界锁等对方的串行命令，读完再核双方身份和可见性。
        SessionResult response;
        try{response=await target.SubmitAsync(new LocalAdventureCommand(LocalAdventurePackets.QueryOpcode,actor),token);}
        catch(OperationCanceledException) when(!token.IsCancellationRequested){return null;}
        catch(LocalEntryLeaseException){return null;}
        if(response.Outcome is not LocalAdventureOutcome {Accepted:true,Profile:{} profile} result
            ||result.Account.Selected?.Id!=actor||!LocalEntryRules.Owns(result.Account,target.Id,target.Account)
            ||await AdventureTargetAsync(viewer,actor,token)!=target
            ||target.Snapshot.Get<LocalAccountSnapshot>()?.Epoch!=result.Account.Epoch
            ||viewer.Snapshot.Get<LocalAccountSnapshot>() is not {} after||after.Epoch!=before.Epoch
            ||after.Selected?.Id!=owner.Id||!LocalEntryRules.Owns(after,viewer.Id,viewer.Account))return null;
        var view=LocalAdventureModule.View(result.Account,profile,proficiency);
        // 仅公开团名、创建日、等级进度和名册。账号余额、限购、登录计数和成长胶囊不出本人的面板。
        return new(view.Name,view.Level,view.Experience,view.Members,view.Actor,view.Created,Server:view.Server);
    }
}

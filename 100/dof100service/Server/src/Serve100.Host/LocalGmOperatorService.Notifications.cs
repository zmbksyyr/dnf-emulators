using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed partial class LocalGmOperatorService
{
    private async ValueTask NotifySkillChangeAsync(LocalAccountSnapshot account,bool levelChanged=false)
    {
        if(account.Selected is not {Gameplay.Initialized:true} character)return;
        await NotifyCommittedAsync(account,async (context,ct)=>
        {
            // A level change can add free skills. Point edits and resets only need the two saved pages.
            if(levelChanged)
            {
                var actor=LocalEntryModule.View(character);
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,2,0,LocalActorProjection.Mode0(context,actor)),ct);
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,2,0,LocalActorProjection.Mode1(context,actor,true)),ct);
            }
            await LocalSkillsModule.ProjectAsync(context,0,character,ct);
        },CancellationToken.None,LocalGmItemRules.Ready);
    }

    // A failed projection never turns a durable grant into a failed operation.
    internal async ValueTask<bool> NotifyCommittedAsync(LocalAccountSnapshot expected,
        Func<RouteContext,CancellationToken,ValueTask> project,CancellationToken token,
        Func<SessionSnapshot,LocalAccountSnapshot,bool>? eligible=null)
    {
        if(route is null||expected.Selected is not {} selected||!_sessions.TryGetValue(expected.OwnerGuid,out var session))
            return false;
        bool Current()
        {
            var snapshot=session.Snapshot;
            return snapshot.Active&&snapshot.Get<LocalAccountSnapshot>() is {} account
                &&LocalEntryRules.Owns(account,session.Id,expected.Account)&&account.Epoch==expected.Epoch
                &&account.Phase==expected.Phase&&account.AssetRevision==expected.AssetRevision
                &&account.Selected?.Id==selected.Id&&account.Selected.Revision==selected.Revision
                &&(eligible is null||eligible(snapshot,account));
        }
        try
        {
            if(!Current()||route(session) is not {} context||!ReferenceEquals(context.Session,session))return false;
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            ValueTask Send(byte[] raw,CancellationToken ct)
            {
                if(!Current())throw new LocalEntryLeaseException();
                return context.SendAsync(raw,ct);
            }
            await project(context with {SendAsync=Send},timeout.Token);
            return true;
        }
        catch(Exception error)
        {
            log.LogWarning(error,"GmCommittedNotificationFailed {Owner} {Epoch} {Character} {Revision}",
                session.Id,expected.Epoch,selected.Id,selected.Revision);
            return false;
        }
    }
}

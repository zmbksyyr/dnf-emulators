using Microsoft.Extensions.Logging;
using Serve100.Game;

namespace Serve100.Host;

public sealed partial class LocalGmOperatorService
{
    // A failed projection never turns a durable grant into a failed operation.
    internal async ValueTask<bool> NotifyCommittedAsync(LocalAccountSnapshot expected,
        Func<RouteContext,CancellationToken,ValueTask> project,CancellationToken token)
    {
        if(route is null||expected.Selected is not {} selected||!_sessions.TryGetValue(expected.OwnerGuid,out var session))
            return false;
        bool Current()
        {
            var snapshot=session.Snapshot;
            return snapshot.Active&&snapshot.Get<LocalAccountSnapshot>() is {} account
                &&LocalEntryRules.Owns(account,session.Id,expected.Account)&&account.Epoch==expected.Epoch
                &&account.Phase==expected.Phase&&account.AssetRevision==expected.AssetRevision
                &&account.Selected?.Id==selected.Id&&account.Selected.Revision==selected.Revision;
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

using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

// One cancellable clock per admitted local game connection. It submits through
// the existing session queue and never owns or mutates a gameplay snapshot.
public sealed class LocalDeathLifecycle(IConnectionLifecycle inner) : IConnectionLifecycle
{
    private sealed record Clock(CancellationTokenSource Cancellation,Task Task);
    private readonly Dictionary<Guid,Clock> _clocks=[];
    private readonly object _gate=new();
    public async ValueTask OpenedAsync(TransportKind transport,RouteContext context,CancellationToken token)
    {
        await inner.OpenedAsync(transport,context,token);
        if(transport!=TransportKind.Game)return;
        var cancellation=CancellationTokenSource.CreateLinkedTokenSource(token);
        lock(_gate)
        {
            if(_clocks.Count>=2 || _clocks.ContainsKey(context.Session.Id)){cancellation.Dispose();throw new InvalidOperationException("Death clock admission capacity exceeded");}
            _clocks.Add(context.Session.Id,new(cancellation,Run(context,cancellation.Token)));
        }
    }
    public async ValueTask ClosedAsync(TransportKind transport,GameSession session)
    {
        Clock? clock=null;
        lock(_gate)if(_clocks.Remove(session.Id,out var found))clock=found;
        try
        {
            if(clock is not null)
            {clock.Cancellation.Cancel();try{await clock.Task;}finally{clock.Cancellation.Dispose();}}
        }
        finally{await inner.ClosedAsync(transport,session);}
    }
    private static async Task Run(RouteContext context,CancellationToken token)
    {
        using var timer=new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        try
        {
            while(await timer.WaitForNextTickAsync(token))
            {
                var run=context.Session.Snapshot.Get<LocalDungeonState>();
                if(run?.Death is null)continue;
                await LocalRevivalModule.ProjectionGate.WaitAsync(token);
                try
                {
                    var result=await context.Session.SubmitAsync(new LocalDeathExpiryCommand(run.RunId,run.DeathCycle),token);
                    if(result.Outcome is LocalRevivalOutcome {Result:LocalRevivalStatus.Returned} outcome)
                        await LocalRevivalModule.SendAsync(outcome,context,0,42,token);
                }
                finally{LocalRevivalModule.ProjectionGate.Release();}
            }
        }
        catch(OperationCanceledException) { }
        catch(Exception ex)
        {
            // An uncertain COMMIT already retires GameSession. A transport or
            // other clock fault also retires this owner instead of retrying fees.
            context.Session.Cancel();
            await context.RecordResultAsync("LocalDeathClockStopped",ex.GetType().Name);
        }
    }
}

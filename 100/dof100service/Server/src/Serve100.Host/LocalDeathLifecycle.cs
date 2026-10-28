using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

// One cancellable clock per admitted local game connection. It submits through
// the existing session queue and never owns or mutates a gameplay snapshot.
public sealed class LocalDeathLifecycle(IConnectionLifecycle inner,ILocalOculusCatalog? oculus=null,TimeProvider? timeProvider=null,
    ILocalDungeonDropCatalog? dropSource=null) : IConnectionLifecycle
{
    private readonly TimeProvider _time=timeProvider??TimeProvider.System;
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
    private async Task Run(RouteContext context,CancellationToken token)
    {
        using var timer=new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        try
        {
            while(await timer.WaitForNextTickAsync(token))
            {
                var snapshot=context.Session.Snapshot;
                var luckClock=snapshot.Get<LocalDungeonLuckClock>();
                var account=snapshot.Get<LocalAccountSnapshot>();
                // The connection clock is admitted before the character is
                // selected.  A persisted luck cursor can therefore look due
                // while the session is still on CharacterList; submitting a
                // gameplay tick through the deferred executor at that point
                // can retire the session before the roster response is sent.
                // Luck and dungeon timers become meaningful only once the
                // account has entered the town lifecycle.
                if(account is not {Phase:LocalEntryPhase.TownLoading or LocalEntryPhase.TownReady})
                    continue;
                if(dropSource?.LuckPolicy is not null&&LocalDungeonLuckClock.Due(luckClock,account,_time))
                {
                    var tick=await context.Session.SubmitAsync(new LocalDungeonLuckTickCommand(account?.Selected?.Id??0,luckClock?.Timestamp??0),token);
                    if(tick.Outcome is not LocalDungeonLuckTickOutcome outcome||outcome.Status=="RolledBack")
                        throw new InvalidOperationException("Luck timer failed; retire rather than repeatedly retrying a write");
                    snapshot=context.Session.Snapshot;
                }
                var party=snapshot.Get<LocalOculusState>();
                var run=LocalOculusSceneRules.EffectiveRun(party,snapshot.Get<LocalDungeonState>());
                bool ritualDue=oculus is not null&&run is {DungeonCleared:false}&&party is
                    {Phase:LocalOculusPhase.Running,Ritual:{} ritual}&&party.PartyId==run.RunId
                    &&LocalOculusRitualRules.Progress(ritual,_time.GetTimestamp())!=party.PrayerProgress;
                bool countdownDue=oculus is not null&&party is {Phase:LocalOculusPhase.Starting}
                    &&LocalOculusStartRules.Due(party,_time.GetTimestamp(),_time.TimestampFrequency);
                var card=snapshot.Get<LocalDungeonSettlementState>();
                bool cardDue=LocalDungeonSettlementRules.CardTimeoutDue(card,run,_time);
                bool abaddonDue=LocalAbaddonMechanicsRules.Due(run,_time.GetTimestamp(),_time.TimestampFrequency);
                if(run?.Death is null&&!ritualDue&&!countdownDue&&!cardDue&&!abaddonDue)continue;
                await LocalRevivalModule.ProjectionGate.WaitAsync(token);
                try
                {
                    if(abaddonDue)
                    {
                        var tick=await context.Session.SubmitAsync(new LocalAbaddonClockCommand(run!.RunId),token);
                        if(tick.Outcome is LocalRevivalOutcome returned)await LocalRevivalModule.SendAsync(returned,context,0,42,token);
                        else if(tick.Outcome is not LocalAbaddonMechanicsOutcome {Status:"Failed" or "Ignored"})
                            throw new ProtocolException("Abaddon clock failed to commit its current failure or return");
                    }
                    if(cardDue)
                    {
                        var result=await context.Session.SubmitAsync(new LocalDungeonCardTimeoutCommand(card!.RunId,card.FreeCardOpenedAt!.Value),token);
                        if(result.Outcome is not LocalDungeonSettlementOutcome outcome)
                            throw new ProtocolException("Card timer has no current settlement owner");
                        if(outcome.Result==LocalDungeonSettlementStatus.FreeCard)
                        {
                            await LocalDungeonSettlementModule.ProjectFreeCardAsync(outcome,context,0,token);
                            uint dungeon=outcome.Run.Definition?.Id??0;
                            if(LocalDungeonSpecialRewardRules.Supported(dungeon)||LocalOculusRewardRules.Supported(dungeon))
                                await LocalDungeonSpecialRewardsModule.ProjectAsync(context,0,token,dungeon);
                            await context.RecordResultAsync("LocalDungeonSettlementAutomaticFreeCard",$"run={outcome.Run.RunId}; UI=NOT_OBSERVED");
                        }
                        else if(outcome.Result!=LocalDungeonSettlementStatus.CardTimeoutSkipped)
                            throw new ProtocolException("Card timer stopped: "+outcome.Result+"; "+outcome.Reason);
                    }
                    if(ritualDue||countdownDue)
                    {
                        var tick=await context.Session.SubmitAsync(new LocalOculusClockCommand(party!.PartyId),token);
                        if(tick.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.EntryStarted} started)
                            await LocalDungeonFlow.SendAutomaticEntryAsync(started,context,token);
                        if(tick.Outcome is LocalOculusOutcome outcome)
                        {
                            if(countdownDue&&outcome is {Result:LocalOculusStatus.Failed,Apply:false})
                            {
                                var stopped=await context.Session.SubmitAsync(new LocalOculusFailCommand
                                    {ExpectedStartingPartyId=party!.PartyId},token);
                                outcome=stopped.Outcome as LocalOculusOutcome
                                    ??throw new ProtocolException("Oculus countdown rollback lacks its fenced cancellation");
                            }
                            await LocalOculusModule.SendAsync(outcome,oculus!,context,0,null,token);
                            if(outcome.Result==LocalOculusStatus.Rejected)
                                throw new InvalidOperationException("Oculus ritual ending failed; the connection clock cannot retry a durable operation indefinitely");
                        }
                    }
                    // A timed-out ritual may already have torn the dungeon
                    // down. Read the now-published death owner again.
                    run=context.Session.Snapshot.Get<LocalDungeonState>();
                    if(run?.Death is not null&&!LocalAbaddonMechanicsRules.Failed(run))
                    {
                        var result=await context.Session.SubmitAsync(new LocalDeathExpiryCommand(run.RunId,run.DeathCycle),token);
                        if(result.Outcome is LocalRevivalOutcome {Result:LocalRevivalStatus.Returned or LocalRevivalStatus.Revived} outcome)
                            await LocalRevivalModule.SendAsync(outcome,context,0,42,token);
                        else if(result.Outcome is LocalOculusOutcome returned)
                        {
                            await LocalOculusModule.SendAsync(returned,oculus??throw new ProtocolException("Oculus death clock lacks its prepared catalog"),context,0,null,token);
                            if(returned.Result==LocalOculusStatus.Rejected)
                                throw new InvalidOperationException("Oculus death return failed; the clock cannot retry a durable operation indefinitely");
                        }
                    }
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
            // Keep the failure reason in the receipt.  The clock is a
            // background helper and its type alone is not enough to explain
            // why a newly admitted game session was retired while the client
            // was still loading the roster.
            await context.RecordResultAsync("LocalDeathClockStopped",$"{ex.GetType().Name}: {ex.Message}");
        }
    }
}

using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

// One cancellable clock per admitted local game connection. It submits through
// the existing session queue and never owns or mutates a gameplay snapshot.
public sealed class LocalDeathLifecycle(IConnectionLifecycle inner,ILocalOculusCatalog? oculus=null,TimeProvider? timeProvider=null,
    ILocalDungeonDropCatalog? dropSource=null,Func<LocalBlackCrowRules?>? blackCrow=null,LocalSemiRaidReconnect? reconnect=null,
    Func<LocalAeternaRules>? aeterna=null,LocalPartyWorld? world=null) : IConnectionLifecycle
{
    private readonly TimeProvider _time=timeProvider??TimeProvider.System;
    private sealed record Clock(CancellationTokenSource Cancellation,Task Task);
    private readonly Dictionary<Guid,Clock> _clocks=[];
    private readonly object _gate=new();
    // One timer per admitted game connection; the transport itself caps
    // simultaneous connections (ServerOptions.MaximumConnections <= 128).
    private const int MaximumClocks=128;
    public async ValueTask OpenedAsync(TransportKind transport,RouteContext context,CancellationToken token)
    {
        await inner.OpenedAsync(transport,context,token);
        if(transport!=TransportKind.Game)return;
        var cancellation=CancellationTokenSource.CreateLinkedTokenSource(token);
        lock(_gate)
        {
            if(_clocks.Count>=MaximumClocks || _clocks.ContainsKey(context.Session.Id)){cancellation.Dispose();throw new InvalidOperationException("Death clock admission capacity exceeded");}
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
        long lastBagCheck=0;
        try
        {
            while(await timer.WaitForNextTickAsync(token))
            {
                if(reconnect?.Due(context.Session.Id)==true)
                {
                    await LocalRevivalModule.ProjectionGate(context.Session).WaitAsync(token);
                    try{await reconnect.PulseAsync(context,token);}
                    finally{LocalRevivalModule.ProjectionGate(context.Session).Release();}
                }
                var snapshot=context.Session.Snapshot;
                var now=_time.GetUtcNow();
                if(now.ToUnixTimeSeconds()!=lastBagCheck)
                {
                    lastBagCheck=now.ToUnixTimeSeconds();
                    if(LocalTownStaminaModule.Pending(snapshot))
                    {
                        await LocalRevivalModule.ProjectionGate(context.Session).WaitAsync(token);
                        try{await LocalTownStaminaModule.PulseAsync(context,token);}
                        finally{LocalRevivalModule.ProjectionGate(context.Session).Release();}
                        snapshot=context.Session.Snapshot;
                    }
                    if(LocalRaidTrophyModule.Changed(context.Session,now))
                    {
                        await LocalRevivalModule.ProjectionGate(context.Session).WaitAsync(token);
                        try{await LocalRaidTrophyModule.RefreshAsync(context,0,token);}
                        finally{LocalRevivalModule.ProjectionGate(context.Session).Release();}
                        snapshot=context.Session.Snapshot;
                    }
                    if(LocalAdventureModule.ConquestDue(context.Session,lastBagCheck))
                    {
                        await LocalRevivalModule.ProjectionGate(context.Session).WaitAsync(token);
                        try{await LocalAdventureModule.ConquestPulseAsync(context,token);}
                        finally{LocalRevivalModule.ProjectionGate(context.Session).Release();}
                        snapshot=context.Session.Snapshot;
                    }
                    if(snapshot.Get<LocalAssetsSnapshot>() is {} bag && LocalInventoryExpiryRules.HasExpiredBag(bag,now))
                    {
                        await LocalRevivalModule.ProjectionGate(context.Session).WaitAsync(token);
                        try{await LocalAssetsModule.ExpireBagAsync(context,bag,token);}
                        finally{LocalRevivalModule.ProjectionGate(context.Session).Release();}
                        snapshot=context.Session.Snapshot;
                    }
                }
                if(snapshot.Get<LocalRaidState>() is {Finished:true,ValidOzma:true})
                    await LocalRaidAuctionModule.PulseAsync(context,token);
                if(snapshot.Get<LocalRaidState>() is {Finished:true,ValidClassic:true,Classic.Prey:false})
                    await LocalRaidCardsModule.RevealDueAsync(context,now,token);
                if(snapshot.Get<LocalRaidState>() is {Timer:{} raidTimer} raid&&raidTimer.Due(_time,raid.Preparation)
                    &&(!raid.Finished||snapshot.Get<LocalDungeonState>() is {Gate:LocalOzmaGuide.Gate or LocalSirocoRun.Gate or LocalClassicRaidRun.FiendGate or LocalClassicRaidRun.PreyGate,DungeonCleared:true}))
                {
                    // Keep N571/board bursts contiguous with dungeon loading and town recovery.
                    await LocalRevivalModule.ProjectionGate(context.Session).WaitAsync(token);
                    try{await LocalRaidModule.PulseAsync(context,raid,token);}
                    finally{LocalRevivalModule.ProjectionGate(context.Session).Release();}
                    snapshot=context.Session.Snapshot;
                }
                var luckClock=snapshot.Get<LocalDungeonLuckClock>();
                var account=snapshot.Get<LocalAccountSnapshot>();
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
                if(LocalLostLandSession.Current(snapshot) is {Due:true} island)
                {
                    await LocalRevivalModule.ProjectionGate(context.Session).WaitAsync(token);
                    try{await LocalLostLandModule.PulseAsync(context,island,token);}
                    finally{LocalRevivalModule.ProjectionGate(context.Session).Release();}
                }
                if(LocalValleyTowerModule.Due(snapshot,_time))
                {
                    await LocalRevivalModule.ProjectionGate(context.Session).WaitAsync(token);
                    try{await LocalValleyTowerModule.PulseAsync(context,_time,token);}
                    finally{LocalRevivalModule.ProjectionGate(context.Session).Release();}
                    continue;
                }
                if(aeterna is not null&&LocalAeternaModule.Due(context))
                {
                    await LocalRevivalModule.ProjectionGate(context.Session).WaitAsync(token);
                    try{await LocalAeternaModule.PulseAsync(context,aeterna(),token);}
                    finally{LocalRevivalModule.ProjectionGate(context.Session).Release();}
                }
                bool abaddonDue=LocalAbaddonMechanicsRules.Due(run,_time.GetTimestamp(),_time.TimestampFrequency);
                bool spiritDue=run is {Definition.SpiritHeaven:not null,SpiritTimedOut:false,Phase:LocalDungeonPhase.Ready,SpiritLoadedAtTimestamp:>0}
                    &&LocalSpiritHeavenRules.Advance(run,System.Diagnostics.Stopwatch.GetTimestamp(),System.Diagnostics.Stopwatch.Frequency) is not null;
                bool deathTimed=run?.Death is not null&&LocalRevivalRules.UsesDeathTimer(run);
                // 半团本倒计时结束和挑战时间耗尽都要推进，即使玩家停留在房间中。
                if(snapshot.Get<LocalEvildomWarState>() is {Phase:LocalEvildomWarPhase.Countdown or LocalEvildomWarPhase.Running} evildom
                    &&account is not null&&evildom.Current(account,snapshot.Get<LocalChannelState>())
                    &&evildom.RemainingSeconds(_time.GetUtcNow())==0)
                    await LocalEvildomWarModule.PulseAsync(context,evildom.Challenge,token);
                if(snapshot.Get<LocalExileState>() is {Phase:LocalExilePhase.Countdown or LocalExilePhase.Running} exile
                    &&account is not null&&exile.Current(account,snapshot.Get<LocalChannelState>())
                    &&exile.RemainingSeconds(_time.GetUtcNow())==0)
                    await LocalExileModule.PulseAsync(context,exile.Challenge,token);
                if(account is not null&&snapshot.Get<LocalBlackCrowState>() is {} crow
                    &&crow.Current(account,snapshot.Get<LocalChannelState>())&&crow.Expired(_time.GetUtcNow()))
                {
                    await LocalRevivalModule.ProjectionGate(context.Session).WaitAsync(token);
                    try{await LocalBlackCrowModule.PulseAsync(context,crow.ActiveRun,blackCrow?.Invoke(),token);}
                    finally{LocalRevivalModule.ProjectionGate(context.Session).Release();}
                }
                if(!deathTimed&&!ritualDue&&!countdownDue&&!cardDue&&!abaddonDue&&!spiritDue)continue;
                await LocalRevivalModule.ProjectionGate(context.Session).WaitAsync(token);
                try
                {
                    if(abaddonDue)
                    {
                        var tick=await context.Session.SubmitAsync(new LocalAbaddonClockCommand(run!.RunId),token);
                        if(tick.Outcome is LocalRevivalOutcome returned)await LocalRevivalModule.SendAsync(returned,context,0,42,token);
                        else if(tick.Outcome is not LocalAbaddonMechanicsOutcome {Status:"Failed" or "Ignored"})
                            throw new ProtocolException("Abaddon clock failed to commit its current failure or return");
                    }
                    if(spiritDue)
                    {
                        var tick=await context.Session.SubmitAsync(new LocalSpiritHeavenClockCommand(run!.RunId),token);
                        if(tick.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.SpiritHeavenIdle}) { }
                        else if(tick.Outcome is LocalDungeonOutcome spirit)
                            await LocalDungeonFlow.ProjectSpiritClockAsync(spirit,context,token);
                        else throw new ProtocolException("Spirit Heaven clock has no current dungeon outcome");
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
                        else if(outcome.Result==LocalDungeonSettlementStatus.CardTimeoutBlocked)
                            await context.RecordResultAsync("LocalDungeonSettlementAutomaticFreeCardBlocked",$"run={outcome.Run.RunId}; reason={outcome.Reason}; UI=NOT_OBSERVED");
                        else if(outcome.Result!=LocalDungeonSettlementStatus.CardTimeoutSkipped)
                            throw new ProtocolException("Card timer stopped: "+outcome.Result+"; "+outcome.Reason);
                    }
                    if(ritualDue||countdownDue)
                    {
                        var tick=await context.Session.SubmitAsync(new LocalOculusClockCommand(party!.PartyId),token);
                        if(tick.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.EntryStarted} started)
                        {
                            if(world!=null)await world.SetInDungeonAsync(context.Session,true,token);
                            await LocalDungeonFlow.SendAutomaticEntryAsync(started,context,token);
                        }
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
                    if(run?.Death is not null&&LocalRevivalRules.UsesDeathTimer(run)&&!LocalAbaddonMechanicsRules.Failed(run))
                    {
                        var result=await context.Session.SubmitAsync(new LocalDeathExpiryCommand(run.RunId,run.DeathCycle),token);
                        if(result.Outcome is LocalRevivalOutcome {Result:LocalRevivalStatus.Returned or LocalRevivalStatus.Revived} outcome)
                        {
                            await LocalRevivalModule.SendAsync(outcome,context,0,42,token);
                            if(outcome.BlackCrow is not null)await LocalBlackCrowModule.ReturnedAsync(context,blackCrow?.Invoke(),token);
                        }
                        else if(result.Outcome is LocalOculusOutcome returned)
                        {
                            await LocalOculusModule.SendAsync(returned,oculus??throw new ProtocolException("Oculus death clock lacks its prepared catalog"),context,0,null,token);
                            if(returned.Result==LocalOculusStatus.Rejected)
                                throw new InvalidOperationException("Oculus death return failed; the clock cannot retry a durable operation indefinitely");
                        }
                    }
                }
                finally{LocalRevivalModule.ProjectionGate(context.Session).Release();}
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

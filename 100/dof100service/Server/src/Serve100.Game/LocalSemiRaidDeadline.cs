namespace Serve100.Game;

// C39/C40/C41 may beat the periodic timeout command to the session actor.
// Only the exact run owned by this selection can be expired, including C45→C37.
public static class LocalSemiRaidDeadline
{
    public static bool Expired(SessionSnapshot snapshot,LocalAccountSnapshot account,LocalDungeonState run,DateTimeOffset now)
    {
        if(run.RunId==Guid.Empty||!run.Current(account))return false;
        var channel=snapshot.Get<LocalChannelState>();
        return run.Gate switch
        {
            LocalExileRules.Gate=>snapshot.Get<LocalExileState>() is {} exile&&exile.Current(account,channel)
                &&exile.ActiveRun==run.RunId&&(exile.Phase==LocalExilePhase.Failed
                    ||exile.Phase==LocalExilePhase.Running&&exile.RemainingSeconds(now)==0),
            LocalEvildomWarRules.Gate=>snapshot.Get<LocalEvildomWarState>() is {} war&&war.Current(account,channel)
                &&war.ActiveRun==run.RunId&&(war.Phase==LocalEvildomWarPhase.Failed
                    ||war.Phase==LocalEvildomWarPhase.Running&&war.RemainingSeconds(now)==0),
            LocalBlackCrowRules.Gate=>snapshot.Get<LocalBlackCrowState>() is {} crow&&crow.Current(account,channel)
                &&crow.ActiveRun==run.RunId&&crow.Expired(now),
            _=>false
        };
    }
}

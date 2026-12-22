namespace Serve100.Game;

public static class LocalExileReconnectCommand
{
    public static readonly LocalTownPoint Waiting=new(93,2,700,260,5);
    public static bool CanReturn(LocalExileState state,DateTimeOffset disconnected,DateTimeOffset now)
    {
        if(!state.SoloAdmission||state.Mode is not (0 or 2 or 6)||state.Challenge==Guid.Empty||state.Rewarded||state.ClearMilliseconds!=0
            ||state.Phase is not (LocalExilePhase.Countdown or LocalExilePhase.Running)
            ||state.StartedAtUnixMilliseconds<=0||state.StartedAtUnixMilliseconds>disconnected.ToUnixTimeMilliseconds()
            ||now<disconnected||now-disconnected>=TimeSpan.FromSeconds(LocalSemiRaidRetryCommand.WaitSeconds))return false;
        // Countdown.RemainingSeconds is the *countdown*, not the challenge deadline.
        return now.ToUnixTimeMilliseconds()-state.StartedAtUnixMilliseconds
            <(state.Rule.LimitSeconds+(long)LocalExileRules.CountdownSeconds)*1000;
    }
}

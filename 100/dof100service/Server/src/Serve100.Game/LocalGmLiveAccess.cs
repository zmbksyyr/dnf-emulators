namespace Serve100.Game;

public interface ILocalGmTarget
{
    string Account { get; }
    ushort Character { get; }
}

public static class LocalGmLiveAccess
{
    public static bool Ready(SessionSnapshot snapshot,LocalAccountSnapshot account)
        =>snapshot.Active && account.Selected is {Gameplay.Initialized:true}
            && account.Phase is LocalEntryPhase.Selected or LocalEntryPhase.TownLoading or LocalEntryPhase.TownReady;

    public static bool CanEdit(SessionSnapshot snapshot,LocalAccountSnapshot account)
        =>account.Selected is null ? snapshot.Active && LocalEntryRules.CanManageRoster(account) : Ready(snapshot,account);
}

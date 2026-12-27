namespace Serve100.Game;

public static class LocalDungeonCommerceRules
{
    public static bool CanManageBag(LocalAccountSnapshot account,LocalDungeonState? run,LocalTownRecovery? recovery)
        =>LocalAssetsRules.CanMove(account,run,recovery)||LocalAssetsRules.CanExchangeInDungeon(account,run,recovery);

    // Delilah's resource says visible on dungeon clear. Town return coordinates
    // are deliberately retained during a run and cannot prove shop permission.
    public static LocalDungeonRoom? CurrentRoom(LocalAccountSnapshot account,LocalDungeonState? run,LocalTownRecovery? recovery=null)
    {
        if(account.Selected is not {} character || !LocalEntryRules.Owns(account,account.OwnerGuid)
            || recovery?.Current(account)==true || run is null || !run.Current(account)
            || run.Phase!=LocalDungeonPhase.Ready || run.RunId==Guid.Empty || !run.DungeonCleared
            || run.Death is not null || !character.Gameplay.Initialized || character.Gameplay.Progression.Hp==0
            || run.Definition is not {} definition || LocalOculusCommerceRules.IsDungeon(run) || string.IsNullOrWhiteSpace(definition.ResourceHash)
            || run.Room is not {} room || !run.InitializedRooms.Contains((room.X,room.Y))
            || !run.ClearedRooms.Contains((room.X,room.Y)))return null;
        var declared=LocalDungeonNavigation.OrderedRooms(definition).SingleOrDefault(r=>r.X==room.X && r.Y==room.Y);
        if(declared!=room || !LocalDungeonCombatRules.RoomCleared(run,room))return null;
        return room;
    }
}

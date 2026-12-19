namespace Serve100.Game;

/// <summary>Oculus lobby admission and transient channel projection only.</summary>
public static class LocalOculusLobbyRules
{
    public const byte MinimumLevel=100,ProjectionDirection=5;
    public const ushort RequiredQuestId=12167;
    private const ushort OculusTown=81;
    private static readonly LocalTownPoint TempleEntrance=new(OculusTown,3,822,193,ProjectionDirection);
    private static readonly LocalTownPoint TempleReturn=new(OculusTown,1,90,321,ProjectionDirection);
    private static readonly LocalTownPoint Hotel=new(OculusTown,0,445,377,ProjectionDirection);
    // 洞察之眼频道的普通城镇步行落点；旅馆没有服务端门路，重选角色后才回到招募点。
    private static readonly (ushort FromArea,LocalTownPoint To)[] TownWalks=[
        (1,TempleEntrance),(3,TempleReturn),(1,Hotel)];

    public static bool Eligible(LocalCharacter character)=>character.Level==MinimumLevel
        &&character.Gameplay.Initialized&&character.Gameplay.Quests.Cleared.ContainsKey(RequiredQuestId);

    public static LocalTownPoint? RecruitPoint(ILocalOculusCatalog? catalog)
        =>Point(catalog?.Get(0)?.Rules.RecruitingArea,1);

    public static LocalTownPoint? WaitingPoint(ILocalOculusCatalog? catalog,ushort mode)
        =>Point(catalog?.Get(mode)?.Rules.WaitingArea,2);

    public static bool AllowsTownWalk(ushort fromTown,ushort fromArea,LocalTownPoint target)
        =>fromTown==OculusTown&&target.Town==OculusTown
            &&TownWalks.Any(row=>row.FromArea==fromArea&&row.To.Area==target.Area
                &&row.To.X==target.X&&row.To.Y==target.Y);

    private static LocalTownPoint? Point(LocalOculusAreaPosition? source,byte expectedArea)
        =>source is {} point&&point.Town==81&&point.Area==expectedArea
            ?new(point.Town,point.Area,point.X,point.Y,ProjectionDirection):null;
}

using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalTownPoint(ushort Town, ushort Area, ushort X, ushort Y, byte Direction);
public readonly record struct LocalTownRect(int X,int Y,int Width,int Height);
public sealed record LocalTownLayout(ImmutableArray<LocalTownRect> Entrances,ImmutableArray<LocalTownRect> Walkable)
{
    public static LocalTownLayout Empty {get;}=new([],[]);
}
public sealed record LocalSceneTransition(ushort CharacterId, LocalTownPoint From, LocalTownPoint To, bool RoomReturn)
{
    public byte TransitionKind { get; init; }
    public uint TargetNpcId { get; init; }
    public bool NativeNpc { get; init; }
}

/// <summary>Resource-backed local routes; unknown resources never grant a route.</summary>
public interface ILocalTownRoutes
{
    LocalTownLayout Layout(ushort town,ushort area,LocalCharacter? character=null)=>LocalTownLayout.Empty;
    bool IsRoom(ushort town, ushort area);
    bool AllowsPosition(ushort town, ushort area, byte level, ushort x, ushort y);
    bool AllowsTransition(LocalTownPoint from, LocalTownPoint to, byte level);
    bool AllowsNpcTransition(LocalTownPoint from,LocalTownPoint to,byte level,uint destinationNpc)=>false;
    bool AllowsNpcTransition(LocalTownPoint from,LocalTownPoint to,LocalCharacter character,uint destinationNpc)
        =>AllowsNpcTransition(from,to,character.Level,destinationNpc);
    bool AllowsPosition(LocalCharacter character, LocalTownPoint point) =>
        AllowsPosition(point.Town, point.Area, character.Level, point.X, point.Y);
    bool AllowsMovement(LocalCharacter character, LocalTownPoint point) =>
        LocalTownRules.SameArea(LocalTownRules.Point(character), point) && AllowsPosition(character, point);
    bool AllowsTransition(LocalCharacter character, LocalTownPoint from, LocalTownPoint to) =>
        AllowsTransition(from, to, character.Level);
    bool AllowsSeriaWarp(LocalCharacter character, LocalTownPoint from, LocalTownPoint to, byte kind) => false;
    bool RecordsRoomReturnFrom(ushort town, ushort area) => true;
    bool HasNpc(LocalCharacter character, LocalQuestNpcRangeTarget target) => false;
    bool HasQuestNpc(LocalCharacter character,uint npc) => false;
    bool NearQuestNpc(LocalCharacter character,uint npc) => false;
    LocalTownPoint? RoomExit(ushort town, ushort area, byte level);
    LocalTownPoint? RoomEntry(ushort town, byte level) => null;
    LocalTownPoint? RoomEntry(ushort town, ushort area, byte level) => RoomEntry(town, level);
    LocalTownPoint? RoomEntry(LocalCharacter character) => RoomEntry(character.Town, character.Area, character.Level);
    LocalTownPoint? LoginRoomReturnPoint(LocalCharacter character) => IsRoom(character.Town,character.Area)
        ||!RecordsRoomReturnFrom(character.Town,character.Area)?character.RoomReturnPoint:LocalTownRules.Point(character);
    int? DungeonGate(ushort town, ushort area) => null;
}

public sealed record LocalTownChangeCommand(uint Town, byte Area, ushort X, ushort Y, byte Direction,
    uint PreviousTown, byte PreviousArea) : SessionCommand
{
    public bool NativeZeroTail { get; init; }
    public byte TransitionKind { get; init; }
    public uint TargetNpcId { get; init; }
    public bool NativeNpc { get; init; }
}
public sealed record LocalRoomReturnCommand : SessionCommand;
public sealed record LocalMotionCommand(ushort X, ushort Y, byte GridDirection, ushort Speed,
    byte VisualState, ushort StateParameter) : SessionCommand;

public static class LocalTownRules
{
    // Elvenguard doubles as the default exterior of Seria's room. Passing
    // through it must not displace an already qualified airship return.
    public static LocalTownPoint RoomOrigin(LocalCharacter character,ILocalTownRoutes routes)
        =>character is {Town:92,Area:0}&&routes.LoginRoomReturnPoint(character) is {Town:92,Area:0} chantri
            ?chantri:character is {Town:38,Area:0,RoomReturnPoint:{Town:76,Area:0} saved}
            &&routes.AllowsPosition(character,saved)?saved:Point(character);
    public static LocalTownPoint Point(LocalCharacter character) =>
        new(character.Town, character.Area, character.X, character.Y, character.Direction);
    public static bool CanMove(LocalAccountSnapshot state) => state.Selected != null && state.Phase == LocalEntryPhase.TownReady;
    public static bool ValidMotion(LocalMotionCommand motion) => motion.GridDirection is >= 1 and <= 9
        && (motion.VisualState == 6 || motion.StateParameter == 0);
    public static bool ValidChangeFields(LocalTownChangeCommand command) => command.Town <= byte.MaxValue
        && command.PreviousTown <= byte.MaxValue && command.X <= short.MaxValue && command.Y <= short.MaxValue
        && command.Direction <= 7 && command.TransitionKind is 0 or 5 or 6
        && (command.TargetNpcId==0 && !command.NativeNpc || command.TransitionKind==0);
    // 公会窗口的“返回公会大厅”固定请求 8/0 (2110,270)，该坐标在 GuildAgit_Inside.map 之外，落到大门内侧的可走区。
    public static readonly LocalTownPoint GuildHall = new(8, 0, 646, 380, 5);
    public static bool GuildHallEntry(LocalTownChangeCommand change) =>
        change is { Town: 8, Area: 0, TransitionKind: 0, TargetNpcId: 0, NativeNpc: false } && change.PreviousTown != 8;
    public static bool SameArea(LocalTownPoint left, LocalTownPoint right) => left.Town == right.Town && left.Area == right.Area;
    public static bool Replay(LocalAccountSnapshot state, LocalTownPoint destination, LocalTownPoint origin, bool roomReturn,
        byte transitionKind=0,uint targetNpcId=0,bool nativeNpc=false)
        => state.Selected is { } selected && state.LastSceneTransition is { } previous
        && previous.CharacterId == selected.Id && previous.RoomReturn == roomReturn
        && previous.TransitionKind == transitionKind
        && previous.NativeNpc == nativeNpc
        && previous.TargetNpcId == targetNpcId
        && previous.To == destination && previous.From.Town == origin.Town && previous.From.Area == origin.Area
        && selected.Town == previous.To.Town && selected.Area == previous.To.Area;
}

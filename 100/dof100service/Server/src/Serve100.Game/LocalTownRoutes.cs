namespace Serve100.Game;

public sealed record LocalTownPoint(ushort Town, ushort Area, ushort X, ushort Y, byte Direction);
public sealed record LocalSceneTransition(ushort CharacterId, LocalTownPoint From, LocalTownPoint To, bool RoomReturn);

/// <summary>Resource-backed local routes; unknown resources never grant a route.</summary>
public interface ILocalTownRoutes
{
    bool IsRoom(ushort town, ushort area);
    bool AllowsPosition(ushort town, ushort area, byte level, ushort x, ushort y);
    bool AllowsTransition(LocalTownPoint from, LocalTownPoint to, byte level);
    bool AllowsPosition(LocalCharacter character, LocalTownPoint point) =>
        AllowsPosition(point.Town, point.Area, character.Level, point.X, point.Y);
    bool AllowsTransition(LocalCharacter character, LocalTownPoint from, LocalTownPoint to) =>
        AllowsTransition(from, to, character.Level);
    LocalTownPoint? RoomExit(ushort town, ushort area, byte level);
    LocalTownPoint? RoomEntry(ushort town, byte level) => null;
    LocalTownPoint? RoomEntry(ushort town, ushort area, byte level) => RoomEntry(town, level);
    LocalTownPoint? RoomEntry(LocalCharacter character) => RoomEntry(character.Town, character.Area, character.Level);
    int? DungeonGate(ushort town, ushort area) => null;
}

public sealed record LocalTownChangeCommand(uint Town, byte Area, ushort X, ushort Y, byte Direction,
    uint PreviousTown, byte PreviousArea) : SessionCommand;
public sealed record LocalRoomReturnCommand : SessionCommand;
public sealed record LocalMotionCommand(ushort X, ushort Y, byte GridDirection, ushort Speed,
    byte VisualState, ushort StateParameter) : SessionCommand;

public static class LocalTownRules
{
    public static LocalTownPoint Point(LocalCharacter character) =>
        new(character.Town, character.Area, character.X, character.Y, character.Direction);
    public static bool CanMove(LocalAccountSnapshot state) => state.Selected != null && state.Phase == LocalEntryPhase.TownReady;
    public static bool ValidMotion(LocalMotionCommand motion) => motion.GridDirection is >= 1 and <= 9
        && (motion.VisualState == 6 || motion.StateParameter == 0);
    public static bool ValidChangeFields(LocalTownChangeCommand command) => command.Town <= byte.MaxValue
        && command.PreviousTown <= byte.MaxValue && command.X <= short.MaxValue && command.Y <= short.MaxValue
        && command.Direction <= 7;
    public static bool SameArea(LocalTownPoint left, LocalTownPoint right) => left.Town == right.Town && left.Area == right.Area;
    public static bool Replay(LocalAccountSnapshot state, LocalTownPoint destination, LocalTownPoint origin, bool roomReturn)
        => state.Selected is { } selected && state.LastSceneTransition is { } previous
        && previous.CharacterId == selected.Id && previous.RoomReturn == roomReturn
        && previous.To == destination && previous.From.Town == origin.Town && previous.From.Area == origin.Area
        && selected.Town == previous.To.Town && selected.Area == previous.To.Area;
}

using System;

namespace DNFOrigin.Dungeon;

/// <summary>How a client reported death was mapped onto server state.</summary>
public enum DeathResolutionKind
{
    /// <summary>Vanilla behaviour: the actor is not part of the current room, drop the report.</summary>
    Rejected = 0,

    /// <summary>The actor is a record of the current room and layer.</summary>
    CurrentRoom = 1,

    /// <summary>Feature D-1: the actor is a record of another room or layer of the same run.</summary>
    OtherRoom = 2,

    /// <summary>Feature D-2: no record anywhere; the report is booked as an unknown target.</summary>
    Unplaced = 3,
}

/// <summary>One room/layer of a run, as the resolver sees it.</summary>
public readonly record struct RoomView(int Room, int Layer, RoomActor[] Actors);

/// <summary>Result of mapping a reported actor id onto run state.</summary>
public sealed record DeathResolution(
    DeathResolutionKind Kind,
    ushort Actor,
    int Room,
    int Layer,
    RoomActor? ActorInfo,
    uint MonsterCode,
    bool IsBoss,
    bool CountsAsKill,
    bool GrantsDrops,
    bool MarkDeadInCurrentRoom,
    string Note)
{
    public bool Accepted => Kind != DeathResolutionKind.Rejected;

    /// <summary>True when the death has to be booked into a room other than the current one.</summary>
    public bool BelongsToAnotherScene => Kind == DeathResolutionKind.OtherRoom;

    public override string ToString()
    {
        return $"kind={Kind} actor={Actor} room={Room} layer={Layer} code={MonsterCode} boss={IsBoss} " +
               $"kill={CountsAsKill} drops={GrantsDrops} current={MarkDeadInCurrentRoom} note=\"{Note}\"";
    }
}

/// <summary>
/// Feature D. The shipping handler rejects a death report whose actor id is not a record of
/// the current room (<c>unknown current-room target</c>). That rejects the report without
/// booking anything, so the room can never reach its clear condition and the client keeps
/// re-reporting. The resolver keeps the same default, and under
/// <c>DFO_DEATH_FALLBACK=1</c> widens the search to the whole run before booking the report
/// as an unknown target.
/// </summary>
public static class DeathResolver
{
    public const string FallbackVariable = "DFO_DEATH_FALLBACK";
    public const string FallbackDropVariable = "DFO_DEATH_FALLBACK_DROP";
    public const string FallbackCodeVariable = "DFO_DEATH_FALLBACK_CODE";
    public const string FallbackCountsKillVariable = "DFO_DEATH_FALLBACK_KILL";

    /// <summary>Vanilla behaviour: current room or nothing.</summary>
    public static DeathResolution ResolveCurrentRoomOnly(
        ushort actor,
        RoomActor[] currentRoomActors,
        int currentRoom,
        int currentLayer)
    {
        ArgumentNullException.ThrowIfNull(currentRoomActors);
        for (int i = 0; i < currentRoomActors.Length; i++)
        {
            if (currentRoomActors[i].Id == actor)
            {
                RoomActor info = currentRoomActors[i];
                return new DeathResolution(
                    DeathResolutionKind.CurrentRoom,
                    actor,
                    currentRoom,
                    currentLayer,
                    info,
                    info.Monster,
                    BossRule.IsBoss(info, BossHints.None),
                    CountsAsKill: true,
                    GrantsDrops: true,
                    MarkDeadInCurrentRoom: true,
                    Note: "current-room record");
            }
        }

        return new DeathResolution(
            DeathResolutionKind.Rejected,
            actor,
            currentRoom,
            currentLayer,
            null,
            0,
            IsBoss: false,
            CountsAsKill: false,
            GrantsDrops: false,
            MarkDeadInCurrentRoom: false,
            Note: "unknown current-room target");
    }

    /// <summary>
    /// Full resolution used by the patched handler. <paramref name="fallbackMonsterCode"/> is
    /// the code the caller wants an unknown kill to be accounted as (typically the run's hunt
    /// monster); zero means "book it without a code", which cannot roll rewards.
    /// </summary>
    public static DeathResolution Resolve(
        ushort actor,
        RoomView[] rooms,
        int currentRoom,
        int currentLayer,
        DungeonTimingOptions options,
        uint fallbackMonsterCode = 0,
        BossHints hints = default)
    {
        ArgumentNullException.ThrowIfNull(rooms);
        ArgumentNullException.ThrowIfNull(options);

        for (int i = 0; i < rooms.Length; i++)
        {
            RoomView view = rooms[i];
            if (view.Room != currentRoom || view.Layer != currentLayer)
            {
                continue;
            }

            DeathResolution here = ResolveCurrentRoomOnly(actor, view.Actors, currentRoom, currentLayer);
            if (here.Accepted)
            {
                RoomActor info = here.ActorInfo!.Value;
                return here with { IsBoss = BossRule.IsBoss(info, hints) };
            }
        }

        if (!options.DeathFallback)
        {
            return new DeathResolution(
                DeathResolutionKind.Rejected,
                actor,
                currentRoom,
                currentLayer,
                null,
                0,
                IsBoss: false,
                CountsAsKill: false,
                GrantsDrops: false,
                MarkDeadInCurrentRoom: false,
                Note: "unknown current-room target; fallback disabled");
        }

        // D-1: the id may belong to another room or layer of the same run. Actor ids are
        // remapped per join, and a client that is a room behind keeps reporting the ids of
        // the room it still has loaded.
        for (int i = 0; i < rooms.Length; i++)
        {
            RoomView view = rooms[i];
            if (view.Room == currentRoom && view.Layer == currentLayer)
            {
                continue;
            }

            for (int a = 0; a < view.Actors.Length; a++)
            {
                RoomActor info = view.Actors[a];
                if (info.Id != actor)
                {
                    continue;
                }

                return new DeathResolution(
                    DeathResolutionKind.OtherRoom,
                    actor,
                    view.Room,
                    view.Layer,
                    info,
                    info.Monster,
                    BossRule.IsBoss(info, hints),
                    CountsAsKill: false,
                    GrantsDrops: false,
                    MarkDeadInCurrentRoom: false,
                    Note: $"resolved in room {view.Room} layer {view.Layer}");
            }
        }

        // D-2: nothing anywhere. Book it so the report is idempotent and visible, but do not
        // invent a monster code: without a code there is no honest reward roll.
        bool hasCode = fallbackMonsterCode != 0;
        return new DeathResolution(
            DeathResolutionKind.Unplaced,
            actor,
            currentRoom,
            currentLayer,
            null,
            fallbackMonsterCode,
            IsBoss: false,
            CountsAsKill: hasCode && options.DeathFallbackCountsKill,
            GrantsDrops: hasCode && options.DeathFallbackGrantsDrops,
            MarkDeadInCurrentRoom: true,
            Note: hasCode
                ? $"unknown target booked as code {fallbackMonsterCode}"
                : "unknown target booked without a code");
    }
}

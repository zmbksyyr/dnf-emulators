// S2C op29 StartMap: tells the client to load a dungeon room.
// Field order and lengths from the measured game-19-10 capture
// (send-0089, room1) and the StartMap builder:
//   GridX(1) GridY(1) RoomVariantMode(1) MapRandomSeed(u32)
//   Opaque07(1) Opaque08(1) Opaque09(u32) LoadKind(1) MapId(u32)
//   ActorCount(1) [actors] ObjectCount(1) [objects]
//   OpaqueAfterObjects(1) TailGroupCount(1) [tail groups]
//   PartySlot(1), then zero padding to a multiple of 8.
// Measured empty room (map 76020, grid 0,0, var 2, LoadKind 1,
// 0 actors, 0 objects, 0 tail groups, party 255) = 24 bytes:
// the 23-byte field run + 1 trailing zero.
// NOTE: "21 bytes" in some notes is the per-ACTOR record width
// in the 11-16 builder (2+4+2+4+1+1+1+1+4+1 = 21), NOT the body
// length. The empty-room body is 24 bytes, measured.
//
// ACTOR RECORD WIDTH -- MEASURED 22, NOT 21 (game-19-10 room 2):
// Room 2 (map 76021, grid 1,0, 3 actors) has a 96-byte body.
// Monster template ids sit at body offsets 27, 49, 71 (stride
// 22), so records start at [19] and are 22 bytes each. A 21-byte
// parse produces garbage for actors 2-3 (EntityId 2560, template
// 4275200). The 22-byte parse also lands the tail exactly:
// ObjectCount=0, OpaqueAfterObjects=0, TailGroupCount=0,
// PartySlot=255 at [88], then 7 zero pad bytes to 96.
// Cap16 rooms (maps 76121+, a different dungeon) DO parse
// cleanly at 21 bytes (sequential EntityIds, Team=100,
// PartySlot=255), so the width differs between captures -- this
// rewrite follows game-19-10, the 37.8 client + tutorial dungeon
// ground truth. The extra byte's exact field assignment is not
// resolvable from these two frames (it could be ActorType-as-u16
// or a standalone byte before Team); the emitted bytes are
// identical either way. It is placed before Team so actor 1's
// Team reads 100, matching cap16's normal-monster Team=100 (the
// trailing-byte placement would read Team=25600 instead).

namespace DnfServer.Game.Dungeon;

// One monster (or other actor) in a dungeon room. Field order is
// the 11-16 builder's, plus one measured extra zero byte before
// Team (see the header comment). Total wire size: 22 bytes.
public sealed record StartMapActor(
    ushort AttachmentParameter,
    uint DefinitionIndex,
    ushort EntityId,
    uint MonsterTemplateId,
    byte Level,
    byte ActorType,
    byte ClassificationOverrideFlag,
    byte AttachedFlag,
    byte Extra,
    uint Team,
    byte PresenceExclusionFlag)
{
    public const int WireSize = 22;

    public void WriteTo(byte[] body, int offset)
    {
        BitConverter.GetBytes(AttachmentParameter).CopyTo(body, offset);
        BitConverter.GetBytes(DefinitionIndex).CopyTo(body, offset + 2);
        BitConverter.GetBytes(EntityId).CopyTo(body, offset + 6);
        BitConverter.GetBytes(MonsterTemplateId).CopyTo(body, offset + 8);
        body[offset + 12] = Level;
        body[offset + 13] = ActorType;
        body[offset + 14] = ClassificationOverrideFlag;
        body[offset + 15] = AttachedFlag;
        body[offset + 16] = Extra;
        BitConverter.GetBytes(Team).CopyTo(body, offset + 17);
        body[offset + 21] = PresenceExclusionFlag;
    }
}

public static class StartMapPacket
{
    // Room 1 of the first dungeon (game-19-10): map 76020, grid (0,0).
    public const uint FirstRoomMapId = 76020;

    // Build an empty-room StartMap body (24 bytes). No actors, no
    // objects, no tail groups. MapRandomSeed is random per run.
    public static byte[] Build(byte gridX, byte gridY, uint mapId) =>
        Build(gridX, gridY, mapId, Array.Empty<StartMapActor>());

    // Build a StartMap body with actors. 19-byte header + 22B per
    // actor + 4 tail bytes (ObjectCount, OpaqueAfterObjects,
    // TailGroupCount, PartySlot), zero-padded to a multiple of 8.
    // Empty room: 23 -> 24. Room 2 (3 actors): 19 + 66 + 4 = 89
    // -> 96 (matches game-19-10 send-0095 except the seed).
    public static byte[] Build(byte gridX, byte gridY, uint mapId, IReadOnlyList<StartMapActor> actors)
    {
        int fields = 19 + actors.Count * StartMapActor.WireSize + 4;
        int length = (fields + 7) & ~7;
        var body = new byte[length];
        body[0] = gridX;
        body[1] = gridY;
        body[2] = 2; // RoomVariantMode (game-19-10 room1/room2)
        BitConverter.GetBytes((uint)Random.Shared.NextInt64()).CopyTo(body, 3); // MapRandomSeed
        // [7] Opaque07 = 0, [8] Opaque08 = 0, [9:13] Opaque09 = 0.
        body[13] = 1; // LoadKind = 1 (full load)
        BitConverter.GetBytes(mapId).CopyTo(body, 14);
        body[18] = (byte)actors.Count;
        int offset = 19;
        foreach (StartMapActor actor in actors)
        {
            actor.WriteTo(body, offset);
            offset += StartMapActor.WireSize;
        }
        // [offset] ObjectCount = 0, [+1] OpaqueAfterObjects = 0,
        // [+2] TailGroupCount = 0, [+3] PartySlot = 255 (solo).
        body[offset + 3] = 255;
        // Remaining bytes stay zero (padding to a multiple of 8).
        return body;
    }
}

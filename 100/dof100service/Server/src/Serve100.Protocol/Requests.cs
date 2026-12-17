namespace Serve100.Protocol;

// 常用游戏请求（选角、装备移动、进入副本等）的 DTO 与解析。
public sealed record SelectCharacterRequest(ushort Slot);
public sealed record EquipmentMoveRequest(byte SourceList, ushort SourceSlot, uint SourceInstance, uint Count,
    byte DestinationList, ushort DestinationSlot, uint DestinationInstance, uint DestinationStack,
    uint ActorIndex, byte State0, byte State1);
public sealed record EnterDungeonRequest(uint Dungeon, byte Difficulty, ushort Field5, byte Field7, byte Field8,
    ushort Field9, uint Field11, byte Field15, uint QuestHint, byte Flag, uint? NativeExtension);
public sealed record ResultReply(byte Result, ushort? Error, byte[] Payload);

public static class RequestParser
{
    public static SelectCharacterRequest Select(ReadOnlySpan<byte> body)
    { var r = new PacketReader(body); var x = new SelectCharacterRequest(r.U16()); r.End(); return x; }
    public static EquipmentMoveRequest Move(ReadOnlySpan<byte> body)
    {
        // Both state bytes belong to the request even when the native frame ends in zeros.
        if (body.Length != 28) throw new ProtocolException("Equipment move request must be 28 bytes");
        var r = new PacketReader(body);
        var x = new EquipmentMoveRequest(r.U8(),r.U16(),r.U32(),r.U32(),r.U8(),r.U16(),r.U32(),r.U32(),r.U32(),r.U8(),r.U8());
        r.End(); return x;
    }
    public static EnterDungeonRequest Enter(ReadOnlySpan<byte> body)
    {
        if (body.Length is not (21 or 25)) throw new ProtocolException("Enter request must be 21 or 25 bytes");
        var r = new PacketReader(body);
        var x = new EnterDungeonRequest(r.U32(),r.U8(),r.U16(),r.U8(),r.U8(),r.U16(),r.U32(),r.U8(),r.U32(),r.U8(),r.Remaining == 4 ? r.U32() : null);
        r.End(); return x;
    }
    public static ResultReply NativeResult(ReadOnlySpan<byte> body)
    {
        var r = new PacketReader(body); byte result = r.U8();
        ushort? error = result == 0 ? r.U16() : null;
        return new(result, error, r.Raw(r.Remaining).ToArray());
    }
}

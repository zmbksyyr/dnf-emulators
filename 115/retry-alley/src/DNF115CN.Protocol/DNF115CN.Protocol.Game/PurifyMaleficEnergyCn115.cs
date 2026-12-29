using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

/// <summary>
/// Current CN115 Purify Malefic Energy event wire primitives only.
/// Activity state and reward handling are deliberately not registered here.
/// Notification (0,2556) consumes 108 bytes: 18 packed six-byte records.
/// The two status bytes are opaque until their business semantics are proven.
/// </summary>
public static class PurifyMaleficEnergyCn115
{
    public const uint EventId = 2717;
    public const ushort ClaimCommand = 680;
    public const ushort StateNotification = 2556;
    public const int DailySlots = 1;
    public const int WeeklySlots = 3;
    public const int AccumulatedSlots = 14;
    public const int RecordSize = 6;
    public const int SlotCount = DailySlots + WeeklySlots + AccumulatedSlots;
    public const int StatePayloadLength = SlotCount * RecordSize;

    /// <summary>
    /// Raw six-byte notification entry. The client uses StatusByte0 for the
    /// enabled state of the claim button and StatusByte1 for the completion
    /// image/animation and inverse button visibility. These are UI effects,
    /// not proof of server-side reward eligibility or persistence semantics.
    /// </summary>
    public readonly record struct StateRecord(uint Value, byte StatusByte0, byte StatusByte1)
    {
        public bool ClaimButtonEnabled => StatusByte0 != 0;
        public bool ClaimButtonVisible => StatusByte1 == 0;
        public bool CompletionControlsVisible => StatusByte1 != 0;
        // Value 1 is necessary for starting the animation; the client also checks its current playing state.
        public bool IsCompletionAnimationTriggerValue => StatusByte1 == 1;
    }

    /// <summary>Build the evidence-backed three-word activity request; cipher padding is handled by the existing protocol.</summary>
    public static byte[] BuildClaim(uint missionId, uint group)
    {
        int limit = group switch
        {
            1 => DailySlots,
            2 => WeeklySlots,
            3 => AccumulatedSlots,
            _ => throw new ArgumentOutOfRangeException(nameof(group))
        };
        if (missionId >= (uint)limit)
            throw new ArgumentOutOfRangeException(nameof(missionId));
        return ActivityEventCn115.BuildRequest(ClaimCommand, EventId, missionId, group);
    }

    /// <summary>Encode the exact 108-byte payload without transport padding.</summary>
    public static byte[] BuildState(ReadOnlySpan<StateRecord> records)
    {
        if (records.Length != SlotCount)
            throw new ArgumentException("Exactly 18 records are required", nameof(records));
        byte[] body = new byte[StatePayloadLength];
        for (int i = 0; i < records.Length; i++)
        {
            int p = i * RecordSize;
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(p, 4), records[i].Value);
            body[p + 4] = records[i].StatusByte0;
            body[p + 5] = records[i].StatusByte1;
        }
        return body;
    }

    /// <summary>Read only the exact known payload; callers handle framing and padding separately.</summary>
    public static StateRecord[] ParseState(ReadOnlySpan<byte> body)
    {
        if (body.Length != StatePayloadLength)
            throw new InvalidDataException("Purify Malefic Energy state payload must be exactly 108 bytes");
        StateRecord[] records = new StateRecord[SlotCount];
        for (int i = 0; i < records.Length; i++)
        {
            int p = i * RecordSize;
            records[i] = new StateRecord(BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(p, 4)), body[p + 4], body[p + 5]);
        }
        return records;
    }
}
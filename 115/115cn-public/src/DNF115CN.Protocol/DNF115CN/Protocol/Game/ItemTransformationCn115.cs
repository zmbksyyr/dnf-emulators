#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

// C874 / S874 (ENUM_CMDPACKET_TRANSFORMATION_ITEM, 0x36a)
// C1962 / S1962 (ENUM_CMDPACKET_CHOICE_TRANSFORMATION_ITEM, 0x7aa)
// Wire layouts verified against CN115 client DNF(1).exe v56.2.17.0:
//   C874  C2S (10B padded to 16B): [0]=TargetSpace, [1..2]=TargetSlot, [3..6]=TargetItemId, [7..8]=TicketSlot, [9]=SelectedOutputIndex (0xFF or 0..N-1)
//   S874  S2C (sub_144fb68c0, 16B):
//     Failure:            [0]=0, [1..2]=ErrorCode
//     Success (in-place): [0]=1, [1]=0, [2]=TargetSpace, [3..4]=TargetSlot, [5]=TradeFlag
//     Success (special):  [0]=1, [1]=IsSpecialResult(!=0), [2..5]=NewItemId, [6..9]=Param2
//   C1962 C2S (10B padded to 16B): [0]=Pad, [1]=TargetSpace, [2..3]=TargetSlot, [4..5]=TicketSlot, [6..9]=ChosenItemId
//   S1962 S2C (sub_144f89c60, 16B):
//     Failure:            [0]=0, [1..2]=ErrorCode
//     Success:            [0]=1, [1..4]=SubError(0), [5]=TargetSpace, [6..7]=TargetSlot, [8..11]=Tail(0)
public static class ItemTransformationCn115
{
	public const ushort OpCode = 874;

	public const ushort ChoiceOpCode = 1962;

	public const byte NoSelectionIndex = 0xFF;

	public const ushort FailureGeneric = 1;

	public const ushort FailureInventoryFull = 22;

	public sealed record Request(
		byte TargetSpace,
		ushort TargetSlot,
		uint TargetItemId,
		ushort TicketSlot,
		byte SelectedOutputIndex);

	public sealed record ChoiceRequest(
		byte Pad,
		byte TargetSpace,
		ushort TargetSlot,
		ushort TicketSlot,
		uint ChosenItemId);

	public static Request Parse(ReadOnlySpan<byte> body)
	{
		if (body.Length != 10 && body.Length != 16)
		{
			throw new InvalidDataException($"C874 item-transformation request requires 10 bytes (or 16-byte padded block), got {body.Length}");
		}
		byte targetSpace = body[0];
		ushort targetSlot = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(1));
		uint targetItemId = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(3));
		ushort ticketSlot = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(7));
		byte selectedOutputIndex = body[9];
		if (targetSlot > short.MaxValue
			|| ticketSlot == 0
			|| ticketSlot > short.MaxValue
			|| targetItemId == 0
			|| targetItemId > int.MaxValue
			|| (targetSpace == 0 && targetSlot == ticketSlot))
		{
			throw new InvalidDataException($"Invalid C874 item-transformation parameters target=({targetSpace},{targetSlot},{targetItemId}) ticketSlot={ticketSlot}");
		}
		return new Request(targetSpace, targetSlot, targetItemId, ticketSlot, selectedOutputIndex);
	}

	public static byte[] SuccessInPlace(byte targetSpace, ushort targetSlot, byte tradeFlag = 0)
	{
		if (targetSlot > short.MaxValue)
		{
			throw new ArgumentException("Invalid C874 in-place target slot");
		}
		byte[] result = new byte[16];
		result[0] = 1;
		result[1] = 0;
		result[2] = targetSpace;
		BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(3), targetSlot);
		result[5] = tradeFlag;
		return result;
	}

	public static byte[] SuccessSpecial(uint newItemId, uint param2 = 0, byte specialResult = 1)
	{
		if (specialResult == 0 || newItemId == 0 || newItemId > int.MaxValue)
		{
			throw new ArgumentException("Invalid C874 special-result fields");
		}
		byte[] result = new byte[16];
		result[0] = 1;
		result[1] = specialResult;
		BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(2), newItemId);
		BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(6), param2);
		return result;
	}

	public static byte[] Failure(ushort errorCode = FailureGeneric)
	{
		byte[] result = new byte[16];
		result[0] = 0;
		BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(1), errorCode);
		return result;
	}

	public static ChoiceRequest ParseChoice(ReadOnlySpan<byte> body)
	{
		if (body.Length != 10 && body.Length != 16)
		{
			throw new InvalidDataException($"C1962 choice item-transformation request requires 10 bytes (or 16-byte padded block), got {body.Length}");
		}
		byte pad = body[0];
		byte targetSpace = body[1];
		ushort targetSlot = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(2));
		ushort ticketSlot = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(4));
		uint chosenItemId = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(6));
		if (targetSlot > short.MaxValue
			|| ticketSlot == 0
			|| ticketSlot > short.MaxValue
			|| chosenItemId == 0
			|| chosenItemId > int.MaxValue
			|| (targetSpace == 0 && targetSlot == ticketSlot))
		{
			throw new InvalidDataException($"Invalid C1962 choice item-transformation parameters target=({targetSpace},{targetSlot}) ticketSlot={ticketSlot} chosen={chosenItemId}");
		}
		return new ChoiceRequest(pad, targetSpace, targetSlot, ticketSlot, chosenItemId);
	}

	public static byte[] ChoiceSuccess(byte targetSpace, ushort targetSlot, uint subError = 0, uint tail = 0)
	{
		if (targetSlot > short.MaxValue)
		{
			throw new ArgumentException("Invalid C1962 choice target slot");
		}
		byte[] result = new byte[16];
		result[0] = 1;
		BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(1), subError);
		result[5] = targetSpace;
		BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(6), targetSlot);
		BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8), tail);
		return result;
	}

	public static byte[] ChoiceFailure(ushort errorCode = FailureGeneric)
	{
		byte[] result = new byte[16];
		result[0] = 0;
		BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(1), errorCode);
		return result;
	}
}

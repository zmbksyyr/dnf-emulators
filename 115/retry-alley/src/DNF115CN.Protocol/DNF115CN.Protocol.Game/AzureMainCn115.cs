using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class AzureMainCn115
{
	public readonly record struct Room(int X, int Y);

	public sealed record NativeFields(byte Flag8, uint Word13, uint Word17, byte Flag21)
	{
		public static NativeFields ConstructorDefaults { get; } = new NativeFields(0, 0u, 0u, 5);
	}

	public sealed record Snapshot(uint Phase, uint Outcome, uint Seconds, ulong KrakenValue, short NativeCoinWord, uint RemainingCoins, IReadOnlyList<Room> Cleared, NativeFields Native);

	public sealed record KrakenRequest(uint Monster, long Delta, int X, int Y);

	public const ushort Start = 2285;

	public const ushort Kraken = 2275;

	public const ushort Info = 2621;

	public const ulong StartContent = 25uL;

	public const byte PartyMode = 31;

	public const byte PartyRoute = 41;

	public const int InfoLength = 116;

	public const int MaximumClearedRooms = 10;

	public static ulong ParseStart(ReadOnlySpan<byte> body)
	{
        if (!SpecialContentStartRequestCn115.TryRead(body, out var request) || request is null)
            throw new InvalidDataException("CN semi-raid start requires eight bytes with a zero Twofish padding tail");
        return ((ulong)request.Raw4 << 32) | request.Raw0;
	}

	public static KrakenRequest ParseKraken(ReadOnlySpan<byte> body)
	{
		int length = body.Length;
		if ((length != 20 && length != 24) || 1 == 0)
		{
			throw new InvalidDataException("CN Kraken request requires twenty bytes or its 8-byte alignment");
		}
		return new KrakenRequest(BinaryPrimitives.ReadUInt32LittleEndian(body), BinaryPrimitives.ReadInt64LittleEndian(body.Slice(4)), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(12)), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(16)));
	}

	public static byte[] StartReply(bool accepted, ushort error = 0, IReadOnlyList<uint>? actors = null)
	{
		if (accepted)
		{
			return new byte[1] { 1 };
		}
		if (actors != null && actors.Count > 4)
		{
			throw new ArgumentException("Azure failure has four actor slots");
		}
		byte[] array = new byte[19];
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), error);
		for (int i = 0; i < 4; i++)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(3 + i * 4), (actors != null && i < actors.Count) ? actors[i] : uint.MaxValue);
		}
		return array;
	}

	public static byte[] EncodeInfo(Snapshot value)
	{
		if (value.Cleared.Count > 10 || value.Cleared.Distinct().Count() != value.Cleared.Count || value.Cleared.Any((Room r) => r.X < 0 || r.Y < 0 || r == new Room(0, 0)))
		{
			throw new ArgumentException("CN Azure cleared-room list is invalid");
		}
		byte[] array = new byte[116];
		BinaryPrimitives.WriteUInt32LittleEndian(array, value.Phase);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(4), value.Outcome);
		array[8] = value.Native.Flag8;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(9), value.Seconds);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(13), value.Native.Word13);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(17), value.Native.Word17);
		array[21] = value.Native.Flag21;
		BinaryPrimitives.WriteUInt64LittleEndian(array.AsSpan(22), value.KrakenValue);
		BinaryPrimitives.WriteInt16LittleEndian(array.AsSpan(30), value.NativeCoinWord);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(32), value.RemainingCoins);
		for (int num = 0; num < value.Cleared.Count; num++)
		{
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(36 + 8 * num), value.Cleared[num].X);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(40 + 8 * num), value.Cleared[num].Y);
		}
		return array;
	}
}

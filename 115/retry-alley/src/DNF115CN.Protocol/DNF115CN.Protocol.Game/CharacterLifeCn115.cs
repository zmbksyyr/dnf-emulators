using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class CharacterLifeCn115
{
	public static (ushort X, ushort Y) Death(ReadOnlySpan<byte> body)
	{
		if (body.Length != 16 || BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(4)) != 0)
		{
			throw new InvalidDataException("Unsupported solo death request");
		}
		return (X: BinaryPrimitives.ReadUInt16LittleEndian(body), Y: BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(2)));
	}

	public static ushort Actor(ReadOnlySpan<byte> body)
	{
		if (body.Length != 8)
		{
			throw new InvalidDataException("Invalid revive request length");
		}
		return BinaryPrimitives.ReadUInt16LittleEndian(body);
	}

	public static byte[] State(ushort actor, bool alive, ushort x, ushort y)
	{
		byte[] array = new byte[8];
		BinaryPrimitives.WriteUInt16LittleEndian(array, actor);
		array[2] = (alive ? ((byte)1) : ((byte)0));
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(4), x);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(6), y);
		return array;
	}

	public static byte[] ReviveRates(ushort actor, int hpPercent, int mpPercent)
	{
		bool flag = ((hpPercent < 0 || hpPercent > 100) ? true : false);
		bool flag2 = flag;
		if (!flag2)
		{
			bool flag3 = ((mpPercent < 0 || mpPercent > 100) ? true : false);
			flag2 = flag3;
		}
		if (flag2)
		{
			throw new ArgumentOutOfRangeException("hpPercent");
		}
		byte[] array = checked(State(actor, alive: true, (ushort)(hpPercent * 10), (ushort)(mpPercent * 10)));
		array[2] = 3;
		return array;
	}

	public static byte[] SacredRevive(ushort actor)
    {
        // [SERVER_POLICY] The native ratio envelope has precision of one per mille.
        byte[] body=State(actor,true,333,0);body[2]=3;return body;
    }

	public static byte[] Success(ushort actor)
	{
		byte[] obj = new byte[8] { 1, 0, 0, 0, 0, 0, 0, 0 };
		BinaryPrimitives.WriteUInt16LittleEndian(obj.AsSpan(1), actor);
		return obj;
	}

	public static byte[] Failure()
	{
		return new byte[8] { 0, 22, 0, 0, 0, 0, 0, 0 };
	}

	public static byte[] CoinUpdate(byte[] core)
	{
		if (core.Length != 212 || BinaryPrimitives.ReadInt16LittleEndian(core) != 1 || BinaryPrimitives.ReadUInt32LittleEndian(core.AsSpan(2)) != 1)
		{
			throw new ArgumentException("Invalid coin wallet");
		}
		byte[] array = new byte[216];
		array[1] = 1;
		core.CopyTo(array, 3);
		return array;
	}
}

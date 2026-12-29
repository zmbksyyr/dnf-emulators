using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace DNF115CN.Protocol.Game;

public static class StormCn115
{
	public sealed record Member(byte Server, uint Character, string Name, bool FatiguePaid, byte Rewards);

	public const ushort Bindings = 2259;

	public static byte[] Roster(IReadOnlyList<Member> rows)
	{
		if (rows.Count > 32767 || rows.Any((Member r) => r.Character == 0 || string.IsNullOrEmpty(r.Name) || r.Name.Contains('\0')) || rows.Select((Member r) => (Server: r.Server, Character: r.Character)).Distinct().Count() != rows.Count)
		{
			throw new ArgumentException("Invalid Storm roster");
		}
		byte[][] array = rows.Select((Member r) => new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetBytes(r.Name)).ToArray();
		if (array.Any((byte[] n) => n.Length > 28))
		{
			throw new ArgumentException("Storm name exceeds native buffer");
		}
		byte[] array2 = new byte[2 + rows.Count * 11 + array.Sum((byte[] n) => n.Length)];
		BinaryPrimitives.WriteInt16LittleEndian(array2, checked((short)rows.Count));
		int num = 2;
		for (int num2 = 0; num2 < rows.Count; num2++)
		{
			Member member = rows[num2];
			array2[num++] = member.Server;
			BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(num), member.Character);
			num += 4;
			BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(num), checked((uint)array[num2].Length));
			num += 4;
			array[num2].CopyTo(array2, num);
			num += array[num2].Length;
			array2[num++] = (member.FatiguePaid ? ((byte)1) : ((byte)0));
			array2[num++] = member.Rewards;
		}
		return array2;
	}
}

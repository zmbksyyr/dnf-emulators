using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class BakalWorldCn115
{
	public sealed record Monster(int Type, int Location, int State, int Hp, byte Buff = 25, byte Additional = 25, byte Third = 25);

	public sealed record Buff(int Type, int Expires);

	public sealed record Party(int Index, int Location, int RemainingCoins, IReadOnlyList<Buff> Buffs);

	public const ushort Monsters = 2286;

	public const ushort Parties = 2285;

	public static byte[] EncodeMonsters(IReadOnlyList<Monster> rows)
	{
		if (rows.Count > 255 || rows.Any(delegate(Monster r)
		{
			int location = r.Location;
			bool flag = ((location < 1 || location > 54) ? true : false);
			bool flag2 = flag || r.Hp < 0;
			if (!flag2)
			{
				int type = r.Type;
				bool flag3 = ((type < 0 || type > 16) ? true : false);
				flag2 = flag3;
			}
			bool flag4 = flag2;
			if (!flag4)
			{
				int type = r.State;
				bool flag3 = ((type < 0 || type > 3) ? true : false);
				flag4 = flag3;
			}
			return flag4;
		}))
		{
			throw new ArgumentException("Invalid CN Bakal portrait state");
		}
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write((byte)rows.Count);
		foreach (Monster row in rows)
		{
			binaryWriter.Write(row.Type);
			binaryWriter.Write(row.Location);
			binaryWriter.Write(row.State);
			binaryWriter.Write(row.Hp);
			binaryWriter.Write(row.Buff);
			binaryWriter.Write(row.Additional);
			binaryWriter.Write(row.Third);
		}
		return memoryStream.ToArray();
	}

	public static byte[] EncodeParties(IReadOnlyList<Party> rows)
	{
		if (rows.Count > 3 || rows.Select((Party r) => r.Index).Distinct().Count() != rows.Count || rows.Any(delegate(Party r)
		{
			int index = r.Index;
			bool flag = ((index < 1 || index > 3) ? true : false);
			bool flag2 = flag;
			if (!flag2)
			{
				int location = r.Location;
				bool flag3 = ((location < 1 || location > 56) ? true : false);
				flag2 = flag3;
			}
			return flag2 || r.RemainingCoins < 0 || r.Buffs.Count > 20 || r.Buffs.Any(delegate(Buff b)
			{
				int type = b.Type;
				return ((type < 0 || type >= 25) ? true : false) || b.Expires <= 0;
			});
		}))
		{
			throw new ArgumentException("Invalid CN Bakal party state");
		}
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write((byte)rows.Count);
		foreach (Party row in rows)
		{
			binaryWriter.Write(row.Index);
			binaryWriter.Write(row.Location);
			binaryWriter.Write(row.RemainingCoins);
			for (int num = 0; num < 20; num++)
			{
				binaryWriter.Write((num < row.Buffs.Count) ? row.Buffs[num].Type : 25);
				binaryWriter.Write((num < row.Buffs.Count) ? row.Buffs[num].Expires : 0);
			}
		}
		return memoryStream.ToArray();
	}
}

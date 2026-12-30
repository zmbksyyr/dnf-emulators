using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed record PvfBoostUpTrainingEnrollmentCatalog(byte Level, uint FameLimit, DateTimeOffset Begins, DateTimeOffset Ends, (int Job, int Grow)[] Buffers, (int Job, int Grow)[] Duals, ushort[] ClearQuests, byte SlotUnlocks)
{
	public bool AllowsBranch(CharacterRecord character, byte branch)
	{
		if (branch <= 1)
		{
			if (!Duals.Contains((character.Job, character.Growth)))
			{
				return (uint)branch == (Buffers.Contains((character.Job, character.Growth)) ? 1u : 0u);
			}
			return true;
		}
		return false;
	}

	public static PvfBoostUpTrainingEnrollmentCatalog Build(IReadOnlyList<PvfToken> tokens, Func<uint, PvfContentRecord?> item, Func<ushort, int?> slotExpansion)
	{
		PvfToken[] head = tokens.TakeWhile((PvfToken t) => t.Text != "[step info]").ToArray();
		PvfToken[] array = Values("[event period]");
		if (array.Length != 2)
		{
			throw new InvalidDataException("Invalid training period extent");
		}
		PvfToken[] array2 = Values("[capsule usable level]");
		PvfToken[] array3 = Values("[fame value limit]");
		bool flag = array2.Length != 1 || !array2[0].IsInteger;
		if (!flag)
		{
			int bits = array2[0].Bits;
			bool flag2 = ((bits < 1 || bits > 255) ? true : false);
			flag = flag2;
		}
		if (flag || array3.Length != 1 || !array3[0].IsInteger || array3[0].Bits <= 0)
		{
			throw new InvalidDataException("Invalid training enrollment bounds");
		}
		List<ushort> list = new List<ushort>();
		byte b = 0;
		PvfToken[] array4 = Block("quest clear item");
		ushort value2 = default(ushort);
		foreach (PvfToken pvfToken in array4)
		{
			int num;
			if (pvfToken.IsInteger && pvfToken.Bits > 0)
			{
				PvfContentRecord pvfContentRecord = item((uint)pvfToken.Bits);
				if ((object)pvfContentRecord != null && pvfContentRecord.Sections.TryGetProperty("[action type]", out var value) && value.GetArrayLength() == 1 && value[0].GetArrayLength() == 2 && !(value[0][0].GetString() != "[any quest clear]"))
				{
					num = ((!value[0][1].TryGetUInt16(out value2)) ? 1 : 0);
					goto IL_01a8;
				}
			}
			num = 1;
			goto IL_01a8;
			IL_01a8:
			flag = (byte)num != 0;
			if (!flag)
			{
				bool flag2 = ((value2 == 0 || value2 == ushort.MaxValue) ? true : false);
				flag = flag2;
			}
			if (flag)
			{
				throw new InvalidDataException("Unverified capsule quest-clear action");
			}
			int num2 = slotExpansion(value2) ?? throw new InvalidDataException("Capsule quest does not have an authored slot expansion");
			if ((num2 < 0 || num2 > 2) ? true : false)
			{
				throw new InvalidDataException("Invalid capsule slot expansion");
			}
			list.Add(value2);
			b |= EquipmentSlotLocksCn115.Bit(num2);
		}
		if (list.Count == 0 || list.Distinct().Count() != list.Count)
		{
			throw new InvalidDataException("Invalid capsule clear quests");
		}
		return new PvfBoostUpTrainingEnrollmentCatalog((byte)array2[0].Bits, (uint)array3[0].Bits, Date(array[0]), Date(array[1]), Pairs("buffer job and grow"), Pairs("dual job and grow"), list.ToArray(), b);
		PvfToken[] Block(string name)
		{
			int num3 = Array.FindIndex(head, (PvfToken t) => t.Kind == 3 && t.Text == "[" + name + "]");
			int num4 = ((num3 < 0) ? (-1) : Array.FindIndex(head, num3 + 1, (PvfToken t) => t.Kind == 3 && t.Text == "[/" + name + "]"));
			if (num4 <= num3)
			{
				throw new InvalidDataException("Missing training enrollment block " + name);
			}
			return head.Skip(num3 + 1).Take(num4 - num3 - 1).ToArray();
		}
		static DateTimeOffset Date(PvfToken t)
		{
			if (t.Kind != 6 || !DateTime.TryParseExact(t.Text, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var result))
			{
				throw new InvalidDataException("Invalid training period");
			}
			return new DateTimeOffset(result, TimeSpan.FromHours(8));
		}
		(int, int)[] Pairs(string name)
		{
			PvfToken[] array5 = Block(name);
			if (array5.Length % 2 != 0 || array5.Any((PvfToken t) => !t.IsInteger || t.Bits < 0))
			{
				throw new InvalidDataException("Invalid training profession pairs");
			}
			return (from r in array5.Chunk(2)
				select (r[0].Bits, r[1].Bits)).ToArray();
		}
		PvfToken[] Values(string name)
		{
			int num3 = Array.FindIndex(head, (PvfToken t) => t.Kind == 3 && t.Text == name);
			if (num3 < 0)
			{
				throw new InvalidDataException("Missing training enrollment field " + name);
			}
			return head.Skip(num3 + 1).TakeWhile((PvfToken t) => t.Kind != 3).ToArray();
		}
	}
}

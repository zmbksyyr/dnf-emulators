using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace FreshRoot;

public static class Packets
{
	public static readonly (ushort Slot, uint Skill, ushort Level)[] DefaultSkills;

	public static readonly uint[] AvailableQuestIds;

	private static readonly Dictionary<uint, (byte X, byte Y, (ushort Actor, uint Code, byte Level, byte WireType)[] Monsters)> StartMapRooms;

	static Packets()
	{
		DefaultSkills = new (ushort, uint, ushort)[7]
		{
			(0, 5u, 1),
			(1, 46u, 1),
			(2, 169u, 1),
			(6, 190u, 1),
			(102, 174u, 1),
			(103, 179u, 7),
			(104, 511u, 1)
		};
		AvailableQuestIds = new uint[2] { 3145u, 9758u };
		StartMapRooms = new Dictionary<uint, (byte, byte, (ushort, uint, byte, byte)[])>
		{
			[53127u] = (0, 0, new (ushort, uint, byte, byte)[3]
			{
				(402, 62969u, 1, 0),
				(403, 62969u, 1, 0),
				(404, 62969u, 1, 0)
			}),
			[53128u] = (1, 0, new (ushort, uint, byte, byte)[3]
			{
				(405, 62965u, 1, 0),
				(406, 62965u, 1, 0),
				(407, 62970u, 1, 0)
			}),
			[58548u] = (0, 1, new (ushort, uint, byte, byte)[4]
			{
				(402, 1u, 5, 0),
				(403, 1u, 5, 0),
				(404, 1u, 5, 0),
				(405, 1u, 5, 0)
			}),
			[58549u] = (1, 1, new (ushort, uint, byte, byte)[5]
			{
				(406, 1u, 5, 0),
				(407, 2u, 5, 0),
				(408, 1u, 5, 0),
				(409, 4u, 5, 0),
				(410, 3u, 5, 0)
			}),
			[58550u] = (1, 0, new (ushort, uint, byte, byte)[5]
			{
				(411, 4u, 5, 0),
				(412, 3u, 5, 0),
				(413, 10u, 5, 0),
				(414, 4u, 5, 0),
				(415, 3u, 5, 0)
			}),
			[58551u] = (2, 1, new (ushort, uint, byte, byte)[5]
			{
				(416, 2u, 5, 0),
				(417, 1u, 5, 0),
				(418, 11u, 5, 0),
				(419, 11u, 5, 0),
				(420, 1u, 5, 0)
			}),
			[58552u] = (2, 0, new (ushort, uint, byte, byte)[5]
			{
				(421, 11u, 5, 0),
				(422, 1u, 5, 0),
				(423, 5u, 5, 0),
				(424, 11u, 5, 0),
				(425, 1u, 5, 0)
			}),
			[58553u] = (3, 0, new (ushort, uint, byte, byte)[8]
			{
				(426, 1u, 5, 0),
				(427, 3u, 5, 0),
				(428, 5u, 5, 0),
				(429, 4u, 5, 0),
				(430, 12u, 5, 3),
				(431, 11u, 5, 0),
				(432, 11u, 5, 0),
				(433, 2u, 5, 0)
			})
		};
		Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
	}

	private static void PutU8(List<byte> b, byte v)
	{
		b.Add(v);
	}

	private static void PutU64(List<byte> b, ulong v)
	{
		for (int i = 0; i < 8; i++)
		{
			b.Add((byte)(v >> 8 * i));
		}
	}

	private static void PutZ(List<byte> b, int n)
	{
		for (int i = 0; i < n; i++)
		{
			b.Add(0);
		}
	}

	private static void PutStr32Gbk(List<byte> b, string s)
	{
		byte[] bytes = Encoding.GetEncoding(54936).GetBytes(s ?? "");
		Wire.PutU32(b, (uint)bytes.Length);
		b.AddRange(bytes);
	}

	public static byte[] Ack(params byte[] payload)
	{
		List<byte> list = new List<byte>();
		list.Add(1);
		list.AddRange(payload);
		return list.ToArray();
	}

	public static byte[] AckU32(uint v)
	{
		List<byte> list = new List<byte> { 1 };
		Wire.PutU32(list, v);
		return list.ToArray();
	}

	public static byte[] Fail(byte code)
	{
		return new byte[3] { 0, code, 0 };
	}

	public static byte[] LoginBody(int peerId, string ip, int port)
	{
		List<byte> list = new List<byte> { 1, 1, 1, 22, 1 };
		Wire.PutU32(list, (uint)peerId);
		byte[] bytes = Encoding.ASCII.GetBytes(ip);
		Wire.PutU32(list, (uint)bytes.Length);
		list.AddRange(bytes);
		Wire.PutU32(list, (uint)port);
		Wire.PutU32(list, 0u);
		list.Add(0);
		list.Add(0);
		list.Add(1);
		list.Add(1);
		for (int i = 0; i < 20; i++)
		{
			list.Add(0);
		}
		return list.ToArray();
	}

	public static byte[] Roster(IReadOnlyList<CharRow> chars)
	{
		List<byte> list = new List<byte>();
		PutU8(list, 2);
		PutU8(list, (byte)chars.Count);
		PutU8(list, 5);
		Wire.PutU16(list, 32);
		Wire.PutU16(list, 32);
		Wire.PutU16(list, (ushort)chars.Count);
		Wire.PutU32(list, 0u);
		Wire.PutU16(list, (ushort)chars.Count);
		for (int i = 0; i < chars.Count; i++)
		{
			CharRow charRow = chars[i];
			Wire.PutU16(list, (ushort)i);
			PutStr32Gbk(list, charRow.Name);
			PutZ(list, 2);
			PutU8(list, (byte)charRow.Job);
            PutU8(list, CharStore.GetGrowType(charRow));
			PutU8(list, (byte)charRow.Level);
			PutZ(list, 2);
			(byte, uint)[] array = (from e in CharStore.GetEquipment(charRow)
				select ((byte)CharStore.ActorSlotForEquipSlot(e.EquipSlot), ItemId: e.ItemId) into e
				orderby e.Item1
				select e).ToArray();
			PutU8(list, (byte)array.Length);
			(byte, uint)[] array2 = array;
			for (int num = 0; num < array2.Length; num++)
			{
				var (v, v2) = array2[num];
				PutU8(list, v);
				Wire.PutU32(list, v2);
				Wire.PutU32(list, 0u);
				PutU8(list, 0);
				PutZ(list, 2);
				Wire.PutU32(list, 0u);
				Wire.PutU32(list, 0u);
				Wire.PutU32(list, 0u);
				PutU8(list, 0);
			}
			Wire.PutU32(list, 0u);
			PutZ(list, 4);
			PutU64(list, 0uL);
			Wire.PutU32(list, 0u);
			Wire.PutU32(list, 0u);
			PutU8(list, 0);
			Wire.PutU32(list, 0u);
			Wire.PutU32(list, 0u);
			PutU8(list, 0);
			PutU8(list, 0);
			PutU8(list, 0);
			PutU8(list, 4);
			PutZ(list, 17);
			PutU8(list, 0);
			PutZ(list, 4);
			Wire.PutU32(list, 0u);
			Wire.PutU16(list, 1);
			PutU8(list, 0);
			PutZ(list, 2);
		}
		PutU8(list, 1);
		PutU8(list, 0);
		Wire.PutU32(list, 0u);
		Wire.PutU32(list, 0u);
		return list.ToArray();
	}

	private static void PutVarint(List<byte> b, uint v)
	{
		do
		{
			byte b2 = (byte)(v & 0x7F);
			v >>= 7;
			if (v != 0)
			{
				b2 |= 0x80;
			}
			b.Add(b2);
		}
		while (v != 0);
	}

	public static byte[] SkillInfo(int sp, IReadOnlyList<(int Slot, int Skill, int Level)> skills)
	{
		return BuildSkillInfo(sp, skills);
	}

	public static byte[] SkillInfoTown(int sp, IReadOnlyList<(int Slot, int Skill, int Level)> skills)
	{
		return BuildSkillInfo(sp, skills);
	}

	private static byte[] BuildSkillInfo(int sp, IReadOnlyList<(int Slot, int Skill, int Level)> skills)
	{
		List<byte> list = new List<byte>();
		list.Add(8);
		PutVarint(list, (uint)Math.Max(0, sp));
		list.Add(16);
		PutVarint(list, 0u);
		foreach (var skill in skills)
		{
			int item = skill.Slot;
			int item2 = skill.Skill;
			int item3 = skill.Level;
			List<byte> list2 = new List<byte>();
			list2.Add(8);
			PutVarint(list2, (uint)item);
			list2.Add(16);
			PutVarint(list2, (uint)item2);
			list2.Add(24);
			PutVarint(list2, (uint)item3);
			list.Add(26);
			PutVarint(list, (uint)list2.Count);
			list.AddRange(list2);
		}
		List<byte> list3 = new List<byte>();
		list3.Add(8);
		PutVarint(list3, 19u);
		list3.Add(18);
		PutVarint(list3, (uint)list.Count);
		list3.AddRange(list);
		List<byte> list4 = new List<byte>();
		Wire.PutU32(list4, (uint)list3.Count);
		list4.AddRange(list3);
		return list4.ToArray();
	}

	public static byte[] BuySkillAck(int tree, int sp, int tp, IReadOnlyList<(int Slot, int Skill, int Level)> changed, int mode)
	{
		List<byte> list = new List<byte>();
		list.Add(1);
		list.Add((byte)tree);
		Wire.PutU16(list, (ushort)Math.Max(0, sp));
		Wire.PutU16(list, (ushort)Math.Max(0, tp));
		list.Add((byte)changed.Count);
		foreach (var (num, num2, num3) in changed)
		{
			list.Add((byte)num);
			Wire.PutU16(list, (ushort)num2);
			list.Add((byte)num3);
			list.Add(0);
		}
		list.Add((byte)mode);
		return list.ToArray();
	}

	public static byte[] BuySkillFail(ushort code)
	{
		List<byte> list = new List<byte> { 0 };
		Wire.PutU16(list, code);
		return list.ToArray();
	}

	public static byte[] ExpBody(byte level, ulong totalExp, ushort sp)
	{
		List<byte> list = new List<byte>();
		PutU8(list, level);
		PutU64(list, totalExp);
		Wire.PutU32(list, 0u);
		Wire.PutU16(list, sp);
		Wire.PutU16(list, sp);
		Wire.PutU16(list, 0);
		Wire.PutU16(list, 0);
		PutZ(list, 13);
		Wire.PutU32(list, 0u);
		PutZ(list, 21);
		Wire.PutU32(list, 0u);
		PutU64(list, 0uL);
		PutZ(list, 20);
		return list.ToArray();
	}

	public static byte[] AcceptQuestAck(uint questId)
	{
		List<byte> list = new List<byte> { 1 };
		Wire.PutU16(list, (ushort)questId);
		list.Add(1);
		PutZ(list, 4);
		return list.ToArray();
	}

	public static byte[] GiveupQuestAck(uint questId)
	{
		List<byte> list = new List<byte> { 1 };
		Wire.PutU16(list, (ushort)questId);
		return list.ToArray();
	}

	public static byte[] ActiveQuestList(IReadOnlyList<uint> questIds)
	{
		uint[] array = questIds.OrderBy((uint q) => q).ToArray();
		List<byte> list = new List<byte>();
		Wire.PutU32(list, (uint)array.Length);
		uint[] array2 = array;
		foreach (uint num2 in array2)
		{
			Wire.PutU16(list, (ushort)num2);
			Wire.PutU32(list, 1u);
		}
		return list.ToArray();
	}

	public static byte[] WorldTreeState()
	{
		return new byte[238];
	}

	public static byte[] QuestList(int level, IReadOnlyList<uint> questIds)
	{
		List<byte> list = new List<byte>();
		list.Add(8);
		PutVarint(list, 21u);
		list.Add(16);
		PutVarint(list, (uint)level);
		// Do not synthesize optional quest field3 from character level.
		foreach (uint questId in questIds)
		{
			list.Add(32);
			PutVarint(list, questId);
		}
		List<byte> list2 = new List<byte>();
		Wire.PutU32(list2, (uint)list.Count);
		list2.AddRange(list);
		return list2.ToArray();
	}

	public static byte[] ItemHead13()
	{
		return S100LogBytes.ItemHead13.ToArray();
	}

	public static byte[] ItemContainer13(uint containerId)
	{
		return new byte[3]
		{
			(byte)containerId,
			0,
			0
		};
	}

	public static byte[] ItemMain13(uint gold, List<(int Slot, long ItemId, long Count)> inventory, ushort extraSlots = 0)
	{
		List<(int, long, long)> list = new List<(int, long, long)>
		{
			(0, 0L, gold),
			(1, 1L, 0L)
		};
		list.AddRange(inventory.OrderBy(((int Slot, long ItemId, long Count) i) => i.Slot));
		List<byte> list2 = new List<byte> { 0 };
		Wire.PutU16(list2, extraSlots);
		Wire.PutU16(list2, (ushort)list.Count);
		foreach (var item4 in list)
		{
			int item = item4.Item1;
			long item2 = item4.Item2;
			long item3 = item4.Item3;
			byte[] array = new byte[153];
			BitConverter.GetBytes((ushort)Math.Clamp(item, 0, 65535)).CopyTo(array, 0);
			BitConverter.GetBytes((uint)Math.Clamp(item2, 0L, 4294967295L)).CopyTo(array, 2);
			BitConverter.GetBytes((uint)Math.Clamp(item3, 0L, 4294967295L)).CopyTo(array, 6);
			list2.AddRange(array);
		}
		return list2.ToArray();
	}

	public static byte[] ItemMain13Town(uint gold, List<(int Slot, long ItemId, long Count)> inventory, ushort extraSlots = 0)
	{
		if (inventory.Any(((int Slot, long ItemId, long Count) i) => i.ItemId == 8474))
		{
			return ItemMain13(gold, inventory, extraSlots);
		}
		List<(int, long, long)> list = inventory.ToList();
		HashSet<int> hashSet = new HashSet<int>(inventory.Select(((int Slot, long ItemId, long Count) i) => i.Slot));
		int num = -1;
		if (!hashSet.Contains(3))
		{
			num = 3;
		}
		else if ((num = CharStore.FirstFreeSlot(hashSet, 4, 8)) < 0)
		{
			num = CharStore.FirstFreeSlot(hashSet, 9, 33 + extraSlots);
		}
		if (num >= 0)
		{
			list.Add((num, 8474L, 1L));
		}
		return ItemMain13(gold, list, extraSlots);
	}

	public static byte[] InventoryExpanded66(ushort extraSlots)
	{
		List<byte> list = new List<byte>();
		Wire.PutU16(list, 11);
		Wire.PutU16(list, extraSlots);
		return list.ToArray();
	}

	public static byte[] CargoExpanded66(ushort capacity)
	{
		List<byte> list = new List<byte>();
		Wire.PutU16(list, 1);
		Wire.PutU16(list, capacity);
		return list.ToArray();
	}

	public static byte[] Mode1WithEquipment(IReadOnlyList<(int EquipSlot, uint ItemId)> equipment, byte[] template, IReadOnlyList<(int Slot, long ItemId, int Period, long PurchasedAt, int Ability)>? wornAvatars)
	{
		byte[] array = template.AsSpan(134, 115).ToArray();
		byte[] array2 = template.AsSpan(249, 115).ToArray();
		byte[] array3 = template.AsSpan(364, 115).ToArray();
		byte[] collection = template.AsSpan(479).ToArray();
		List<byte> list = new List<byte>();
		list.AddRange(template.AsSpan(0, 133).ToArray());
		list.Add((byte)equipment.Count);
		long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
		foreach (var item3 in equipment.OrderBy(((int EquipSlot, uint ItemId) e) => e.EquipSlot))
		{
			int item = item3.EquipSlot;
			uint item2 = item3.ItemId;
			int num = CharStore.ActorSlotForEquipSlot(item);
			bool flag;
			switch (item)
			{
			case 0:
			case 1:
			case 2:
			case 3:
			case 4:
			case 5:
			case 6:
			case 7:
			case 8:
			case 9:
			case 10:
			case 24:
				flag = true;
				break;
			default:
				flag = false;
				break;
			}
			if (flag)
			{
				(int, long, int)? tuple = null;
				if (wornAvatars != null)
				{
					foreach (var wornAvatar in wornAvatars)
					{
						if (wornAvatar.Slot == item)
						{
							tuple = (wornAvatar.Period, wornAvatar.PurchasedAt, wornAvatar.Ability);
							break;
						}
					}
				}
				int period = tuple?.Item1 ?? 3;
				long purchasedAt = tuple?.Item2 ?? 0;
				int ability = tuple?.Item3 ?? 0;
				var (avatarValue, expiresAt) = AvatarExpiry(period, purchasedAt, nowUnix);
				list.AddRange(AvatarRow123(num, item2, avatarValue, ability, expiresAt));
			}
			else
			{
				byte[] array4 = (item switch
				{
					15 => (IEnumerable<byte>)array3, 
					11 => array, 
					_ => array2, 
				}).ToArray();
				array4[0] = (byte)num;
				Array.Copy(BitConverter.GetBytes(item2), 0, array4, 1, 4);
				list.AddRange(array4);
			}
		}
		list.AddRange(collection);
		return list.ToArray();
	}

	public static int Mode1RowLength(int equipSlot)
	{
		bool flag;
		switch (equipSlot)
		{
		case 0:
		case 1:
		case 2:
		case 3:
		case 4:
		case 5:
		case 6:
		case 7:
		case 8:
		case 9:
		case 10:
		case 24:
			flag = true;
			break;
		default:
			flag = false;
			break;
		}
		if (!flag)
		{
			return 115;
		}
		return 123;
	}

	public static byte[] AvatarRow123(int actorSlot, uint itemId, uint avatarValue, int ability, uint expiresAt)
	{
		byte[] array = new byte[123];
		array[0] = (byte)actorSlot;
		BitConverter.GetBytes(itemId).CopyTo(array, 1);
		BitConverter.GetBytes(avatarValue).CopyTo(array, 5);
		BitConverter.GetBytes((ushort)Math.Clamp(ability, 0, 65535)).CopyTo(array, 10);
		BitConverter.GetBytes(expiresAt).CopyTo(array, 39);
		BitConverter.GetBytes(4u).CopyTo(array, 57);
		BitConverter.GetBytes(8u).CopyTo(array, 65);
		BitConverter.GetBytes(5u).CopyTo(array, 78);
		BitConverter.GetBytes(1u).CopyTo(array, 87);
		BitConverter.GetBytes(1u).CopyTo(array, 92);
		BitConverter.GetBytes(1u).CopyTo(array, 97);
		BitConverter.GetBytes(4u).CopyTo(array, 106);
		BitConverter.GetBytes(5u).CopyTo(array, 114);
		return array;
	}

	public static byte[] Mode1Dynamic(IReadOnlyList<(int EquipSlot, uint ItemId)> equipment, IReadOnlyList<(int Skill, int Level)> skills, ulong totalExp, byte[] template, IReadOnlyList<(int Slot, long ItemId, int Period, long PurchasedAt, int Ability)>? wornAvatars)
	{
		byte[] array = Mode1WithEquipment(equipment, template, wornAvatars);
		int num = equipment.Sum(((int EquipSlot, uint ItemId) e) => Mode1RowLength(e.EquipSlot));
		int length = 134 + num + 26;
		List<byte> list = new List<byte>();
		list.AddRange(array.AsSpan(0, length).ToArray());
		list.Add((byte)skills.Count);
		foreach (var (num2, value) in skills.OrderBy(((int Skill, int Level) s) => s.Skill))
		{
			Wire.PutU16(list, (ushort)num2);
			list.Add((byte)Math.Clamp(value, 0, 255));
		}
		list.Add(0);
		list.AddRange(new byte[21]);
		byte[] array2 = list.ToArray();
		BitConverter.GetBytes(totalExp).CopyTo(array2, 28);
		return array2;
	}

	public static byte[] ItemUpdate14A()
	{
		return S100LogBytes.ItemUpdate14A.ToArray();
	}

	public static byte[] ItemUpdate14B()
	{
		return S100LogBytes.ItemUpdate14B.ToArray();
	}

	public static byte[] PickupGoldResult39(uint objectKey, ushort picker, uint amount)
	{
		List<byte> list = new List<byte>();
		Wire.PutU32(list, objectKey);
		Wire.PutU16(list, picker);
		for (int i = 0; i < 8; i++)
		{
			if (i == 0)
			{
				list.Add(1);
				Wire.PutU32(list, amount);
				list.Add(1);
				Wire.PutU32(list, 0u);
				Wire.PutU32(list, 0u);
			}
			else
			{
				list.Add(0);
				Wire.PutU32(list, 0u);
			}
		}
		return list.ToArray();
	}

	public static byte[] GoldWallet14(uint totalGold)
	{
		byte[] array = new byte[156];
		array[1] = 1;
		BitConverter.GetBytes(totalGold).CopyTo(array, 9);
		return array;
	}

	public static byte[] CeraWallet53(long cera)
	{
		List<byte> list = new List<byte> { 1 };
		Wire.PutU32(list, (uint)Math.Clamp(cera, 0L, 2147483647L));
		Wire.PutU32(list, 0u);
		Wire.PutU32(list, 0u);
		return list.ToArray();
	}

	public static byte[] CashShopPurchased(uint commodity, int total, int completed)
	{
		List<byte> list = new List<byte> { 1, 0 };
		Wire.PutU32(list, uint.MaxValue);
		Wire.PutU32(list, commodity);
		Wire.PutU32(list, (uint)total);
		Wire.PutU32(list, (uint)completed);
		Wire.PutU32(list, 0u);
		Wire.PutU16(list, 0);
		return list.ToArray();
	}

	public static byte[] CashShopRejected(ushort error, uint commodity, int total = 0, int completed = 0)
	{
		List<byte> list = new List<byte> { 0 };
		Wire.PutU16(list, error);
		list.Add(0);
		Wire.PutU32(list, uint.MaxValue);
		Wire.PutU32(list, commodity);
		Wire.PutU32(list, (uint)total);
		Wire.PutU32(list, (uint)completed);
		Wire.PutU32(list, 0u);
		return list.ToArray();
	}

	private static byte[] InventoryRow156(int slot, long itemId, long count)
	{
		byte[] array = new byte[156];
		array[0] = 0;
		array[1] = 1;
		BitConverter.GetBytes((ushort)Math.Clamp(slot, 0, 65535)).CopyTo(array, 3);
		BitConverter.GetBytes((uint)Math.Clamp(itemId, 0L, 4294967295L)).CopyTo(array, 5);
		BitConverter.GetBytes((uint)Math.Clamp(count, 0L, 4294967295L)).CopyTo(array, 9);
		return array;
	}

	public static byte[] NewItem916(int slot, long itemId, long count)
	{
		return InventoryRow156(slot, itemId, count);
	}

	public static byte[] UpdateItem14(int slot, long itemId, long count)
	{
		return InventoryRow156(slot, itemId, count);
	}

	public static byte[] MoveItemspaceAck(byte srcList, ushort srcSlot, uint moveValue, byte dstList, ushort dstSlot)
	{
		List<byte> list = new List<byte> { 1, srcList };
		Wire.PutU16(list, srcSlot);
		Wire.PutU32(list, moveValue);
		list.Add(dstList);
		Wire.PutU16(list, dstSlot);
		return list.ToArray();
	}

	public static byte[] MoveItemspaceFail(ushort error, byte srcList, byte dstList, uint srcInstance)
	{
		List<byte> list = new List<byte> { 0 };
		Wire.PutU16(list, error);
		list.Add(srcList);
		list.Add(dstList);
		Wire.PutU32(list, srcInstance);
		return list.ToArray();
	}

	public static (uint AvatarValue, uint ExpiresAt) AvatarExpiry(int period, long purchasedAt, long nowUnix)
	{
		int num;
		switch (period)
		{
		case 3:
			return (AvatarValue: 0u, ExpiresAt: 0u);
		default:
			num = 30;
			break;
		case 1:
			num = 7;
			break;
		}
		long num2 = num;
		long num3 = purchasedAt + num2 * 86400;
		return (AvatarValue: (uint)((num3 <= nowUnix) ? uint.MaxValue : Math.Min(num3 - nowUnix, 2147483647L)), ExpiresAt: (uint)num3);
	}

	public static byte[] AvatarRow168(int slot, long itemId, int period, long purchasedAt, int ability, long nowUnix)
	{
		(uint AvatarValue, uint ExpiresAt) tuple = AvatarExpiry(period, purchasedAt, nowUnix);
		uint item = tuple.AvatarValue;
		uint item2 = tuple.ExpiresAt;
		byte[] array = new byte[168];
		array[0] = 1;
		array[1] = 1;
		BitConverter.GetBytes((ushort)Math.Clamp(slot, 0, 65535)).CopyTo(array, 3);
		BitConverter.GetBytes((uint)Math.Clamp(itemId, 0L, 4294967295L)).CopyTo(array, 5);
		BitConverter.GetBytes(item).CopyTo(array, 9);
		BitConverter.GetBytes((ushort)Math.Clamp(ability, 0, 65535)).CopyTo(array, 14);
		BitConverter.GetBytes(item2).CopyTo(array, 59);
		return array;
	}

	public static byte[] NewAvatar916(int slot, long itemId, int period, long purchasedAt, int ability, long nowUnix)
	{
		return AvatarRow168(slot, itemId, period, purchasedAt, ability, nowUnix);
	}

	public static byte[] UpdateAvatar14(int slot, long itemId, int period, long purchasedAt, int ability, long nowUnix)
	{
		return AvatarRow168(slot, itemId, period, purchasedAt, ability, nowUnix);
	}

	public static byte[] CeraPackageOpened510(ushort slot)
	{
		byte[] array = new byte[3] { 1, 0, 0 };
		BitConverter.GetBytes(slot).CopyTo(array, 1);
		return array;
	}

	public static byte[] CeraPackageFailed510(ushort error)
	{
		byte[] array = new byte[3] { 0, 0, 0 };
		BitConverter.GetBytes(error).CopyTo(array, 1);
		return array;
	}

	public static byte[] UserArea(uint charId, uint town, uint area, int x, int y, byte dir = 5)
	{
		List<byte> list = new List<byte>();
		Wire.PutU16(list, (ushort)charId);
		Wire.PutU32(list, town);
		PutU8(list, (byte)area);
		Wire.PutU16(list, (ushort)x);
		Wire.PutU16(list, (ushort)y);
		PutU8(list, dir);
		PutU8(list, 0);
		return list.ToArray();
	}

	public static byte[] AreaUsersSelf(uint town, uint area, uint charId, int x, int y, byte dir = 5)
	{
		List<byte> list = new List<byte>();
		Wire.PutU32(list, town);
		PutU8(list, (byte)area);
		Wire.PutU16(list, 1);
		Wire.PutU16(list, (ushort)charId);
		Wire.PutU16(list, (ushort)x);
		Wire.PutU16(list, (ushort)y);
		PutU8(list, dir);
		PutU8(list, 0);
		PutU8(list, 1);
		return list.ToArray();
	}

	public static byte[] AreaUsers(IReadOnlyList<(string Account, uint CharId)> users)
	{
		List<byte> list = new List<byte>();
		Wire.PutU32(list, (uint)users.Count);
		foreach (var (s, v) in users)
		{
			Wire.PutStr(list, s);
			Wire.PutU32(list, v);
		}
		return list.ToArray();
	}

	public static byte[] DungeonList()
	{
		List<byte> list = new List<byte>();
		Wire.PutU32(list, 2u);
		Wire.PutU32(list, 53127u);
		Wire.PutStr(list, "Tutorial");
		Wire.PutU32(list, 53128u);
		Wire.PutStr(list, "Elvenguard");
		return list.ToArray();
	}

	public static byte[] Fatigue(int used, int limit)
	{
		List<byte> list = new List<byte>();
		Wire.PutU16(list, (ushort)used);
		Wire.PutU16(list, (ushort)limit);
		Wire.PutU16(list, 0);
		Wire.PutU16(list, 0);
		Wire.PutU16(list, 0);
		return list.ToArray();
	}

	public static byte[] DungeonInfo(uint dungeonId)
	{
		List<byte> list = new List<byte>();
		Wire.PutU32(list, dungeonId);
		PutU8(list, 0);
		Wire.PutU16(list, 0);
		PutU8(list, 0);
		PutU8(list, (byte)((dungeonId == 7115 || dungeonId == 3) ? 3 : 0));
		PutU8(list, 0);
		PutU8(list, byte.MaxValue);
		PutU8(list, byte.MaxValue);
		PutU8(list, 0);
		PutU8(list, 0);
		Wire.PutU16(list, 0);
		Wire.PutU16(list, 12);
		PutZ(list, 2);
		Wire.PutU32(list, uint.MaxValue);
		PutZ(list, 6);
		PutU8(list, 0);
		PutU8(list, 0);
		PutZ(list, 6);
		return list.ToArray();
	}

	public static byte[] StartMap(uint mapId, uint seed)
	{
		List<byte> list = new List<byte>();
		(byte, byte, (ushort, uint, byte, byte)[]) tuple = ((byte, byte, (ushort, uint, byte, byte)[]))(StartMapRooms.TryGetValue(mapId, out (byte, byte, (ushort, uint, byte, byte)[]) value) ? (((int, int, (ushort, uint, byte, byte)[]))value) : (0, 0, Array.Empty<(ushort, uint, byte, byte)>()));
		PutU8(list, tuple.Item1);
		PutU8(list, tuple.Item2);
		PutU8(list, 0);
		Wire.PutU32(list, seed);
		PutU8(list, 2);
		PutU8(list, 0);
		Wire.PutU32(list, 1u);
		PutU8(list, 1);
		Wire.PutU32(list, mapId);
		PutU8(list, (byte)tuple.Item3.Length);
		for (int i = 0; i < tuple.Item3.Length; i++)
		{
			Wire.PutU16(list, 0);
			Wire.PutU32(list, (uint)i);
			Wire.PutU16(list, tuple.Item3[i].Item1);
			Wire.PutU32(list, tuple.Item3[i].Item2);
			PutU8(list, tuple.Item3[i].Item3);
			PutU8(list, tuple.Item3[i].Item4);
			PutU8(list, 0);
			PutU8(list, 0);
			PutU8(list, byte.MaxValue);
			Wire.PutU32(list, 0u);
			PutU8(list, 0);
		}
		PutZ(list, 3);
		PutU8(list, byte.MaxValue);
		return list.ToArray();
	}

	public static uint[] DungeonRooms(uint dungeonId)
	{
		return dungeonId switch
		{
			7115u => new uint[4] { 53127u, 53128u, 53129u, 53130u }, 
			3u => new uint[6] { 58548u, 58549u, 58550u, 58551u, 58552u, 58553u }, 
			_ => Array.Empty<uint>(), 
		};
	}

	public static uint DungeonFirstRoom(uint dungeonId)
	{
		uint[] array = DungeonRooms(dungeonId);
		if (array.Length == 0)
		{
			return dungeonId;
		}
		return array[0];
	}

	public static (uint MapId, int Index) RoomAt(uint dungeonId, byte x, byte y)
	{
		uint[] array = DungeonRooms(dungeonId);
		for (int i = 0; i < array.Length; i++)
		{
			if (StartMapRooms.TryGetValue(array[i], out (byte, byte, (ushort, uint, byte, byte)[]) value) && value.Item1 == x && value.Item2 == y)
			{
				return (MapId: array[i], Index: i);
			}
		}
		return (MapId: 0u, Index: -1);
	}

	public static byte[] PartyInfo(uint partyId, IReadOnlyList<(string Account, uint CharId)> members)
	{
		List<byte> list = new List<byte>();
		Wire.PutU32(list, partyId);
		Wire.PutU32(list, (uint)members.Count);
		foreach (var (s, v) in members)
		{
			Wire.PutStr(list, s);
			Wire.PutU32(list, v);
		}
		return list.ToArray();
	}

	public static byte[] PartyRealtime(uint partyId, IReadOnlyList<(uint CharId, int X, int Y)> members)
	{
		List<byte> list = new List<byte>();
		Wire.PutU32(list, partyId);
		Wire.PutU32(list, (uint)members.Count);
		foreach (var (v, v2, v3) in members)
		{
			Wire.PutU32(list, v);
			Wire.PutI32(list, v2);
			Wire.PutI32(list, v3);
		}
		return list.ToArray();
	}
}




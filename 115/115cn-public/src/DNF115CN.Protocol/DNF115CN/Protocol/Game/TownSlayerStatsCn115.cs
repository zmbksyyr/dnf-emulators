using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class TownSlayerStatsCn115
{
	public const int StateLength = 252;

	public const int OathStateOffset = 237;

	public const int OathStateLength = 15;

	public const int Mode3OathStateOffset = 243;

	public static void WriteOathState(Span<byte> state, uint choice, ReadOnlySpan<byte> reinforce)
	{
		if (state.Length != StateLength)
		{
			throw new ArgumentException("Invalid CN115 state size", nameof(state));
		}
		if (reinforce.Length != OathSelectionCn115.ReinforceStateLength)
		{
			throw new ArgumentException("CN oath reinforcement state must contain eleven bytes", nameof(reinforce));
		}
		BinaryPrimitives.WriteUInt32LittleEndian(state.Slice(OathStateOffset, 4), choice);
		reinforce.CopyTo(state.Slice(OathStateOffset + 4, OathSelectionCn115.ReinforceStateLength));
	}

	public static (uint Choice, byte[] Reinforce) ReadOathState(ReadOnlySpan<byte> state)
	{
		if (state.Length != StateLength)
		{
			throw new ArgumentException("Invalid CN115 state size", nameof(state));
		}
		uint choice = BinaryPrimitives.ReadUInt32LittleEndian(state.Slice(OathStateOffset, 4));
		byte[] reinforce = state.Slice(OathStateOffset + 4, OathSelectionCn115.ReinforceStateLength).ToArray();
		return (choice, reinforce);
	}
	public sealed record SkillPage(byte[][] Skills, byte[] Extra);

	public sealed record OddItem(byte Slot, uint ItemId, byte[] Data);

	public sealed record Body(byte Server, byte Channel, byte[] State, ushort Key, ulong Experience, byte[] Combat, byte ExtraEquipment, byte[][] Equipment, byte[] Middle, byte[] Values, byte SkillPageIndex, SkillPage[] Pages, byte Creature, byte[][] Modifiers, byte[] Footer, OddItem[]? Odds = null);

	public static Body Parse(byte[] plain, Func<uint, TownEquipmentCn115.Shape>? classify = null)
	{
		int cursor = 0;
		byte[] array = Take(5);
		if (array[0] != 1 || BinaryPrimitives.ReadUInt16LittleEndian(array.AsSpan(1)) != 1)
		{
			throw new InvalidDataException("Expected single mode1 entity");
		}
		byte[] state = Take(252);
		ushort key = BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
		ulong experience = BinaryPrimitives.ReadUInt64LittleEndian(Take(8));
		if (BinaryPrimitives.ReadUInt32LittleEndian(Take(4)) != 87)
		{
			throw new InvalidDataException("Unsupported combat block");
		}
		byte[] combat = Take(87);
		byte extraEquipment = Take(1)[0];
		byte count = Take(1)[0];
		TownEquipmentCn115.Collection collection = TownEquipmentCn115.Parse(plain.AsSpan(cursor).ToArray(), count, classify ?? ((Func<uint, TownEquipmentCn115.Shape>)((uint _) => TownEquipmentCn115.Shape.Ordinary)));
		Take(collection.Consumed);
		byte[][] equipment = collection.Items.Select((TownEquipmentCn115.Item item) => TownEquipmentCn115.Build(new TownEquipmentCn115.Item[1] { item })).ToArray();
		byte[] middlePrefix = Take(13);
		byte oddCount = Take(1)[0];
		if (oddCount > 9)
		{
			throw new InvalidDataException("Excessive mode1 odd equipment");
		}
		OddItem[] odds = new OddItem[oddCount];
		HashSet<byte> seenOddSlots = new HashSet<byte>();
		for (int oddIndex = 0; oddIndex < oddCount; oddIndex++)
		{
			byte oddSlot = Take(1)[0];
			uint oddItemId = BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
			byte[] oddData = Take(16);
			if (oddSlot < 200 || oddSlot > 208 || oddItemId == 0 || oddItemId == uint.MaxValue || !seenOddSlots.Add(oddSlot))
			{
				throw new InvalidDataException("Invalid mode1 odd equipment");
			}
			odds[oddIndex] = new OddItem(oddSlot, oddItemId, oddData);
		}
		byte[] middleSuffix = Take(11);
		byte[] array2 = new byte[25];
		middlePrefix.CopyTo(array2, 0);
		middleSuffix.CopyTo(array2, 14);
		if (((ReadOnlySpan<byte>)array2.AsSpan(8)).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Unsupported auxiliary equipment");
		}
		byte[] values = Take(8);
		byte skillPageIndex = Take(1)[0];
		SkillPage[] array3 = new SkillPage[2];
		for (int num = 0; num < array3.Length; num++)
		{
			array3[num] = new SkillPage(Rows(3), Take(53));
		}
		byte creature = Take(1)[0];
		byte[][] modifiers = Rows(8);
		byte[] footer = Take(19);
		if (cursor != plain.Length)
		{
			throw new InvalidDataException("Unsupported variable stats footer");
		}
		return new Body(array[3], array[4], state, key, experience, combat, extraEquipment, equipment, array2, values, skillPageIndex, array3, creature, modifiers, footer, odds);
		byte[][] Rows(int width)
		{
			byte b = Take(1)[0];
			byte[][] array4 = new byte[b][];
			for (int i = 0; i < b; i++)
			{
				array4[i] = Take(width);
			}
			return array4;
		}
		byte[] Take(int size)
		{
			if (size < 0 || size > plain.Length - cursor)
			{
				throw new InvalidDataException("Truncated Slayer stats");
			}
			byte[] result = plain.AsSpan(cursor, size).ToArray();
			cursor += size;
			return result;
		}
	}

	public static byte[] Build(Body body, Func<uint, TownEquipmentCn115.Shape>? classify = null)
	{
		if (body.State.Length != 252 || body.Combat.Length != 87 || body.Middle.Length != 25 || ((ReadOnlySpan<byte>)body.Middle.AsSpan(8)).IndexOfAnyExcept((byte)0) >= 0 || body.Values.Length != 8 || body.Pages.Length != 2 || body.Footer.Length != 19)
		{
			throw new ArgumentException("Invalid restricted Slayer stats fields");
		}
		using MemoryStream memoryStream = new MemoryStream();
		BinaryWriter writer = new BinaryWriter(memoryStream);
		try
		{
			writer.Write((byte)1);
			writer.Write((ushort)1);
			writer.Write(body.Server);
			writer.Write(body.Channel);
			writer.Write(body.State);
			writer.Write(body.Key);
			writer.Write(body.Experience);
			writer.Write((uint)body.Combat.Length);
			writer.Write(body.Combat);
			writer.Write(body.ExtraEquipment);
			if (body.Equipment.Length > 255)
			{
				throw new ArgumentException("Excessive equipment rows");
			}
			writer.Write((byte)body.Equipment.Length);
			HashSet<byte> hashSet = new HashSet<byte>();
			byte[][] equipment = body.Equipment;
			foreach (byte[] array in equipment)
			{
				TownEquipmentCn115.Collection collection = TownEquipmentCn115.Parse(array, 1, classify ?? ((Func<uint, TownEquipmentCn115.Shape>)((uint _) => TownEquipmentCn115.Shape.Ordinary)));
				if (collection.Consumed != array.Length || !hashSet.Add(collection.Items[0].Slot))
				{
					throw new ArgumentException("Invalid equipment boundaries or repeated slot");
				}
				writer.Write(array);
			}
			OddItem[] odds = body.Odds ?? Array.Empty<OddItem>();
			ValidateOdds(odds);
			writer.Write(body.Middle.AsSpan(0, 13));
			writer.Write((byte)odds.Length);
			foreach (OddItem odd in odds)
			{
				writer.Write(odd.Slot);
				writer.Write(odd.ItemId);
				writer.Write(odd.Data);
			}
			writer.Write(body.Middle.AsSpan(14, 11));
			writer.Write(body.Values);
			writer.Write(body.SkillPageIndex);
			SkillPage[] pages = body.Pages;
			foreach (SkillPage skillPage in pages)
			{
				if (skillPage.Extra.Length != 53)
				{
					throw new ArgumentException("Invalid skill page extension");
				}
				Rows(skillPage.Skills, 3);
				writer.Write(skillPage.Extra);
			}
			writer.Write(body.Creature);
			Rows(body.Modifiers, 8);
			writer.Write(body.Footer);
			return memoryStream.ToArray();
		}
		finally
		{
			if (writer != null)
			{
				((IDisposable)writer).Dispose();
			}
		}
		void Rows(byte[][] rows, int width)
		{
			if (rows.Length > 255)
			{
				throw new ArgumentException("Excessive stats rows");
			}
			writer.Write((byte)rows.Length);
			foreach (byte[] array2 in rows)
			{
				if (array2.Length != width)
				{
					throw new ArgumentException("Invalid stats row width");
				}
				writer.Write(array2);
			}
		}
	}

	/// <summary>
	/// Builds N2(mode=3) (verified against DNF(1).exe sub_1438e8d70 L539-549 &amp; sub_1438f2670).
	/// Unlike N2(mode=7), which leaves InspectWindowParam+0x31 uninitialized on the stack and crashes
	/// CUserInfoWindow(0x1f5) at sub_146250620, mode=3 populates both server (+0x31) and channel (+0x30)
	/// via sub_1438ea800 and opens 0x1f5 + 0x21b cleanly via sub_1438ea9e0.
	/// </summary>
	public static byte[] BuildInspectMode3(Body body, Func<uint, TownEquipmentCn115.Shape>? classify = null)
	{
		if (body.State.Length != 252 || body.Combat.Length != 87 || body.Middle.Length != 25 || ((ReadOnlySpan<byte>)body.Middle.AsSpan(8)).IndexOfAnyExcept((byte)0) >= 0 || body.Values.Length != 8 || body.Pages.Length != 2 || body.Footer.Length != 19)
		{
			throw new ArgumentException("Invalid restricted Slayer stats fields");
		}
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter writer = new BinaryWriter(memoryStream);
		writer.Write((byte)3);
		writer.Write((ushort)1);
		writer.Write(body.Server);
		writer.Write(body.Channel);

		// 258-byte (0x102) mode=3 state header (0x150411ef0..0x150411ff1) mapped from mode=1 252-byte state + footer:
		byte[] state3 = new byte[258];
		body.Footer.AsSpan(8, 4).CopyTo(state3.AsSpan(0, 4));     // +0x00: Explorer level (sub_145598900)
		body.State.AsSpan(0, 2).CopyTo(state3.AsSpan(4, 2));      // +0x04: sub_1440a1250
		body.State.AsSpan(14, 7).CopyTo(state3.AsSpan(6, 7));     // +0x06..0x0c: Aura/Earring/Creature locks + flags
		body.State.AsSpan(21, 4).CopyTo(state3.AsSpan(27, 4));    // +0x1b: Fame (sub_1440a1490 @ 0x150411f0b)
		body.State.AsSpan(OathStateOffset, OathStateLength).CopyTo(state3.AsSpan(Mode3OathStateOffset, OathStateLength)); // +0xf3: sub_147e3e490 @ 0x150411fe3
		writer.Write(state3);

		writer.Write(body.Key);
		writer.Write(body.Experience);
		writer.Write((uint)body.Combat.Length);
		writer.Write(body.Combat);
		writer.Write(body.ExtraEquipment);

		if (body.Equipment.Length > 255)
		{
			throw new ArgumentException("Excessive equipment rows");
		}
		writer.Write((byte)body.Equipment.Length);
		HashSet<byte> seenSlots = new HashSet<byte>();
		foreach (byte[] equip in body.Equipment)
		{
			TownEquipmentCn115.Collection collection = TownEquipmentCn115.Parse(equip, 1, classify ?? ((Func<uint, TownEquipmentCn115.Shape>)((uint _) => TownEquipmentCn115.Shape.Ordinary)));
			if (collection.Consumed != equip.Length || !seenSlots.Add(collection.Items[0].Slot))
			{
				throw new ArgumentException("Invalid equipment boundaries or repeated slot");
			}
			writer.Write(equip);
		}
		// sub_144fe21b0 trailing 13 bytes (u32 v168 + u8 v169 + 8B v172) + u8 oddCount + oddCount * 21B
		OddItem[] odds = body.Odds ?? Array.Empty<OddItem>();
		ValidateOdds(odds);
		writer.Write(new byte[13]);
		writer.Write((byte)odds.Length);
		foreach (OddItem odd in odds)
		{
			writer.Write(odd.Slot);
			writer.Write(odd.ItemId);
			writer.Write(odd.Data);
		}
		// sub_1438ec5a0 NameTag 8 bytes (mode=3 does NOT read sub_1438edf00's 3 buff-swap bytes)
		writer.Write(body.Middle.AsSpan(0, 8));
		writer.Write(body.Values);

		// sub_1438ee760 skill pages (identical layout to mode=1)
		writer.Write(body.SkillPageIndex);
		foreach (SkillPage skillPage in body.Pages)
		{
			if (skillPage.Extra.Length != 53)
			{
				throw new ArgumentException("Invalid skill page extension");
			}
			if (skillPage.Skills.Length > 255)
			{
				throw new ArgumentException("Excessive stats rows");
			}
			writer.Write((byte)skillPage.Skills.Length);
			foreach (byte[] skillRow in skillPage.Skills)
			{
				if (skillRow.Length != 3)
				{
					throw new ArgumentException("Invalid stats row width");
				}
				writer.Write(skillRow);
			}
			writer.Write(skillPage.Extra);
		}

		writer.Write(body.Creature);      // L282
		writer.Write(new byte[17]);       // L296 sub_1438ea800: 3*u32 + 4*u8 + u8 vecCount(0)
		writer.Write(0u);                 // L339: u32
		writer.Write(new byte[12]);       // L340 sub_1438ec8d0: u16 + u32 + GbkStr(u32 len=0) + u8 + u8
		writer.Write(0u);                 // L342: u32 buffCount=0
		writer.Write((byte)0);            // L353 sub_1438eafc0: u8 count=0
		writer.Write((byte)0);            // L366 sub_1438eb4b0: u8 count=0
		writer.Write(0u);                 // L492: u32 v66
		writer.Write(0u);                 // L493: u32 v67
		writer.Write(0u);                 // L495: u32 v55
		writer.Write(new byte[124]);      // L498: 0x7c bytes v68
		return memoryStream.ToArray();
	}

	public static byte[] ConvertMode1ToMode3(byte[] mode1Plain, Func<uint, TownEquipmentCn115.Shape>? classify = null, byte? serverOverride = null, byte? channelOverride = null)
	{
		Body body = Parse(mode1Plain, classify);
		if (serverOverride.HasValue || channelOverride.HasValue)
		{
			body = body with
			{
				Server = serverOverride ?? body.Server,
				Channel = channelOverride ?? body.Channel
			};
		}
		return BuildInspectMode3(body, classify);
	}

	private static void ValidateOdds(OddItem[] odds)
	{
		if (odds.Length > 9)
		{
			throw new ArgumentException("Excessive odd equipment rows");
		}
		HashSet<byte> seenSlots = new HashSet<byte>();
		foreach (OddItem odd in odds)
		{
			if (odd.Slot < 200 || odd.Slot > 208 || odd.ItemId == 0 || odd.ItemId == uint.MaxValue || odd.Data == null || odd.Data.Length != 16 || !seenSlots.Add(odd.Slot))
			{
				throw new ArgumentException("Invalid odd equipment entry or repeated slot");
			}
		}
	}
}

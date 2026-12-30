using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115RosterUnlocks(SqliteCharacterStore characters, PvfSpecialChannelCatalog channels)
{
	private static readonly (int[] Channels, int ProfileOffset)[] QuestFlags = new(int[], int)[11]
	{
		(new int[1] { 45 }, 1567),
		(new int[1] { 50 }, 1568),
		(new int[1] { 67 }, 1569),
		(new int[1] { 68 }, 1570),
		(new int[1] { 76 }, 1571),
		(new int[1] { 78 }, 1572),
		(new int[1] { 81 }, 1573),
		(new int[1] { 82 }, 1575),
		(new int[1] { 83 }, 1576),
		(new int[1] { 84 }, 1577),
		(new int[1] { 91 }, 1580)
	};

	private const int ProfileBaseOffset = 1564;
	private const int EnterQuestBitmapProfileOffset = 1584;
	private const int EnterQuestBitmapBitCount = sizeof(uint) * 8;

	public byte[] Project(long account, long character, byte[] tail)
	{
		if (tail.Length != 93)
		{
			throw new ArgumentException("Invalid CN115 roster tail", "tail");
		}
		byte[] array = tail.ToArray();
		ProjectFlags(account, character, array, 31);
		return array;
	}

	public byte[] ProjectEntity(long account, long character, byte[] state)
	{
		if (state.Length != 164)
		{
			throw new ArgumentException("Invalid CN115 entity state", "state");
		}
		byte[] array = state.ToArray();
		ProjectFlags(account, character, array, 64);
		return array;
	}

	private void ProjectFlags(long account, long character, byte[] target, int start)
	{
		IReadOnlyList<uint> completed = characters.CompletedQuests(account, character);
		(int[], int)[] questFlags = QuestFlags;
		for (int i = 0; i < questFlags.Length; i++)
		{
			(int[], int) tuple = questFlags[i];
			int[] item = tuple.Item1;
			int item2 = tuple.Item2;
			int[] array = item.Select((int channel) => channels.Entries.GetValueOrDefault(channel)?.UnlockQuest).OfType<int>().ToArray();
			if (array.Length != 0)
			{
				target[start + item2 - 1564] = (array.Any((int quest) => Enumerable.Contains(completed, checked((uint)quest))) ? ((byte)1) : ((byte)0));
			}
		}
		// The PVF supplies an enter-quest bit position per channel entry. These positions
		// share the same 32-bit profile bitmap already projected at profile offset 1584
		// (the known type-96 entry uses bit 1). Do not synthesize a bit for entries that
		// have no unlock quest; some current PVF entries expose a bit position without one.
		Dictionary<int, uint> entryQuestBits = new Dictionary<int, uint>();
		foreach (PvfSpecialChannelCatalog.Entry entry in channels.Entries.Values)
		{
			if (!entry.UnlockQuest.HasValue || !entry.EnterQuestBitPosition.HasValue)
			{
				continue;
			}
			int bit = entry.EnterQuestBitPosition.Value;
			if (bit < 0 || bit >= EnterQuestBitmapBitCount)
			{
				throw new InvalidDataException("Invalid special-channel entry quest bit");
			}
			uint quest = checked((uint)entry.UnlockQuest.Value);
			if (entryQuestBits.TryGetValue(bit, out uint mappedQuest) && mappedQuest != quest)
			{
				throw new InvalidDataException("Conflicting special-channel entry quest bit");
			}
			entryQuestBits[bit] = quest;
		}
		if (entryQuestBits.Count != 0)
		{
			Span<byte> span = target.AsSpan(start + EnterQuestBitmapProfileOffset - ProfileBaseOffset, sizeof(uint));
			uint bitmap = BinaryPrimitives.ReadUInt32LittleEndian(span);
			foreach (KeyValuePair<int, uint> entryQuestBit in entryQuestBits)
			{
				uint mask = 1u << entryQuestBit.Key;
				bitmap = Enumerable.Contains(completed, entryQuestBit.Value) ? bitmap | mask : bitmap & ~mask;
			}
			BinaryPrimitives.WriteUInt32LittleEndian(span, bitmap);
		}
	}
}

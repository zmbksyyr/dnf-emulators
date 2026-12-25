using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115RosterUnlocks(SqliteCharacterStore characters, PvfSpecialChannelCatalog channels)
{
	private static readonly (int[] Channels, int ProfileOffset)[] QuestFlags = new (int[], int)[8]
	{
		(new int[1] { 45 }, 1567),
		(new int[1] { 50 }, 1568),
		(new int[2] { 67, 68 }, 1570),
		(new int[2] { 76, 78 }, 1573),
		(new int[1] { 81 }, 1575),
		(new int[2] { 82, 83 }, 1576),
		(new int[1] { 84 }, 1577),
		(new int[1] { 91 }, 1580)
	};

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
				target[start + item2 - 1564] = (array.Any((int quest) => completed.Contains(checked((uint)quest))) ? ((byte)1) : ((byte)0));
			}
		}
		if (!channels.Entries.TryGetValue(96, out PvfSpecialChannelCatalog.Entry value))
		{
			return;
		}
		int? unlockQuest = value.UnlockQuest;
		if (!unlockQuest.HasValue)
		{
			return;
		}
		int valueOrDefault = unlockQuest.GetValueOrDefault();
		unlockQuest = value.EnterQuestBitPosition;
		if (unlockQuest.HasValue)
		{
			int valueOrDefault2 = unlockQuest.GetValueOrDefault();
			if ((valueOrDefault2 < 0 || valueOrDefault2 > 31) ? true : false)
			{
				throw new InvalidDataException("Invalid forest character-entry bit");
			}
			Span<byte> span = target.AsSpan(start + 1584 - 1564, 4);
			uint num = (uint)(1 << valueOrDefault2);
			uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(span);
			BinaryPrimitives.WriteUInt32LittleEndian(span, completed.Contains(checked((uint)valueOrDefault)) ? (num2 | num) : (num2 & ~num));
		}
	}
}

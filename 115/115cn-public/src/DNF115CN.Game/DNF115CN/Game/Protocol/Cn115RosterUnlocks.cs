using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115RosterUnlocks(SqliteCharacterStore characters, PvfSpecialChannelCatalog channels)
{
	public const ushort AccountSpecialChannelEnterInfoOpCode = 2711;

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

	public byte[] Project(long account, long character, byte[] tail, byte? level = null)
	{
		if (tail.Length != 93)
		{
			throw new ArgumentException("Invalid CN115 roster tail", "tail");
		}
		byte[] array = tail.ToArray();
		ProjectFlags(account, character, array, 31, level);
		return array;
	}

	public byte[] ProjectEntity(long account, long character, byte[] state, byte? level = null)
	{
		if (state.Length != 164)
		{
			throw new ArgumentException("Invalid CN115 entity state", "state");
		}
		byte[] array = state.ToArray();
		ProjectFlags(account, character, array, 64, level);
		return array;
	}

	private void ProjectFlags(long account, long character, byte[] target, int start, byte? level)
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
		Cn110RaidWave3.ProjectUnlocks(channels.Entries.Values, completed, target.AsSpan(start + 20, 4));
		if ((level ?? characters.Find(account, character)?.Level) is byte currentLevel)
			Cn110NightmareGateR25.Project(channels.Entries, currentLevel, target.AsSpan(start + 20, 4));
	}

	public uint AccountEnterMask(long account)
	{
		uint mask = 0u;
		IReadOnlyList<CharacterRecord>? roster = null;
		foreach (IGrouping<int, PvfSpecialChannelCatalog.Entry> group in channels.Entries.Values
			.Where(e => e.AccountEnterQuestBitPosition is >= 0 and <= 31)
			.GroupBy(e => e.AccountEnterQuestBitPosition!.Value))
		{
			roster ??= characters.List(account);
			bool unlocked = false;
			foreach (PvfSpecialChannelCatalog.Entry entry in group)
			{
				int minLevel = entry.MinimumLevel ?? 1;
				if (!entry.UnlockQuest.HasValue)
				{
					if (roster.Any(ch => ch.Level >= minLevel))
					{
						unlocked = true;
						break;
					}
					continue;
				}
				int questId = entry.UnlockQuest.Value;
				if (entry.Channel == PvfZodiacLibraryCatalog.ChannelType && questId == 22949)
				{
					if (roster.Any(ch => ch.Level >= minLevel))
					{
						unlocked = true;
						break;
					}
				}
				uint questKey = checked((uint)questId);
				foreach (CharacterRecord ch in roster)
				{
					if (characters.CompletedQuests(account, ch.Id).Contains(questKey) ||
						(entry.OpenByQuestAccept && characters.ActiveQuests(account, ch.Id).Any(q => q.Id == questId)))
					{
						unlocked = true;
						break;
					}
				}
				if (unlocked)
				{
					break;
				}
			}
			if (unlocked)
			{
				mask |= 1u << group.Key;
			}
		}
		return mask;
	}

	public byte[] BuildAccountEnterInfoFrame(byte[] keys, long account)
	{
		byte[] body = new byte[16];
		BinaryPrimitives.WriteUInt32LittleEndian(body, AccountEnterMask(account));
		return GamePacketCn115.Seal(0, AccountSpecialChannelEnterInfoOpCode,
			Cn115PacketCipher.Transform(keys, AccountSpecialChannelEnterInfoOpCode, body, encrypt: true));
	}
}

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class Cn110MercenaryGroupService
{
	public sealed record PowerEntry(long CharacterId, int Points, byte ServerNo, string Name, byte[] NameBytes, byte Job, byte GrowType, byte Awakening);

	public sealed record Snapshot(byte Level, int TotalPoints, int NextLevelThreshold, Cn110MercenaryGroupCatalog.LevelBonus Bonus, int RegistableCount, int CommissionRate, IReadOnlyList<PowerEntry> TopCharacters);

	public const ushort PowerCheckNoticeOpcode = 2846;

	public const ushort BoundCharactersNoticeOpcode = 2841;

	public const int PowerCheckBodyLength = 764;

	public const int BoundCharactersBodyLength = 850;

	public const int MaxPowerEntries = 20;

	private static readonly Encoding Gbk;

	private readonly Cn110MercenaryGroupCatalog _catalog;

	private readonly Cn110MercenaryGroupStore _store;

	private readonly ICharacterStore _characters;

	private readonly Cn115Inventory _inventory;

	private readonly byte _defaultServerNo;

	private readonly TimeProvider _clock;

	public Cn110MercenaryGroupCatalog Catalog => _catalog;

	static Cn110MercenaryGroupService()
	{
		Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
		Gbk = Encoding.GetEncoding(936);
	}

	public Cn110MercenaryGroupService(Cn110MercenaryGroupCatalog catalog, Cn110MercenaryGroupStore store, ICharacterStore characters, Cn115Inventory inventory, byte defaultServerNo = 1, TimeProvider? clock = null)
	{
		_catalog = catalog;
		_store = store;
		_characters = characters;
		_inventory = inventory;
		_defaultServerNo = (byte)((defaultServerNo == 0) ? 1 : defaultServerNo);
		_clock = clock ?? TimeProvider.System;
	}

	public Snapshot EvaluateAccount(long accountId, byte serverNo = 0)
	{
		byte serverNo2 = ((serverNo == 0) ? _defaultServerNo : serverNo);
		IReadOnlyList<CharacterRecord> readOnlyList = _characters.List(accountId);
		if (readOnlyList.Count == 0)
		{
			return BuildSnapshot(1, 0, Array.Empty<PowerEntry>());
		}
		List<(long, int)> list = new List<(long, int)>(readOnlyList.Count);
		foreach (CharacterRecord item2 in readOnlyList)
		{
			int item = ComputeCurrentOathPoints(item2);
			list.Add((item2.Id, item));
		}
		long nowUnix = _clock.GetUtcNow().ToUnixTimeSeconds();
		Dictionary<long, int> dictionary = _store.ReadAndUpdatePeaks(accountId, list, nowUnix);
		List<PowerEntry> list2 = new List<PowerEntry>(readOnlyList.Count);
		foreach (CharacterRecord item3 in readOnlyList)
		{
			int valueOrDefault = dictionary.GetValueOrDefault(item3.Id, 0);
			if (valueOrDefault >= 1)
			{
				list2.Add(new PowerEntry(item3.Id, valueOrDefault, serverNo2, item3.Name, item3.NameBytes, item3.Job, item3.Growth, item3.Awakening));
			}
		}
		list2.Sort((PowerEntry a, PowerEntry b) =>
		{
			int num2 = b.Points.CompareTo(a.Points);
			return (num2 == 0) ? a.CharacterId.CompareTo(b.CharacterId) : num2;
		});
		if (list2.Count > 20)
		{
			list2.RemoveRange(20, list2.Count - 20);
		}
		long num = 0L;
		foreach (PowerEntry item4 in list2)
		{
			num += item4.Points;
		}
		int totalPoints = (int)Math.Min(num, 2147483647L);
		byte level = _catalog.LevelForPoints(totalPoints);
		return BuildSnapshot(level, totalPoints, list2);
	}

	public byte MercenaryLevel(long accountId, byte serverNo = 0)
	{
		return EvaluateAccount(accountId, serverNo).Level;
	}

	public (int DiscoveryBonus, int SideBonus) DailyTicketBonuses(long accountId)
	{
		Cn110MercenaryGroupCatalog.LevelBonus bonus = EvaluateAccount(accountId, 0).Bonus;
		return (DiscoveryBonus: bonus.RefillDiscoveryTickets, SideBonus: bonus.RefillSideTickets);
	}

	private Snapshot BuildSnapshot(byte level, int totalPoints, IReadOnlyList<PowerEntry> entries)
	{
		Cn110MercenaryGroupCatalog.LevelBonus bonus = _catalog.BonusForLevel(level);
		return new Snapshot(level, totalPoints, _catalog.NextLevelThreshold(level), bonus, _catalog.RegistableCount(level), _catalog.CommissionRate(level), entries);
	}

	private int ComputeCurrentOathPoints(CharacterRecord character)
	{
		PvfEquipmentPointCatalog equipmentPoints = _inventory.EquipmentPoints;
		if (equipmentPoints == null)
		{
			return 0;
		}
		try
		{
			IReadOnlyList<InventoryItemRecord> items = _inventory.Items(character);
			return (int)Math.Min(equipmentPoints.Calculate(items).Oath, 2147483647u);
		}
		catch
		{
			return 0;
		}
	}

	public static byte[] EncodePowerCheckN2846(Snapshot snapshot)
	{
		byte[] array = new byte[764];
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(0, 4), Math.Clamp((int)snapshot.Level, 1, 11));
		for (int i = 0; i < 20; i++)
		{
			int num = 4 + i * 38;
			if (i < snapshot.TopCharacters.Count)
			{
				PowerEntry powerEntry = snapshot.TopCharacters[i];
				BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num, 4), powerEntry.Points);
				array[num + 4] = powerEntry.ServerNo;
				WriteGbkFixed(powerEntry.Name, powerEntry.NameBytes, array.AsSpan(num + 5, 30));
				array[num + 35] = powerEntry.Job;
				array[num + 36] = powerEntry.GrowType;
				array[num + 37] = powerEntry.Awakening;
			}
			else
			{
				array[num + 4] = 237;
				array[num + 35] = 18;
			}
		}
		return array;
	}

	public static byte[] EncodeBoundCharactersN2841(IReadOnlyList<PowerEntry>? higherBound = null, IReadOnlyList<PowerEntry>? legionBound = null)
	{
		byte[] array = new byte[850];
		WriteBoundBlock(array.AsSpan(0, 510), 15, higherBound);
		WriteBoundBlock(array.AsSpan(510, 340), 10, legionBound);
		return array;
	}

	private static void WriteBoundBlock(Span<byte> dest, int slotCount, IReadOnlyList<PowerEntry>? list)
	{
		for (int i = 0; i < slotCount; i++)
		{
			Span<byte> span = dest.Slice(i * 34, 34);
			if (list != null && i < list.Count)
			{
				PowerEntry powerEntry = list[i];
				span[0] = powerEntry.ServerNo;
				WriteGbkFixed(powerEntry.Name, powerEntry.NameBytes, span.Slice(1, 30));
				span[31] = powerEntry.Job;
				span[32] = powerEntry.GrowType;
				span[33] = powerEntry.Awakening;
			}
			else
			{
				span[0] = 237;
				span[31] = 18;
			}
		}
	}

	internal static void WriteGbkFixed(string name, byte[]? nameBytes, Span<byte> dest)
	{
		dest.Clear();
		ReadOnlySpan<byte> readOnlySpan = ((nameBytes != null && nameBytes.Length > 0) ? nameBytes : Gbk.GetBytes(name ?? string.Empty));
		int val = Math.Max(0, dest.Length - 1);
		int length = Math.Min(readOnlySpan.Length, val);
		int num = readOnlySpan.Slice(0, length).IndexOf((byte)0);
		if (num >= 0)
		{
			length = num;
		}
		readOnlySpan.Slice(0, length).CopyTo(dest);
	}
}

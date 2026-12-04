using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Host;

public static class LocalAdventureGroupPackets
{
	public const ushort PushOpcode = 1331;

	private const int ProfileBlock = 7524;

	private const int CardSize = 52;

	private const int CardOrigin = 72;

	// 客户端实测读的是 5272+24=5296（把 points3 设为 3333 时界面才显示）。
	// 这里保留默认值，同时允许用 runtime/wallet-offset.txt 覆盖，
	// 调偏移不必重新编译/重启（BuildProfile 每次推送时重读该文件）。
	private const int DefaultWalletOffset = 5296;

	private static int WalletOffset()
	{
		try
		{
			string path = Path.Combine(Directory.GetCurrentDirectory(), "runtime", "wallet-offset.txt");
			if (File.Exists(path) && int.TryParse(File.ReadAllText(path).Trim(), out int value) && value >= 0 && value + 40 <= ProfileBlock)
			{
				return value;
			}
		}
		catch (IOException)
		{
		}
		catch (UnauthorizedAccessException)
		{
		}
		return DefaultWalletOffset;
	}

	public static byte GrowCode(byte grow)
	{
		byte b = (byte)(grow & 0xF);
		if (b < 1 || b > 5)
		{
			return 1;
		}
		return b;
	}

	public static byte Awakening(byte grow)
	{
		return (byte)((grow >> 4) & 7);
	}

	public static byte[] EliteGroups(IReadOnlyDictionary<ushort, LocalWeeklyEliteGroup> groups)
	{
		List<byte> list = new List<byte>(1 + groups.Count * 531) { (byte)Math.Min(255, groups.Count) };
		foreach (KeyValuePair<ushort, LocalWeeklyEliteGroup> item in groups.OrderBy((KeyValuePair<ushort, LocalWeeklyEliteGroup> pair) => pair.Key))
		{
			byte[] array = new byte[531];
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(13), item.Key);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(35), -1);
			for (int num = 0; num < 3; num++)
			{
				int num2 = ((num < item.Value.Slots.Length) ? item.Value.Slots[num] : (-1));
				BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(39 + num * 4), num2);
				int[] array2 = ((num < item.Value.Skills.Length) ? item.Value.Skills[num] : null);
				if (num2 >= 0 && array2 != null)
				{
					for (int num3 = 0; num3 < array2.Length && num3 < 30; num3++)
					{
						BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(171 + 120 * num + num3 * 4), array2[num3]);
					}
				}
			}
			list.AddRange(array);
		}
		return list.ToArray();
	}

	internal static async Task<IReadOnlyDictionary<uint, int>?> ReadClearsAsync(LocalAccountSnapshot? account, ILocalAdventureGroupStore? store, CancellationToken token)
	{
		if ((object)account == null || store == null)
		{
			return null;
		}
		try
		{
			return (await store.ReadAradAsync(account.Account, token)).DungeonClears;
		}
		catch (LocalEntryPersistenceException)
		{
			return null;
		}
	}

	public static byte[] ColumnConfig(IReadOnlyList<int> dungeonIds)
	{
		byte[] array = new byte[5];
		int num;
		int num3;
		for (int i = 0; i < 5; array[num] = (byte)num3, i++)
		{
			num = i;
			if (i < dungeonIds.Count)
			{
				int num2 = dungeonIds[i];
				if (num2 >= 0 && num2 <= 27)
				{
					num3 = dungeonIds[i];
					continue;
				}
			}
			num3 = 255;
		}
		return array;
	}

	public static byte[] NamePrefix(string text, int maximum)
	{
		Encoding encoding = Encoding.GetEncoding(54936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
		byte[] bytes;
		try
		{
			bytes = encoding.GetBytes(text ?? "");
		}
		catch (EncoderFallbackException)
		{
			return Array.Empty<byte>();
		}
		if (bytes.Length <= maximum)
		{
			return bytes;
		}
		for (int num = maximum; num > 0; num--)
		{
			try
			{
				encoding.GetDecoder().GetCharCount(bytes, 0, num, flush: true);
				return bytes[..num];
			}
			catch (DecoderFallbackException)
			{
			}
		}
		return Array.Empty<byte>();
	}

	private static (int Progress, byte Completed) ChallengeProgress(LocalAdventureChallenge item, ILocalAdventureChallengeConditionCatalog? conditions, LocalAccountSnapshot? account, IReadOnlyDictionary<uint, int>? dungeonClears)
	{
		if (conditions == null || (object)account == null)
		{
			return (Progress: 0, Completed: 0);
		}
		LocalChallengeCondition localChallengeCondition = conditions.Find(item.Id);
		if ((object)localChallengeCondition == null)
		{
			return (Progress: 0, Completed: 0);
		}
		if (localChallengeCondition.Type.Contains("specific dungeon clear", StringComparison.Ordinal))
		{
			if (dungeonClears == null || localChallengeCondition.Targets.IsDefaultOrEmpty)
			{
				return (Progress: 0, Completed: 0);
			}
			int num = 0;
			foreach (int target in localChallengeCondition.Targets)
			{
				if (target > 0)
				{
					num += (dungeonClears.TryGetValue((uint)target, out var value) ? value : 0);
				}
			}
			int num2 = ((item.DisplayGoal <= 0) ? 1 : item.DisplayGoal);
			if (num > num2)
			{
				num = num2;
			}
			return (Progress: num, Completed: (num >= num2) ? ((byte)1) : ((byte)0));
		}
		if (!localChallengeCondition.Type.Contains("quest clear", StringComparison.Ordinal))
		{
			return (Progress: 0, Completed: 0);
		}
		int sub = localChallengeCondition.Sub;
		if ((sub <= 0 || sub > 65535) ? true : false)
		{
			return (Progress: 0, Completed: 0);
		}
		ushort quest = (ushort)sub;
		int num3 = ((!account.Characters.IsDefault) ? account.Characters.Count((LocalCharacter character) => character.Gameplay.Quests.Cleared.ContainsKey(quest)) : 0);
		int num4 = ((item.DisplayGoal <= 0) ? 1 : item.DisplayGoal);
		if (num3 > num4)
		{
			num3 = num4;
		}
		return (Progress: num3, Completed: (num3 >= num4) ? ((byte)1) : ((byte)0));
	}

	public static byte[] BuildChallengeBody(IAdventureChallengeCatalog? catalog, LocalAdventureGroupState? state = null, ILocalAdventureChallengeConditionCatalog? conditions = null, LocalAccountSnapshot? account = null, IReadOnlyDictionary<uint, int>? dungeonClears = null)
	{
		ImmutableArray<LocalAdventureChallenge> immutableArray = catalog?.Challenges ?? ImmutableArray<LocalAdventureChallenge>.Empty;
		List<byte> list = new List<byte>(16 + immutableArray.Length * 7);
		list.Add(5);
		byte type;
		for (type = 1; type <= 4; type++)
		{
			LocalAdventureChallenge[] array = immutableArray.Where((LocalAdventureChallenge c) => c.Type == type).ToArray();
			list.Add(type);
			list.Add((byte)(array.Length & 0xFF));
			list.Add((byte)((array.Length >> 8) & 0xFF));
			LocalAdventureChallenge[] array2 = array;
			foreach (LocalAdventureChallenge localAdventureChallenge in array2)
			{
				list.Add((byte)(localAdventureChallenge.Id & 0xFF));
				list.Add((byte)(localAdventureChallenge.Id >> 8));
				var (value, item) = ChallengeProgress(localAdventureChallenge, conditions, account, dungeonClears);
				list.AddRange(BitConverter.GetBytes(value));
				list.Add(item);
			}
		}
		ushort num2 = state?.ChallengeCategory ?? 0;
		ushort[] array3 = (from result in immutableArray.Select((LocalAdventureChallenge c) => c.Category).Distinct()
			orderby result
			select result).ToArray();
		if (num2 != 0 && !array3.Contains(num2))
		{
			num2 = 0;
		}
		list.Add((byte)(array3.Length & 0xFF));
		list.Add((byte)(array3.Length >> 8));
		ushort[] array4 = array3;
		foreach (ushort num3 in array4)
		{
			list.Add((byte)(num3 & 0xFF));
			list.Add((byte)(num3 >> 8));
		}
		list.AddRange(BitConverter.GetBytes((uint)num2));
		return list.ToArray();
	}

	public static byte[] BuildPush(ushort userId, LocalAdventureGroupSummary summary, IReadOnlyList<LocalCharacter> characters, string groupName, LocalCharacter? selected, LocalAdventureGroupState? state, IAdventure2018Catalog adventure, IAdventureShopCatalog? shop = null)
	{
		return BuildProfile(userId, summary, characters, groupName, selected, state, adventure, withSuccessPrefix: false, shop);
	}

	public static LocalAdventureGroupReply Build(ushort requestOpcode, ushort userId, LocalAdventureGroupSummary summary, IReadOnlyList<LocalCharacter> characters, LocalCharacter? selected, string accountName, LocalAdventureGroupState? state, IAdventure2018Catalog adventure, IAdventureShopCatalog? shop = null)
	{
		if (requestOpcode == 433)
		{
			return new LocalAdventureGroupReply(requestOpcode, 1, new byte[1]);
		}
		return new LocalAdventureGroupReply(requestOpcode, 1, BuildProfile(userId, summary, characters, state?.GroupName ?? accountName, selected, state, adventure, withSuccessPrefix: true, shop));
	}

	public static byte[] BuildProfile(ushort userId, LocalAdventureGroupSummary summary, IReadOnlyList<LocalCharacter> characters, string groupName, LocalCharacter? selected, LocalAdventureGroupState? state, IAdventure2018Catalog adventure, bool withSuccessPrefix = true, IAdventureShopCatalog? shop = null)
	{
		byte[] array = NamePrefix(state?.GroupName ?? groupName ?? "", 16);
		if (array.Length < 1)
		{
			array = NamePrefix("冒险团", 16);
		}
		byte b = state?.Level ?? 1;
		ulong num = state?.LevelExperience ?? 0;
		if (!adventure.IsValid(b, num))
		{
			b = 1;
			num = 0uL;
		}
		byte[] array2 = new byte[(withSuccessPrefix ? 1 : 0) + 2 + 4 + 4 + 4 + 4 + 7524 + 4 + array.Length + 2 + 4 + 2 + 1];
		int offset = 0;
		if (withSuccessPrefix)
		{
			array2[offset++] = 1;
		}
		W16(array2, ref offset, userId);
		W32(array2, ref offset, CreatedDate(state?.CreatedAtUtc, selected));
		offset += 4;
		W32(array2, ref offset, 0u);
		W32(array2, ref offset, 7524u);
		Span<byte> span = array2.AsSpan(offset, 7524);
		W32(span, 0, b);
		W64(span, 8, num);
		byte b2;
		for (b2 = 0; b2 < 20; b2++)
		{
			// 旧服务器（old2026 LocalAdventureGroupPackets.cs:271-276）原版：
			// [7360]=组号，[7361]=该组已登记数（截到 255），[7362]=0。
			span[7360 + b2 * 3] = b2;
			span[7361 + b2 * 3] = (byte)Math.Min(255, ((object)state != null) ? state.Representatives.Count((LocalAdventureRepresentative r) => r.GroupTag == b2) : 0);
			span[7362 + b2 * 3] = 0;
		}
		long num2 = Math.Max(0L, state?.CapsuleCharge ?? 0);
		ulong val = ((shop == null) ? 0 : LocalAdventureCapsules.DisplayAward(shop.Capsules, num2));
		W64(span, 7424, (ulong)num2);
		W32(span, 7432, (uint)Math.Min(val, 4294967295uL));
		ImmutableArray<long> immutableArray = state?.Points ?? ImmutableArray.Create((ReadOnlySpan<long>)new long[5] { 0L, 0L, 0L, 0L, 0L });
		for (int num3 = 0; num3 < 5 && num3 < immutableArray.Length; num3++)
		{
			W64(span, WalletOffset() + num3 * 8, (ulong)Math.Max(0L, immutableArray[num3]));
		}
		if ((object)state != null)
		{
			LocalAdventurePurchaseCount[] array3 = (from p in state.Purchases.Where((LocalAdventurePurchaseCount p) =>
				{
					uint itemId = p.ItemId;
					return itemId != 0 && itemId <= int.MaxValue;
				})
				group p by p.ItemId into g
				select new LocalAdventurePurchaseCount(g.First().Shop, g.Key, (uint)Math.Min(4294967295uL, g.Aggregate(0uL, (ulong sum, LocalAdventurePurchaseCount p) => sum + p.PurchasedCount))) into p
				orderby p.ItemId
				select p).Take(256).ToArray();
			for (int num4 = 0; num4 < array3.Length; num4++)
			{
				W32(span, 5312 + num4 * 8, array3[num4].ItemId);
				W32(span, 5316 + num4 * 8, array3[num4].PurchasedCount);
			}
		}
		FillCards(span, characters, state);
		offset += 7524;
		W32(array2, ref offset, (uint)array.Length);
		array.CopyTo(array2.AsSpan(offset));
		offset += array.Length;
		W16(array2, ref offset, 0);
		W32(array2, ref offset, 0u);
		W16(array2, ref offset, 0);
		array2[offset] = 0;
		return array2;
	}

	private static void FillCards(Span<byte> block, IReadOnlyList<LocalCharacter> characters, LocalAdventureGroupState? state)
	{
		(byte, byte)[] array = (from k in (from c in characters.Where((LocalCharacter c) =>
				{
					if (c.Id != 0 && c.Job <= 15)
					{
						byte level = c.Level;
						if (level >= 90 && level <= 100 && !string.IsNullOrEmpty(c.Name))
						{
							int num2 = c.Gameplay.Progression.GrowType & 0xF;
							if (num2 >= 1 && num2 <= 5)
							{
								level = Awakening(c.Gameplay.Progression.GrowType);
								if (level >= 2)
								{
									return level <= 3;
								}
								return false;
							}
						}
					}
					return false;
				})
				select (Job: c.Job, Grow: GrowCode(c.Gameplay.Progression.GrowType))).Distinct()
			orderby k.Job, k.Grow
			select k).Take(100).ToArray();
		for (int num = 0; num < array.Length; num++)
		{
			(byte, byte) tuple = array[num];
			byte job = tuple.Item1;
			byte grow = tuple.Item2;
			Span<byte> target = block.Slice(72 + num * 52, 52);
			target[0] = job;
			target[1] = grow;
			LocalAdventureRepresentative representative = state?.Representatives.FirstOrDefault((LocalAdventureRepresentative r) => r.Job == job && GrowCode(r.PackedGrow) == grow);
			if ((object)representative == null)
			{
				continue;
			}
			LocalCharacter localCharacter = characters.FirstOrDefault((LocalCharacter row) => row.Id == representative.CharacterId);
			if ((object)localCharacter != null && localCharacter.Id != 0 && !string.IsNullOrEmpty(localCharacter.Name))
			{
				byte growType = localCharacter.Gameplay.Progression.GrowType;
				W32(target, 4, 0u);
				byte[] array2 = NamePrefix(localCharacter.Name, 29);
				if (array2.Length != 0)
				{
					array2.CopyTo(target.Slice(12));
				}
				target[42] = 1;
				W16(target, 44, Awakening(growType));
				W32(target, 48, localCharacter.Level);
			}
		}
	}

	private static uint CreatedDate(string? createdAtUtc, LocalCharacter? c)
	{
		DateTimeOffset dateTimeOffset = ((!string.IsNullOrWhiteSpace(createdAtUtc) && DateTimeOffset.TryParse(createdAtUtc, out var result)) ? result : (((object)c == null || c.Created == 0) ? DateTimeOffset.UtcNow : DateTimeOffset.FromUnixTimeSeconds(c.Created))).ToOffset(TimeSpan.FromHours(8));
		return (uint)(dateTimeOffset.Year * 10000 + dateTimeOffset.Month * 100 + dateTimeOffset.Day);
	}

	public static byte[] BuildProgress(ushort userId, LocalAdventureGroupState state, IAdventure2018Catalog adventure, IAdventureShopCatalog? shop)
	{
		byte b = state.Level;
		ulong num = state.LevelExperience;
		if (!adventure.IsValid(b, num))
		{
			b = 1;
			num = 0uL;
		}
		ulong value = adventure.ThresholdAfter(b);
		long num2 = Math.Max(0L, state.CapsuleCharge);
		ulong val = ((shop == null) ? 0 : LocalAdventureCapsules.DisplayAward(shop.Capsules, num2));
		byte[] array = new byte[46];
		W16(array, 0, userId);
		W32(array, 2, 36u);
		W32(array, 6, b);
		W64(array, 14, num);
		W64(array, 22, value);
		W64(array, 30, (ulong)num2);
		W32(array, 38, (uint)Math.Min(val, 4294967295uL));
		return array;
	}

	internal static void W16(Span<byte> target, ref int offset, ushort value)
	{
		BinaryPrimitives.WriteUInt16LittleEndian(target.Slice(offset), value);
		offset += 2;
	}

	internal static void W32(Span<byte> target, ref int offset, uint value)
	{
		BinaryPrimitives.WriteUInt32LittleEndian(target.Slice(offset), value);
		offset += 4;
	}

	internal static void W32(Span<byte> target, int offset, uint value)
	{
		BinaryPrimitives.WriteUInt32LittleEndian(target.Slice(offset), value);
	}

	internal static void W16(Span<byte> target, int offset, ushort value)
	{
		BinaryPrimitives.WriteUInt16LittleEndian(target.Slice(offset), value);
	}

	internal static void W64(Span<byte> target, int offset, ulong value)
	{
		BinaryPrimitives.WriteUInt64LittleEndian(target.Slice(offset), value);
	}
}

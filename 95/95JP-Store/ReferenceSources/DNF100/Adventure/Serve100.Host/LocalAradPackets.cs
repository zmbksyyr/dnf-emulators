using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Host;

public static class LocalAradPackets
{
	public sealed record LocalAradUnitRow(uint Server, uint Character, uint Mercenary, string Name, uint Grade, byte Job, byte Grow, byte Level, uint Experience, uint Power, uint RewardLevel, uint ReadyAt);

	public static readonly int[][] ExperienceThresholds = new int[4][]
	{
		new int[49]
		{
			11560, 27434, 47621, 72122, 100936, 134064, 171505, 213260, 259328, 308006,
			359295, 413194, 469704, 528823, 590553, 654893, 721844, 791404, 863575, 938356,
			1015748, 1095749, 1178361, 1263584, 1351416, 1441859, 1534912, 1630575, 1728848, 1834228,
			1946713, 2066304, 2193001, 2326804, 2467712, 2615727, 2770847, 2933073, 3102405, 3278842,
			3462386, 3653036, 3850791, 4055652, 4267619, 4486691, 4712870, 4946154, 5186544
		},
		new int[49]
		{
			20230, 48009, 83337, 126213, 176638, 234611, 300133, 373204, 453823, 539011,
			628766, 723089, 821981, 925440, 1033467, 1146063, 1263226, 1384957, 1511256, 1642123,
			1777558, 1917561, 2062132, 2211271, 2364978, 2523253, 2686095, 2853506, 3025484, 3209899,
			3406748, 3616032, 3837752, 4071907, 4318496, 4577522, 4848982, 5132878, 5429208, 5737974,
			6059175, 6392812, 6738884, 7097390, 7468333, 7851709, 8247522, 8655770, 9076452
		},
		new int[49]
		{
			28900, 68584, 119052, 180303, 252339, 335158, 428761, 533148, 648318, 770015,
			898237, 1032984, 1174258, 1322057, 1476381, 1637232, 1804608, 1978509, 2158936, 2345889,
			2539368, 2739372, 2945902, 3158958, 3378539, 3604646, 3837278, 4076437, 4322120, 4585569,
			4866782, 5165760, 5482502, 5817009, 6169280, 6539316, 6927116, 7332682, 7756011, 8197105,
			8655964, 9132588, 9626976, 10139128, 10669046, 11216727, 11782174, 12365385, 12966360
		},
		new int[49]
		{
			34680, 82301, 142863, 216364, 302807, 402190, 514514, 639778, 777982, 924018,
			1077885, 1239581, 1409110, 1586469, 1771658, 1964679, 2165530, 2374211, 2590724, 2815067,
			3047242, 3287247, 3535083, 3790750, 4054247, 4325576, 4604734, 4891725, 5186544, 5502683,
			5840139, 6198912, 6579003, 6980411, 7403136, 7847180, 8312540, 8799219, 9307214, 9836526,
			10387157, 10959106, 11552372, 12166954, 12802856, 13460073, 14138609, 14838462, 15559632
		}
	};

	// 1881 区域信息：头部 5 个 int + 每个区域 (区域ID + 进度0 + 进度1 + 3 个今日属性字节)。
	// 属性段为空时客户端在渲染"今日属性"会闪退，所以必须带上。
	// 属性值暂用固定占位（1..6），后续可改为按天从 PVF [attribute] 轮换。
	public static byte[] RuntimeSnapshot(ILocalAradConquestCatalog? catalog)
	{
		// 1881 是变长包：20 + 区域数×15。每个区域 15 字节 =
		//   u32 区域Id + u32 进度0 + u32 进度1 + 3 字节属性
		// 依据：商业服 Client100AradRuntimeBodyBuilder.A(Client100AradRuntimeSnapshot) 对每区硬校验
		//   attributes.Length == 3 && progress.Length == 2，不满足直接抛 InvalidDataException。
		// 之前按 1001 改成纯 20 字节（attrCount=0）后，客户端点讨伐地区拿不到属性数据 → 闪退。
		LocalAradConquestZone[] zones = ((catalog == null || catalog.Zones.IsDefaultOrEmpty)
			? Array.Empty<LocalAradConquestZone>()
			: catalog.Zones.OrderBy((LocalAradConquestZone zone) => zone.Id).ToArray());
		byte[] array = new byte[20 + zones.Length * 15];
		WriteInt32(array, 0, 1);
		WriteInt32(array, 4, 1);
		WriteInt32(array, 8, (zones.Length != 0) ? zones[0].Id : 0);
		WriteInt32(array, 12, (zones.Length > 1) ? zones[1].Id : ((zones.Length != 0) ? zones[0].Id : 0));
		WriteInt32(array, 16, zones.Length);
		for (int index = 0; index < zones.Length; index++)
		{
			int offset = 20 + index * 15;
			WriteInt32(array, offset, zones[index].Id);
			WriteInt32(array, offset + 4, 0);
			WriteInt32(array, offset + 8, 0);
			// offset+12..14 = 3 字节区域属性，暂保持 0（长度必须存在，否则客户端抛异常）
		}
		return array;
	}

	public static byte[] Units(byte mode, IReadOnlyList<LocalAradUnitRow> units)
	{
		List<byte> list = new List<byte>(8 + units.Count * 69);
		list.AddRange(BitConverter.GetBytes((uint)mode));
		list.AddRange(BitConverter.GetBytes((uint)units.Count));
		foreach (LocalAradUnitRow unit in units)
		{
			list.Add((byte)Math.Clamp((int)unit.Server, 0, 255));
			list.AddRange(BitConverter.GetBytes(unit.Character));
			list.AddRange(BitConverter.GetBytes(unit.Mercenary));
			byte[] bytes = Encoding.GetEncoding(54936).GetBytes(unit.Name ?? string.Empty);
			byte[] array = new byte[30];
			Array.Copy(bytes, array, Math.Min(29, bytes.Length));
			list.AddRange(array);
			list.AddRange(BitConverter.GetBytes(unit.Grade));
			list.Add(unit.Job);
			list.Add(unit.Grow);
			list.AddRange(BitConverter.GetBytes((uint)unit.Level));
			list.AddRange(BitConverter.GetBytes(unit.Experience));
			list.AddRange(BitConverter.GetBytes(unit.Power));
			list.AddRange(BitConverter.GetBytes(0u));
			list.AddRange(BitConverter.GetBytes(unit.RewardLevel));
			list.AddRange(BitConverter.GetBytes(unit.ReadyAt));
		}
		return list.ToArray();
	}

	public static int AdventureLevelFor(IAdventure2018Catalog? catalog, ulong experience)
	{
		if (catalog == null)
		{
			return 1;
		}
		int level = 1;
		while (level < catalog.MaximumLevel)
		{
			ulong threshold = catalog.ThresholdAfter((byte)level);
			if (threshold == 0UL || experience < threshold)
			{
				break;
			}
			level++;
		}
		return level;
	}

	// 荣誉等级（角色卡"熟练度"的真实来源，PVF etc/honorlevel.etc）：
	// 1 级门槛 0、2 级 10000000，每级 +10000000，上限 59 级 / 589999999 经验。
	public static int HonorLevelFor(IAdventure2018Catalog? catalog, ulong experience)
	{
		if (catalog == null)
		{
			return 1;
		}
		ulong maximumExperience = catalog.HonorMaximumExperience;
		if (maximumExperience != 0UL && experience > maximumExperience)
		{
			experience = maximumExperience;
		}
		int maximumLevel = Math.Max(1, (int)catalog.HonorMaximumLevel);
		int level = 1;
		while (level < maximumLevel)
		{
			ulong threshold = catalog.HonorThresholdFor((byte)(level + 1));
			if (threshold == 0UL || experience < threshold)
			{
				break;
			}
			level++;
		}
		return level;
	}

	// 讨伐休息 key：与参考实现一致，角色 "c{id}"、佣兵 "m{id}"（Client100AradConquestState.A）。
	public static string ConquestRestKey(uint character, uint mercenary)
	{
		return ((mercenary != 0) ? ("m" + mercenary.ToString(CultureInfo.InvariantCulture)) : ("c" + character.ToString(CultureInfo.InvariantCulture)));
	}

	// 单位行的 ReadyAt：该成员休息结束的 Unix 秒；0 = 无冷却。过期的记录按 0 下发。
	public static uint ConquestRestUntil(LocalAradState? state, string key, long nowUnix)
	{
		if (string.IsNullOrEmpty(key) || state?.ConquestRest is null || !state.ConquestRest.TryGetValue(key, out int[]? value) || value == null || value.Length < 2)
		{
			return 0u;
		}
		long until = value[0];
		return ((until > nowUnix) ? (uint)Math.Min(until, uint.MaxValue) : 0u);
	}

	// 讨伐记录第 4 段起的参战成员标记："c5,m7,m9"。
	public static string[] ParseConquestMembers(string? runText)
	{
		if (string.IsNullOrEmpty(runText))
		{
			return Array.Empty<string>();
		}
		string[] parts = runText.Split(',');
		if (parts.Length < 4)
		{
			return Array.Empty<string>();
		}
		List<string> keys = new List<string>(parts.Length - 3);
		for (int i = 3; i < parts.Length; i++)
		{
			string token = parts[i].Trim();
			if (token.Length < 2)
			{
				continue;
			}
			char kind = char.ToLowerInvariant(token[0]);
			if ((kind != 'c' && kind != 'm') || !uint.TryParse(token.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id == 0)
			{
				continue;
			}
			keys.Add(kind.ToString() + id.ToString(CultureInfo.InvariantCulture));
		}
		return keys.ToArray();
	}

	// 讨伐记录编码：zone,start,ready[,c5,m7,...]。前三段与旧存档完全兼容。
	public static string ConquestRun(uint zone, long startedUnix, long readyUnix, IReadOnlyList<string> members)
	{
		StringBuilder builder = new StringBuilder();
		builder.Append(zone.ToString(CultureInfo.InvariantCulture));
		builder.Append(',');
		builder.Append(startedUnix.ToString(CultureInfo.InvariantCulture));
		builder.Append(',');
		builder.Append(readyUnix.ToString(CultureInfo.InvariantCulture));
		if (members != null)
		{
			for (int i = 0; i < members.Count; i++)
			{
				string key = members[i];
				if (string.IsNullOrEmpty(key))
				{
					continue;
				}
				builder.Append(',');
				builder.Append(key);
			}
		}
		return builder.ToString();
	}

	// 给参战成员累加一档休息：count = min(5, 旧 count + 1)，until = 基准时间 + wait[count-1]。
	public static ImmutableDictionary<string, int[]> AddConquestRest(ImmutableDictionary<string, int[]>? current, IReadOnlyList<string> keys, long untilUnix, ImmutableArray<int> wait)
	{
		ImmutableDictionary<string, int[]> builder = (current ?? ImmutableDictionary<string, int[]>.Empty);
		if (keys == null || keys.Count == 0)
		{
			return builder;
		}
		int waitCount = (wait.IsDefaultOrEmpty ? 0 : wait.Length);
		for (int i = 0; i < keys.Count; i++)
		{
			string key = keys[i];
			if (string.IsNullOrEmpty(key))
			{
				continue;
			}
			int count = 1;
			if (builder.TryGetValue(key, out int[]? previous) && previous != null && previous.Length >= 2)
			{
				count = Math.Clamp(previous[1], 0, 5) + 1;
			}
			count = Math.Clamp(count, 1, 5);
			int seconds = ((waitCount > 0) ? Math.Max(0, wait[Math.Min(count, waitCount) - 1]) : 0);
			long until = untilUnix + seconds;
			builder = builder.SetItem(key, new int[2]
			{
				(int)Math.Clamp(until, 0L, int.MaxValue),
				count
			});
		}
		return builder;
	}

	public static LocalAradUnitRow[] CharacterUnits(LocalAccountSnapshot? account, LocalAradState? state = null, IAdventure2018Catalog? catalog = null)
	{
		if ((object)account == null || account.Characters.IsDefault)
		{
			return Array.Empty<LocalAradUnitRow>();
		}
		List<LocalAradUnitRow> list = new List<LocalAradUnitRow>();
		foreach (LocalCharacter character in account.Characters)
		{
			if (character.Id != 0 && character.Job <= 15 && !string.IsNullOrEmpty(character.Name))
			{
				// 旧版（old2026 LocalAradPackets.cs:95-117）全占位：
				// Level = 游戏等级/2（Lv100 → 50）、Experience = 0、RewardLevel = 1、ReadyAt = 0、Power = Level*1000。
				byte b = (byte)Math.Clamp(character.Level / 2, 1, 50);
				uint power = (uint)Math.Max(1, b * 1000);
				byte b2 = (byte)(character.Gameplay.Progression.GrowType & 0xF);
				if ((b2 < 1 || b2 > 5) ? true : false)
				{
					b2 = 1;
				}
				list.Add(new LocalAradUnitRow(1u, character.Id, 0u, character.Name, 4u, character.Job, b2, b, 0u, power, 1u, 0u));
			}
		}
		return list.ToArray();
	}

	public static LocalAradState WithRecomputedPower(LocalAradState? state, ILocalAradMercenaryCatalog? catalog)
	{
		if ((object)state == null || state.Mercenaries.IsDefaultOrEmpty || catalog == null)
		{
			return state ?? LocalAradState.Empty;
		}
		ImmutableArray<int> antievil = catalog.Antievil;
		if (antievil.IsDefaultOrEmpty)
		{
			return state;
		}
		List<LocalAradMercenary> list = new List<LocalAradMercenary>(state.Mercenaries.Length);
		bool flag = false;
		foreach (LocalAradMercenary mercenary in state.Mercenaries)
		{
			int index = Math.Clamp(mercenary.Grade, 0, antievil.Length - 1);
			uint num = (uint)Math.Max(1, antievil[index] + catalog.LevelAntievil * Math.Max(0, mercenary.Level - 1));
			if (num != mercenary.Power)
			{
				list.Add(mercenary with
				{
					Power = num
				});
				flag = true;
			}
			else
			{
				list.Add(mercenary);
			}
		}
		if (!flag)
		{
			return state;
		}
		return state with
		{
			Mercenaries = ImmutableArray.CreateRange(list)
		};
	}

	public static LocalAradUnitRow[] MercenaryUnits(LocalAradState? state)
	{
		if ((object)state == null || state.Mercenaries.IsDefaultOrEmpty)
		{
			return Array.Empty<LocalAradUnitRow>();
		}
		List<LocalAradUnitRow> list = new List<LocalAradUnitRow>(state.Mercenaries.Length);
		foreach (LocalAradMercenary mercenary in state.Mercenaries)
		{
			// 旧版（old2026 LocalAradPackets.cs:159-176）原值下发：不跳过 id==0、不 clamp Grade/Level/RewardLevel，
			// Experience 保持原值，RewardLevel = 0、ReadyAt = 0。
			byte b = (byte)(mercenary.Grow & 0xF);
			if ((b < 1 || b > 5) ? true : false)
			{
				b = 1;
			}
			list.Add(new LocalAradUnitRow(1u, 0u, mercenary.Id, mercenary.Name, mercenary.Grade, mercenary.Job, b, mercenary.Level, (uint)Math.Max(0, mercenary.Experience), mercenary.Power, 0u, 0u));
		}
		return list.ToArray();
	}

	public static byte[] ConquestZones(ILocalAradConquestCatalog? catalog, IReadOnlyDictionary<uint, string>? runs = null, IReadOnlyDictionary<uint, int>? clears = null, DateTimeOffset? now = null)
	{
		// 1969 定长 8020：@0 当前区域；每区域基址 4+(Id-1)*4008。
		// 每个关卡 200 字节块（依据商业服 Client100AradRuntimeBodyBuilder.A(state, catalog, now)）：
		//   +0 区域Id / +8 DungeonId / +12 开始时间 / +16 结束时间 / +24 当前时间 / +28 SceneType
		//   +32 得分 / +40 清关次数 / +48 属性(u32×N) / +68 派遣状态 / +72 8×12 成员 / +176,+188 奖励
		// 之前只写 +0/+8/+28，客户端点地区拿不到清关/状态/成员 → 显示空。
		byte[] array = new byte[8020];
		long nowUnix = (now ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds();
		if (catalog == null || catalog.Zones.IsDefaultOrEmpty)
		{
			return array;
		}
		int value = 0;
		if (runs != null)
		{
			foreach (KeyValuePair<uint, string> run in runs)
			{
				string[] array2 = (run.Value ?? string.Empty).Split(',');
				if (array2.Length != 0 && int.TryParse(array2[0], out var result) && result > 0)
				{
					value = result;
					break;
				}
			}
		}
		WriteInt32(array, 0, value);
		foreach (LocalAradConquestZone item in catalog.Zones.OrderBy((LocalAradConquestZone zone) => zone.Id))
		{
			int num = 4 + (item.Id - 1) * 4008;
			if (num < 0 || num + 4008 > array.Length)
			{
				continue;
			}
			WriteInt32(array, num, (int)item.Id);
			for (int num2 = 0; num2 < item.Stages.Length; num2++)
			{
				int dungeonId = item.Stages[num2].DungeonId;
				int num3 = num + 8 + num2 * 200;
				if (num3 + 40 + 4 > num + 4008)
				{
					break;
				}
				WriteInt32(array, num3, (int)item.Id);
				WriteInt32(array, num3 + 8, (int)dungeonId);
				WriteInt32(array, num3 + 28, item.Stages[num2].SceneType);
				WriteInt32(array, num3 + 40, (clears != null) ? clears.GetValueOrDefault((uint)dungeonId) : 0);
				if (runs != null && runs.TryGetValue((uint)dungeonId, out var runText))
				{
					string[] parts = (runText ?? string.Empty).Split(',');
					if (parts.Length >= 3 && long.TryParse(parts[1], out long startedUnix) && long.TryParse(parts[2], out long readyUnix))
					{
						WriteInt32(array, num3 + 12, (int)startedUnix);
						WriteInt32(array, num3 + 16, (int)readyUnix);
						WriteInt32(array, num3 + 24, (int)nowUnix);
						WriteInt32(array, num3 + 68, 1);
						for (int memberIndex = 0; memberIndex < 8; memberIndex++)
						{
							if (3 + memberIndex >= parts.Length)
							{
								break;
							}
							string token = parts[3 + memberIndex];
							if (token.Length < 2 || !uint.TryParse(token.Substring(1), out var memberId) || memberId == 0)
							{
								continue;
							}
							int memberOffset = num3 + 72 + memberIndex * 12;
							WriteInt32(array, memberOffset + 4, 1);
							if (token[0] == 'c')
							{
								WriteInt32(array, memberOffset + 8, (int)memberId);
							}
							else if (token[0] == 'm')
							{
								WriteInt32(array, memberOffset, (int)memberId);
							}
						}
					}
				}
				int num4 = num + 2008 + num2 * 76;
				if (num4 + 12 > num + 4008)
				{
					break;
				}
				WriteInt32(array, num4, (int)item.Id);
				WriteInt32(array, num4 + 8, (int)dungeonId);
			}
		}
		return array;
	}

	private static void WriteInt32(byte[] target, int offset, int value)
	{
		BinaryPrimitives.WriteInt32LittleEndian(target.AsSpan(offset), value);
	}

	// 周序号（UTC+8 起算的 7 天周期）。ConquestClaims 的 0 号键存本周序号，用于惰性周重置：
	// 序号变化时下一读取/写入即视为新的一周，旧计数全部作废。
	public static int WeekOrdinal()
	{
		long localUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 28800L;
		return (int)(localUnix / 604800L);
	}

	// 归一化周次数：0 号键 = 周序号哨兵；序号不符（跨周）或从来没写过 → 返回只含哨兵的空表。
	public static ImmutableDictionary<uint, int> NormalizeConquestClaims(ImmutableDictionary<uint, int>? claims, int weekOrdinal)
	{
		ImmutableDictionary<uint, int> current = claims ?? ImmutableDictionary<uint, int>.Empty;
		if (current.TryGetValue(0u, out var stored) && stored == weekOrdinal)
		{
			return current;
		}
		ImmutableDictionary<uint, int>.Builder builder = ImmutableDictionary.CreateBuilder<uint, int>();
		builder[0u] = weekOrdinal;
		return builder.ToImmutable();
	}

	public static int ConquestClaimCount(ImmutableDictionary<uint, int>? claims, int key, int weekOrdinal)
	{
		return ((key > 0) ? NormalizeConquestClaims(claims, weekOrdinal).GetValueOrDefault((uint)key) : 0);
	}

	// 本 PVF 没有 [conquest limit] 数据（全库无该段），所以 EntranceLimits 会回退到 dungeon_enterance.etc、
	// count 恒 0 —— 这里只负责对齐客户端包结构（2048 定长 / key 升序 / (key,count) 成对），
	// 不代表真实周次数上限；LimitKeyFor 返回 0 时不计数也不拦截。
	public static byte[] ConquestLimits(ILocalAradConquestCatalog? catalog, LocalAradState? state = null)
	{
		byte[] array = new byte[2048];
		if (catalog == null)
		{
			return array;
		}
		ImmutableDictionary<uint, int> claims = NormalizeConquestClaims(state?.ConquestClaims, WeekOrdinal());
		int num = 0;
		foreach (KeyValuePair<int, int> item in catalog.EntranceLimits.OrderBy((KeyValuePair<int, int> pair) => pair.Key))
		{
			if (num + 8 > array.Length)
			{
				break;
			}
			WriteInt32(array, num, item.Key);
			// 旧版恒 0：这一列不是"本周已用"。
			WriteInt32(array, num + 4, 0);
			num += 8;
		}
		return array;
	}

	public static byte[] WalletPacket(LocalAradState? state, uint excludeItem)
	{
		KeyValuePair<uint, int>[] array = (from kv in state?.Items ?? ImmutableDictionary<uint, int>.Empty
			where kv.Value > 0 && kv.Key != excludeItem
			orderby kv.Key
			select kv).ToArray();
		List<byte> list = new List<byte> { 44 };
		list.AddRange(BitConverter.GetBytes((ushort)array.Length));
		short num = 0;
		KeyValuePair<uint, int>[] array2 = array;
		for (int num2 = 0; num2 < array2.Length; num2++)
		{
			KeyValuePair<uint, int> keyValuePair = array2[num2];
			byte[] array3 = new byte[153];
			BitConverter.TryWriteBytes(array3.AsSpan(0, 2), (ushort)num);
			BitConverter.TryWriteBytes(array3.AsSpan(2, 4), keyValuePair.Key);
			BitConverter.TryWriteBytes(array3.AsSpan(6, 4), keyValuePair.Value);
			array3[93] = byte.MaxValue;
			list.AddRange(array3);
			num++;
		}
		return list.ToArray();
	}

	public static bool WalletTake(ref ImmutableDictionary<uint, int> items, IReadOnlyList<uint> ids, uint count)
	{
		ImmutableDictionary<uint, int> current = items;
		if ((uint)ids.Sum((uint id) => Math.Max(0, current.GetValueOrDefault(id))) < count)
		{
			return false;
		}
		uint num = count;
		foreach (uint id in ids)
		{
			if (num == 0)
			{
				break;
			}
			int num2 = Math.Max(0, current.GetValueOrDefault(id));
			if (num2 > 0)
			{
				uint num3 = Math.Min((uint)num2, num);
				current = current.SetItem(id, num2 - (int)num3);
				num -= num3;
			}
		}
		items = current;
		return true;
	}

	public static int LevelFor(uint experience, byte grade)
	{
		int[] array = ExperienceThresholds[Math.Clamp(grade, 0, ExperienceThresholds.Length - 1)];
		int i;
		for (i = 1; i - 1 < array.Length && experience >= (uint)array[i - 1]; i++)
		{
		}
		return i;
	}

	public static byte[] Presets(IReadOnlyDictionary<int, string>? presets = null)
	{
		int num = ((presets != null && presets.Count != 0) ? (presets.Keys.Max() + 1) : 0);
		List<byte> list = new List<byte>(4 + num * 73);
		list.AddRange(BitConverter.GetBytes(num));
		for (int i = 0; i < num; i++)
		{
			if (presets != null && presets.TryGetValue(i, out string value) && value.Length >= 146)
			{
				byte[] array = Convert.FromHexString(value.Substring(0, 146));
				byte[] array2 = new byte[25 + ((array.Length > 25) ? (array.Length - 25) : 0)];
				BitConverter.TryWriteBytes(array2, i);
				// 1879 每预设布局：@0 索引(4) + @4 名字(21，客户端回显的原样字节) + @25 成员(4×12)。
				// 名字必须按 21 字节原样搬运，不能把首 4 字节当长度解析（否则名字变乱码）。
				Array.Copy(array, 4, array2, 4, Math.Min(21, Math.Max(0, array.Length - 4)));
				if (array.Length > 25)
				{
					Array.Copy(array, 25, array2, 25, array.Length - 25);
				}
				list.AddRange(array2);
			}
			else
			{
				byte[] array3 = new byte[73];
				BitConverter.TryWriteBytes(array3, i);
				list.AddRange(array3);
			}
		}
		return list.ToArray();
	}

	public static byte[] AbilityPoints(uint points = 0u, ushort[]? ranks = null)
	{
		// 1878 契约（旧版）：u32 未分配点数 + N 个 u16 档位，N = ranks.Length（客户端模型是 5 档）。
		// 之前写死 12 字节（4 档）会短 2 字节，客户端按 5 档读会越界。
		ushort[] slots = ranks ?? Array.Empty<ushort>();
		byte[] array = new byte[4 + slots.Length * 2];
		BitConverter.TryWriteBytes(array, points);
		for (int i = 0; i < slots.Length; i++)
		{
			BitConverter.TryWriteBytes(array.AsSpan(4 + i * 2), slots[i]);
		}
		return array;
	}

	public static byte[] AbilityPoints(LocalAradState? state)
	{
		LocalAradState localAradState = state ?? LocalAradState.Empty;
		return AbilityPoints(localAradState.AbilityPoints, localAradState.AbilityRanks.IsDefaultOrEmpty ? null : localAradState.AbilityRanks.ToArray());
	}

	public static byte[] RecruitmentAccount(uint capsules, uint goldPicks, bool tutorial, bool firstGem, bool claimedToday)
	{
		return new byte[11]
		{
			(byte)capsules,
			(byte)(capsules >> 8),
			(byte)(capsules >> 16),
			(byte)(capsules >> 24),
			(byte)goldPicks,
			(byte)(goldPicks >> 8),
			(byte)(goldPicks >> 16),
			(byte)(goldPicks >> 24),
			tutorial ? ((byte)1) : ((byte)0),
			firstGem ? ((byte)1) : ((byte)0),
			// @10 旧版三个调用点全传 false → 恒 0（真实语义是 tutorialDone ? 0 : 1，不是"今日已领"）。
			(byte)0
		};
	}

	// 每日重置日键（UTC+8 yyyyMMdd），必须与 1805 领取写入的 DailyClaim 同源，
	// 否则 1883 第 11 字节（1=今日已领取）永远算不对。
	public static string TodayKey()
	{
		return DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).ToString("yyyyMMdd", CultureInfo.InvariantCulture);
	}

	public static byte[] RecruitmentAccount(LocalAradState? state)
	{
		LocalAradState localAradState = state ?? LocalAradState.Empty;
		return RecruitmentAccount(localAradState.GrowthCapsules, localAradState.GoldPickCount, tutorial: true, localAradState.FirstGemBoxUsed, string.Equals(localAradState.DailyClaim, TodayKey(), StringComparison.Ordinal));
	}
}

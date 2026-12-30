// 改编自高木《插件管理器》1.4.0 随附修复，来源与使用范围见 1229-来源.md。
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// 自动附魔宝珠（称号随机附魔）的独立处理通道。
/// 与普通附魔卡（[enchant waste]）完全分开：只在入口按道具类型分流，
/// 不进 Cn115EquipmentEnhancements.Enchant 的任何分支。
/// </summary>
public sealed class Cn115TitleRandomEnchants(SqliteInventoryStore store, PvfContentStore equipment, PvfContentStore stackables, IProtocolLog log, Cn115BootstrapOptions? options = null)
{
	private const string AutoEnchantKind = "[auto enchant]";

	private const string TitleKind = "[title name]";

	private const string RandomPoolTable = "etc/randomtitleenchant.etc";

	private readonly System.Collections.Concurrent.ConcurrentDictionary<uint, IReadOnlyList<PoolEntry>> pools = new();

	private sealed record PoolEntry(string Job, long Weight, int Index, int Enchant, byte Level);

	public Cn115Inventory? Inventory { get; set; }

	public PvfBoostUpTrainingItemRestrictions? TrainingRestrictions { get; set; }

	/// <summary>
	/// 若本次附魔请求的宝珠不是 [auto enchant]，返回 null，交回普通附魔通道。
	/// </summary>
	public InventoryUseResult? TryEnchant(CharacterRecord character, string key, byte[] identity, byte[] trailer)
	{
		EquipmentEnhancementCn115.EnchantRequest request = EquipmentEnhancementCn115.ParseEnchant(identity);
		IReadOnlyList<InventoryItemRecord> items = store.List(character.AccountId, character.Id);
		InventoryItemRecord? source = items.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(request.SourceSpace, request.SourceSlot));
		InventoryItemRecord? target = items.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(request.TargetSpace, request.TargetSlot));
		if (source == null || target == null)
		{
			return null;
		}
		InventoryUseResult? replayed = store.FindUse(character.AccountId, character.Id, key, identity);
		if (replayed != null)
		{
			return replayed;
		}
		PvfContentRecord? sourceRecord = stackables.FindStackable(source.Item);
		if (sourceRecord == null)
		{
			return null;
		}
		PvfStackableInventoryRules.Rule sourceRule;
		try
		{
			sourceRule = PvfStackableInventoryRules.Read(sourceRecord);
		}
		catch (InvalidDataException)
		{
			return null;
		}
		if (sourceRule.Type != AutoEnchantKind)
		{
			return null;
		}
		return Enchant(character, key, identity, trailer, request, source, target, sourceRecord, sourceRule);
	}

	private InventoryUseResult Enchant(CharacterRecord character, string key, byte[] identity, byte[] trailer, EquipmentEnhancementCn115.EnchantRequest request, InventoryItemRecord source, InventoryItemRecord target, PvfContentRecord sourceRecord, PvfStackableInventoryRules.Rule sourceRule)
	{
		if (source.State.Length != 212 || target.State.Length != 212 || source.Instance == target.Instance
			|| target.State[13] != 0
			|| target.State[109] != 0
			|| target.State[19] > 4
			|| Cn110InventorySortLocks.Locked(target.State)
			|| Cn115ItemExpiration.IsExpired(target.State, null, DateTimeOffset.UtcNow, options?.LocalPermanentItems ?? false))
		{
			throw new InvalidDataException("Title enchant target is sealed, locked, unpurified or expired");
		}
		TrainingRestrictions?.RequireAllowed(target, "restrict enchant");
		if (BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(6)) == 0
			|| Cn115ItemExpiration.IsExpired(source.State, sourceRule.ExpirationLocal, DateTimeOffset.UtcNow, options?.LocalPermanentItems ?? false))
		{
			throw new InvalidDataException("Title enchant bead is empty or expired");
		}
		PvfConsumableRules.Rule consumable = PvfConsumableRules.Read(sourceRecord, options?.LocalPermanentItems ?? false);
		string job = PvfEnchantmentRules.ResolveJobToken(character.Job, Inventory?.JobToken(character)) ?? throw new InvalidDataException("Unknown job for title enchant");
		bool jobMismatch = consumable.Jobs.Length != 0 && !consumable.Jobs.Contains("[all]") && !consumable.Jobs.Contains(job);
		if (character.Level < consumable.MinimumLevel || jobMismatch)
		{
			throw new InvalidDataException("Character does not meet bead requirements");
		}
		PvfContentRecord targetRecord = equipment.FindEquipment(target.Item) ?? throw new InvalidDataException("Target is not equipment");
		PvfEquipmentRules.Rule? targetRule = PvfEquipmentRules.Read(targetRecord);
		if (targetRule?.Type != TitleKind)
		{
			throw new InvalidDataException("Auto enchant bead requires a title");
		}
		JsonElement[] limited = PvfEnchantmentRules.Values(sourceRecord.Sections, "[bead limited usable item]");
		if (limited.Length != 0
			&& !limited.Any((JsonElement v) => v.ValueKind == JsonValueKind.Number && v.TryGetUInt32(out uint only) && only == target.Item))
		{
			throw new InvalidDataException("Auto enchant bead cannot be used on this title");
		}
		// 随机池取宝珠对应的官方随机池（etc/randomtitleenchant.etc），池里按职业分组：
		// 暗夜使者宝珠的池 30007 里 69 条全部是 [thief]，也就是"暗夜使者自己的 +2 技能"，
		// 按职业过滤后天然只会出本职业技能（池号与职业一一对应，不跨职业）。
		// 称号自带的 [skill data up] 只有寥寥几条（月华遮蔽者是 4 条），是称号本身的属性，不是附魔池。
		uint poolId = PoolId(sourceRecord);
		IReadOnlyList<PoolEntry> entries = PoolTable(poolId);
		if (poolId > ushort.MaxValue || entries.Count == 0)
		{
			throw new InvalidDataException($"Random title enchant pool {poolId} is missing or empty");
		}
		List<PoolEntry> candidates = entries.Where((PoolEntry e) => string.Equals(e.Job, job, StringComparison.OrdinalIgnoreCase) || e.Job == "[all]").Where((PoolEntry e) => e.Enchant is >= 1 and <= ushort.MaxValue).ToList();
		if (candidates.Count == 0)
		{
			throw new InvalidDataException($"Random title enchant pool {poolId} has no entries for {job}");
		}
		PoolEntry picked = Roll(candidates);
		// 称号随机附魔数据落在 state[97..100]，2026-12-29 用实物逐条对死：
		//   97 = 池号低字节、98 = 池号高字节（两字节小端合成池号，例：30018 = 0x7542 → 66 / 117）
		//   99 = 池内第几条（从 1 数起，就是池表里的序号）
		//   100 = 0
		// 实证一：$$66/117/2$$ → 帝国骑士池 30018 第 2 条 → 客户端显示「停航戒令 +2」。
		// 实证二：$$55/117/9$$ → 暗夜使者池 30007 第 9 条 → 客户端显示「百鬼夜行 +2」。
		// 技能等级由池条目自带，客户端自己带上 +2，不需要我们写。卡片字段保持不动（写卡片会把卡片属性一起带出来）。
		byte[] nextState = target.State.ToArray();
		nextState[97] = (byte)(poolId & 0xFFu);
		nextState[98] = (byte)((poolId >> 8) & 0xFFu);
		nextState[99] = checked((byte)picked.Index);
		nextState[100] = 0;
		byte[] response = EquipmentEnhancementCn115.EnchantSuccess(request, trailer);
		// 成功包 9..11 回与存档完全相同的三个值，保证界面即时显示和服务端记录一致。
		response[9] = nextState[97];
		response[10] = nextState[98];
		response[11] = nextState[99];
		log.Write(ProtocolLogLevel.Info, "TITLE-ENCHANT", $"title={target.Item} job={job} pool={poolId} size={candidates.Count} idx={picked.Index} skill={picked.Enchant}/{picked.Level} source={source.Item}", null);
		return store.EnhanceOnce(character.AccountId, character.Id, key, identity, target, nextState, new EquipmentMaterialConsumption[1] { new EquipmentMaterialConsumption(source, 1u) }, checked((uint)store.Gold(character.AccountId, character.Id)), 0u, Array.Empty<EquipmentSharedConsumption>(), response, cooldown: null) ?? throw new InvalidDataException("Title or bead changed before title enchant commit");
	}

	private static uint PoolId(PvfContentRecord source)
	{
		JsonElement[] values = PvfEnchantmentRules.Values(source.Sections, "[random title enchant]");
		if (values.Length == 0 || values[0].ValueKind != JsonValueKind.Number || !values[0].TryGetUInt32(out uint poolId) || poolId == 0)
		{
			throw new InvalidDataException("Auto enchant bead has no random title enchant pool");
		}
		return poolId;
	}

	private IReadOnlyList<PoolEntry> PoolTable(uint poolId)
	{
		if (pools.TryGetValue(poolId, out IReadOnlyList<PoolEntry>? cached))
		{
			return cached;
		}
		List<PoolEntry> found = new List<PoolEntry>();
		PvfDocuments? documents = stackables.Runtime ?? equipment.Runtime;
		if (documents != null)
		{
			try
			{
				found.AddRange(ReadPool(documents.Tokens(RandomPoolTable), poolId));
			}
			catch (FileNotFoundException)
			{
			}
			catch (InvalidDataException)
			{
			}
		}
		IReadOnlyList<PoolEntry> table = found;
		pools[poolId] = table;
		return table;
	}

	private static IEnumerable<PoolEntry> ReadPool(JsonElement tokens, uint poolId)
	{
		List<string?> texts = new List<string?>();
		List<long?> numbers = new List<long?>();
		bool inside = false;
		foreach (JsonElement token in tokens.EnumerateArray())
		{
			if (token.GetArrayLength() < 2)
			{
				continue;
			}
			int kind = token[0].GetInt32();
			JsonElement value = token[1];
			if (value.ValueKind == JsonValueKind.String)
			{
				string text = value.GetString() ?? string.Empty;
				if (kind == 3 && text.Equals("[index]", StringComparison.OrdinalIgnoreCase))
				{
					texts.Clear();
					numbers.Clear();
					inside = true;
					continue;
				}
				if (kind == 3 && text.Equals("[/index]", StringComparison.OrdinalIgnoreCase))
				{
					foreach (PoolEntry entry in Slice(texts, numbers, poolId))
					{
						yield return entry;
					}
					texts.Clear();
					numbers.Clear();
					inside = false;
					continue;
				}
				if (inside)
				{
					texts.Add(text);
					numbers.Add(null);
				}
				continue;
			}
			if (inside && value.ValueKind == JsonValueKind.Number)
			{
				texts.Add(null);
				numbers.Add(value.TryGetInt64(out long number) ? number : 0L);
			}
		}
	}

	/// <summary>
	/// 解析称号 state[97..100] 上的随机附魔：池号（97/98 小端）、池内序号（99）。
	/// 返回对应技能等级加成；仅当池条目技能 ID 与目标技能一致时计数。
	/// </summary>
	public static int ResolveStateSkillLevel(PvfDocuments? documents, byte[]? state, string jobToken, ushort skillId)
	{
		if (documents == null || state == null || state.Length < 100)
		{
			return 0;
		}
		uint poolId = (uint)(state[97] | (state[98] << 8));
		int wantedIndex = state[99];
		if (poolId == 0 || wantedIndex <= 0)
		{
			return 0;
		}
		try
		{
			foreach (PoolEntry entry in ReadPool(documents.Tokens(RandomPoolTable), poolId))
			{
				if (entry.Index == wantedIndex && entry.Enchant == skillId && (entry.Job == "[all]" || string.Equals(entry.Job, jobToken, StringComparison.OrdinalIgnoreCase)))
				{
					return entry.Level;
				}
			}
		}
		catch (FileNotFoundException)
		{
		}
		catch (InvalidDataException)
		{
		}
		return 0;
	}

	private static IEnumerable<PoolEntry> Slice(List<string?> texts, List<long?> numbers, uint poolId)
	{
		if (texts.Count < 2 || numbers[0] != poolId)
		{
			yield break;
		}
		int i = 1;
		while (i + 5 < texts.Count)
		{
			string? job = texts[i + 3];
			if (numbers[i].HasValue && numbers[i + 1].HasValue && numbers[i + 2].HasValue && job != null && numbers[i + 4].HasValue && numbers[i + 5].HasValue)
			{
				long index = numbers[i]!.Value;
				long weight = numbers[i + 2]!.Value;
				long enchant = numbers[i + 4]!.Value;
				long level = numbers[i + 5]!.Value;
				if (index is >= 1 and <= 255 && weight > 0 && enchant > 0 && enchant <= ushort.MaxValue && level is >= 0 and <= 255)
				{
					yield return new PoolEntry(job, weight, (int)index, (int)enchant, (byte)level);
				}
				i += 6;
			}
			else
			{
				i++;
			}
		}
	}

	private static PoolEntry Roll(List<PoolEntry> candidates)
	{
		long total = 0;
		foreach (PoolEntry entry in candidates)
		{
			total = checked(total + entry.Weight);
		}
		if (total <= 0)
		{
			return candidates[^1];
		}
		long roll = Random.Shared.NextInt64(total);
		foreach (PoolEntry entry in candidates)
		{
			if (roll < entry.Weight)
			{
				return entry;
			}
			roll -= entry.Weight;
		}
		return candidates[^1];
	}
}

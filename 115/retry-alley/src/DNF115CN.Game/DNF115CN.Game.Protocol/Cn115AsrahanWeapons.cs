using System;
using System.Collections.Generic;
using System.Collections.Frozen;
using System.IO;
using System.Linq;

namespace DNF115CN.Game.Protocol;

































public sealed class Cn115AsrahanWeapons
{
	/// <summary>一次升阶要吃的材料。</summary>
	public sealed record Cost(uint Item, uint Count);

	/// <summary>一阶的规则：该阶属性 + 升到该阶要吃的材料（材料缺失时由构造方给空数组，不在这里兜底）。</summary>
	public sealed record StageRule(byte Stage, AsrahanWeaponCn115.Attribute Attribute, Cost[] Costs);

	/// <summary>一件武器的规则：所属系 + 门槛等级 + 阶表 + 领取配方。</summary>
	public sealed record WeaponRule(uint Item, AsrahanWeaponCn115.Element Element, int MinimumLevel, StageRule[] Stages, uint AcquireRecipe, uint AcquireCount)
	{
		/// <summary>最高阶（阶表最大 stage；空表 = 0）。</summary>
		public byte MaxStage => Stages.Length == 0 ? (byte)0 : Stages.Max(s => s.Stage);
	}

	/// <summary>注入表：物品号 → 规则。</summary>
	public sealed class Table
	{
		private readonly FrozenDictionary<uint, WeaponRule> rules;

		public Table(IEnumerable<WeaponRule> rules)
		{
			ArgumentNullException.ThrowIfNull(rules);
			Dictionary<uint, WeaponRule> map = new Dictionary<uint, WeaponRule>();
			foreach (WeaponRule rule in rules)
			{
				ArgumentNullException.ThrowIfNull(rule);
				if (rule.Item == 0 || rule.MinimumLevel <= 0 || rule.MinimumLevel > 200)
				{
					throw new InvalidDataException("亚斯兰武器规则非法");
				}
				if (rule.Stages.Select(s => s.Stage).Distinct().Count() != rule.Stages.Length
					|| rule.Stages.Any(s => s.Stage > AsrahanWeaponCn115.MaxStage))
				{
					throw new InvalidDataException("亚斯兰武器阶表重复或越界");
				}
				if (!map.TryAdd(rule.Item, rule))
				{
					throw new InvalidDataException("亚斯兰武器规则重复");
				}
			}
			this.rules = map.ToFrozenDictionary();
		}

		public int Count => rules.Count;

		public WeaponRule? Find(uint item)
		{
			return rules.GetValueOrDefault(item);
		}

		public StageRule? Stage(uint item, byte stage)
		{
			return rules.GetValueOrDefault(item)?.Stages.FirstOrDefault(s => s.Stage == stage);
		}
	}

	/// <summary>亚斯兰进度（对应 <c>character_asrahan_library_progress</c> 的 revision/records/primeval）。</summary>
	public sealed record Progress(int Revision, int Records, int Primeval)
	{
		public static Progress Empty { get; } = new Progress(0, 0, 0);

		internal void Validate()
		{
			if (Revision < 0 || Records < 0 || Primeval < 0)
			{
				throw new InvalidDataException("亚斯兰进度计数为负");
			}
		}
	}

	/// <summary>拒绝原因（结构化；宿主映射到错误码，不抛给连接层）。</summary>
	public enum Refusal
	{
		None = 0,
		UnknownWeapon = 1,
		LevelTooLow = 2,
		StageOutOfRange = 3,
		StaleRevision = 4,
		NotEnoughMaterials = 5,
		ElementMismatch = 6,
		AlreadyMaxStage = 7,
		StaleStage = 8,
	}

	/// <summary>规则层结论：通过时带回新阶、新进度、奖励请求与属性。</summary>
	public sealed record Decision(
		bool Accepted,
		Refusal Refusal,
		AsrahanWeaponCn115.Weapon? Weapon,
		Progress Progress,
		IReadOnlyList<Cn115ContentRewards.Request> Rewards,
		AsrahanWeaponCn115.Attribute Attribute)
	{
		public static Decision Reject(Refusal refusal, Progress progress)
		{
			return new Decision(false, refusal, null, progress, Array.Empty<Cn115ContentRewards.Request>(), AsrahanWeaponCn115.Attribute.Zero);
		}
	}

	private readonly Table table;

	/// <summary>升阶消耗记录（records）与属性货币（primeval）的折算率由宿主给，本类只用它做门槛判定。</summary>
	public Cn115AsrahanWeapons(Table table)
	{
		this.table = table ?? throw new ArgumentNullException(nameof(table));
	}

	public int RuleCount => table.Count;

	/// <summary>按当前阶把属性逐阶加总（0 阶也算，若表里有该阶）。</summary>
	public AsrahanWeaponCn115.Attribute Project(uint item, byte stage)
	{
		WeaponRule rule = table.Find(item) ?? throw new InvalidDataException("亚斯兰武器无规则");
		AsrahanWeaponCn115.Attribute total = AsrahanWeaponCn115.Attribute.Zero;
		foreach (StageRule step in rule.Stages.Where(s => s.Stage <= stage).OrderBy(s => s.Stage))
		{
			total = total.Add(step.Attribute);
		}
		return total;
	}

	/// <summary>
	/// 领取武器：校验等级与系别后，产出走 <see cref="Cn115ContentRewards"/> 的请求。
	/// 不扣进度、不写库 —— 真正的扣减在宿主用 <see cref="Progress"/> + revision 做条件更新时完成。
	/// </summary>
	public Decision Acquire(uint item, AsrahanWeaponCn115.Element element, int level, Progress progress)
	{
		ArgumentNullException.ThrowIfNull(progress);
		progress.Validate();
		WeaponRule? rule = table.Find(item);
		if (rule is null)
		{
			return Decision.Reject(Refusal.UnknownWeapon, progress);
		}
		if (rule.Element != element)
		{
			return Decision.Reject(Refusal.ElementMismatch, progress);
		}
		if (level < rule.MinimumLevel)
		{
			return Decision.Reject(Refusal.LevelTooLow, progress);
		}
		if (rule.AcquireRecipe == 0)
		{
			return Decision.Reject(Refusal.UnknownWeapon, progress);
		}
		Cn115ContentRewards.Request[] rewards = new[]
		{
			new Cn115ContentRewards.Request(rule.AcquireRecipe, rule.AcquireCount == 0 ? 1 : rule.AcquireCount, "asrahan-weapon"),
		};
		AsrahanWeaponCn115.Weapon weapon = new AsrahanWeaponCn115.Weapon(item, rule.Element, 0, 0);
		AsrahanWeaponCn115.Validate(weapon);
		return new Decision(true, Refusal.None, weapon, progress, rewards, Project(item, 0));
	}

	




	public Decision Upgrade(
		AsrahanWeaponCn115.Weapon held,
		Progress progress,
		int level,
		int expectedRevision,
		IReadOnlyDictionary<uint, uint> owned,
		Dictionary<uint, uint>? consumed)
	{
		ArgumentNullException.ThrowIfNull(held);
		ArgumentNullException.ThrowIfNull(progress);
		ArgumentNullException.ThrowIfNull(owned);
		progress.Validate();
		AsrahanWeaponCn115.Validate(held);
		WeaponRule? rule = table.Find(held.Item);
		if (rule is null)
		{
			return Decision.Reject(Refusal.UnknownWeapon, progress);
		}
		if (rule.Element != held.Element)
		{
			return Decision.Reject(Refusal.ElementMismatch, progress);
		}
		if (level < rule.MinimumLevel)
		{
			return Decision.Reject(Refusal.LevelTooLow, progress);
		}
		if (progress.Revision != expectedRevision)
		{
			return Decision.Reject(Refusal.StaleRevision, progress);
		}
		if (held.Stage >= rule.MaxStage)
		{
			return Decision.Reject(Refusal.AlreadyMaxStage, progress);
		}
		byte target = checked((byte)(held.Stage + 1));
		StageRule? step = rule.Stages.FirstOrDefault(s => s.Stage == target);
		if (step is null)
		{
			return Decision.Reject(Refusal.StageOutOfRange, progress);
		}
		Dictionary<uint, uint> needs = new Dictionary<uint, uint>();
		foreach (Cost cost in step.Costs)
		{
			if (cost.Item == 0 || cost.Count == 0)
			{
				return Decision.Reject(Refusal.UnknownWeapon, progress);
			}
			needs[cost.Item] = needs.TryGetValue(cost.Item, out uint have) ? checked(have + cost.Count) : cost.Count;
		}
		foreach (KeyValuePair<uint, uint> need in needs)
		{
			if (owned.GetValueOrDefault(need.Key) < need.Value)
			{
				return Decision.Reject(Refusal.NotEnoughMaterials, progress);
			}
		}
		if (consumed is not null)
		{
			foreach (KeyValuePair<uint, uint> need in needs)
			{
				consumed[need.Key] = need.Value;
			}
		}
		AsrahanWeaponCn115.Weapon upgraded = held with { Stage = target };
		Progress next = progress with { Revision = checked(progress.Revision + 1) };
		return new Decision(true, Refusal.None, upgraded, next, Array.Empty<Cn115ContentRewards.Request>(), Project(held.Item, target));
	}
}

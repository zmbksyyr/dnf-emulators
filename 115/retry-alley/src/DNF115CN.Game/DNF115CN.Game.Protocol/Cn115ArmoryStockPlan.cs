using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;





































public sealed class Cn115ArmoryStockPlan
{
	private readonly PvfEquipmentArmory armory;

	private readonly Func<uint, PvfContentRecord?> source;


	public Cn115ArmoryStockPlan(PvfEquipmentArmory armory, Func<uint, PvfContentRecord?> source)
	{
		this.armory = armory ?? throw new ArgumentNullException(nameof(armory));
		this.source = source ?? throw new ArgumentNullException(nameof(source));
		Dictionary<uint, uint> plan = new Dictionary<uint, uint>();
		List<uint> missing = new List<uint>();
		foreach (ArmoryItemRecord item in armory.Initial)
		{
			if (item.Item == 0 || item.Quantity == 0)
			{
				throw new InvalidDataException($"Armory initial stock has an empty entry ({item.Item} x {item.Quantity})");
			}
			if (plan.ContainsKey(item.Item))
			{
				throw new InvalidDataException($"Armory initial stock lists item {item.Item} twice");
			}
			PvfContentRecord? content = this.source(item.Item);
			if (content == null)
			{
				// PVF 里给了初始库存却没给物品定义 —— 这是 PVF 自身不一致，记下来供调用方决策，不猜。
				missing.Add(item.Item);
				continue;
			}
			uint cap = armory.Maximum(content);
			if (cap == 0)
			{
				throw new InvalidDataException($"Armory item {item.Item} is in the initial stock but has no journal cap");
			}
			if (item.Quantity > cap)
			{
				throw new InvalidDataException($"Armory initial stock {item.Item} x {item.Quantity} exceeds its journal cap {cap}");
			}
			plan.Add(item.Item, item.Quantity);
		}
		Targets = plan;
		MissingDefinitions = missing.ToArray();
	}

	/// <summary>物品 → 目标库存（已按分类上限夹过，且只含 PVF 给出了物品定义的条目）。</summary>
	public IReadOnlyDictionary<uint, uint> Targets { get; }

	/// <summary>PVF <c>initial</c> 里有、但 PVF 物品表里查不到定义的物品（构造期已记录）。</summary>
	public IReadOnlyList<uint> MissingDefinitions { get; }

	/// <summary>按角色当前库存算出补货计划。</summary>
	public Plan Build(IReadOnlyList<ArmoryItemRecord> current)
	{
		ArgumentNullException.ThrowIfNull(current);
		Dictionary<uint, uint> held = new Dictionary<uint, uint>();
		foreach (ArmoryItemRecord item in current)
		{
			if (held.ContainsKey(item.Item))
			{
				throw new InvalidDataException($"Armory state lists item {item.Item} twice");
			}
			held.Add(item.Item, item.Quantity);
		}
		List<Step> steps = new List<Step>();
		foreach (KeyValuePair<uint, uint> target in Targets.OrderBy(pair => pair.Key))
		{
			uint have = held.TryGetValue(target.Key, out uint quantity) ? quantity : 0u;
			long delta = (long)target.Value - (long)have;
			steps.Add(new Step(target.Key, have, target.Value, delta, armory.Maximum(source(target.Key)!)));
		}
		uint[] unlisted = held.Keys.Where(item => !armory.Contains(item) && !Targets.ContainsKey(item)).Order().ToArray();
		return new Plan(steps.ToArray(), unlisted, MissingDefinitions);
	}

	/// <summary>单件上限（PVF journal 的 (装备类型, 稀有度) 上限）；不在军械清单里返回 0。</summary>
	public uint Cap(uint item)
	{
		PvfContentRecord? content = source(item) ?? throw new InvalidDataException($"Item {item} is not in the PVF item table");
		return armory.Maximum(content);
	}

	/// <summary>一件补货动作。<see cref="Delta"/> 为正表示要补，为 0 表示已达标，为负表示已超目标（本模块不建议回收）。</summary>
	public sealed record Step(uint Item, uint Current, uint Target, long Delta, uint Cap)
	{
		public bool NeedsRestock => Delta > 0;
	}

	/// <summary>整份计划。</summary>
	public sealed record Plan(IReadOnlyList<Step> Steps, uint[] Unlisted, IReadOnlyList<uint> MissingDefinitions)
	{
		/// <summary>需要补的总件数。</summary>
		public long RestockTotal => Steps.Sum(step => step.Delta > 0 ? step.Delta : 0L);

		/// <summary>需要补的物品数。</summary>
		public int RestockItems => Steps.Count(step => step.NeedsRestock);

		/// <summary>是否无需补货（清单外物品不影响达标判定，它们只做提示）。</summary>
		public bool Satisfied => RestockTotal == 0L;
	}
}

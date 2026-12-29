using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115GmWeiyang
{
	private readonly PvfWeiyangCatalog catalog;

	private readonly PvfWeiyangRewardCatalog rewards;

	private readonly PvfWeiyangCompoundOutcomeCatalog outputs;

	private readonly PvfWeiyangOddCatalog odds;

	private readonly PvfWeiyangCompassCatalog compass;

	private readonly PvfWeiyangFusionCatalog fusion;

	private readonly Cn115Inventory inventory;

	private readonly SqliteInventoryStore store;

	private readonly Cn115WeiyangInstances instances;

	private readonly byte[] tail;

	private static readonly Dictionary<string, string> EffectNames = new Dictionary<string, string>
	{
		["HP"] = "怪物生命值",
		["Attack"] = "怪物攻击力",
		["Defense"] = "怪物防御力",
		["Speed"] = "怪物速度",
		["OddAdditionalDrop"] = "玉类追加掉落",
		["CompassAdditionalDrop"] = "司南追加掉落",
		["PartyCompassAdditionalDrop"] = "组队司南碎片追加掉落",
		["AddVillainFirst"] = "增加恶徒（第一类）",
		["AddVillainSecond"] = "增加恶徒（第二类）",
		["AddVillainThrid"] = "增加恶徒（第三类）",
		["AddVillainFourth"] = "增加恶徒（第四类）",
		["MonsterCount"] = "怪物数量",
		["FollowerCount"] = "精英怪物数量",
		["MonsterHp"] = "怪物生命值",
		["MonsterAttackSpeed"] = "怪物攻击速度",
		["MonsterMoveSpeed"] = "怪物移动速度",
		["MonsterCritical"] = "怪物暴击率",
		["MonsterCriticalDamageRate"] = "怪物暴击伤害",
		["MonsterCriticalTolerance"] = "怪物暴击抗性",
		["MonsterElementAttackAdd"] = "怪物属性攻击",
		["MonsterElementToleranceDark"] = "怪物暗属性抗性",
		["MonsterElementToleranceFire"] = "怪物火属性抗性",
		["MonsterElementToleranceLight"] = "怪物光属性抗性",
		["MonsterElementToleranceWater"] = "怪物冰属性抗性",
		["MonsterEquipmentMagicalAttack"] = "怪物魔法攻击力",
		["MonsterEquipmentPhysicalAttack"] = "怪物物理攻击力",
		["MonsterEquipmentMagicalDefense"] = "怪物魔法防御力",
		["MonsterEquipmentPhysicalDefense"] = "怪物物理防御力",
		["MonsterHitRate"] = "怪物命中率",
		["MonsterHoldImmuneTimeRate"] = "怪物控制免疫时间",
		["MonsterToleranceAllAdd"] = "怪物异常状态抗性",
		["MonsterToleranceStuckAdd"] = "怪物回避率",
		["CharacterHpMax"] = "角色生命值上限",
		["CharacterMpMax"] = "角色魔法值上限",
		["LimitMemberCoinLimit"] = "复活币额度",
		["UsableStackable"] = "消耗品使用额度",
		["SummonPassiveObject"] = "场景效果",
		["Appendage"] = "附加状态",
		["None"] = "无效果"
	};

	private static readonly Dictionary<string, string> OddNames = new Dictionary<string, string>
	{
		["all add absolute damage amplify"] = "附加伤害增幅",
		["dark add absolute damage amplify"] = "暗属性附加伤害增幅",
		["light add absolute damage amplify"] = "光属性附加伤害增幅",
		["fire add absolute damage amplify"] = "火属性附加伤害增幅",
		["water add absolute damage amplify"] = "冰属性附加伤害增幅",
		["skill attack bonus amplify"] = "技能攻击力增幅",
		["increase critical damage amplify"] = "暴击伤害增幅",
		["increase damage amplify"] = "伤害增加增幅",
		["all attack bonus amplify"] = "最终伤害增幅",
		["physical_magical attack amplify"] = "物理、魔法攻击力增幅",
		["equipment attack amplify"] = "装备攻击力增幅",
		["all elemental attack amplify"] = "所有属性强化增幅",
		["buffer buff status"] = "增益技能力智",
		["buffer buff status rate"] = "增益技能力智增幅",
		["buffer buff equipment damage"] = "增益技能攻击力",
		["buffer buff equipment damage rate"] = "增益技能攻击力增幅",
		["buffer awaken status"] = "觉醒力智",
		["buffer awaken status rate"] = "觉醒力智增幅",
		["hp max"] = "生命值上限",
		["mp max"] = "魔法值上限",
		["physical defence"] = "物理防御力",
		["magical defence"] = "魔法防御力",
		["physical critical"] = "物理暴击率",
		["magical critical"] = "魔法暴击率",
		["dark element defence"] = "暗属性抗性",
		["light element defence"] = "光属性抗性",
		["fire element defence"] = "火属性抗性",
		["water element defence"] = "冰属性抗性",
		["speed"] = "速度",
		["avoid"] = "回避率",
		["stuck"] = "命中率",
		["jump"] = "跳跃力",
		["hp regen"] = "生命值恢复",
		["mp regen"] = "魔法值恢复",
		["dark element"] = "暗属性强化",
		["light element"] = "光属性强化",
		["fire element"] = "火属性强化",
		["water element"] = "冰属性强化",
		["awaken skill 1 level skill up"] = "一次觉醒技能等级",
		["awaken skill 2 level skill up"] = "二次觉醒技能等级",
		["awaken skill 3 level skill up"] = "三次觉醒技能等级",
		["inventory max weight"] = "负重上限",
		["add critical resist"] = "暴击抗性",
		["all attack bonus"] = "最终伤害",
		["equipment attack"] = "装备攻击力",
		["physical_magical attack"] = "物理、魔法攻击力",
		["skill attack bonus"] = "技能攻击力",
		["increase damage"] = "伤害增加",
		["increase critical damage"] = "暴击伤害",
		["add damage by back attack"] = "背击伤害",
		["add damage by counter"] = "破招伤害",
		["add damage by beast"] = "对野兽伤害",
		["add damage by devil"] = "对恶魔族伤害",
		["add damage by human"] = "对类人族伤害",
		["add damage by organic"] = "对组合体伤害",
		["add damage by spirit"] = "对精灵族伤害",
		["add damage by undead"] = "对不死族伤害",
		["add damage by oddpower"] = "玉荣力伤害加成",
		["aura add all attack bonus rate"] = "光环伤害加成",
		["aura magical defence"] = "光环魔法防御力",
		["aura physical defence"] = "光环物理防御力",
		["decrease dark resist"] = "降低暗属性抗性",
		["decrease fire resist"] = "降低火属性抗性",
		["decrease light resist"] = "降低光属性抗性",
		["decrease water resist"] = "降低冰属性抗性",
		["decrease magical damage reduce"] = "魔法减伤降低",
		["decrease physical damage reduce"] = "物理减伤降低",
		["dual hpmax magicaldefence"] = "生命值与魔法防御力",
		["dual hpmax physicaldefence"] = "生命值与物理防御力",
		["dochel power"] = "饕餮之力",
		["dool power"] = "梼杌之力",
		["gunggi power"] = "穷奇之力",
		["hondon power"] = "混沌之力",
		["hold immune"] = "控制免疫",
		["super armor"] = "霸体"
	};

	public object Catalog { get; }

	public Cn115GmWeiyang(PvfGameContent content, Cn115Inventory inventory, SqliteInventoryStore store, string compassTailHex)
	{
		Cn115GmWeiyang cn115GmWeiyang = this;
		this.inventory = inventory;
		this.store = store;
		catalog = new PvfWeiyangCatalog(content.Weiyang);
		rewards = new PvfWeiyangRewardCatalog(catalog);
		outputs = new PvfWeiyangCompoundOutcomeCatalog(catalog);
		fusion = new PvfWeiyangFusionCatalog(catalog);
		odds = new PvfWeiyangOddCatalog(catalog.Rule("odddata.etc").GetProperty("tokens"));
		compass = new PvfWeiyangCompassCatalog(catalog.Rule("miangdevilpalaceinstancebuff.etc").GetProperty("tokens"));
		instances = new Cn115WeiyangInstances(inventory, odds);
		tail = Convert.FromHexString(compassTailHex);
		if (tail.Length != 8)
		{
			throw new InvalidDataException("司南实例模板必须包含八字节尾部。");
		}
		PvfStringTable strings = new PvfStringTable(content.Documents);
		IReadOnlyDictionary<long, (string Name, string Kind)> names = content.Items.ItemNames(catalog.Routes.Keys.Select((Func<int, long>)((int i) => i)).Concat(outputs.Real.Concat(outputs.Virtual).Select((Func<PvfWeiyangCompoundOutcomeCatalog.Odd, long>)((PvfWeiyangCompoundOutcomeCatalog.Odd i) => i.Item))).Distinct()
			.ToArray());
		Catalog = new
		{
			Compasses = (from p in catalog.Routes
				orderby p.Value.Floor.Number, p.Key
				select new
				{
					Item = p.Key,
					Name = Name((uint)p.Key),
					Floor = p.Value.Floor.Number,
					Ticket = cn115GmWeiyang.Ticket(p.Key),
					RequiredPower = p.Value.Floor.RequiredOddPower,
					OptionCount = p.Value.Floor.OptionCount,
					Groups = (from g in cn115GmWeiyang.rewards.Floors[p.Value.Floor.Number].Compasses
						where g.RawWeight > 0
						select g.Choices.Where((PvfWeiyangRewardCatalog.CompassChoice c) => c.RawWeight > 0).Select((Func<PvfWeiyangRewardCatalog.CompassChoice, int>)((PvfWeiyangRewardCatalog.CompassChoice c) => c.Option)).ToArray()).ToArray(),
					Additional = ((IEnumerable<byte>)cn115GmWeiyang.Additional(p.Key)).Select((Func<byte, int>)((byte id) => id)).ToArray()
				}).ToArray(),
			Odds = outputs.Real.Select((PvfWeiyangCompoundOutcomeCatalog.Odd o) => OddItem(o, "real")).Concat(outputs.Virtual.Select((PvfWeiyangCompoundOutcomeCatalog.Odd o) => OddItem(o, "virtual"))).ToArray(),
			OddOptions = odds.Real.Values.Concat(odds.Virtual.Values).Select(OddOption).ToArray(),
			CompassOptions = compass.Rules.Values.Select((PvfWeiyangCompassCatalog.Rule r) => new
			{
				Id = r.Id,
				Label = string.Join("；", r.Effects.Select(EffectLabel))
			}).ToArray(),
			MaximumCount = 9
		};
		string Name(uint item)
		{
			PvfStringTable pvfStringTable = strings;
			string text;
			if (names.TryGetValue(item, out (string, string) value))
			{
				(text, _) = value;
			}
			else
			{
				text = item.ToString();
			}
			return pvfStringTable.Expand(text);
		}
		object OddItem(PvfWeiyangCompoundOutcomeCatalog.Odd o, string kind)
		{
			return new
			{
				Kind = kind,
				Item = o.Item,
				Name = Name(o.Item),
				Rarity = Rarity(o.Item),
				Trade = o.Trade,
				Options = o.Options,
				Colors = (from i in Enumerable.Range(0, o.Options)
					select Color((!(kind == "real")) ? o.Mounts[i] : PvfWeiyangOddCatalog.Mount.Real)).ToArray()
			};
			string Rarity(uint item)
			{
				return strings.Find(20, "common_rarity_" + PvfNpcShopCatalog.Scalar(inventory.Equipment(item), "[rarity]")) ?? "";
			}
		}
		static object OddOption(PvfWeiyangOddCatalog.Rule r)
		{
			return new
			{
				Id = r.Id,
				Label = OddLabel(r.Name),
				Color = Color(r.Color),
				Minimum = r.Minimum,
				Maximum = r.Maximum
			};
		}
	}

	public bool HasCompassRoute(uint item) =>
		item <= int.MaxValue && catalog.Routes.ContainsKey((int)item);

	private string Ticket(int item)
	{
		PvfWeiyangCatalog.Dungeon dungeon = catalog.Dungeons[catalog.Routes[item].Route.Dungeon];
		string type = dungeon.Type;
		if (!(type == "miang devil palace special"))
		{
			if (type == "miang devil palace damaged")
			{
				return "damaged";
			}
			return (dungeon.PartyLimit == 1) ? "single" : "party";
		}
		return "trial";
	}

	private byte[] Additional(int item)
	{
		string text = Ticket(item);
		if (!(text == "single"))
		{
			if (text == "party")
			{
				return fusion.PartyAdditionalOptions;
			}
			return Array.Empty<byte>();
		}
		return fusion.SingleAdditionalOptions;
	}

	private static string Color(PvfWeiyangOddCatalog.Mount color)
	{
		return color.ToString().ToLowerInvariant();
	}

	public MailAttachment[] Plan(GmWeiyangItem request)
	{
		int count = request.Count;
		if ((count < 1 || count > 9) ? true : false)
		{
			throw new ArgumentException("每批可发放1～9件。");
		}
		byte[] state;
		if (request.Kind == "compass")
		{
			if (catalog.Routes.TryGetValue(checked((int)request.Item), out (PvfWeiyangCatalog.Floor, PvfWeiyangCatalog.Route) value) && !(request.Trade != ""))
			{
				WeiyangOddCn115.Option[] oddOptions = request.OddOptions;
				if (oddOptions == null || oddOptions.Length <= 0)
				{
					byte[] array;
					byte[] array2;
					checked
					{
						array = (request.CompassOptions ?? Array.Empty<int>()).Select((int id) => (byte)id).ToArray();
						array2 = (request.AdditionalOptions ?? Array.Empty<int>()).Select((int id) => (byte)id).ToArray();
					}
					if (!AcceptCompassCounts((int)request.Item, value.Item1.OptionCount, array.Length, array2))
					{
						throw new ArgumentException("司南属性数量或追加属性不符合当前票型。");
					}
					PvfWeiyangRewardCatalog.CompassGroup[] array3 = rewards.Floors[value.Item1.Number].Compasses.Where((PvfWeiyangRewardCatalog.CompassGroup g) => g.RawWeight > 0).ToArray();
					HashSet<int> hashSet = new HashSet<int>();
					byte[] array4 = array;
					foreach (byte option in array4)
					{
						int num = Array.FindIndex(array3, (PvfWeiyangRewardCatalog.CompassGroup g) => g.Choices.Any((PvfWeiyangRewardCatalog.CompassChoice c) => c.Option == option && c.RawWeight > 0));
						if (option == 0 || num < 0 || !hashSet.Add(num))
						{
							throw new ArgumentException("普通属性必须来自本阶司南的不同属性组。");
						}
					}
					state = inventory.NewGroundState(request.Item, 1u);
					Array.Clear(state, 128, 16);
					array.CopyTo(state, 128);
					array2.CopyTo(state, 128 + array.Length);
					tail.CopyTo(state, 136);
					var route = catalog.Dungeons[value.Item2.Dungeon];
					var population = PvfWeiyangPopulation.Read(catalog.Scripts.GetProperty(route.Path).GetProperty("tokens"));
					state[136] = checked((byte)population.FollowerCountFor(state.AsSpan(128, 8), compass));
					state[137] = checked((byte)population.CommonCount);
					goto IL_03ae;
				}
			}
			throw new ArgumentException("请选择当前可用的司南。");
		}
		string kind = request.Kind;
		if ((kind == "real" || kind == "virtual") ? true : false)
		{
			int[] compassOptions = request.CompassOptions;
			if (compassOptions == null || compassOptions.Length <= 0)
			{
				compassOptions = request.AdditionalOptions;
				if (compassOptions == null || compassOptions.Length <= 0)
				{
					PvfWeiyangCompoundOutcomeCatalog.Odd result = ((request.Kind == "real") ? outputs.Real : outputs.Virtual).SingleOrDefault((PvfWeiyangCompoundOutcomeCatalog.Odd o) => o.Item == request.Item && o.Trade == request.Trade) ?? throw new ArgumentException("该物品不支持所选交易状态。");
					state = instances.Odd(result, (short)((!(request.Kind == "real")) ? 100 : 0), request.OddOptions ?? Array.Empty<WeiyangOddCn115.Option>(), 999999999u).State;
					goto IL_03ae;
				}
			}
		}
		throw new ArgumentException("请选择辟邪玉或玉荣及对应词条。");
		IL_03ae:
		return (from _ in Enumerable.Range(0, request.Count)
			select new MailAttachment(request.Item, 1u, state.ToArray(), Array.Empty<byte>(), Array.Empty<byte>())).ToArray();
	}

	public bool Send(long account, long character, Guid requestId, GmWeiyangItem item)
	{
		MailAttachment[] attachments = Plan(item);
		long num = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
		return store.QueueMail(account, character, requestId, "GM", attachments, num, num + 2592000);
	}

	private static string EffectLabel(PvfWeiyangCompassCatalog.Effect e)
	{
		return (EffectNames.GetValueOrDefault(e.Kind) ?? e.Kind) + " " + e.Value + ((e.Parameter == 0) ? "" : ("（" + e.Parameter + "）"));
	}

	private static string OddLabel(string name)
	{
		if (OddNames.TryGetValue(name, out string value))
		{
			return value;
		}
		string[] array = new string[13]
		{
			"bleeding", "blind", "burn", "confuse", "curse", "freeze", "hold", "lightning", "poison", "sleep",
			"slow", "stone", "stun"
		};
		string[] array2 = new string[13]
		{
			"出血", "失明", "灼伤", "混乱", "诅咒", "冰冻", "束缚", "感电", "中毒", "睡眠",
			"减速", "石化", "眩晕"
		};
		for (int i = 0; i < array.Length; i++)
		{
			if (name == "add damage by " + array[i])
			{
				return "对" + array2[i] + "敌人的伤害";
			}
			if (name == "add " + array[i])
			{
				return "附加" + array2[i] + "效果";
			}
			if (name == "add " + array[i] + " resist")
			{
				return array2[i] + "抗性";
			}
			if (name == "decrease " + array[i])
			{
				return array2[i] + "持续时间减少";
			}
		}
		if (name.EndsWith(" skill level up", StringComparison.Ordinal))
		{
			return "Lv." + name.Substring(0, name.Length - 15).Replace('_', '～') + " 技能等级";
		}
		return name;
	}
}

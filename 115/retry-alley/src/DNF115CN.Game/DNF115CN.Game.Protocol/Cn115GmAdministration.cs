using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115GmAdministration(SqliteCharacterStore characters, SqliteInventoryStore items, SqliteCashShopStore cash, PvfQuestRewards? rewards = null, PvfQuestChain? chain = null, IProtocolLog? log = null)
{
	public const byte MaximumLevel = 150;

	private static readonly string[] StatNames = new string[19]
	{
		"生命上限", "魔力上限", "物理攻击", "物理防御", "魔法攻击", "魔法防御", "火抗", "冰抗", "暗抗", "光抗",
		"负重上限", "生命恢复", "魔力恢复", "移动速度", "攻击速度", "施放速度", "硬直", "跳跃力", "重量"
	};

	public bool HasExperienceTable => rewards != null;

	public bool HasQuestChain => chain != null;

	public PvfExplorerClubCatalog? Club { get; init; }
    public PvfOathSelectionCatalog? Oath { get; init; }
    public PvfExpertUpgradeRules? ExpertLevels { get; init; }
    public PvfExpertJobCatalog? Experts { get; init; }

    public SqliteGmStore? Operations { get; init; }

	public PvfSkillCatalog? SkillCatalog { get; init; }

	public SqliteSkillStore? SkillPreferences { get; init; }

	public PvfContentStore? Content { get; init; }

	public Cn115BootstrapOptions? Bootstrap { get; init; }

	public PvfStringTable? Strings { get; init; }

	private SqliteGmStore Store => Operations ?? throw new InvalidDataException("GM事务未启用。");

	public Cn115Storage? Storage { get; init; }

	public Func<IReadOnlyCollection<uint>, IReadOnlyDictionary<uint, string>>? StorageNames { get; init; }

	public Cn115Skills? Skills { get; init; }

	public Cn115BlackDiamond? BlackDiamond { get; init; }

	private void Record(string action, string detail)
	{
		log?.Write(ProtocolLogLevel.Info, "GM", action + " " + detail);
	}

	public GmWriteResult SetLevel(long account, long character, int level)
	{
		if (rewards == null)
		{
			return GmWriteResult.Fail("经验表未加载，无法换算等级对应的经验。");
		}
		if ((level < 1 || level > 150) ? true : false)
		{
			return GmWriteResult.Fail($"等级必须在 1 到 {150} 之间。");
		}
		long experience = ((level == 1) ? 0 : checked(rewards.MaximumExperience((byte)(level - 1)) + 1));
		CharacterRecord characterRecord = characters.SetProgress(account, character, (byte)level, experience);
		if ((object)characterRecord == null)
		{
			return GmWriteResult.Fail("角色不存在，或不属于这个账号。");
		}
		Record("level", $"account={account} character={character} level={characterRecord.Level} experience={characterRecord.Experience}");
		return GmWriteResult.Done(new { characterRecord.Level, characterRecord.Experience });
	}

	public GmWriteResult SetGold(long account, long character, long gold)
	{
		if ((gold < 0 || gold > uint.MaxValue) ? true : false)
		{
			return GmWriteResult.Fail("金币必须在 0 到 4294967295 之间。");
		}
		if (!items.SetGold(account, character, gold))
		{
			return GmWriteResult.Fail("角色不存在，或不属于这个账号。");
		}
		Record("gold", $"account={account} character={character} gold={gold}");
		return GmWriteResult.Done(new
		{
			Gold = gold
		});
	}

	public GmWriteResult CreditCash(long account, int amount, Guid requestId)
	{
		if ((amount <= 0 || amount > 100000000) ? true : false)
		{
			return GmWriteResult.Fail("充值点券必须在 1 到 100000000 之间。");
		}
		if (requestId == Guid.Empty)
		{
			return GmWriteResult.Fail("缺少请求 ID。");
		}
		CashShopResult cashShopResult = cash.CreditOnce(account, $"gm:{requestId:N}", amount);
		CashShopStatus status = cashShopResult.Status;
		if ((uint)status > 1u)
		{
			return GmWriteResult.Fail($"充值被拒绝：{cashShopResult.Status}");
		}
		Record("cash", $"account={account} amount={amount} status={cashShopResult.Status} balance={cashShopResult.Balance}");
		return GmWriteResult.Done(new
		{
			Balance = cashShopResult.Balance,
			Replayed = (cashShopResult.Status == CashShopStatus.Replayed)
		});
	}

	public GmWriteResult SetSharedMaterial(long account, uint item, long count)
	{
		if (!SqliteAccountMaterialStore.Contains(item))
		{
			return GmWriteResult.Fail($"{item} 不是已确认的 17 类共享材料。");
		}
		if ((count < 0 || count > int.MaxValue) ? true : false)
		{
			return GmWriteResult.Fail("数量必须在 0 到 2147483647 之间。");
		}
		if (!items.SetSharedMaterial(account, item, (uint)count))
		{
			return GmWriteResult.Fail("账号不存在。");
		}
		Record("material", $"account={account} item={item} count={count}");
		return GmWriteResult.Done(new
		{
			Item = item,
			Count = count
		});
	}

	public GmWriteResult CancelMail(long account, long character, IReadOnlyList<long> ids)
	{
		if (ids.Count == 0)
		{
			return GmWriteResult.Fail("没有选择邮件。");
		}
		if (ids.Count > 100)
		{
			return GmWriteResult.Fail("一次最多撤销 100 封。");
		}
		int num = items.CancelMailBatch(account, character, ids);
		Record("mail-cancel", $"account={account} character={character} requested={ids.Count} cancelled={num}");
		return GmWriteResult.Done(new
		{
			Cancelled = num,
			Requested = ids.Count
		});
	}

	public GmWriteResult CancelAllPendingMail(long account, long character)
	{
		IReadOnlyList<long> readOnlyList = items.PendingMail(account, character, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
		if (readOnlyList.Count == 0)
		{
			return GmWriteResult.Done(new
			{
				Cancelled = 0,
				Requested = 0
			});
		}
		return CancelMail(account, character, readOnlyList);
	}

	public GmWriteResult AcceptQuest(long account, long character, ushort quest)
	{
		if (chain == null)
		{
			return GmWriteResult.Fail("任务链配置未加载。");
		}
		CharacterRecord characterRecord = characters.Find(account, character);
		if ((object)characterRecord == null)
		{
			return GmWriteResult.Fail("角色不存在，或不属于这个账号。");
		}
		IReadOnlyList<uint> readOnlyList = characters.CompletedQuests(account, character);
		if (readOnlyList.Contains(quest))
		{
			return GmWriteResult.Fail("这个任务已经完成了。");
		}
		if (!chain.Supports(quest))
		{
			return GmWriteResult.Fail("当前任务目标尚未接入，请选择已实现目标的任务。");
		}
		if (!chain.CanAccept(characterRecord, quest, readOnlyList, characters.ActiveQuests(account, character)))
		{
			return GmWriteResult.Fail("PVF 准入条件不满足：职业、序章、等级区间、冲突或前置任务未达成。");
		}
		if (!characters.AcceptQuest(account, character, quest, chain.InitialRemaining(quest)))
		{
			return GmWriteResult.Fail("接受失败：需等级≥2、已完成序章且任务栏未满（30）。");
		}
		Record("quest-accept", $"account={account} character={character} quest={quest}");
		return GmWriteResult.Done(new
		{
			Quest = quest
		});
	}

	public GmWriteResult MarkQuestReady(long account, long character, ushort quest)
	{
		if (!characters.CompleteQuestObjective(account, character, quest))
		{
			return GmWriteResult.Fail("这个任务不在进行中，或者已经完成。");
		}
		Record("quest-ready", $"account={account} character={character} quest={quest}");
		return GmWriteResult.Done(new
		{
			Quest = quest
		});
	}

	private int MaximumAdditionalSp(GmSnapshot snapshot)
	{
		if (SkillCatalog != null)
		{
			return Math.Max(0, 65535 - SkillCatalog.TotalSp(150) - snapshot.SpBonus);
		}
		return 0;
	}

	private int MaximumAdditionalCustomization(GmSnapshot snapshot)
	{
		if (Bootstrap != null && Cn115Skills.CustomizationUnlocked(snapshot.Character))
		{
			return Math.Max(0, int.MaxValue - Bootstrap.SkillCustomizationPoints - snapshot.CustomizationBonus);
		}
		return 0;
	}

	public object Progression(long account, long character)
	{
		GmSnapshot gmSnapshot = Store.Snapshot(account, character);
		PvfSkillCatalog.Profession p = SkillCatalog?.For(gmSnapshot.Character.Job);
		IReadOnlyList<ushort> mainQuests = chain?.PastStoryCompletion(gmSnapshot.Character, gmSnapshot.Completed, gmSnapshot.Active, includeCurrentLevel: true) ?? Array.Empty<ushort>();
		return new
		{
			Revision = gmSnapshot.Revision,
			Character = gmSnapshot.Character,
			Profile = gmSnapshot.Profile,
            ExplorerLevel = Club?.Project(checked(gmSnapshot.Profile!.Natural + gmSnapshot.Profile.Extra)).Level,
            ExplorerFloor = Club?.Project(gmSnapshot.Profile!.Natural).Level,
            ExplorerMax = Club?.MaximumLevel,
            ExpertMax = ExpertLevels?.AllowedLevel(ExpertJobCn115.Enchant, uint.MaxValue, gmSnapshot.Character.Level),
            OathOptions = gmSnapshot.Character.Level >= 115 ? Oath?.Options(gmSnapshot.Profile!.OathItem) : Array.Empty<uint>(),
            OathDefault = Oath?.Default(gmSnapshot.Profile!.OathItem),
            SpBonus = gmSnapshot.SpBonus,
			CustomizationBonus = gmSnapshot.CustomizationBonus,
			SkillPreferences = SkillPreferences?.Saved(account, character)?.Select(delegate(SkillPageRecord page, int index)
			{
				var commands = page.Commands?.Select((KeyValuePair<ushort, byte[]> c) => new
				{
					Skill = c.Key,
					Tokens = ((IEnumerable<byte>)c.Value).Select((Func<byte, int>)((byte b) => b)).ToArray()
				});
				byte[] preset = page.Preset;
				return new
				{
					Page = index,
					Commands = commands,
					Preset = ((preset != null) ? new
					{
						Delay = BinaryPrimitives.ReadUInt16LittleEndian(preset),
						Skills = Enumerable.Range(0, 4).Select((Func<int, int>)((int i) => BinaryPrimitives.ReadInt16LittleEndian(preset.AsSpan(2 + i * 2)))).ToArray()
					} : null)
				};
			}),
			BaseSp = SkillCatalog?.TotalSp(gmSnapshot.Character.Level),
			MainQuests = mainQuests,
			Growths = p?.Growths.Where((int g) => g <= p.MaxGrowth).Select((int g) => new
			{
				Value = g,
				Name = GrowthName(p.Job, g),
				Awakenings = new int[1].Concat(p.AwakeningStages[g])
			}),
			Unlock = (byte)19,
			BaseStats = PvfCharacterStats.Default.Calculate(gmSnapshot.Character.Job, gmSnapshot.Character.Growth, gmSnapshot.Character.Level).Select((long value, int index) => new
			{
				Name = StatNames[index],
				Value = (decimal)value / 10m
			})
		};
	}

	public object[] ProfessionNames()
	{
		return ((IEnumerable<PvfSkillCatalog.Profession>)SkillCatalog?.Professions).Select((Func<PvfSkillCatalog.Profession, object>)((PvfSkillCatalog.Profession p) => new
		{
			Job = p.Job,
			Name = GrowthName(p.Job, 0)
		})).ToArray() ?? Array.Empty<object>();
	}

	private string GrowthName(byte job, int growth)
	{
		PvfGameContent current = PvfGameContent.Current;
		if (current != null)
		{
			PvfToken[] character = current.ProfessionSources().Single((PvfGameContent.ProfessionSource p) => p.Job == job).Character;
			int num = Array.FindIndex(character, (PvfToken t) => t.Text == "[growtype name]");
			if (num >= 0)
			{
				PvfToken[] array = (from t in character.Skip(num + 1).TakeWhile((PvfToken t) => t.Kind != 3)
					where t.Text != null
					select t).ToArray();
				if (growth < array.Length)
				{
					return Strings?.Expand(array[growth].Text) ?? array[growth].Text;
				}
			}
		}
		if (growth != 0)
		{
			return $"转职 {growth}";
		}
		return "基础职业";
	}

	public GmWriteResult ApplyProgression(long character, string action, GmProgressionRequest request)
	{
		try
		{
			GmReceipt gmReceipt = Store.Apply(request.AccountId, character, request.RequestId, request.Revision ?? "", action,
                action is "name" or "expertjob" or "oath" or "progress" or "honor" or "guild-honor"
                    ? (object)new { request.Value, request.Name, request.Job, request.Item, request.Choice }
                    : new { request.Value, request.Awakening, request.Instances, request.MailIds }, (GmSnapshot s) => Plan(s, action, request));
			Record(action, $"account={request.AccountId} character={character} request={request.RequestId:N} replay={gmReceipt.Replayed}");
			return GmWriteResult.Done(gmReceipt);
		}
		catch (Exception ex) when (((ex is ArgumentException || ex is InvalidDataException || ex is OverflowException) ? 1 : 0) != 0)
		{
			return GmWriteResult.Fail(ex.Message);
		}
	}

	private GmChange Plan(GmSnapshot s, string action, GmProgressionRequest r)
	{
		switch (action)
		{
		case "name":
            {
                var name = r.Name ?? "";
                if (name.Length is < 1 or > 12 || name.Trim() != name || name.Any(char.IsControl))
                    throw new InvalidDataException("请输入符合命名规则的角色名。");
                var gbk = System.Text.Encoding.GetEncoding(936, System.Text.EncoderFallback.ExceptionFallback, System.Text.DecoderFallback.ExceptionFallback);
                var bytes = gbk.GetBytes(name);
                if (Handlers.Cn115NameCheckHandler.DecodeName(bytes) != name || !PvfRenamePolicy.Live.Accept(name, bytes, 12)
                    || string.Equals(name, s.Character.Name, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("重名或不符合当前命名规则，最多 12 字节。");
                return new GmChange(Profile: new(action, Name: name, Bytes: bytes, Reservation: PvfRenamePolicy.Live.ReleaseSeconds));
            }
            case "expertjob":
            {
                if (r.Job is < 1 or > 4 || ExpertLevels == null || s.Profile!.ShopOpen) throw new InvalidDataException("请选择有效副职业并先关闭店铺。");
                var job = (ExpertJobCn115)r.Job;
                var def = Experts?.Find(job) ?? throw new InvalidDataException("副职业定义未加载。");
                long xp = ExpertLevels.MinimumExperience(job, r.Value);
                if (ExpertLevels.AllowedLevel(job, xp, s.Character.Level) != r.Value) throw new InvalidDataException("角色等级未达到副职业升级条件。");
                if (s.Profile.Job == r.Job && s.Profile.ExpertLevel == r.Value) xp = s.Profile.ExpertExperience;
                int? cap = Cn115ExpertStores.HasMachine(job) ? def.RepairAt(r.Value)?.Maximum ?? throw new InvalidDataException("缺少机器等级配置。") : null;
                return new GmChange(Profile: new(action, r.Value, r.Job, xp, MaxDurability: cap));
            }
            case "oath":
                if (s.Character.Level < 115 || r.Item == 0 || s.Profile!.OathItem != r.Item || Oath?.Allows(r.Item, r.Choice) != true)
                    throw new InvalidDataException("需要 115 级、已装备的迷雾誓约和对应的有效节点。");
                return new GmChange(Profile: new(action, r.Choice, Item: r.Item));
            case "progress":
            {
                if (Club == null || r.Value < 1 || r.Value > Club.MaximumLevel) throw new InvalidDataException("冒险团等级超出当前版本范围。");
                long natural = s.Profile!.Natural;
                if (Club.Project(natural).Level > r.Value) throw new InvalidDataException("不可覆盖角色自然贡献。");
                long extra = Club.Project(checked(natural + s.Profile.Extra)).Level == r.Value ? s.Profile.Extra : Math.Max(0L, Club.RequiredCharacterExperience(r.Value) - natural);
                if (Club.Project(checked(natural + extra)).Level != r.Value) throw new InvalidDataException("无法换算目标等级。");
                return new GmChange(Profile: new(action, extra));
            }
            case "honor":
                if (r.Value is < 0 or > 255) throw new InvalidDataException("独立荣誉等级范围为 0–255。");
                return new GmChange(Profile: new(action, r.Value));
            case "guild-honor":
                if (r.Value < 0) throw new InvalidDataException("公会荣誉点数不能为负。");
                return new GmChange(Profile: new(action, r.Value));
            case "growtype":
		{
			PvfSkillCatalog.Profession profession = SkillCatalog?.For(s.Character.Job) ?? throw new InvalidDataException("技能目录未加载。");
			int num = r.Value;
			bool flag2 = ((num < 0 || num > 255) ? true : false);
			bool flag = flag2 || !profession.Growths.Contains(r.Value) || r.Value > profession.MaxGrowth;
			if (!flag)
			{
				int awakening = r.Awakening;
				bool flag3 = ((awakening < 0 || awakening > 3) ? true : false);
				flag = flag3;
			}
			if (flag || (r.Awakening != 0 && !profession.SupportsAwakening((byte)r.Value, (byte)r.Awakening)))
			{
				throw new InvalidDataException("PVF不支持该转职或觉醒阶段。");
			}
			if (r.Awakening > 0 && (Bootstrap == null || s.Character.Level < Bootstrap.SkillAwakeningLevels[r.Awakening - 1]))
			{
				throw new InvalidDataException("角色等级未达到该觉醒阶段要求。");
			}
			return new GmChange((byte)r.Value, (byte)r.Awakening, 0);
		}
		case "unlock-special-slots":
			return new GmChange(null, null, 19);
		case "add-sp":
		{
			if (r.Value <= 0 || r.Value > MaximumAdditionalSp(s))
			{
				throw new InvalidDataException("SP增量必须为正数且总预算不能超出协议u16范围。");
			}
			int num = r.Value;
			return new GmChange(null, null, 0, num);
		}
		case "add-customization":
		{
			if (!Cn115Skills.CustomizationUnlocked(s.Character))
			{
				throw new InvalidDataException("技能定制点需要先完成三次觉醒。");
			}
			if (r.Value <= 0 || r.Value > MaximumAdditionalCustomization(s))
			{
				throw new InvalidDataException("技能定制点增量必须为正整数，总预算不能超过2147483647。");
			}
			int num = r.Value;
			return new GmChange(null, null, 0, 0, num);
		}
		case "complete-main-quests":
		{
			if (chain == null)
			{
				throw new InvalidDataException("任务目录未加载。");
			}
			ushort[] completeQuests = chain.PastStoryCompletion(s.Character, s.Completed, s.Active, includeCurrentLevel: true).ToArray();
			return new GmChange(null, null, 0, 0, 0, null, completeQuests);
		}
		case "complete-quest":
		{
			int num = r.Value;
			bool flag = ((num <= 0 || num >= 65535) ? true : false);
			if (flag || chain == null)
			{
				throw new InvalidDataException("任务ID无效。");
			}
			if (!chain.PastStoryCompletion(s.Character, s.Completed, s.Active, includeCurrentLevel: true).Contains((ushort)r.Value) || !chain.CanGmComplete(s.Character, (ushort)r.Value, s.Completed, s.Active))
			{
				throw new InvalidDataException("该任务不满足当前角色的PVF主线、等级、前置或冲突要求。");
			}
			ushort[] completeQuests = new ushort[1] { (ushort)r.Value };
			return new GmChange(null, null, 0, 0, 0, null, completeQuests);
		}
		case "inventory-delete":
		{
			long[] mailIds = r.Instances;
			if (mailIds != null)
			{
				int num = mailIds.Length;
				if (num > 0 && num <= 1024 && r.Instances.Distinct().Count() == r.Instances.Length)
				{
					mailIds = r.Instances;
					foreach (long id in mailIds)
					{
						GmStoredItem gmStoredItem = s.Items.SingleOrDefault((GmStoredItem i) => i.Instance == id) ?? throw new InvalidDataException("物品不属于角色。");
						byte space = gmStoredItem.Space;
						bool flag = (((uint)space <= 1u || space == 3 || space == 7) ? true : false);
						if (!flag || SqliteAccountMaterialStore.Contains(gmStoredItem.Item))
						{
							throw new InvalidDataException("共享材料请使用共享余额入口。");
						}
					}
					mailIds = r.Instances;
					return new GmChange(null, null, 0, 0, 0, mailIds);
				}
			}
			throw new InvalidDataException("请选择1至1024件不同的物品。");
		}
		case "mail-delete":
		{
			long[] mailIds = r.MailIds;
			if (mailIds != null)
			{
				int num = mailIds.Length;
				if (num > 0 && num <= 100)
				{
					mailIds = r.MailIds;
					return new GmChange(null, null, 0, 0, 0, null, null, mailIds);
				}
			}
			throw new InvalidDataException("请选择1至100封邮件。");
		}
		default:
			throw new ArgumentException("未知GM操作。");
		}
	}

	public object StorageView(long account, long character)
	{
		Cn115Storage service = Storage ?? throw new InvalidDataException("仓库服务未启用。");
		StorageSnapshot storageSnapshot = service.Read(account, character);
		IReadOnlyDictionary<uint, string> names = StorageNames?.Invoke(storageSnapshot.Items.Select((InventoryItemRecord i) => i.Item).Distinct().ToArray());
		return new
		{
			Account = storageSnapshot.Account,
			Character = storageSnapshot.Character,
			Revision = storageSnapshot.Revision,
			FirstCapacity = storageSnapshot.FirstCapacity,
			SecondCapacity = storageSnapshot.SecondCapacity,
			AccountCapacity = storageSnapshot.AccountCapacity,
			AccountGold = storageSnapshot.AccountGold,
			CharacterGold = storageSnapshot.CharacterGold,
			PersonalTiers = from i in Enumerable.Range(0, 17)
				select 8 + i * 16,
			AccountTiers = service.Rules?.Tiers,
			Rows = from i in storageSnapshot.Items.Where(delegate(InventoryItemRecord i)
				{
					switch (i.Address.Space)
					{
					case 0:
					case 2:
					case 7:
					case 12:
					case 49:
						return true;
					default:
						return false;
					}
				})
				select new
				{
					Instance = i.Instance,
					Item = i.Item,
					Name = (names?.GetValueOrDefault(i.Item) ?? i.Item.ToString()),
					Space = i.Address.Space,
					Slot = i.Address.Slot,
					Count = service.ItemCount(i)
				}
		};
	}

	public GmWriteResult ApplyStorage(long account, string action, GmStorageRequest r)
	{
		try
		{
			if (r.RequestId == Guid.Empty || string.IsNullOrEmpty(r.Revision))
			{
				throw new InvalidDataException("缺少请求凭据或仓库版本，请刷新。");
			}
			Cn115Storage cn115Storage = Storage ?? throw new InvalidDataException("仓库服务未启用。");
			CharacterRecord character = characters.Find(account, r.CharacterId) ?? throw new InvalidDataException("角色归属不匹配。");
			string key = $"gm-storage:{action}:{r.RequestId:N}";
			StorageReceipt storageReceipt;
			switch (action)
			{
			case "capacity":
				storageReceipt = cn115Storage.SetCapacity(account, r.CharacterId, r.Space, r.Capacity, key, r.Revision);
				break;
			case "gold":
				storageReceipt = cn115Storage.Gold(account, r.CharacterId, r.Amount, r.Deposit, key, r.Revision);
				break;
			case "sort":
				storageReceipt = cn115Storage.Sort(account, r.CharacterId, r.Space, r.Permutation ?? Array.Empty<short>(), key, r.Revision);
				break;
			case "move":
				if ((object)r.Move != null)
				{
					storageReceipt = cn115Storage.Move(character, r.Move, key, JsonSerializer.SerializeToUtf8Bytes(r.Move), Array.Empty<byte>(), r.Revision);
					break;
				}
				goto default;
			default:
				throw new InvalidDataException("无效仓库操作。");
			}
			StorageReceipt storageReceipt2 = storageReceipt;
			Record("storage-" + action, $"account={account} character={r.CharacterId} request={r.RequestId:N} replay={storageReceipt2.Replayed}");
			return GmWriteResult.Done(new
			{
				storageReceipt2.Replayed,
				storageReceipt2.Snapshot.Revision
			});
		}
		catch (Exception ex) when (((ex is ArgumentException || ex is InvalidDataException || ex is OverflowException) ? 1 : 0) != 0)
		{
			return GmWriteResult.Fail(ex.Message);
		}
	}

	public GmSnapshot ToolSnapshot(long account, long character)
	{
		return Store.Snapshot(account, character);
	}

	public object ToolProgress(long account, long character, bool online)
	{
		GmSnapshot gmSnapshot = Store.Snapshot(account, character);
		PvfSkillCatalog.Profession profession = SkillCatalog?.For(gmSnapshot.Character.Job);
		IReadOnlyList<ushort> readOnlyList = chain?.PastStoryCompletion(gmSnapshot.Character, gmSnapshot.Completed, gmSnapshot.Active, includeCurrentLevel: true) ?? Array.Empty<ushort>();
		int num = (SkillCatalog?.TotalSp(gmSnapshot.Character.Level) ?? 0) + gmSnapshot.SpBonus;
		SkillPageRecord skillPageRecord = SkillPreferences?.Saved(account, character)?.FirstOrDefault();
		int num2 = 0;
		if ((object)skillPageRecord != null && SkillCatalog != null && (object)profession != null)
		{
			Dictionary<ushort, byte> dictionary = SkillCatalog.FreeSkills(gmSnapshot.Character, gmSnapshot.Character.Awakening);
			LearnedSkillRecord[] skills = skillPageRecord.Skills;
			foreach (LearnedSkillRecord learnedSkillRecord in skills)
			{
				if (profession.ById.TryGetValue(learnedSkillRecord.Id, out PvfSkillCatalog.Skill value))
				{
					for (int j = dictionary.GetValueOrDefault(learnedSkillRecord.Id) + 1; j <= learnedSkillRecord.Level; j++)
					{
						num2 = checked(num2 + value.CostAt(j));
					}
				}
			}
		}
		int num3 = Cn115Skills.CustomizationBudget(gmSnapshot.Character, Bootstrap?.SkillCustomizationPoints ?? 0, gmSnapshot.CustomizationBonus);
		return new
		{
			Revision = gmSnapshot.Revision,
			job = gmSnapshot.Character.Job,
			level = gmSnapshot.Character.Level,
			growType = gmSnapshot.Character.Growth,
			subGrowType = gmSnapshot.Character.Awakening,
			specialSlotFlags = gmSnapshot.Character.EquipmentSlots,
			branches = profession?.Growths.Where((int g) => g <= profession.MaxGrowth).Select((int g) => new
			{
				id = g,
				name = GrowthName(profession.Job, g),
				awakenings = new int[1].Concat(profession.AwakeningStages[g])
			}),
			questCount = readOnlyList.Count,
			questIds = readOnlyList,
			requiresReselect = online,
			bonusSp = gmSnapshot.SpBonus,
			totalSp = num,
			remainingSp = (((object)skillPageRecord != null && Skills != null) ? Skills.RemainingSp(gmSnapshot.Character, skillPageRecord) : Math.Max(0, num - num2)),
			maxAdditionalSp = MaximumAdditionalSp(gmSnapshot),
			bonusTp = gmSnapshot.CustomizationBonus,
			totalTp = num3,
			remainingTp = Cn115Skills.RemainingCustomizationPoints(num3, skillPageRecord?.Evolution),
			maxAdditionalTp = MaximumAdditionalCustomization(gmSnapshot),
			customizationUnlocked = Cn115Skills.CustomizationUnlocked(gmSnapshot.Character),
			pointLabel = "技能定制点",
			maximumLevel = (byte)150,
			blackDiamondUntil = (BlackDiamond?.Until(account) ?? 0),
			blackDiamondActive = (BlackDiamond?.Active(account) ?? false),
			baseStats = PvfCharacterStats.Default.Calculate(gmSnapshot.Character.Job, gmSnapshot.Character.Growth, gmSnapshot.Character.Level)
		};
	}

	public GmReceipt ToolApply(long character, string action, GmToolEdit r)
	{
		return Store.Apply(r.AccountId, character, r.RequestId, r.Revision, "tool-" + action, r, delegate(GmSnapshot s)
		{
			switch (action)
			{
			case "black-diamond":
			{
				bool flag = BlackDiamond == null;
				if (!flag)
				{
					long value = r.Value;
					bool flag2 = ((value < 1 || value > 3650) ? true : false);
					flag = flag2;
				}
				if (flag)
				{
					throw new ArgumentException("黑钻开通天数须为1至3650天。");
				}
				BlackDiamondExtension blackDiamond = new BlackDiamondExtension(BlackDiamond.Clock.GetUtcNow().ToUnixTimeSeconds(), checked(r.Value * 86400));
				return new GmChange(null, null, 0, 0, 0, null, null, null, null, null, null, null, null, null, null, null, null, blackDiamond);
			}
			case "level":
			{
				long value = r.Value;
				bool flag = ((value < 1 || value > 150) ? true : false);
				if (flag || rewards == null)
				{
					throw new ArgumentException("等级或经验表无效。");
				}
				byte? level = (byte)r.Value;
				long? experience = ((r.Value == 1) ? 0 : checked(rewards.MaximumExperience((byte)(r.Value - 1)) + 1));
				return new GmChange(null, null, 0, 0, 0, null, null, null, level, experience);
			}
			case "gold":
			{
				long value = r.Value;
				if ((value < 0 || value > uint.MaxValue) ? true : false)
				{
					throw new ArgumentException("金币越界。");
				}
				long? experience = r.Value;
				return new GmChange(null, null, 0, 0, 0, null, null, null, null, null, experience);
			}
			case "cera":
			{
				long value = r.Value;
				if ((value < 0 || value > int.MaxValue) ? true : false)
				{
					throw new ArgumentException("点券越界。");
				}
				long? experience = r.Value;
				return new GmChange(null, null, 0, 0, 0, null, null, null, null, null, null, experience);
			}
			case "cube":
			{
				bool flag = !SqliteAccountMaterialStore.Contains(r.ExpectedItemId);
				if (!flag)
				{
					long value = r.Value;
					bool flag2 = ((value < 0 || value > int.MaxValue) ? true : false);
					flag = flag2;
				}
				if (flag)
				{
					throw new ArgumentException("请选择当前115CN共享材料与合法数量。");
				}
				uint? material = r.ExpectedItemId;
				uint? materialCount = (uint)r.Value;
				return new GmChange(null, null, 0, 0, 0, null, null, null, null, null, null, null, material, materialCount);
			}
			case "delete-item":
			{
				if (r.ExpectedRevision != s.Revision)
				{
					throw new InvalidOperationException("物品快照已变化，请刷新。");
				}
				GmStoredItem gmStoredItem = s.Items.SingleOrDefault((GmStoredItem i) => i.Space == r.ListType && i.Slot == r.Slot && i.Item == r.ExpectedItemId) ?? throw new InvalidDataException("物品已变化或不属于角色。");
				return Plan(s, "inventory-delete", new GmProgressionRequest(r.AccountId, r.RequestId, r.Revision, 0, 0, new long[1] { gmStoredItem.Instance }));
			}
			default:
			{
				string action2 = action switch
				{
					"grow" => "growtype", 
					"complete-quests" => "complete-main-quests", 
					"add-tp" => "add-customization", 
					"delete-mail" => "mail-delete", 
					_ => action, 
				};
				return Plan(s, action2, new GmProgressionRequest(r.AccountId, r.RequestId, r.Revision, checked((int)r.Value), r.Slot, null, r.MailIds));
			}
			}
		});
	}

	public object ToolQuests(long account, long character, bool online)
	{
		GmSnapshot gmSnapshot = Store.Snapshot(account, character);
		Dictionary<long, QuestRecord> active = ((IEnumerable<QuestRecord>)gmSnapshot.Active).ToDictionary((Func<QuestRecord, long>)((QuestRecord q) => q.Id));
		HashSet<long> complete = ((IEnumerable<uint>)gmSnapshot.Completed).Select((Func<uint, long>)((uint q) => q)).ToHashSet();
		return new
		{
			Revision = gmSnapshot.Revision,
			canEdit = !online,
			quests = (from q in Content?.QuestRecords() ?? Array.Empty<PvfContentRecord>()
				select new
				{
					questId = q.Id,
					name = (Strings?.Expand(QuestText(q.Sections, "[name]")) ?? QuestText(q.Sections, "[name]")),
					description = (Strings?.Expand(QuestText(q.Sections, "[explain]")) ?? ""),
					level = QuestNumbers(q.Sections, "[level]").FirstOrDefault(),
					grade = QuestText(q.Sections, "[grade]").Split('\n')[0].Trim(new char[4] { '[', ']', '\r', ' ' }),
					prerequisites = QuestNumbers(q.Sections, "[pre required quest]"),
					status = (complete.Contains(q.Id) ? "completed" : ((!active.TryGetValue(q.Id, out var value)) ? "available" : ((value.Remaining == 0) ? "ready" : "active"))),
					trigger = active.GetValueOrDefault(q.Id)?.Remaining
				} into q
				orderby q.level, q.questId
				select q).ToArray()
		};
	}

	public GmReceipt ToolEditQuests(long character, GmToolQuestEdit r)
	{
		int[] questIds = r.QuestIds;
		if (questIds != null)
		{
			int num = questIds.Length;
			if (num > 0 && num <= 512 && !r.QuestIds.Any((int q) => (q <= 0 || q >= 65535) ? true : false))
			{
				Dictionary<ushort, PvfContentRecord> catalog = Content?.QuestRecords().Where(delegate(PvfContentRecord q)
				{
					long id = q.Id;
					return id > 0 && id < 65535;
				}).ToDictionary((PvfContentRecord q) => (ushort)q.Id) ?? throw new InvalidDataException("任务目录未加载。");
				HashSet<ushort> hashSet = r.QuestIds.Select((int q) => (ushort)q).ToHashSet();
				if (hashSet.Any((ushort q) => !catalog.ContainsKey(q)))
				{
					throw new ArgumentException("任务不在当前115CN目录中。");
				}
				if (r.Action == "complete-chain")
				{
					Stack<ushort> stack = new Stack<ushort>(hashSet);
					ushort result;
					while (stack.TryPop(out result))
					{
						questIds = QuestNumbers(catalog[result].Sections, "[pre required quest]");
						foreach (int num2 in questIds)
						{
							bool flag = ((num2 <= 0 || num2 >= 65535) ? true : false);
							if (flag || !catalog.ContainsKey((ushort)num2))
							{
								throw new InvalidDataException("前置任务缺少当前PVF定义。");
							}
							if (hashSet.Add((ushort)num2))
							{
								stack.Push((ushort)num2);
							}
							if (hashSet.Count > 512)
							{
								throw new ArgumentException("前置任务超过单次512项上限。");
							}
						}
					}
				}
				ushort[] planned = hashSet.Order().ToArray();
				return Store.Apply(r.AccountId, character, r.RequestId, r.Revision, "tool-quests", r, delegate
				{
					switch (r.Action)
					{
					case "ready":
					{
						ushort[] completeQuests = planned;
						return new GmChange(null, null, 0, 0, 0, null, null, null, null, null, null, null, null, null, completeQuests);
					}
					case "give-up":
					{
						ushort[] completeQuests = planned;
						return new GmChange(null, null, 0, 0, 0, null, null, null, null, null, null, null, null, null, null, completeQuests);
					}
					case "uncomplete":
					{
						ushort[] completeQuests = planned;
						return new GmChange(null, null, 0, 0, 0, null, null, null, null, null, null, null, null, null, null, null, completeQuests);
					}
					case "complete":
					case "complete-chain":
					{
						ushort[] completeQuests = planned;
						return new GmChange(null, null, 0, 0, 0, null, completeQuests);
					}
					default:
						throw new ArgumentException("未知任务管理操作。");
					}
				});
			}
		}
		throw new ArgumentException("请选择1至512个当前版本任务。");
	}

	public bool ToolDeleteCharacter(long account, long character, string exactName)
	{
		CharacterRecord characterRecord = characters.Find(account, character) ?? throw new ArgumentException("角色不属于账号。");
		if (characterRecord.Name != exactName)
		{
			throw new ArgumentException("请输入完整角色名确认。");
		}
		CharacterDeletionResult? characterDeletionResult = characters.Delete(account, characterRecord.NameBytes);
		if ((object)characterDeletionResult == null)
		{
			return false;
		}
		return characterDeletionResult.CharacterId == character;
	}

	private static int[] QuestNumbers(JsonElement fields, string name)
	{
		if (!fields.TryGetProperty(name, out var value))
		{
			return Array.Empty<int>();
		}
		return (from v in value.EnumerateArray().SelectMany((JsonElement r) => r.EnumerateArray())
			where v.TryGetInt32(out var _)
			select v.GetInt32()).ToArray();
	}

	private static string QuestText(JsonElement fields, string name)
	{
		if (!fields.TryGetProperty(name, out var value))
		{
			return "";
		}
		return string.Join("\n", from v in value.EnumerateArray().SelectMany((JsonElement r) => r.EnumerateArray())
			where v.ValueKind == JsonValueKind.String
			select v.GetString());
	}
}

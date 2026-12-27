using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DNF115CN.Game.Protocol;
using DNF115CN.Persistence;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class Conquest115RunStore(
	SqliteSpecialDungeonStore store,
	SqliteInventoryStore inventory,
	PvfApostateCastleCatalog apostateCatalog,
	PvfFinalTrialCatalog finalTrialCatalog,
	Func<int, QuestAdventureProfile> apostateScene,
	Func<int, uint?, QuestAdventureProfile> finalTrialScene)
{
	public sealed record Envelope(string Process, Conquest115Run.Checkpoint State);

	public sealed record Transition(byte[] Response, IReadOnlyList<SpecialDungeonEconomy> Economy)
	{
		public IReadOnlyList<SpecialDungeonQuestProgress> Quests { get; init; } = Array.Empty<SpecialDungeonQuestProgress>();
	}

	private readonly string process = Guid.NewGuid().ToString("N");

	public Cn115GmDropRules? GmDrops { get; set; }

	public PvfAzureMainCatalog? AzureCatalog { get; set; }

	public Func<int, QuestAdventureProfile>? AzureScene { get; set; }

	public PvfSingleDungeonCatalog.Group? AzureBindingGroup { get; set; }

	public PvfZodiacLibraryCatalog? ZodiacCatalog { get; set; }

	public Func<IReadOnlyList<uint>, QuestAdventureProfile>? ZodiacScene { get; set; }

	public PvfMoonLakeCatalog? MoonLakeCatalog { get; set; }

	public Func<int, int, QuestAdventureProfile>? MoonLakeScene { get; set; }

	public PvfSingleDungeonCatalog.Group? MoonLakeBindingGroup { get; set; }

	public PvfTempleOfDeathCatalog? TempleOfDeathCatalog { get; set; }

	public Func<int, int, QuestAdventureProfile>? TempleOfDeathScene { get; set; }

	public PvfSingleDungeonCatalog.Group? TempleOfDeathBindingGroup { get; set; }

	public PvfNightmareCatalog? NightmareCatalog { get; set; }

	public Func<int, bool, QuestAdventureProfile>? NightmareScene { get; set; }

	public PvfEmberResistanceCatalog? EmberCatalog { get; set; }

	public Func<int, QuestAdventureProfile>? EmberScene { get; set; }

	public PvfSingleDungeonCatalog.Group? EmberBindingGroup { get; set; }

	public PvfWorldBossCatalog? WorldBossCatalog { get; set; }

	public Func<int, QuestAdventureProfile>? WorldBossScene { get; set; }

	public PvfDreamTowerCatalog? DreamTowerCatalog { get; set; }

	public Func<int, QuestAdventureProfile>? DreamTowerScene { get; set; }

	private DungeonAccessSettings Access => GmDrops?.Access ?? new DungeonAccessSettings();

	private byte[] Serialize(Conquest115Run run) =>
		JsonSerializer.SerializeToUtf8Bytes(new Envelope(process, run.Capture()));

	private QuestAdventureProfile SceneFor(Conquest115Run.Checkpoint cp) => cp.ContentKind switch
	{
		Conquest115Run.Kind.ApostateCastle => apostateScene(cp.MazeIndex),
		Conquest115Run.Kind.AzureMain => (AzureScene ?? throw new InvalidOperationException("Azure Main scene not attached"))(cp.MazeIndex),
		Conquest115Run.Kind.ZodiacLibrary => (ZodiacScene ?? throw new InvalidOperationException("Zodiac Library scene not attached"))(
			cp.ZodiacNamedMonsters is { Length: 3 } named ? named : ZodiacCatalog!.NamedRotations[0]),
		Conquest115Run.Kind.MoonLake => (MoonLakeScene ?? throw new InvalidOperationException("Moon Lake scene not attached"))(cp.Floor, cp.MazeIndex),
		Conquest115Run.Kind.TempleOfDeath => (TempleOfDeathScene ?? throw new InvalidOperationException("Temple of Death scene not attached"))(
			cp.Floor,
			cp.Floor == 1 && cp.TemplePhase1MazeIndex >= 0 ? cp.TemplePhase1MazeIndex : cp.MazeIndex),
		Conquest115Run.Kind.NightmareWeekly => (NightmareScene ?? throw new InvalidOperationException("Nightmare scene not attached"))(cp.NightmareActiveDungeonId, false),
		Conquest115Run.Kind.NightmareChallenge => (NightmareScene ?? throw new InvalidOperationException("Nightmare scene not attached"))(cp.NightmareActiveDungeonId, true),
		Conquest115Run.Kind.EmberResistance => (EmberScene ?? throw new InvalidOperationException("Ember Resistance scene not attached"))(
			cp.EmberRouteDungeons is { Length: > 0 } arr
				&& (cp.EmberAwaitingStageMove && cp.Floor > 0 ? cp.Floor - 1 : cp.Floor) is int emberStage
				&& emberStage >= 0 && emberStage < arr.Length && arr[emberStage] > 0
				? checked((int)arr[emberStage])
				: (EmberCatalog?.CounterDungeon ?? 100005302)),
		Conquest115Run.Kind.WorldBoss => (WorldBossScene ?? throw new InvalidOperationException("World Boss scene not attached"))(
			cp.WorldBossDungeonId > 0 ? cp.WorldBossDungeonId : (WorldBossCatalog?.Rotations[0].NormalDungeonId ?? 100000755)),
		Conquest115Run.Kind.DreamTower => (DreamTowerScene ?? throw new InvalidOperationException("Dream Tower scene not attached"))(
			cp.DreamTowerFloor > 0 ? cp.DreamTowerFloor : 1),
		_ => finalTrialScene(cp.Floor, cp.Floor is >= 1 and <= 4 ? finalTrialCatalog.BossForFloor(cp.RotationIndex, cp.Floor).MonsterId : null)
	};

	public int EntryUsage(SpecialDungeonOwner owner, Conquest115Run.Kind kind, string week)
	{
		if (kind is Conquest115Run.Kind.NightmareChallenge or Conquest115Run.Kind.WorldBoss or Conquest115Run.Kind.DreamTower)
		{
			return 0;
		}
		if (kind == Conquest115Run.Kind.NightmareWeekly)
		{
			PvfNightmareCatalog nm = NightmareCatalog ?? throw new InvalidOperationException("Nightmare catalog not attached");
			return store.UsageByStages(owner.Account, owner.Character, week, "entry", nm.WeeklySlots.Select(s => s.DungeonId).ToArray());
		}
		int counterDungeon = kind switch
		{
			Conquest115Run.Kind.ApostateCastle => apostateCatalog.CounterDungeon,
			Conquest115Run.Kind.FinalTrial => finalTrialCatalog.CounterDungeon,
			Conquest115Run.Kind.AzureMain => (AzureCatalog ?? throw new InvalidOperationException("Azure Main catalog not attached")).CounterDungeon,
			Conquest115Run.Kind.ZodiacLibrary => (ZodiacCatalog ?? throw new InvalidOperationException("Zodiac Library catalog not attached")).CounterDungeon,
			Conquest115Run.Kind.MoonLake => (MoonLakeCatalog ?? throw new InvalidOperationException("Moon Lake catalog not attached")).CounterDungeon,
			Conquest115Run.Kind.TempleOfDeath => (TempleOfDeathCatalog ?? throw new InvalidOperationException("Temple of Death catalog not attached")).CounterDungeon,
			Conquest115Run.Kind.EmberResistance => (EmberCatalog ?? throw new InvalidOperationException("Ember Resistance catalog not attached")).CounterDungeon,
			_ => throw new ArgumentOutOfRangeException(nameof(kind))
		};
		return store.UsageByStages(owner.Account, owner.Character, week, "entry", [counterDungeon]);
	}

	public int RemainingEntries(SpecialDungeonOwner owner, Conquest115Run.Kind kind, string week)
	{
		if (kind is Conquest115Run.Kind.NightmareChallenge or Conquest115Run.Kind.WorldBoss or Conquest115Run.Kind.DreamTower)
		{
			return 99;
		}
		int nativeLimit = kind switch
		{
			Conquest115Run.Kind.ApostateCastle => apostateCatalog.WeeklyEntries,
			Conquest115Run.Kind.FinalTrial => finalTrialCatalog.WeeklyEntries,
			Conquest115Run.Kind.AzureMain => (AzureCatalog ?? throw new InvalidOperationException("Azure Main catalog not attached")).WeeklyEntries,
			Conquest115Run.Kind.ZodiacLibrary => (ZodiacCatalog ?? throw new InvalidOperationException("Zodiac Library catalog not attached")).WeeklyEntries,
			Conquest115Run.Kind.MoonLake => (MoonLakeCatalog ?? throw new InvalidOperationException("Moon Lake catalog not attached")).WeeklyEntries,
			Conquest115Run.Kind.TempleOfDeath => (TempleOfDeathCatalog ?? throw new InvalidOperationException("Temple of Death catalog not attached")).WeeklyEntries,
			Conquest115Run.Kind.NightmareWeekly => (NightmareCatalog ?? throw new InvalidOperationException("Nightmare catalog not attached")).WeeklyEntries,
			Conquest115Run.Kind.EmberResistance => (EmberCatalog ?? throw new InvalidOperationException("Ember Resistance catalog not attached")).WeeklyEntries,
			_ => throw new ArgumentOutOfRangeException(nameof(kind))
		};
		if (Access.IgnoreWeeklyEntryLimits)
		{
			return nativeLimit;
		}
		return Math.Max(0, nativeLimit - EntryUsage(owner, kind, week));
	}

	public int RemainingMonthlyChallengeRewards(SpecialDungeonOwner owner, string monthPeriod)
	{
		if (Access.IgnoreRewardLimits)
		{
			return 1;
		}
		PvfNightmareCatalog nm = NightmareCatalog ?? throw new InvalidOperationException("Nightmare catalog not attached");
		int used = store.Usage(owner.Account, owner.Character, Conquest115Run.NightmareChallengeContentKey, monthPeriod, "reward", nm.ChallengeCounterDungeon);
		return Math.Max(0, 1 - used);
	}

	public int RemainingWeeklyWorldBossRewards(SpecialDungeonOwner owner, string week)
	{
		if (Access.IgnoreRewardLimits)
		{
			return 1;
		}
		PvfWorldBossCatalog wb = WorldBossCatalog ?? throw new InvalidOperationException("World Boss catalog not attached");
		int used = store.Usage(owner.Account, owner.Character, Conquest115Run.WorldBossContentKey, week, "reward", wb.CounterDungeon);
		return Math.Max(0, 1 - used);
	}

	public int RemainingMonthlyDreamTowerFloorRewards(SpecialDungeonOwner owner, string monthPeriod, int floorDungeonId)
	{
		if (Access.IgnoreRewardLimits)
		{
			return 1;
		}
		int used = store.Usage(owner.Account, owner.Character, Conquest115Run.DreamTowerContentKey, monthPeriod, "reward", floorDungeonId);
		return Math.Max(0, 1 - used);
	}

	public bool IsDreamTowerFloorCleared(SpecialDungeonOwner owner, string monthPeriod, int floorDungeonId) =>
		store.Usage(owner.Account, owner.Character, Conquest115Run.DreamTowerContentKey, monthPeriod, "reward", floorDungeonId) > 0;

	public int SharedRewardUsage(SpecialDungeonOwner owner, string week) =>
		store.UsageByStages(owner.Account, owner.Character, week, "reward", Cn115ConquestEntrySync.SharedConquestRewardDungeons);

	public int RemainingSharedRewards(SpecialDungeonOwner owner, string week)
	{
		int limit = Cn115ConquestEntrySync.DefaultSharedWeeklyRewardLimit;
		if (Access.IgnoreRewardLimits)
		{
			return limit;
		}
		return Math.Max(0, limit - SharedRewardUsage(owner, week));
	}

	public SpecialDungeonCommitResult? Create(
		SpecialDungeonOwner leader,
		Conquest115Run run,
		IReadOnlyDictionary<long, CharacterFatigueConsumption> fatigues,
		string key,
		byte[] request,
		byte[] response)
	{
		string runId = run.Id.ToString("N");
		if (store.FindReceipt(leader.Account, leader.Character, runId, key, request) is { } existing)
		{
			return existing;
		}
		DungeonAccessSettings access = Access;
		bool unlimitedEntries = run.ContentKind is Conquest115Run.Kind.NightmareChallenge or Conquest115Run.Kind.WorldBoss or Conquest115Run.Kind.DreamTower;
		int weeklyEntries = run.ContentKind switch
		{
			Conquest115Run.Kind.ApostateCastle => apostateCatalog.WeeklyEntries,
			Conquest115Run.Kind.FinalTrial => finalTrialCatalog.WeeklyEntries,
			Conquest115Run.Kind.AzureMain => AzureCatalog!.WeeklyEntries,
			Conquest115Run.Kind.ZodiacLibrary => ZodiacCatalog!.WeeklyEntries,
			Conquest115Run.Kind.MoonLake => MoonLakeCatalog!.WeeklyEntries,
			Conquest115Run.Kind.TempleOfDeath => TempleOfDeathCatalog!.WeeklyEntries,
			Conquest115Run.Kind.NightmareWeekly => NightmareCatalog!.WeeklyEntries,
			Conquest115Run.Kind.NightmareChallenge => 99,
			Conquest115Run.Kind.EmberResistance => EmberCatalog!.WeeklyEntries,
			Conquest115Run.Kind.WorldBoss => 99,
			Conquest115Run.Kind.DreamTower => 99,
			_ => throw new ArgumentOutOfRangeException()
		};
		int entryLimit = access.WeeklyLimit(weeklyEntries);
		PvfSingleDungeonCatalog.Group? bindGroup = run.ContentKind switch
		{
			Conquest115Run.Kind.AzureMain => AzureBindingGroup,
			Conquest115Run.Kind.MoonLake => MoonLakeBindingGroup,
			Conquest115Run.Kind.TempleOfDeath => TempleOfDeathBindingGroup,
			Conquest115Run.Kind.EmberResistance => EmberBindingGroup,
			_ => null
		};
		SpecialDungeonCharacterBinding? binding = bindGroup != null
			? new SpecialDungeonCharacterBinding(bindGroup.Id, run.EntryWeek, access.WeeklyLimit(bindGroup.MaximumCharacters))
			: null;
		List<SpecialDungeonEconomy> economies = new(run.Members.Count);
		List<SpecialDungeonOwner> owners = new(run.Members.Count);
		foreach (Conquest115Run.Member m in run.Members)
		{
			SpecialDungeonOwner owner = new(m.Account, m.Character);
			owners.Add(owner);
			int used = unlimitedEntries ? 0 : store.Usage(m.Account, m.Character, run.ContentKey, run.EntryWeek, "entry", run.CounterDungeon);
			if (!unlimitedEntries && !access.IgnoreWeeklyEntryLimits && used >= entryLimit)
			{
				throw new InvalidDataException($"Conquest 115 weekly entry exhausted for character {m.Character}");
			}
			IReadOnlyList<SpecialDungeonUsage> usageList = unlimitedEntries || access.IgnoreWeeklyEntryLimits
				? Array.Empty<SpecialDungeonUsage>()
				: [new SpecialDungeonUsage(run.EntryWeek, "entry", run.CounterDungeon, 1, entryLimit, used)];
			CharacterFatigueConsumption? fatigue = fatigues.TryGetValue(m.Character, out CharacterFatigueConsumption? f) ? f : null;
			economies.Add(new SpecialDungeonEconomy(
				owner,
				checked((uint)inventory.Gold(m.Account, m.Character)),
				0u, 0u,
				Array.Empty<EquipmentMaterialConsumption>(),
				Array.Empty<EquipmentSharedConsumption>(),
				Array.Empty<CashShopDelivery>(),
				Array.Empty<InventoryStackUpdate>(),
				usageList)
			{
				Fatigue = fatigue,
				CharacterBinding = binding
			});
		}
		return inventory.CommitSpecialDungeon(
			leader,
			new SpecialDungeonCheckpoint(runId, run.ContentKey, run.RulesHash, -1L, Serialize(run)),
			owners,
			key,
			request,
			response,
			economies);
	}

	public Conquest115Run? Find(SpecialDungeonOwner owner, string? id, DateTimeOffset now, bool advanceTime = true)
	{
		SavedSpecialDungeon? saved = store.Find(owner.Account, owner.Character, id);
		if (saved == null || !Conquest115Run.IsConquest115Content(saved.Content))
		{
			return null;
		}
		return Decode(saved, now, advanceTime);
	}

	public Conquest115Run[] RecoverOpen(DateTimeOffset now)
	{
		List<Conquest115Run> recovered = new();
		List<string> keys = [Conquest115Run.ApostateContentKey, Conquest115Run.FinalTrialContentKey];
		if (AzureCatalog != null && AzureScene != null)
		{
			keys.Add(Conquest115Run.AzureMainContentKey);
		}
		if (ZodiacCatalog != null && ZodiacScene != null)
		{
			keys.Add(Conquest115Run.ZodiacLibraryContentKey);
		}
		if (MoonLakeCatalog != null && MoonLakeScene != null)
		{
			keys.Add(Conquest115Run.MoonLakeContentKey);
		}
		if (TempleOfDeathCatalog != null && TempleOfDeathScene != null)
		{
			keys.Add(Conquest115Run.TempleOfDeathContentKey);
		}
		if (NightmareCatalog != null && NightmareScene != null)
		{
			keys.Add(Conquest115Run.NightmareWeeklyContentKey);
			keys.Add(Conquest115Run.NightmareChallengeContentKey);
		}
		if (EmberCatalog != null && EmberScene != null)
		{
			keys.Add(Conquest115Run.EmberResistanceContentKey);
		}
		if (WorldBossCatalog != null && WorldBossScene != null)
		{
			keys.Add(Conquest115Run.WorldBossContentKey);
		}
		if (DreamTowerCatalog != null && DreamTowerScene != null)
		{
			keys.Add(Conquest115Run.DreamTowerContentKey);
		}
		foreach (string contentKey in keys)
		{
			foreach (var item in store.OpenRuns(contentKey))
			{
				string key = "recovery:" + process;
				Execute(item.Owner, item.RunId, key, Encoding.UTF8.GetBytes(key), now, _ => new Transition([1], Array.Empty<SpecialDungeonEconomy>()));
				if (Find(item.Owner, item.RunId, now) is { Closed: false } run)
				{
					recovered.Add(run);
				}
			}
		}
		return recovered.ToArray();
	}

	public SpecialDungeonCommitResult? Execute(
		SpecialDungeonOwner actor,
		string id,
		string key,
		byte[] request,
		DateTimeOffset now,
		Func<Conquest115Run, Transition> change)
	{
		SavedSpecialDungeon? saved = store.Find(actor.Account, actor.Character, id);
		if (saved == null || !Conquest115Run.IsConquest115Content(saved.Content))
		{
			return null;
		}
		if (store.FindReceipt(actor.Account, actor.Character, id, key, request) is { } receipt)
		{
			return receipt;
		}
		if (saved.Closed)
		{
			return null;
		}
		Conquest115Run run = Decode(saved, now);
		Transition transition = change(run);
		return inventory.CommitSpecialDungeon(
			actor,
			new SpecialDungeonCheckpoint(saved.RunId, run.ContentKey, run.RulesHash, saved.Revision, Serialize(run), run.Closed)
			{
				ReleasedOwners = run.Closed
					? Array.Empty<SpecialDungeonOwner>()
					: run.Members
						.Where(m => m.Expired || m.Exited)
						.Select(m => new SpecialDungeonOwner(m.Account, m.Character))
						.ToArray()
			},
			run.Members.Select(m => new SpecialDungeonOwner(m.Account, m.Character)).ToArray(),
			key,
			request,
			transition.Response,
			transition.Economy,
			transition.Quests);
	}

	public SpecialDungeonCheckpoint PrepareBattleUse(
		SpecialDungeonOwner actor,
		string id,
		DateTimeOffset now,
		Func<Conquest115Run, bool> update)
	{
		SavedSpecialDungeon? saved = store.Find(actor.Account, actor.Character, id);
		if (saved == null || saved.Closed || !Conquest115Run.IsConquest115Content(saved.Content))
		{
			throw new InvalidDataException("Missing Conquest 115 battle run");
		}
		Conquest115Run run = Decode(saved, now);
		if (run.State != Conquest115Run.RunState.Fighting || !update(run))
		{
			throw new InvalidDataException("Conquest 115 revive transition rejected");
		}
		return new SpecialDungeonCheckpoint(saved.RunId, run.ContentKey, run.RulesHash, saved.Revision, Serialize(run), run.Closed);
	}

	public SpecialDungeonEconomy[] BuildRewardFreezeEconomy(Conquest115Run run, IReadOnlyList<Conquest115Run.RewardBundle> bundles)
	{
		DungeonAccessSettings access = Access;
		int rewardLimit = run.ContentKind switch
		{
			Conquest115Run.Kind.NightmareChallenge or Conquest115Run.Kind.WorldBoss or Conquest115Run.Kind.DreamTower => access.RewardLimit(1),
			Conquest115Run.Kind.EmberResistance => access.RewardLimit(EmberCatalog?.WeeklyEntries ?? 3),
			_ => access.RewardLimit(Cn115ConquestEntrySync.DefaultSharedWeeklyRewardLimit)
		};
		List<SpecialDungeonEconomy> list = new();
		foreach (Conquest115Run.RewardBundle bundle in bundles)
		{
			if (!bundle.RewardConsumed || access.IgnoreRewardLimits)
			{
				continue;
			}
			Conquest115Run.Member m = run.Members.Single(x => x.Character == bundle.Character);
			SpecialDungeonOwner owner = new(m.Account, m.Character);
			int currentPerContent = store.Usage(m.Account, m.Character, run.ContentKey, run.EntryWeek, "reward", run.CounterDungeon);
			list.Add(new SpecialDungeonEconomy(
				owner,
				checked((uint)inventory.Gold(m.Account, m.Character)),
				0u, 0u,
				Array.Empty<EquipmentMaterialConsumption>(),
				Array.Empty<EquipmentSharedConsumption>(),
				Array.Empty<CashShopDelivery>(),
				Array.Empty<InventoryStackUpdate>(),
				[new SpecialDungeonUsage(run.EntryWeek, "reward", run.CounterDungeon, 1, rewardLimit, currentPerContent)]));
		}
		return list.ToArray();
	}

	public bool Claim(SpecialDungeonOwner owner, string id, DateTimeOffset now, Cn115ContentRewards rewards)
	{
		SavedSpecialDungeon? saved = store.Find(owner.Account, owner.Character, id);
		if (saved == null || !Conquest115Run.IsConquest115Content(saved.Content))
		{
			return false;
		}
		Conquest115Run run = Decode(saved, now);
		Conquest115Run.Member? member = run.FindMember(owner.Character);
		if (member == null)
		{
			return false;
		}
		if (member.Claimed)
		{
			return true;
		}
		if (saved.Closed || !run.RewardsFrozen || run.State is not (Conquest115Run.RunState.Succeeded or Conquest115Run.RunState.Rewarding))
		{
			return false;
		}
		Conquest115Run.RewardBundle? bundle = run.RewardsFor(owner.Character);
		Cn115ContentRewards.Draw[] draws = bundle?.Draws ?? Array.Empty<Cn115ContentRewards.Draw>();
		Cn115ContentRewards.Delivery? delivery = draws.Length > 0
			? rewards.AllocateWithMail(inventory.List(owner.Account, owner.Character), draws)
			: null;
		uint currentGold = checked((uint)inventory.Gold(owner.Account, owner.Character));
		uint grantedGold = delivery == null ? 0u : (uint)Math.Min((ulong)delivery.Direct.Gold, (ulong)(uint.MaxValue - currentGold));
		CashShopDelivery[] newItems = delivery?.Direct.Inventory.NewItems ?? Array.Empty<CashShopDelivery>();
		InventoryStackUpdate[] updates = delivery?.Direct.Inventory.Updates ?? Array.Empty<InventoryStackUpdate>();
		MailAttachment[] mailItems = delivery?.Mail ?? Array.Empty<MailAttachment>();
		string mailTitle = run.ContentKind switch
		{
			Conquest115Run.Kind.ApostateCastle => "叛教者城堡奖励",
			Conquest115Run.Kind.AzureMain => "蔚蓝号奖励",
			Conquest115Run.Kind.ZodiacLibrary => "星座灵龟大书库奖励",
			Conquest115Run.Kind.MoonLake => "沉月湖奖励",
			Conquest115Run.Kind.TempleOfDeath => "幽冥之女神殿奖励",
			Conquest115Run.Kind.NightmareWeekly => "噩梦循环奖励",
			Conquest115Run.Kind.NightmareChallenge => "噩梦循环(挑战)每月奖励",
			Conquest115Run.Kind.EmberResistance => "余烬之抵抗奖励",
			Conquest115Run.Kind.WorldBoss => "世界领主：感染地奖励",
			Conquest115Run.Kind.DreamTower => "梦境之塔奖励",
			_ => "最后的试炼奖励"
		};
		Guid requestId = new(SHA256.HashData(Encoding.UTF8.GetBytes($"{run.ContentKey}:{id}:{owner.Character}")).AsSpan(0, 16));
		long sentAt = now.ToUnixTimeSeconds();
		SpecialDungeonEconomy econ = new(
			owner,
			currentGold,
			0u,
			grantedGold,
			Array.Empty<EquipmentMaterialConsumption>(),
			Array.Empty<EquipmentSharedConsumption>(),
			newItems,
			updates,
			Array.Empty<SpecialDungeonUsage>())
		{
			Mail = mailItems.Length == 0 ? null : new SpecialDungeonMail(requestId, mailTitle, sentAt, checked(sentAt + 2592000L), mailItems)
		};
		if (!run.MarkClaimed(owner.Character))
		{
			return false;
		}
		string key = $"reward-claim:{owner.Character}";
		return inventory.CommitSpecialDungeon(
			owner,
			new SpecialDungeonCheckpoint(saved.RunId, run.ContentKey, run.RulesHash, saved.Revision, Serialize(run), run.Closed),
			run.Members.Select(m => new SpecialDungeonOwner(m.Account, m.Character)).ToArray(),
			key,
			Encoding.UTF8.GetBytes(key),
			[1],
			[econ]) != null;
	}

	private Conquest115Run Decode(SavedSpecialDungeon saved, DateTimeOffset now, bool advanceTime = true)
	{
		Envelope envelope = JsonSerializer.Deserialize<Envelope>(saved.Payload)
			?? throw new InvalidDataException("Empty Conquest 115 checkpoint");
		QuestAdventureProfile scene = SceneFor(envelope.State);
		Conquest115Run run = Conquest115Run.Restore(
			envelope.State.ContentKind == Conquest115Run.Kind.ApostateCastle ? apostateCatalog : null,
			envelope.State.ContentKind == Conquest115Run.Kind.FinalTrial ? finalTrialCatalog : null,
			scene,
			envelope.State,
			envelope.State.ContentKind == Conquest115Run.Kind.AzureMain ? AzureCatalog : null,
			envelope.State.ContentKind == Conquest115Run.Kind.ZodiacLibrary ? ZodiacCatalog : null,
			envelope.State.ContentKind == Conquest115Run.Kind.MoonLake ? MoonLakeCatalog : null,
			envelope.State.ContentKind == Conquest115Run.Kind.TempleOfDeath ? TempleOfDeathCatalog : null,
			envelope.State.ContentKind is Conquest115Run.Kind.NightmareWeekly or Conquest115Run.Kind.NightmareChallenge ? NightmareCatalog : null,
			envelope.State.ContentKind == Conquest115Run.Kind.EmberResistance ? EmberCatalog : null,
			envelope.State.ContentKind == Conquest115Run.Kind.WorldBoss ? WorldBossCatalog : null,
			envelope.State.ContentKind == Conquest115Run.Kind.DreamTower ? DreamTowerCatalog : null);
		if (envelope.Process != process && !run.Closed)
		{
			foreach (Conquest115Run.Member m in run.Members.Where(x => !x.Expired && !x.Exited && !x.DisconnectedAt.HasValue))
			{
				run.Disconnect(m.Character, m.Connection, now);
			}
		}
		if (advanceTime) run.Advance(now);
		return run;
	}
}

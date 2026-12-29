#nullable enable annotations
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DNF115CN.Game.Protocol;
using DNF115CN.Persistence;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class AzureMainRunStore(SqliteSpecialDungeonStore store, SqliteInventoryStore inventory, ITimedSoloCatalog catalog, Func<int, QuestAdventureProfile> scene)
{
	public sealed record Envelope(string Process, AzureMainRun.Checkpoint State);

	public const string Content = "azure-main";

	private readonly string process = Guid.NewGuid().ToString("N");

	public Cn115GmDropRules? GmDrops { get; init; }

	private DungeonAccessSettings Access => GmDrops?.Access ?? new DungeonAccessSettings();

	private byte[] Serialize(AzureMainRun run)
	{
		return JsonSerializer.SerializeToUtf8Bytes(new Envelope(process, run.Capture()));
	}

	private void Validate(AzureMainRun run)
	{
		AzureMainRun.Restore(catalog, scene(run.Maze), run.Capture());
	}

	public int Usage(SpecialDungeonOwner owner, string week, string counter)
	{
		return store.Usage(owner.Account, owner.Character, catalog.StorageKey, week, counter, catalog.CounterDungeon);
	}

	private SpecialDungeonUsage Allowance(SpecialDungeonOwner owner, string week, string counter, int limit)
	{
		if (!DateOnly.TryParseExact(week, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var _))
		{
			throw Bad("week key");
		}
		int num = Usage(owner, week, counter);
		// In Afterglow -1 is no extra reward cap. Track each settlement, separately from three weekly entries.
        int num2 = catalog is PvfAfterglowExpedition && counter=="reward" && limit==-1 ? int.MaxValue : Access.WeeklyLimit(limit);
		if (num >= num2)
		{
			throw Bad("exhausted " + counter);
		}
		return new SpecialDungeonUsage(week, counter, catalog.CounterDungeon, 1, num2, num);
	}

	public SpecialDungeonCommitResult? Create(SpecialDungeonOwner owner, AzureMainRun run, string week, CharacterFatigueConsumption? fatigue, string key, byte[] request, byte[] response)
	{
		if (owner != run.Owner)
		{
			throw Bad("admission owner");
		}
		string runId = run.Id.ToString("N");
		SpecialDungeonCommitResult specialDungeonCommitResult = store.FindReceipt(owner.Account, owner.Character, runId, key, request);
		if ((object)specialDungeonCommitResult != null)
		{
			return specialDungeonCommitResult;
		}
		Validate(run);
		// Check reward capacity before admission. Only FreezeRewards consumes it.
        bool allowsPractice = catalog is PvfNightmareRotation { Challenge: true } or PvfFeatExpedition or PvfContagionRotation;
        if (!allowsPractice) _ = Allowance(owner, week, "reward", catalog.WeeklyRewards);
        bool invalidFee = (allowsPractice || catalog is PvfAfterglowExpedition) ? catalog.Fatigue != 0 || fatigue != null :
            fatigue == null || fatigue.Cost != catalog.Fatigue || SqliteFatigueStore.Project(fatigue) == null;
		if (run.State != AzureMainRun.Phase.Preparing || run.Exited || run.DisconnectedAt.HasValue || run.Generation != 1 || invalidFee)
		{
			throw Bad("admission state/fatigue");
		}
		SpecialDungeonEconomy item = new SpecialDungeonEconomy(owner, checked((uint)inventory.Gold(owner.Account, owner.Character)), 0u, 0u, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), allowsPractice ? Array.Empty<SpecialDungeonUsage>() : new[] { Allowance(owner, week, "entry", catalog.WeeklyEntries) })
		{
			Fatigue = fatigue
		};
		return inventory.CommitSpecialDungeon(owner, new SpecialDungeonCheckpoint(runId, catalog.StorageKey, run.RulesHash, -1L, Serialize(run)), new global::_003C_003Ez__ReadOnlySingleElementList<SpecialDungeonOwner>(owner), key, request, response, new global::_003C_003Ez__ReadOnlySingleElementList<SpecialDungeonEconomy>(item));
	}

    internal string? OpenContent(SpecialDungeonOwner owner) => store.Find(owner.Account, owner.Character)?.Content;

	public AzureMainRun? Find(SpecialDungeonOwner owner, string? id, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(owner.Account, owner.Character, id);
		if (!(savedSpecialDungeon?.Content == catalog.StorageKey))
		{
			return null;
		}
		return Decode(savedSpecialDungeon, now);
	}

	public AzureMainRun[] RecoverOpen(DateTimeOffset now)
	{
		List<AzureMainRun> list = new List<AzureMainRun>();
		foreach (var item in store.OpenRuns(catalog.StorageKey))
		{
			string text = "recovery:" + process;
			if ((object)Battle(item.Owner, item.RunId, text, Encoding.UTF8.GetBytes(text), new byte[1] { 1 }, now, (AzureMainRun _) => true) == null)
			{
				throw Bad("recovery conflict");
			}
			list.Add(Find(item.Owner, item.RunId, now));
		}
		return list.ToArray();
	}

	public SpecialDungeonCommitResult? Battle(SpecialDungeonOwner owner, string id, string key, byte[] request, byte[] response, DateTimeOffset now, Func<AzureMainRun, bool> transition, IReadOnlyList<SpecialDungeonQuestProgress>? quests = null)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(owner.Account, owner.Character, id);
		if (savedSpecialDungeon?.Content != catalog.StorageKey)
		{
			return null;
		}
		SpecialDungeonCommitResult specialDungeonCommitResult = store.FindReceipt(owner.Account, owner.Character, id, key, request);
		if ((object)specialDungeonCommitResult != null)
		{
			return specialDungeonCommitResult;
		}
		if (savedSpecialDungeon.Closed)
		{
			return null;
		}
		AzureMainRun azureMainRun = Decode(savedSpecialDungeon, now);
		AzureMainRun.Checkpoint checkpoint = azureMainRun.Capture();
		if (!transition(azureMainRun))
		{
			return null;
		}
		if (azureMainRun.Claimed != checkpoint.Claimed || azureMainRun.CoinsUsed != checkpoint.CoinsUsed || !((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(azureMainRun.Capture().Rewards).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(checkpoint.Rewards)))
		{
			throw Bad("economics through battle transition");
		}
		IReadOnlyList<SpecialDungeonQuestProgress> questProgress = quests ?? Array.Empty<SpecialDungeonQuestProgress>();
		bool finalClear = checkpoint.State != AzureMainRun.Phase.Succeeded && azureMainRun.State == AzureMainRun.Phase.Succeeded;
		if (questProgress.Count != 0 && (!finalClear || questProgress.Count != 1 || questProgress[0].Owner != owner || questProgress[0].Progress.Quest != (catalog is PvfFinalTrialExpedition ? PvfFinalTrialExpedition.Guide : catalog is PvfCastleExpedition ? PvfCastleExpedition.Guide : catalog is PvfAzureMainCatalog ? 22899 : -1) || questProgress[0].Progress.Expected != 1 || questProgress[0].Progress.Remaining != 0 || questProgress[0].HuntEvent != null))
		{
			throw Bad("quest progress must be the content guide single final-clear delta");
		}
		return Commit(owner, savedSpecialDungeon, azureMainRun, key, request, response, Array.Empty<SpecialDungeonEconomy>(), questProgress, finalClear);
	}

	public SpecialDungeonCheckpoint PrepareBattleUse(SpecialDungeonOwner owner, string id, DateTimeOffset now, Func<AzureMainRun, bool> update)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(owner.Account, owner.Character, id);
		if (savedSpecialDungeon?.Content != catalog.StorageKey || savedSpecialDungeon.Closed)
		{
			throw Bad("missing battle use");
		}
		AzureMainRun azureMainRun = Decode(savedSpecialDungeon, now);
		AzureMainRun.Checkpoint checkpoint = azureMainRun.Capture();
		if (azureMainRun.State == AzureMainRun.Phase.Fighting && update(azureMainRun) && azureMainRun.State == AzureMainRun.Phase.Fighting && azureMainRun.Room == checkpoint.Room && azureMainRun.Generation == checkpoint.Generation && azureMainRun.Connection == checkpoint.Connection && !azureMainRun.Exited && azureMainRun.Loaded == checkpoint.Loaded)
		{
			DateTimeOffset? disconnectedAt = azureMainRun.DisconnectedAt;
			DateTimeOffset? disconnectedAt2 = checkpoint.DisconnectedAt;
			if (disconnectedAt.HasValue == disconnectedAt2.HasValue && (!disconnectedAt.HasValue || !(disconnectedAt.GetValueOrDefault() != disconnectedAt2.GetValueOrDefault())) && azureMainRun.KrakenValue == checkpoint.KrakenValue && azureMainRun.LifeGeneration == checkpoint.LifeGeneration && azureMainRun.X == checkpoint.X && azureMainRun.Y == checkpoint.Y && azureMainRun.Deaths.SequenceEqual(checkpoint.Deaths) && azureMainRun.CoinsUsed >= checkpoint.CoinsUsed && azureMainRun.CoinsUsed <= checkpoint.CoinsUsed + 1 && (azureMainRun.CoinsUsed != checkpoint.CoinsUsed || azureMainRun.Dead == checkpoint.Dead) && (azureMainRun.CoinsUsed != checkpoint.CoinsUsed + 1 || (checkpoint.Dead && !azureMainRun.Dead)))
			{
				Validate(azureMainRun);
				return new SpecialDungeonCheckpoint(id, catalog.StorageKey, azureMainRun.RulesHash, savedSpecialDungeon.Revision, Serialize(azureMainRun));
			}
		}
		throw Bad("battle use transition");
	}

	public bool FreezeRewards(SpecialDungeonOwner owner, string id, string week, DateTimeOffset now, Func<IReadOnlyList<Cn115ContentRewards.Draw>> draw)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(owner.Account, owner.Character, id);
		if (savedSpecialDungeon?.Content != catalog.StorageKey)
		{
			return false;
		}
		AzureMainRun azureMainRun = Decode(savedSpecialDungeon, now);
		if (azureMainRun.RewardsFrozen)
		{
			return true;
		}
		if (savedSpecialDungeon.Closed || azureMainRun.State != AzureMainRun.Phase.Succeeded)
		{
			return false;
		}
        // [SERVER_POLICY] These modes can be practised repeatedly. The first successful clear of the
        // corresponding period consumes one prize atomically. Further practice never draws or duplicates it.
        bool allowsPractice = catalog is PvfNightmareRotation { Challenge: true } or PvfFeatExpedition or PvfContagionRotation;
        bool practice = catalog is PvfContagionRotation { Exercise:true } ||
            allowsPractice && Usage(owner, week, "reward") != 0;
        SpecialDungeonUsage[] charges = allowsPractice
            ? (practice ? [] : [new SpecialDungeonUsage(week, "reward", catalog.CounterDungeon, 1, 1, 0)])
            : [Allowance(owner, week, "reward", catalog.WeeklyRewards)];
		if (!azureMainRun.FreezeRewards(owner, practice ? Array.Empty<Cn115ContentRewards.Draw>() : draw()))
		{
			return false;
		}
		SpecialDungeonEconomy item2 = new SpecialDungeonEconomy(owner, checked((uint)inventory.Gold(owner.Account, owner.Character)), 0u, 0u, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), charges);
		return (object)Commit(owner, savedSpecialDungeon, azureMainRun, "reward-freeze", "reward-freeze"u8.ToArray(), new byte[1] { 1 }, new global::_003C_003Ez__ReadOnlySingleElementList<SpecialDungeonEconomy>(item2)) != null;
	}

	public bool Claim(SpecialDungeonOwner owner, string id, DateTimeOffset now, Cn115ContentRewards rewards)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(owner.Account, owner.Character, id);
		if (savedSpecialDungeon?.Content != catalog.StorageKey)
		{
			return false;
		}
		AzureMainRun azureMainRun = Decode(savedSpecialDungeon, now);
		if (azureMainRun.Claimed)
		{
			return true;
		}
		if (savedSpecialDungeon.Closed || !azureMainRun.RewardsFrozen || azureMainRun.State != AzureMainRun.Phase.Succeeded)
		{
			return false;
		}
		Cn115ContentRewards.Delivery delivery = rewards.AllocateWithMail(inventory.List(owner.Account, owner.Character), azureMainRun.Rewards);
		if ((object)delivery == null)
		{
			return false;
		}
		uint num = checked((uint)inventory.Gold(owner.Account, owner.Character));
		if ((ulong)((long)num + (long)delivery.Direct.Gold) > 4294967295uL)
		{
			return false;
		}
		Guid request = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(catalog.StorageKey + ":" + id)).AsSpan(0, 16));
		long num2 = now.ToUnixTimeSeconds();
		SpecialDungeonEconomy item = new SpecialDungeonEconomy(owner, num, 0u, delivery.Direct.Gold, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), delivery.Direct.Inventory.NewItems, delivery.Direct.Inventory.Updates, Array.Empty<SpecialDungeonUsage>())
		{
			Mail = ((delivery.Mail.Length == 0) ? null : new SpecialDungeonMail(request, catalog is PvfFinalTrialExpedition ? "最终试炼通关奖励" : catalog is PvfCastleExpedition ? "背叛者城堡通关奖励" : catalog is PvfAfterglowExpedition ? "余晖通关奖励" : catalog is PvfContagionRotation ? "世界领主击杀奖励" : catalog is PvfFeatExpedition ? "功绩之忆奖励" : catalog is PvfMoonLakeExpedition ? "月湖奖励" : catalog is PvfTempleExpedition ? "死亡神殿奖励" : catalog is PvfNightmareRotation ? "梦魇奖励" : catalog is PvfLibraryExpedition ? "星龟图书馆奖励" : "蔚蓝号奖励", num2, checked(num2 + 2592000), delivery.Mail))
		};
		if (!azureMainRun.Claim(owner))
		{
			throw Bad("claim transition");
		}
		return (object)Commit(owner, savedSpecialDungeon, azureMainRun, "reward-claim", "reward-claim"u8.ToArray(), new byte[1] { 1 }, new global::_003C_003Ez__ReadOnlySingleElementList<SpecialDungeonEconomy>(item)) != null;
	}

	private SpecialDungeonCommitResult? Commit(SpecialDungeonOwner owner, SavedSpecialDungeon saved, AzureMainRun run, string key, byte[] request, byte[] response, IReadOnlyList<SpecialDungeonEconomy> economy, IReadOnlyList<SpecialDungeonQuestProgress>? quests = null, bool finalClear = false)
	{
		Validate(run);
		return inventory.CommitSpecialDungeon(owner, new SpecialDungeonCheckpoint(saved.RunId, catalog.StorageKey, run.RulesHash, saved.Revision, Serialize(run), run.Exited)
        {
            PassClear = finalClear ? new SpecialDungeonMissionClear(MissionDungeonKind.Higher, new[] { run.Owner }) : null
        }, new global::_003C_003Ez__ReadOnlySingleElementList<SpecialDungeonOwner>(run.Owner), key, request, response, economy, quests);
	}

	private AzureMainRun Decode(SavedSpecialDungeon saved, DateTimeOffset now)
	{
		Envelope envelope = JsonSerializer.Deserialize<Envelope>(saved.Payload) ?? throw Bad("empty checkpoint");
		if (saved.RunId != envelope.State.Id.ToString("N") || saved.RulesHash != envelope.State.RulesHash || !saved.Owners.SequenceEqual(new ReadOnlySpan<SpecialDungeonOwner>(envelope.State.Owner)) || saved.Closed != envelope.State.Exited)
		{
			throw Bad("checkpoint owner/identity");
		}
		AzureMainRun azureMainRun = AzureMainRun.Restore(catalog, scene(envelope.State.Maze), envelope.State);
		if (envelope.Process != process && !azureMainRun.Exited && !azureMainRun.DisconnectedAt.HasValue)
		{
			azureMainRun.Disconnect(azureMainRun.Owner, azureMainRun.Connection, now);
		}
		azureMainRun.Advance(now);
		return azureMainRun;
	}

	private static InvalidDataException Bad(string detail)
	{
		return new InvalidDataException("Azure Main storage: " + detail);
	}
}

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

public sealed class AzureMainRunStore(SqliteSpecialDungeonStore store, SqliteInventoryStore inventory, PvfAzureMainCatalog catalog, Func<int, QuestAdventureProfile> scene)
{
	public sealed record Envelope(string Process, AzureMainRun.Checkpoint State);

	public const string Content = "azure-main";

	private readonly string process = Guid.NewGuid().ToString("N");

	public Cn115GmDropRules? GmDrops { get; set; }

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
		return store.Usage(owner.Account, owner.Character, "azure-main", week, counter, catalog.CounterDungeon);
	}

	private SpecialDungeonUsage Allowance(SpecialDungeonOwner owner, string week, string counter, int limit)
	{
		if (!DateOnly.TryParseExact(week, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var _))
		{
			throw Bad("week key");
		}
		int num = Usage(owner, week, counter);
		int num2 = counter == "reward" ? Access.RewardLimit(limit) : Access.WeeklyLimit(limit);
		if (num >= num2)
		{
			throw Bad("exhausted " + counter);
		}
		return new SpecialDungeonUsage(week, counter, catalog.CounterDungeon, 1, num2, num);
	}

	public SpecialDungeonCommitResult? Create(SpecialDungeonOwner owner, AzureMainRun run, string week, CharacterFatigueConsumption fatigue, string key, byte[] request, byte[] response)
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
		if (run.State != AzureMainRun.Phase.Preparing || run.Exited || run.DisconnectedAt.HasValue || run.Generation != 1 || fatigue.Cost != catalog.Fatigue || (object)SqliteFatigueStore.Project(fatigue) == null)
		{
			throw Bad("admission state/fatigue");
		}
		SpecialDungeonEconomy item = new SpecialDungeonEconomy(owner, checked((uint)inventory.Gold(owner.Account, owner.Character)), 0u, 0u, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonUsage>(Allowance(owner, week, "entry", catalog.WeeklyEntries)))
		{
			Fatigue = fatigue
		};
		return inventory.CommitSpecialDungeon(owner, new SpecialDungeonCheckpoint(runId, "azure-main", run.RulesHash, -1L, Serialize(run)), new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonOwner>(owner), key, request, response, new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonEconomy>(item));
	}

	public AzureMainRun? Find(SpecialDungeonOwner owner, string? id, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(owner.Account, owner.Character, id);
		if (!(savedSpecialDungeon?.Content == "azure-main"))
		{
			return null;
		}
		return Decode(savedSpecialDungeon, now);
	}

	public AzureMainRun[] RecoverOpen(DateTimeOffset now)
	{
		List<AzureMainRun> list = new List<AzureMainRun>();
		foreach (var item in store.OpenRuns("azure-main"))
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

	public SpecialDungeonCommitResult? Battle(SpecialDungeonOwner owner, string id, string key, byte[] request, byte[] response, DateTimeOffset now, Func<AzureMainRun, bool> transition)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(owner.Account, owner.Character, id);
		if (savedSpecialDungeon?.Content != "azure-main")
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
		return Commit(owner, savedSpecialDungeon, azureMainRun, key, request, response, Array.Empty<SpecialDungeonEconomy>());
	}

	public SpecialDungeonCheckpoint PrepareBattleUse(SpecialDungeonOwner owner, string id, DateTimeOffset now, Func<AzureMainRun, bool> update)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(owner.Account, owner.Character, id);
		if (savedSpecialDungeon?.Content != "azure-main" || savedSpecialDungeon.Closed)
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
				return new SpecialDungeonCheckpoint(id, "azure-main", azureMainRun.RulesHash, savedSpecialDungeon.Revision, Serialize(azureMainRun));
			}
		}
		throw Bad("battle use transition");
	}

	public bool FreezeRewards(SpecialDungeonOwner owner, string id, string week, DateTimeOffset now, Func<IReadOnlyList<Cn115ContentRewards.Draw>> draw)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(owner.Account, owner.Character, id);
		if (savedSpecialDungeon?.Content != "azure-main")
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
		SpecialDungeonUsage item = Allowance(owner, week, "reward", catalog.WeeklyRewards);
		if (!azureMainRun.FreezeRewards(owner, draw()))
		{
			return false;
		}
		SpecialDungeonEconomy item2 = new SpecialDungeonEconomy(owner, checked((uint)inventory.Gold(owner.Account, owner.Character)), 0u, 0u, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonUsage>(item));
		return (object)Commit(owner, savedSpecialDungeon, azureMainRun, "reward-freeze", "reward-freeze"u8.ToArray(), new byte[1] { 1 }, new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonEconomy>(item2)) != null;
	}

	public bool Claim(SpecialDungeonOwner owner, string id, DateTimeOffset now, Cn115ContentRewards rewards)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(owner.Account, owner.Character, id);
		if (savedSpecialDungeon?.Content != "azure-main")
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
		uint num = checked((uint)inventory.Gold(owner.Account, owner.Character));
		uint grantedGold = ((object)delivery == null) ? 0u : (uint)Math.Min((ulong)delivery.Direct.Gold, (ulong)(uint.MaxValue - num));
		CashShopDelivery[] newItems = ((object)delivery == null) ? Array.Empty<CashShopDelivery>() : delivery.Direct.Inventory.NewItems;
		InventoryStackUpdate[] updates = ((object)delivery == null) ? Array.Empty<InventoryStackUpdate>() : delivery.Direct.Inventory.Updates;
		MailAttachment[] mailItems = ((object)delivery == null) ? Array.Empty<MailAttachment>() : delivery.Mail;
		Guid request = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes("azure-main:" + id)).AsSpan(0, 16));
		long num2 = now.ToUnixTimeSeconds();
		SpecialDungeonEconomy item = new SpecialDungeonEconomy(owner, num, 0u, grantedGold, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), newItems, updates, Array.Empty<SpecialDungeonUsage>())
		{
			Mail = ((mailItems.Length == 0) ? null : new SpecialDungeonMail(request, "蔚蓝号奖励", num2, checked(num2 + 2592000), mailItems))
		};
		if (!azureMainRun.Claim(owner))
		{
			throw Bad("claim transition");
		}
		return (object)Commit(owner, savedSpecialDungeon, azureMainRun, "reward-claim", "reward-claim"u8.ToArray(), new byte[1] { 1 }, new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonEconomy>(item)) != null;
	}

	private SpecialDungeonCommitResult? Commit(SpecialDungeonOwner owner, SavedSpecialDungeon saved, AzureMainRun run, string key, byte[] request, byte[] response, IReadOnlyList<SpecialDungeonEconomy> economy)
	{
		Validate(run);
		return inventory.CommitSpecialDungeon(owner, new SpecialDungeonCheckpoint(saved.RunId, "azure-main", run.RulesHash, saved.Revision, Serialize(run), run.Exited), new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonOwner>(run.Owner), key, request, response, economy);
	}

	private AzureMainRun Decode(SavedSpecialDungeon saved, DateTimeOffset now)
	{
		if (saved.Content != Content)
		{
			throw new InvalidDataException("Another special run owns this character");
		}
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

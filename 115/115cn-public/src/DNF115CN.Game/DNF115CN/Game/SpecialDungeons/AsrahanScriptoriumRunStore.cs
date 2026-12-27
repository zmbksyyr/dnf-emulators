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

public sealed class AsrahanScriptoriumRunStore(SqliteSpecialDungeonStore store, SqliteInventoryStore inventory, PvfAsrahanScriptoriumCatalog rules, Cn115AsrahanScriptoriumOptions options)
{
	public sealed record Envelope(string Process, AsrahanScriptoriumRun.Checkpoint State);

	public sealed record Transition(byte[] Response)
	{
		public SpecialDungeonExperience? Experience { get; set; }

		public IReadOnlyList<SpecialDungeonQuestProgress> Quests { get; set; } = Array.Empty<SpecialDungeonQuestProgress>();
	}

	public const string Content = "asrahan-scriptorium";

	private readonly string process = Guid.NewGuid().ToString("N");

	public Cn115GmDropRules? GmDrops { get; set; }

	public int WeeklyEntryLimit => (GmDrops?.Access ?? new DungeonAccessSettings()).WeeklyLimit(options.WeeklyEntries);

	public int EntryTicketCount
	{
		get
		{
			Cn115GmDropRules? gmDrops = GmDrops;
			if (gmDrops == null || !gmDrops.Access.FreeEntryMaterials)
			{
				return rules.TicketCount;
			}
			return 0;
		}
	}

	public int Entries(SpecialDungeonOwner owner, string period)
	{
		return store.Usage(owner.Account, owner.Character, "asrahan-scriptorium", period, "entry", -1);
	}

	private byte[] Serialize(AsrahanScriptoriumRun run)
	{
		return JsonSerializer.SerializeToUtf8Bytes(new Envelope(process, run.Capture()));
	}

	private void Validate(AsrahanScriptoriumRun run)
	{
		AsrahanScriptoriumRun.Restore(rules, options, run.Capture(), cold: false);
	}

	private SpecialDungeonEconomy Empty(SpecialDungeonOwner owner)
	{
		return new SpecialDungeonEconomy(owner, checked((uint)inventory.Gold(owner.Account, owner.Character)), 0u, 0u, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), Array.Empty<SpecialDungeonUsage>());
	}

	public SpecialDungeonCommitResult? Create(SpecialDungeonOwner owner, AsrahanScriptoriumRun run, DateTimeOffset now)
	{
		Validate(run);
		if (run.Owner != owner || run.State != AsrahanScriptoriumRun.RunState.Ready || run.Period != Cn115AsrahanScriptoriumOptions.Week(now))
		{
			throw Bad("creation owner/week");
		}
		if (Entries(owner, run.Period) >= WeeklyEntryLimit)
		{
			return null;
		}
		return inventory.CommitSpecialDungeon(owner, new SpecialDungeonCheckpoint(run.Id.ToString("N"), "asrahan-scriptorium", rules.Fingerprint, -1L, Serialize(run)), new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonOwner>(owner), "create", new byte[1], new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
	}

	public SpecialDungeonCommitResult? Admit(SpecialDungeonOwner owner, string id, long connection, SpecialDungeonEconomy quote, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(owner.Account, owner.Character, id);
		if (savedSpecialDungeon?.Content != "asrahan-scriptorium")
		{
			return null;
		}
		byte[] bytes = Encoding.UTF8.GetBytes("entry");
		SpecialDungeonCommitResult specialDungeonCommitResult = store.FindReceipt(owner.Account, owner.Character, id, "entry", bytes);
		if ((object)specialDungeonCommitResult != null)
		{
			return specialDungeonCommitResult;
		}
		if (savedSpecialDungeon.Closed)
		{
			return null;
		}
		AsrahanScriptoriumRun asrahanScriptoriumRun = Decode(savedSpecialDungeon);
		SpecialDungeonEconomy b = new SpecialDungeonEconomy(owner, quote.ExpectedGold, 0u, 0u, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), Array.Empty<SpecialDungeonUsage>());
		if (!Same(quote with
		{
			Materials = Array.Empty<EquipmentMaterialConsumption>(),
			Shared = Array.Empty<EquipmentSharedConsumption>(),
			Fatigue = null
		}, b) || quote.Owner != owner)
		{
			throw Bad("entry quote extras");
		}
		Dictionary<uint, long> dictionary = (from m in quote.Materials.Select((EquipmentMaterialConsumption m) => ((uint Item, long Count))(Item: m.Item.Item, Count: m.Count)).Concat(quote.Shared.Select((EquipmentSharedConsumption m) => ((uint Item, long Count))(Item: m.Item, Count: m.Count)))
			group m by m.Item).ToDictionary((IGrouping<uint, (uint Item, long Count)> g) => g.Key, (IGrouping<uint, (uint Item, long Count)> g) => g.Sum(((uint Item, long Count) m) => m.Count));
		int entryTicketCount = EntryTicketCount;
		bool num;
		if (entryTicketCount != 0)
		{
			if (dictionary.Count != 1)
			{
				goto IL_021a;
			}
			num = dictionary.GetValueOrDefault(checked((uint)rules.Ticket)) != entryTicketCount;
		}
		else
		{
			num = dictionary.Count != 0;
		}
		if (!num)
		{
			CharacterFatigueConsumption fatigue = quote.Fatigue;
			if ((object)fatigue != null && fatigue.Cost == rules.Fatigue && (object)SqliteFatigueStore.Project(fatigue) != null)
			{
				if (!asrahanScriptoriumRun.Start(connection, now))
				{
					return null;
				}
				int num2 = Entries(owner, asrahanScriptoriumRun.Period);
				if (num2 >= WeeklyEntryLimit)
				{
					return null;
				}
				SpecialDungeonEconomy item = quote with
				{
					Usage = new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonUsage>(new SpecialDungeonUsage(asrahanScriptoriumRun.Period, "entry", -1, 1, WeeklyEntryLimit, num2))
				};
				Validate(asrahanScriptoriumRun);
				return inventory.CommitSpecialDungeon(owner, new SpecialDungeonCheckpoint(id, "asrahan-scriptorium", rules.Fingerprint, savedSpecialDungeon.Revision, Serialize(asrahanScriptoriumRun)), new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonOwner>(owner), "entry", bytes, new byte[1] { 1 }, new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonEconomy>(item));
			}
		}
		goto IL_021a;
		IL_021a:
		throw Bad("entry costs");
	}

	public AsrahanScriptoriumRun? Find(SpecialDungeonOwner owner, string? id)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(owner.Account, owner.Character, id);
		if (!(savedSpecialDungeon?.Content == "asrahan-scriptorium"))
		{
			return null;
		}
		return Decode(savedSpecialDungeon);
	}

	public AsrahanScriptoriumRun[] RecoverOpen()
	{
		List<AsrahanScriptoriumRun> list = new List<AsrahanScriptoriumRun>();
		foreach (var item in store.OpenRuns("asrahan-scriptorium"))
		{
			string text = "recovery:" + process;
			if ((object)Execute(item.Owner, item.RunId, text, Encoding.UTF8.GetBytes(text), (AsrahanScriptoriumRun _) => new Transition(new byte[1] { 1 })) == null)
			{
				throw Bad("recovery conflict");
			}
			list.Add(Find(item.Owner, item.RunId));
		}
		return list.ToArray();
	}

	public SpecialDungeonCommitResult? Execute(SpecialDungeonOwner owner, string id, string key, byte[] identity, Func<AsrahanScriptoriumRun, Transition> transition)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(owner.Account, owner.Character, id);
		if (savedSpecialDungeon?.Content != "asrahan-scriptorium")
		{
			return null;
		}
		SpecialDungeonCommitResult specialDungeonCommitResult = store.FindReceipt(owner.Account, owner.Character, id, key, identity);
		if ((object)specialDungeonCommitResult != null)
		{
			return specialDungeonCommitResult;
		}
		if (savedSpecialDungeon.Closed)
		{
			return null;
		}
		AsrahanScriptoriumRun asrahanScriptoriumRun = Decode(savedSpecialDungeon);
		AsrahanScriptoriumRun.Checkpoint checkpoint = asrahanScriptoriumRun.Capture();
		Transition transition2 = transition(asrahanScriptoriumRun);
		AsrahanScriptoriumRun.Checkpoint checkpoint2 = asrahanScriptoriumRun.Capture();
		int num = checkpoint2.Ledger.Deaths.Length - checkpoint.Ledger.Deaths.Length;
		int num2;
		if (!(owner != asrahanScriptoriumRun.Owner))
		{
			DateTimeOffset? startedAt = checkpoint.StartedAt;
			DateTimeOffset? startedAt2 = checkpoint2.StartedAt;
			if (startedAt.HasValue == startedAt2.HasValue && (!startedAt.HasValue || !(startedAt.GetValueOrDefault() != startedAt2.GetValueOrDefault())) && checkpoint.Delivered == checkpoint2.Delivered)
			{
				num2 = ((asrahanScriptoriumRun.State == AsrahanScriptoriumRun.RunState.Complete) ? 1 : 0);
				goto IL_0135;
			}
		}
		num2 = 1;
		goto IL_0135;
		IL_0135:
		bool flag = (byte)num2 != 0;
		if (!flag)
		{
			bool flag2 = ((num < 0 || num > 1) ? true : false);
			flag = flag2;
		}
		if (flag || !checkpoint.Ledger.Deaths.SequenceEqual(checkpoint2.Ledger.Deaths.Take(checkpoint.Ledger.Deaths.Length)) || transition2.Quests.Any((SpecialDungeonQuestProgress q) => q.Owner != owner) || (num == 0 && ((object)transition2.Experience != null || transition2.Quests.Count > 0)))
		{
			throw Bad("transition economics");
		}
		Validate(asrahanScriptoriumRun);
		SpecialDungeonEconomy[] economy = (((object)transition2.Experience == null) ? Array.Empty<SpecialDungeonEconomy>() : new SpecialDungeonEconomy[1] { Empty(owner) with
		{
			Experience = transition2.Experience
		} });
		return inventory.CommitSpecialDungeon(owner, new SpecialDungeonCheckpoint(id, "asrahan-scriptorium", rules.Fingerprint, savedSpecialDungeon.Revision, Serialize(asrahanScriptoriumRun), asrahanScriptoriumRun.Closed), new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonOwner>(owner), key, identity, transition2.Response, economy, transition2.Quests);
	}

	public SpecialDungeonCommitResult? ClaimBatch(SpecialDungeonOwner owner, string id, int before, Cn115ContentRewards delivery, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(owner.Account, owner.Character, id);
		if (savedSpecialDungeon?.Content != "asrahan-scriptorium")
		{
			return null;
		}
		string text = "claim:" + before;
		byte[] bytes = Encoding.UTF8.GetBytes(text);
		SpecialDungeonCommitResult specialDungeonCommitResult = store.FindReceipt(owner.Account, owner.Character, id, text, bytes);
		if ((object)specialDungeonCommitResult != null)
		{
			return specialDungeonCommitResult;
		}
		if (savedSpecialDungeon.Closed)
		{
			return null;
		}
		AsrahanScriptoriumRun asrahanScriptoriumRun = Decode(savedSpecialDungeon);
		if (asrahanScriptoriumRun.Owner != owner || asrahanScriptoriumRun.State != AsrahanScriptoriumRun.RunState.Claimable || asrahanScriptoriumRun.Delivered != before)
		{
			return null;
		}
		Cn115ContentRewards.Draw[] array = asrahanScriptoriumRun.NextDelivery();
		IReadOnlyList<InventoryItemRecord> stored = inventory.List(owner.Account, owner.Character);
		int num = Math.Max(0, 100 - Enumerable.Count(inventory.Mail(owner.Account, owner.Character), (StoredMail m) => m.Status == 0 && m.ExpiresAt > now.ToUnixTimeSeconds()));
		Cn115ContentRewards.Delivery delivery2 = delivery.AllocateWithMail(stored, array);
		while ((object)delivery2 != null && delivery2.Mail.Length > num && array.Length != 0)
		{
			array = array[..^1];
			delivery2 = delivery.AllocateWithMail(stored, array);
		}
		if (array.Length == 0 && asrahanScriptoriumRun.NextDelivery().Length != 0)
		{
			return null;
		}
		if ((object)delivery2 == null || !asrahanScriptoriumRun.CommitDelivery(before, array.Length))
		{
			return null;
		}
		SpecialDungeonEconomy specialDungeonEconomy = Empty(owner);
		long num2 = now.ToUnixTimeSeconds();
		Guid request = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"scriptorium-mail:{id}:{before}")).AsSpan(0, 16));
		SpecialDungeonEconomy item = specialDungeonEconomy with
		{
			GoldReward = delivery2.Direct.Gold,
			Deliveries = delivery2.Direct.Inventory.NewItems,
			StackUpdates = delivery2.Direct.Inventory.Updates,
			Mail = ((delivery2.Mail.Length == 0) ? null : new SpecialDungeonMail(request, "缥渺殿记录室奖励", num2, checked(num2 + 2592000), delivery2.Mail))
		};
		Validate(asrahanScriptoriumRun);
		return inventory.CommitSpecialDungeon(owner, new SpecialDungeonCheckpoint(id, "asrahan-scriptorium", rules.Fingerprint, savedSpecialDungeon.Revision, Serialize(asrahanScriptoriumRun), asrahanScriptoriumRun.Closed), new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonOwner>(owner), text, bytes, new byte[1] { 1 }, new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonEconomy>(item));
	}

	public SpecialDungeonCheckpoint PrepareBattleUse(SpecialDungeonOwner owner, string id, Func<AsrahanScriptoriumRun, bool> update)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(owner.Account, owner.Character, id);
		if (savedSpecialDungeon?.Content != "asrahan-scriptorium" || savedSpecialDungeon.Closed)
		{
			throw Bad("battle owner");
		}
		AsrahanScriptoriumRun asrahanScriptoriumRun = Decode(savedSpecialDungeon);
		AsrahanScriptoriumRun.Checkpoint checkpoint = asrahanScriptoriumRun.Capture();
		if (!update(asrahanScriptoriumRun))
		{
			throw Bad("battle state");
		}
		if (!Same(asrahanScriptoriumRun.Capture() with
		{
			Dead = checkpoint.Dead,
			LifeGeneration = checkpoint.LifeGeneration,
			Revives = checkpoint.Revives,
			LifeX = checkpoint.LifeX,
			LifeY = checkpoint.LifeY
		}, checkpoint))
		{
			throw Bad("battle mutation");
		}
		Validate(asrahanScriptoriumRun);
		return new SpecialDungeonCheckpoint(id, "asrahan-scriptorium", rules.Fingerprint, savedSpecialDungeon.Revision, Serialize(asrahanScriptoriumRun));
	}

	private AsrahanScriptoriumRun Decode(SavedSpecialDungeon saved)
	{
		if (saved.Content != Content)
		{
			throw new InvalidDataException("Another special run owns this character");
		}
		Envelope envelope = JsonSerializer.Deserialize<Envelope>(saved.Payload) ?? throw Bad("checkpoint");
		AsrahanScriptoriumRun run = AsrahanScriptoriumRun.Restore(rules, options, envelope.State, envelope.Process != process);
		if (saved.RunId != run.Id.ToString("N") || saved.RulesHash != rules.Fingerprint || saved.Closed != run.Closed || saved.Owners.Any((SpecialDungeonOwner o) => o != run.Owner) || (!saved.Closed && saved.Owners.Length != 1))
		{
			throw Bad("checkpoint identity");
		}
		return run;
	}

	private static bool Same<T>(T a, T b)
	{
		return JsonSerializer.Serialize(a) == JsonSerializer.Serialize(b);
	}

	private static InvalidDataException Bad(string detail)
	{
		return new InvalidDataException("Invalid Scriptorium store " + detail);
	}
}

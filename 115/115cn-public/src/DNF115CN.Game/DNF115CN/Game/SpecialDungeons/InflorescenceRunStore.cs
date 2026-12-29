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

public sealed class InflorescenceRunStore(SqliteSpecialDungeonStore store, SqliteInventoryStore inventory, PvfInflorescenceCatalog rules, int disconnectSeconds)
{
	public sealed record Envelope(string Process, InflorescenceRun.Checkpoint State);

	public sealed record Transition(byte[] Response)
	{
		public IReadOnlyList<SpecialDungeonQuestProgress> Quests { get; set; } = Array.Empty<SpecialDungeonQuestProgress>();
	}

	public const string Content = "infinite-inflorescence";

	public const string MailSender = "无尽妖谱";

	private const int MailboxCapacity = 100;

	private readonly string process = Guid.NewGuid().ToString("N");

	public Cn115GmDropRules? GmDrops { get; set; }

	public int StoneCost
	{
		get
		{
			Cn115GmDropRules? gmDrops = GmDrops;
			if (gmDrops == null || !gmDrops.Access.FreeEntryMaterials)
			{
				return rules.StoneCost;
			}
			return 0;
		}
	}

	private byte[] Serialize(InflorescenceRun run)
	{
		return JsonSerializer.SerializeToUtf8Bytes(new Envelope(process, run.Capture()));
	}

	private void Validate(InflorescenceRun run, DateTimeOffset now)
	{
		if (run.DisconnectSeconds != disconnectSeconds)
		{
			throw Bad("recovery policy changed");
		}
		InflorescenceRun.Restore(rules, run.Capture(), now, cold: false);
	}

	private SpecialDungeonEconomy Empty(SpecialDungeonOwner owner)
	{
		return new SpecialDungeonEconomy(owner, checked((uint)inventory.Gold(owner.Account, owner.Character)), 0u, 0u, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), Array.Empty<SpecialDungeonUsage>());
	}

	public SpecialDungeonCommitResult? Create(SpecialDungeonOwner owner, InflorescenceRun run, DateTimeOffset now)
	{
		Validate(run, now);
		if (run.Owner != owner || run.State != InflorescenceRun.RunState.Ready)
		{
			throw Bad("creation owner/state");
		}
		return inventory.CommitSpecialDungeon(owner, new SpecialDungeonCheckpoint(run.Id.ToString("N"), "infinite-inflorescence", rules.Fingerprint, -1L, Serialize(run)), new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonOwner>(owner), "create", new byte[1], new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
	}

	public SpecialDungeonCommitResult? Admit(SpecialDungeonOwner owner, string id, long connection, SpecialDungeonEconomy quote, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(owner.Account, owner.Character, id);
		if (savedSpecialDungeon?.Content != "infinite-inflorescence")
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
		InflorescenceRun inflorescenceRun = Decode(savedSpecialDungeon, now);
		if (quote.Owner != owner || !Same(quote with
		{
			Materials = Array.Empty<EquipmentMaterialConsumption>(),
			Shared = Array.Empty<EquipmentSharedConsumption>(),
			Fatigue = null
		}, Empty(owner) with
		{
			ExpectedGold = quote.ExpectedGold
		}))
		{
			throw Bad("entry quote extras");
		}
		if (quote.Materials.Where((EquipmentMaterialConsumption m) => rules.Stones.Contains(checked((int)m.Item.Item))).Sum((EquipmentMaterialConsumption m) => m.Count) + quote.Shared.Where((EquipmentSharedConsumption m) => rules.Stones.Contains(checked((int)m.Item))).Sum((EquipmentSharedConsumption m) => m.Count) == StoneCost && !quote.Materials.Any((EquipmentMaterialConsumption m) => !rules.Stones.Contains(checked((int)m.Item.Item))) && !quote.Shared.Any((EquipmentSharedConsumption m) => !rules.Stones.Contains(checked((int)m.Item))))
		{
			CharacterFatigueConsumption fatigue = quote.Fatigue;
			if ((object)fatigue != null && fatigue.Cost <= rules.Fatigue && (fatigue.Cost >= Math.Min(rules.Fatigue, rules.MinimumFatigue) || fatigue.Waived) && (object)SqliteFatigueStore.Project(fatigue) != null)
			{
				if (!inflorescenceRun.Start(connection, now))
				{
					return null;
				}
				Validate(inflorescenceRun, now);
				return inventory.CommitSpecialDungeon(owner, new SpecialDungeonCheckpoint(id, "infinite-inflorescence", rules.Fingerprint, savedSpecialDungeon.Revision, Serialize(inflorescenceRun)), new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonOwner>(owner), "entry", bytes, new byte[1] { 1 }, new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonEconomy>(quote));
			}
		}
		throw Bad("entry costs");
	}

	public InflorescenceRun? Find(SpecialDungeonOwner owner, string? id, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(owner.Account, owner.Character, id);
		if (!(savedSpecialDungeon?.Content == "infinite-inflorescence"))
		{
			return null;
		}
		return Decode(savedSpecialDungeon, now);
	}

	public InflorescenceRun[] RecoverOpen(DateTimeOffset now)
	{
		List<InflorescenceRun> list = new List<InflorescenceRun>();
		foreach (var item3 in store.OpenRuns("infinite-inflorescence"))
		{
			string item = item3.RunId;
			SpecialDungeonOwner item2 = item3.Owner;
			string text = "recover:" + process;
			if ((object)Execute(item2, item, text, Encoding.UTF8.GetBytes(text), now, (InflorescenceRun _) => new Transition(new byte[1] { 1 })) == null)
			{
				throw Bad("recovery conflict");
			}
			list.Add(Find(item2, item, now));
		}
		return list.ToArray();
	}

	public SpecialDungeonCommitResult? Execute(SpecialDungeonOwner owner, string id, string key, byte[] identity, DateTimeOffset now, Func<InflorescenceRun, Transition> transition)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(owner.Account, owner.Character, id);
		if (savedSpecialDungeon?.Content != "infinite-inflorescence")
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
		InflorescenceRun inflorescenceRun = Decode(savedSpecialDungeon, now);
		InflorescenceRun.Checkpoint checkpoint = inflorescenceRun.Capture();
		Transition transition2 = transition(inflorescenceRun);
		InflorescenceRun.Checkpoint checkpoint2 = inflorescenceRun.Capture();
		if (!(owner != inflorescenceRun.Owner))
		{
			DateTimeOffset? startedAt = checkpoint.StartedAt;
			DateTimeOffset? startedAt2 = checkpoint2.StartedAt;
			if (startedAt.HasValue == startedAt2.HasValue && (!startedAt.HasValue || !(startedAt.GetValueOrDefault() != startedAt2.GetValueOrDefault())) && checkpoint.Finished == checkpoint2.Finished && transition2.Quests.Count == 0 && checkpoint2.Grants.Length >= checkpoint.Grants.Length && checkpoint.Grants.SequenceEqual(checkpoint2.Grants.Take(checkpoint.Grants.Length)))
			{
				Validate(inflorescenceRun, now);
				return inventory.CommitSpecialDungeon(owner, new SpecialDungeonCheckpoint(id, "infinite-inflorescence", rules.Fingerprint, savedSpecialDungeon.Revision, Serialize(inflorescenceRun), inflorescenceRun.Closed), new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonOwner>(owner), key, identity, transition2.Response, Array.Empty<SpecialDungeonEconomy>(), transition2.Quests);
			}
		}
		throw Bad("transition");
	}

	public SpecialDungeonCommitResult? Finish(SpecialDungeonOwner owner, string id, string key, byte[] identity, DateTimeOffset now, Cn115ContentRewards rewards, Func<InflorescenceRun, Transition> transition)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(owner.Account, owner.Character, id);
		if (savedSpecialDungeon?.Content != "infinite-inflorescence")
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
		InflorescenceRun inflorescenceRun = Decode(savedSpecialDungeon, now);
		InflorescenceRun.Checkpoint checkpoint = inflorescenceRun.Capture();
		Transition transition2 = transition(inflorescenceRun);
		InflorescenceRun.Checkpoint checkpoint2 = inflorescenceRun.Capture();
		if (owner != inflorescenceRun.Owner || checkpoint.State != InflorescenceRun.RunState.Exploring || checkpoint2.State != InflorescenceRun.RunState.Finished || transition2.Quests.Any((SpecialDungeonQuestProgress q) => q.Owner != owner) || (checkpoint2.Finished != InflorescenceRun.Outcome.Cleared && transition2.Quests.Count != 0) || checkpoint2.Grants.Length < checkpoint.Grants.Length || !checkpoint.Grants.SequenceEqual(checkpoint2.Grants.Take(checkpoint.Grants.Length)))
		{
			throw Bad("settlement");
		}
		List<SpecialDungeonEconomy> list = new List<SpecialDungeonEconomy>();
		PvfInflorescenceCatalog.Award[] rewards2 = inflorescenceRun.Rewards;
		long created;
		Guid mailId;
		if (rewards2.Length != 0)
		{
			PvfContentRewardRecipe.Selection[] array = rewards2.Select((PvfInflorescenceCatalog.Award a) => checked(new PvfContentRewardRecipe.Selection((uint)a.Item, (uint)a.Count, null))).ToArray();
			Cn115ContentRewards.Draw[] array2 = rewards.ResolveSelections(array, "infinite-inflorescence", InflorescenceRun.Random(inflorescenceRun.Seed, "mail"));
			if (array2.Length != array.Length || !array2.Zip(array).All(((Cn115ContentRewards.Draw First, PvfContentRewardRecipe.Selection Second) p) => p.First.Item.Item == p.Second.Item && p.First.Item.Quantity == p.Second.Count))
			{
				throw Bad("reward carrier expansion");
			}
			created = now.ToUnixTimeSeconds();
			int num = 100 - Enumerable.Count(inventory.Mail(owner.Account, owner.Character), (StoredMail m) => m.Status == 0 && m.ExpiresAt > created);
			mailId = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"inflorescence-mail:{id}:{owner.Character}")).AsSpan(0, 16));
			if (array2.Length <= num)
			{
				SpecialDungeonEconomy specialDungeonEconomy = Empty(owner) with { };
				List<MailAttachment> list2 = new List<MailAttachment>();
				list2.AddRange(array2.Select((Cn115ContentRewards.Draw d) => d.Item));
				specialDungeonEconomy.Mail = Mail(new _003C_003Ez__ReadOnlyList<MailAttachment>(list2));
				list.Add(specialDungeonEconomy);
			}
			else
			{
				Cn115ContentRewards.Delivery delivery = rewards.AllocateWithMail(inventory.List(owner.Account, owner.Character), array2);
				if ((object)delivery == null || delivery.Mail.Length > num || delivery.Direct.Gold != 0)
				{
					return null;
				}
				list.Add(Empty(owner) with
				{
					Deliveries = delivery.Direct.Inventory.NewItems,
					StackUpdates = delivery.Direct.Inventory.Updates,
					Mail = ((delivery.Mail.Length == 0) ? null : Mail(delivery.Mail))
				});
			}
		}
		Validate(inflorescenceRun, now);
		return inventory.CommitSpecialDungeon(owner, new SpecialDungeonCheckpoint(id, "infinite-inflorescence", rules.Fingerprint, savedSpecialDungeon.Revision, Serialize(inflorescenceRun)), new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonOwner>(owner), key, identity, transition2.Response, list, transition2.Quests);
		SpecialDungeonMail Mail(IReadOnlyList<MailAttachment> items)
		{
			return new SpecialDungeonMail(mailId, "无尽妖谱", created, checked(created + 2592000), items);
		}
	}

	public SpecialDungeonCheckpoint PrepareBattleUse(SpecialDungeonOwner owner, string id, DateTimeOffset now, Func<InflorescenceRun, bool> update)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(owner.Account, owner.Character, id);
		if (savedSpecialDungeon?.Content != "infinite-inflorescence" || savedSpecialDungeon.Closed)
		{
			throw Bad("battle use owner");
		}
		InflorescenceRun inflorescenceRun = Decode(savedSpecialDungeon, now);
		InflorescenceRun.Checkpoint checkpoint = inflorescenceRun.Capture();
		if (!update(inflorescenceRun))
		{
			throw Bad("battle use state");
		}
		if (!Same(inflorescenceRun.Capture() with
		{
			Dead = checkpoint.Dead,
			LifeGeneration = checkpoint.LifeGeneration,
			Revives = checkpoint.Revives,
			LifeX = checkpoint.LifeX,
			LifeY = checkpoint.LifeY
		}, checkpoint))
		{
			throw Bad("battle use transition");
		}
		Validate(inflorescenceRun, now);
		return new SpecialDungeonCheckpoint(id, "infinite-inflorescence", rules.Fingerprint, savedSpecialDungeon.Revision, Serialize(inflorescenceRun));
	}

	private InflorescenceRun Decode(SavedSpecialDungeon saved, DateTimeOffset now)
	{
		if (saved.Content != Content)
		{
			throw new InvalidDataException("Another special run owns this character");
		}
		Envelope envelope = JsonSerializer.Deserialize<Envelope>(saved.Payload) ?? throw Bad("checkpoint");
		InflorescenceRun run = InflorescenceRun.Restore(rules, envelope.State, now, envelope.Process != process);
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

	private static InvalidDataException Bad(string reason)
	{
		return new InvalidDataException("Invalid Infinite Inflorescence storage " + reason);
	}
}

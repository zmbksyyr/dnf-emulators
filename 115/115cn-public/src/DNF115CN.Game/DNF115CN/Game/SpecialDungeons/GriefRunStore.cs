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

public sealed class GriefRunStore(SqliteSpecialDungeonStore store, SqliteInventoryStore inventory, PvfGriefCatalog rules, Func<int, PvfLegacyRaidScene> scene, int disconnectSeconds, Func<DateTimeOffset, string> day)
{
	public sealed record Envelope(string Process, GriefRun.Checkpoint State);

	public sealed record Transition(byte[] Response)
	{
		public IReadOnlyList<SpecialDungeonQuestProgress> Quests { get; set; } = Array.Empty<SpecialDungeonQuestProgress>();
	}

	public const string Content = "grief";

	private const string Lifetime = "lifetime";

	private readonly string process = Guid.NewGuid().ToString("N");

	public Cn115GmDropRules? GmDrops { get; set; }

	private byte[] Serialize(GriefRun run)
	{
		return JsonSerializer.SerializeToUtf8Bytes(new Envelope(process, run.Capture()));
	}

	public int Cleared(SpecialDungeonOwner owner)
	{
		return store.Usage(owner.Account, owner.Character, "grief", "lifetime", "floor", -1);
	}

	public int DailyClears(SpecialDungeonOwner owner, DateTimeOffset now)
	{
		return store.Usage(owner.Account, owner.Character, "grief", Day(now), "clear", -1);
	}

	public int Entries(SpecialDungeonOwner owner, DateTimeOffset now)
	{
		return store.Usage(owner.Account, owner.Character, "grief", Day(now), "entry", -1);
	}

	private string Day(DateTimeOffset now)
	{
		string text = day(now);
		if (text != null)
		{
			int length = text.Length;
			if (length > 0 && length <= 64)
			{
				return text;
			}
		}
		throw Bad("reset period");
	}

	private SpecialDungeonUsage[] Progress(GriefRun run, DateTimeOffset at, bool grant)
	{
		return new SpecialDungeonUsage[2]
		{
			new SpecialDungeonUsage("lifetime", "floor", -1, grant ? 1 : 0, rules.Floors.Count, run.Before)
			{
				CheckOnly = !grant
			},
			new SpecialDungeonUsage(Day(at), "clear", -1, grant ? 1 : 0, 1, 0)
			{
				CheckOnly = !grant
			}
		};
	}

	private SpecialDungeonEconomy ProgressOnly(GriefRun run, DateTimeOffset at)
	{
		return new SpecialDungeonEconomy(run.Owner, checked((uint)inventory.Gold(run.Owner.Account, run.Owner.Character)), 0u, 0u, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), Progress(run, at, grant: false));
	}

	private void Validate(GriefRun run, DateTimeOffset now)
	{
		if (run.DisconnectSeconds != disconnectSeconds)
		{
			throw Bad("recovery policy changed");
		}
		GriefRun.Restore(rules, scene(run.Floor), run.Capture(), now, disconnect: false);
	}

	public SpecialDungeonCommitResult? Create(SpecialDungeonOwner actor, GriefRun run, string key, byte[] identity, byte[] response, DateTimeOffset now)
	{
		run.FreezeGm(GmDrops?.Snapshot.Profile(run.Encounter.Scene.Profile.Id, run.Encounter.Scene.Profile.Difficulty), GmDrops?.Access ?? new DungeonAccessSettings());
		Validate(run, now);
		if (actor != run.Owner || run.State != GriefRun.RunState.Ready)
		{
			throw Bad("creation owner/state");
		}
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(run.Id.ToString("N"), "grief", rules.Fingerprint, -1L, Serialize(run)), new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonOwner>(actor), key, identity, response, new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonEconomy>(ProgressOnly(run, now)));
	}

	public GriefRun? Find(SpecialDungeonOwner actor, string? id, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (!(savedSpecialDungeon?.Content == "grief"))
		{
			return null;
		}
		return Decode(savedSpecialDungeon, now);
	}

	public SpecialDungeonCommitResult? Admit(SpecialDungeonOwner actor, string id, long connection, Cn115EquipmentPayment.Plan payment, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "grief")
		{
			return null;
		}
		byte[] bytes = Encoding.UTF8.GetBytes("entry");
		SpecialDungeonCommitResult specialDungeonCommitResult = store.FindReceipt(actor.Account, actor.Character, id, "entry", bytes);
		if ((object)specialDungeonCommitResult != null)
		{
			return specialDungeonCommitResult;
		}
		if (savedSpecialDungeon.Closed)
		{
			return null;
		}
		GriefRun griefRun = Decode(savedSpecialDungeon, now);
		if (!griefRun.Start(connection, now))
		{
			return null;
		}
		int num = Entries(actor, now);
		bool flag = !griefRun.Access.FreeEntryMaterials && num >= rules.EnterableCount;
		Dictionary<uint, long> costs = (from m in payment.Materials.Select((EquipmentMaterialConsumption m) => (Item: m.Item.Item, Count: m.Count)).Concat(payment.Shared.Select((EquipmentSharedConsumption m) => (Item: m.Item, Count: m.Count)))
			group m by m.Item).ToDictionary((IGrouping<uint, (uint Item, uint Count)> g) => g.Key, (IGrouping<uint, (uint Item, uint Count)> g) => g.Sum(((uint Item, uint Count) m) => m.Count));
		if (payment.GoldCost != 0 || (!flag && costs.Count != 0) || (flag && (costs.Count != 1 || !rules.Floors[griefRun.Floor].Tickets.Any((PvfGriefCatalog.Ticket t) => t.Mode == 1 && costs.TryGetValue((uint)t.Item, out var value) && value == t.Count))))
		{
			throw Bad("entry payment");
		}
		Validate(griefRun, now);
		uint goldBefore = payment.GoldBefore;
		EquipmentMaterialConsumption[] materials = payment.Materials;
		EquipmentSharedConsumption[] shared = payment.Shared;
		CashShopDelivery[] deliveries = Array.Empty<CashShopDelivery>();
		InventoryStackUpdate[] stackUpdates = Array.Empty<InventoryStackUpdate>();
		SpecialDungeonUsage[] array = Progress(griefRun, now, grant: false);
		int num2 = 0;
		SpecialDungeonUsage[] array2 = new SpecialDungeonUsage[1 + array.Length];
		ReadOnlySpan<SpecialDungeonUsage> readOnlySpan = new ReadOnlySpan<SpecialDungeonUsage>(array);
		readOnlySpan.CopyTo(new Span<SpecialDungeonUsage>(array2).Slice(num2, readOnlySpan.Length));
		num2 += readOnlySpan.Length;
		array2[num2] = new SpecialDungeonUsage(Day(now), "entry", -1, 1, int.MaxValue, num);
		SpecialDungeonEconomy item = new SpecialDungeonEconomy(actor, goldBefore, 0u, 0u, materials, shared, deliveries, stackUpdates, new _003C_003Ez__ReadOnlyArray<SpecialDungeonUsage>(array2));
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(id, "grief", rules.Fingerprint, savedSpecialDungeon.Revision, Serialize(griefRun)), new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonOwner>(actor), "entry", bytes, new byte[1] { 1 }, new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonEconomy>(item));
	}

	public GriefRun[] RecoverOpen(DateTimeOffset now)
	{
		List<GriefRun> list = new List<GriefRun>();
		foreach (var item in store.OpenRuns("grief"))
		{
			string text = "recover:" + process;
			if ((object)Execute(item.Owner, item.RunId, text, Encoding.UTF8.GetBytes(text), now, (GriefRun _) => new Transition(new byte[1] { 1 })) == null)
			{
				throw Bad("recovery conflict");
			}
			list.Add(Find(item.Owner, item.RunId, now));
		}
		return list.ToArray();
	}

	public SpecialDungeonCommitResult? Execute(SpecialDungeonOwner actor, string id, string key, byte[] identity, DateTimeOffset now, Func<GriefRun, Transition> transition)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "grief")
		{
			return null;
		}
		SpecialDungeonCommitResult specialDungeonCommitResult = store.FindReceipt(actor.Account, actor.Character, id, key, identity);
		if ((object)specialDungeonCommitResult != null)
		{
			return specialDungeonCommitResult;
		}
		if (savedSpecialDungeon.Closed)
		{
			return null;
		}
		GriefRun run = Decode(savedSpecialDungeon, now);
		GriefRun.Checkpoint checkpoint = run.Capture();
		Transition transition2 = transition(run);
		SemiraidEncounter.Death[] array = run.Encounter.Deaths.Except(checkpoint.Encounter.Deaths).ToArray();
		bool flag = !checkpoint.StartedAt.HasValue && run.StartedAt.HasValue;
		if ((actor != run.Owner || checkpoint.Claimed != run.Claimed || checkpoint.Encounter.Deaths.Any((SemiraidEncounter.Death d) => !run.Encounter.Deaths.Contains(d)) || array.Length > 1 || array.Any((SemiraidEncounter.Death d) => d.Room != 0 || d.Layer != -1) || transition2.Quests.Any((SpecialDungeonQuestProgress q) => q.Owner != actor) || (transition2.Quests.Count > 0 && array.Length != 1)) | flag)
		{
			throw Bad("state/quest progression");
		}
		Validate(run, now);
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(id, "grief", rules.Fingerprint, savedSpecialDungeon.Revision, Serialize(run), run.Closed), new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonOwner>(actor), key, identity, transition2.Response, Array.Empty<SpecialDungeonEconomy>(), transition2.Quests);
	}

	public SpecialDungeonCommitResult? Claim(SpecialDungeonOwner actor, string id, Cn115ContentRewards delivery, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "grief")
		{
			return null;
		}
		byte[] bytes = Encoding.UTF8.GetBytes("claim");
		SpecialDungeonCommitResult specialDungeonCommitResult = store.FindReceipt(actor.Account, actor.Character, id, "claim", bytes);
		if ((object)specialDungeonCommitResult != null)
		{
			return specialDungeonCommitResult;
		}
		if (savedSpecialDungeon.Closed)
		{
			return null;
		}
		GriefRun griefRun = Decode(savedSpecialDungeon, now);
		if (griefRun.Owner != actor || !griefRun.Claim())
		{
			return null;
		}
		PvfContentRewardRecipe.Selection[] array = griefRun.Rewards.Select((PvfGriefCatalog.Reward r) => checked(new PvfContentRewardRecipe.Selection((uint)r.Item, (uint)r.Count, null))).ToArray();
		Cn115ContentRewards.Draw[] array2 = delivery.ResolveSelections(array, "grief", new Random((int)griefRun.Seed));
		if (array2.Length != array.Length || !array2.Zip(array).All(((Cn115ContentRewards.Draw First, PvfContentRewardRecipe.Selection Second) p) => p.First.Item.Item == p.Second.Item && p.First.Item.Quantity == p.Second.Count))
		{
			throw Bad("reward carrier expansion");
		}
		Cn115ContentRewards.Delivery delivery2 = delivery.AllocateWithMail(inventory.List(actor.Account, actor.Character), array2);
		if ((object)delivery2 == null)
		{
			return null;
		}
		if (delivery2.Direct.Gold != 0)
		{
			throw Bad("unexpected gold");
		}
		checked
		{
			uint expectedGold = (uint)inventory.Gold(actor.Account, actor.Character);
			long num = now.ToUnixTimeSeconds();
			Guid request = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"grief-mail:{id}:{actor.Character}")).AsSpan(0, 16));
			SpecialDungeonEconomy item = new SpecialDungeonEconomy(actor, expectedGold, 0u, 0u, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), delivery2.Direct.Inventory.NewItems, delivery2.Direct.Inventory.Updates, Progress(griefRun, griefRun.CompletedAt.Value, grant: true))
			{
				Mail = ((delivery2.Mail.Length == 0) ? null : new SpecialDungeonMail(request, "悲叹之塔奖励", num, num + 2592000, delivery2.Mail))
			};
			Validate(griefRun, now);
			return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(id, "grief", rules.Fingerprint, savedSpecialDungeon.Revision, Serialize(griefRun)), new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonOwner>(actor), "claim", bytes, new byte[1] { 1 }, new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonEconomy>(item));
		}
	}

	public SpecialDungeonCheckpoint PrepareBattleUse(SpecialDungeonOwner actor, string id, DateTimeOffset now, Func<GriefRun, bool> update)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "grief" || savedSpecialDungeon.Closed)
		{
			throw Bad("battle use owner");
		}
		GriefRun griefRun = Decode(savedSpecialDungeon, now);
		GriefRun.Checkpoint checkpoint = griefRun.Capture();
		if (griefRun.State != GriefRun.RunState.Fighting || !update(griefRun))
		{
			throw Bad("battle use state");
		}
		if (JsonSerializer.Serialize(griefRun.Capture() with
		{
			Dead = checkpoint.Dead,
			LifeGeneration = checkpoint.LifeGeneration,
			LifeX = checkpoint.LifeX,
			LifeY = checkpoint.LifeY
		}) != JsonSerializer.Serialize(checkpoint))
		{
			throw Bad("battle use transition");
		}
		Validate(griefRun, now);
		return new SpecialDungeonCheckpoint(id, "grief", rules.Fingerprint, savedSpecialDungeon.Revision, Serialize(griefRun));
	}

	private GriefRun Decode(SavedSpecialDungeon saved, DateTimeOffset now)
	{
		if (saved.Content != Content)
		{
			throw new InvalidDataException("Another special run owns this character");
		}
		Envelope envelope = JsonSerializer.Deserialize<Envelope>(saved.Payload) ?? throw Bad("checkpoint");
		GriefRun run = GriefRun.Restore(rules, scene(envelope.State.Before + 1), envelope.State, now, envelope.Process != process);
		if (saved.RunId != run.Id.ToString("N") || saved.RulesHash != rules.Fingerprint || saved.Closed != run.Closed || saved.Owners.Any((SpecialDungeonOwner o) => o != run.Owner) || (!saved.Closed && saved.Owners.Length != 1))
		{
			throw Bad("checkpoint identity");
		}
		Validate(run, now);
		return run;
	}

	private static InvalidDataException Bad(string reason)
	{
		return new InvalidDataException("Invalid Grief storage " + reason);
	}
}

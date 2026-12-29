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

public sealed class OriginRunStore(SqliteSpecialDungeonStore store, SqliteInventoryStore inventory, PvfOriginCatalog rules, Func<int, PvfLegacyRaidScene> scenes, int disconnectSeconds)
{
	public sealed record Envelope(string Process, OriginRun.Checkpoint State);

	public sealed record Transition(byte[] Response)
	{
		public IReadOnlyList<SpecialDungeonQuestProgress> Quests { get; set; } = Array.Empty<SpecialDungeonQuestProgress>();
	}

	public const string Content = "origin";

	public Cn115GmDropRules? GmDrops { get; init; }

	private const string KeptPeriod = "kept";

	private readonly string process = Guid.NewGuid().ToString("N");

	private byte[] Serialize(OriginRun run)
	{
		return JsonSerializer.SerializeToUtf8Bytes(new Envelope(process, run.Capture()));
	}

	public static string Day(DateTimeOffset now)
	{
		return DazzlementStash.Day(now);
	}

	public static string Week(DateTimeOffset now)
	{
		return DazzlementStash.Week(now);
	}

	public static string DailyEntryCounter(DateTimeOffset now)
	{
		if (!(Day(now) == Week(now)))
		{
			return "entry";
		}
		return "daily-entry";
	}

	public (int Daily, int Weekly) Entries(SpecialDungeonOwner owner, DateTimeOffset now)
	{
		var access = GmDrops?.Access ?? new DungeonAccessSettings();
        return (access.IgnoreDailyEntryLimits ? 0 : Usage(owner, Day(now), DailyEntryCounter(now)),
            access.IgnoreWeeklyEntryLimits ? 0 : Usage(owner, Week(now), "entry"));
	}

	private int Usage(SpecialDungeonOwner owner, string period, string counter, int stage = -1)
	{
		return store.Usage(owner.Account, owner.Character, "origin", period, counter, stage);
	}

	private static string Generation(int generation)
	{
		return $"{"kept"}:{generation}";
	}

	public OriginRun.Kept ReadKept(SpecialDungeonOwner owner)
	{
		int generation = Usage(owner, "kept", "generation");
		string period = Generation(generation);
		int num = Usage(owner, period, "cycle");
		if (num == 0)
		{
			return OriginRun.Kept.None(generation);
		}
		int count = Usage(owner, period, "cards");
		OriginRun.Kept kept = new OriginRun.Kept(generation, num, Usage(owner, period, "soul"), Usage(owner, period, "shown"), Usage(owner, period, "solidarity"), new int[4]
		{
			Usage(owner, period, "slot", 0),
			Usage(owner, period, "slot", 1),
			Usage(owner, period, "slot", 2),
			0
		}, (from i in Enumerable.Range(0, count)
			select Usage(owner, period, "card", i)).ToArray());
		if (!OriginRun.Valid(rules, kept))
		{
			throw Bad("carried contracts");
		}
		return kept;
	}

	private static SpecialDungeonUsage KeptUnchanged(OriginRun.Kept carried)
	{
		return new SpecialDungeonUsage("kept", "generation", -1, 0, int.MaxValue, carried.Generation)
		{
			CheckOnly = true
		};
	}

	private static IEnumerable<SpecialDungeonUsage> KeptChange(OriginRun.Kept before, OriginRun.Kept after)
	{
		if (after.Generation != before.Generation + 1)
		{
			throw Bad("carried generation");
		}
		yield return new SpecialDungeonUsage("kept", "generation", -1, 1, int.MaxValue, before.Generation);
		string period = Generation(after.Generation);
		List<(string, int, int)> list = new List<(string, int, int)>();
		list.Add(("cycle", -1, after.Cycle));
		list.Add(("soul", -1, after.Soul));
		list.Add(("shown", -1, after.Shown));
		list.Add(("solidarity", -1, after.Solidarity));
		list.Add(("slot", 0, after.Slots[0]));
		list.Add(("slot", 1, after.Slots[1]));
		list.Add(("slot", 2, after.Slots[2]));
		list.Add(("cards", -1, after.Chosen.Length));
		list.AddRange(after.Chosen.Select((int card, int i) => ("card", i: i, card: card)));
		IEnumerable<(string, int, int)> source = new _003C_003Ez__ReadOnlyList<(string, int, int)>(list);
		foreach (var (counter, stage, num) in source.Where(((string Counter, int Stage, int Value) v) => v.Value > 0))
		{
			yield return new SpecialDungeonUsage(period, counter, stage, num, num, 0);
		}
	}

	private void Validate(OriginRun run, DateTimeOffset now)
	{
		if (run.DisconnectSeconds != disconnectSeconds)
		{
			throw Bad("recovery policy changed");
		}
		OriginRun.Restore(rules, scenes, run.Capture(), now, disconnect: false);
	}

	public SpecialDungeonCommitResult? Create(SpecialDungeonOwner actor, OriginRun run, string key, byte[] identity, byte[] response, DateTimeOffset now)
	{
		Validate(run, now);
		if (actor != run.Owner || run.State != OriginRun.RunState.Ready)
		{
			throw Bad("creation owner/state");
		}
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(run.Id.ToString("N"), "origin", rules.Fingerprint, -1L, Serialize(run)), new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonOwner>(actor), key, identity, response, Array.Empty<SpecialDungeonEconomy>());
	}

	public OriginRun? Find(SpecialDungeonOwner actor, string? id, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (!(savedSpecialDungeon?.Content == "origin"))
		{
			return null;
		}
		return Decode(savedSpecialDungeon, now);
	}

	public SpecialDungeonCommitResult? Admit(SpecialDungeonOwner actor, string id, long connection, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "origin")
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
		OriginRun originRun = Decode(savedSpecialDungeon, now);
		if (originRun.Day != Day(now) || !originRun.Start(connection, now))
		{
			return null;
		}
		var access = GmDrops?.Access ?? new DungeonAccessSettings();
        var usage = new List<SpecialDungeonUsage> { KeptUnchanged(originRun.Carried) };
        foreach (var limit in EntryLimits(now, rules.DailyLimit, rules.WeeklyLimit, access))
            usage.Add(limit with { ExpectedCount = Usage(actor, limit.Period, limit.Counter) });
		Validate(originRun, now);
		SpecialDungeonEconomy item = new SpecialDungeonEconomy(actor, checked((uint)inventory.Gold(actor.Account, actor.Character)), 0u, 0u, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), usage);
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(id, "origin", rules.Fingerprint, savedSpecialDungeon.Revision, Serialize(originRun)), new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonOwner>(actor), "entry", bytes, new byte[1] { 1 }, new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonEconomy>(item));
	}

	internal static IEnumerable<SpecialDungeonUsage> EntryLimits(DateTimeOffset now, int daily, int weekly, DungeonAccessSettings access)
    {
        if (!access.IgnoreDailyEntryLimits)
            yield return new SpecialDungeonUsage(Day(now), DailyEntryCounter(now), -1, 1, daily);
        if (!access.IgnoreWeeklyEntryLimits)
            yield return new SpecialDungeonUsage(Week(now), "entry", -1, 1, weekly);
    }

	public OriginRun[] RecoverOpen(DateTimeOffset now)
	{
		List<OriginRun> list = new List<OriginRun>();
		foreach (var item in store.OpenRuns("origin"))
		{
			string text = "recover:" + process;
			if ((object)Execute(item.Owner, item.RunId, text, Encoding.UTF8.GetBytes(text), now, (OriginRun _) => new Transition(new byte[1] { 1 })) == null)
			{
				throw Bad("recovery conflict");
			}
			list.Add(Find(item.Owner, item.RunId, now));
		}
		return list.ToArray();
	}

	public SpecialDungeonCommitResult? Execute(SpecialDungeonOwner actor, string id, string key, byte[] identity, DateTimeOffset now, Func<OriginRun, Transition> transition)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "origin")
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
		OriginRun originRun = Decode(savedSpecialDungeon, now);
		OriginRun.Checkpoint checkpoint = originRun.Capture();
		Transition transition2 = transition(originRun);
		OriginRun.Checkpoint after = originRun.Capture();
		if (actor != originRun.Owner || checkpoint.Finished != after.Finished || transition2.Quests.Any((SpecialDungeonQuestProgress q) => q.Owner != actor) || checkpoint.Chosen.Any((int c) => !after.Chosen.Contains(c)) || after.Chosen.Length > checkpoint.Chosen.Length + 1 || after.Soul < checkpoint.Soul || (!checkpoint.StartedAt.HasValue && after.StartedAt.HasValue))
		{
			throw Bad("state/quest progression");
		}
		Validate(originRun, now);
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(id, "origin", rules.Fingerprint, savedSpecialDungeon.Revision, Serialize(originRun), originRun.Closed), new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonOwner>(actor), key, identity, transition2.Response, Array.Empty<SpecialDungeonEconomy>(), transition2.Quests);
	}

	public SpecialDungeonCommitResult? Finish(SpecialDungeonOwner actor, string id, OriginRun.Outcome? outcome, Cn115ContentRewards rewards, Func<OriginRun.Outcome, OriginRun.Award[], byte[]> response, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "origin")
		{
			return null;
		}
		byte[] bytes = Encoding.UTF8.GetBytes("finish");
		SpecialDungeonCommitResult specialDungeonCommitResult = store.FindReceipt(actor.Account, actor.Character, id, "finish", bytes);
		if ((object)specialDungeonCommitResult != null)
		{
			return specialDungeonCommitResult;
		}
		if (savedSpecialDungeon.Closed)
		{
			return null;
		}
		OriginRun originRun = Decode(savedSpecialDungeon, now);
		if (originRun.Owner != actor)
		{
			return null;
		}
		OriginRun.Outcome outcome2 = outcome ?? originRun.AbnormalOutcome;
		if (outcome2 == OriginRun.Outcome.None)
		{
			return null;
		}
		OriginRun.Award[] array = originRun.DrawRewards(outcome2);
		if (!((!outcome.HasValue) ? originRun.FinishAbnormal(array) : originRun.Finish(outcome2, array)))
		{
			return null;
		}
		PvfContentRewardRecipe.Selection[] array2 = array.Select((OriginRun.Award a) => checked(new PvfContentRewardRecipe.Selection((uint)a.Item, (uint)a.Count, null))).ToArray();
		Cn115ContentRewards.Draw[] array3 = rewards.ResolveSelections(array2, "origin", OriginRun.Random(originRun.Seed, "finish"));
		if (array3.Length != array2.Length || !array3.Zip(array2).All(((Cn115ContentRewards.Draw First, PvfContentRewardRecipe.Selection Second) p) => p.First.Item.Item == p.Second.Item && p.First.Item.Quantity == p.Second.Count))
		{
			throw Bad("reward carrier expansion");
		}
		MailAttachment[] array4 = (from d in array3
			where d.Item.Item == rules.CoinItem
			select d.Item).ToArray();
		Cn115ContentRewards.Delivery delivery = rewards.AllocateWithMail(inventory.List(actor.Account, actor.Character), array3.Where((Cn115ContentRewards.Draw d) => d.Item.Item != rules.CoinItem).ToArray());
		if ((object)delivery == null)
		{
			return null;
		}
		if (delivery.Direct.Gold != 0)
		{
			throw Bad("unexpected gold");
		}
		MailAttachment[] array5 = array4;
		MailAttachment[] mail = delivery.Mail;
		int num = 0;
		MailAttachment[] array6 = new MailAttachment[array5.Length + mail.Length];
		ReadOnlySpan<MailAttachment> readOnlySpan = new ReadOnlySpan<MailAttachment>(array5);
		readOnlySpan.CopyTo(new Span<MailAttachment>(array6).Slice(num, readOnlySpan.Length));
		num += readOnlySpan.Length;
		ReadOnlySpan<MailAttachment> readOnlySpan2 = new ReadOnlySpan<MailAttachment>(mail);
		readOnlySpan2.CopyTo(new Span<MailAttachment>(array6).Slice(num, readOnlySpan2.Length));
		num += readOnlySpan2.Length;
		MailAttachment[] array7 = array6;
		long num2 = now.ToUnixTimeSeconds();
		Guid request = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"origin-mail:{id}:{actor.Character}")).AsSpan(0, 16));
		checked
		{
			uint expectedGold = (uint)inventory.Gold(actor.Account, actor.Character);
			EquipmentMaterialConsumption[] materials = Array.Empty<EquipmentMaterialConsumption>();
			EquipmentSharedConsumption[] shared = Array.Empty<EquipmentSharedConsumption>();
			CashShopDelivery[] newItems = delivery.Direct.Inventory.NewItems;
			InventoryStackUpdate[] updates = delivery.Direct.Inventory.Updates;
			List<SpecialDungeonUsage> list = new List<SpecialDungeonUsage>();
			list.AddRange(KeptChange(originRun.Carried, originRun.KeptAfter(outcome2)));
			SpecialDungeonEconomy item = new SpecialDungeonEconomy(actor, expectedGold, 0u, 0u, materials, shared, newItems, updates, new _003C_003Ez__ReadOnlyList<SpecialDungeonUsage>(list))
			{
				Mail = ((array7.Length == 0) ? null : new SpecialDungeonMail(request, "契约之塔通关奖励", num2, num2 + 2592000, array7))
			};
			Validate(originRun, now);
			return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(id, "origin", rules.Fingerprint, savedSpecialDungeon.Revision, Serialize(originRun)), new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonOwner>(actor), "finish", bytes, response(outcome2, array), new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonEconomy>(item));
		}
	}

	public SpecialDungeonCheckpoint PrepareBattleUse(SpecialDungeonOwner actor, string id, DateTimeOffset now, Func<OriginRun, bool> update)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if ((object)savedSpecialDungeon == null || savedSpecialDungeon.Content != "origin" || savedSpecialDungeon.Closed)
		{
			throw Bad("battle use owner");
		}
		OriginRun originRun = Decode(savedSpecialDungeon, now);
		OriginRun.Checkpoint checkpoint = originRun.Capture();
		if (originRun.State != OriginRun.RunState.Fighting || !update(originRun))
		{
			throw Bad("battle use state");
		}
		if (JsonSerializer.Serialize(originRun.Capture() with
		{
			Dead = checkpoint.Dead,
			LifeGeneration = checkpoint.LifeGeneration,
			Revives = checkpoint.Revives,
			LifeX = checkpoint.LifeX,
			LifeY = checkpoint.LifeY
		}) != JsonSerializer.Serialize(checkpoint))
		{
			throw Bad("battle use transition");
		}
		Validate(originRun, now);
		return new SpecialDungeonCheckpoint(id, "origin", rules.Fingerprint, savedSpecialDungeon.Revision, Serialize(originRun));
	}

	private OriginRun Decode(SavedSpecialDungeon saved, DateTimeOffset now)
	{
		if (saved.Content != Content)
		{
			throw new InvalidDataException("Another special run owns this character");
		}
		Envelope envelope = JsonSerializer.Deserialize<Envelope>(saved.Payload) ?? throw Bad("checkpoint");
		OriginRun run = OriginRun.Restore(rules, scenes, envelope.State, now, envelope.Process != process);
		if (saved.RunId != run.Id.ToString("N") || saved.RulesHash != rules.Fingerprint || saved.Closed != run.Closed || saved.Owners.Any((SpecialDungeonOwner o) => o != run.Owner) || (!saved.Closed && saved.Owners.Length != 1))
		{
			throw Bad("checkpoint identity");
		}
		Validate(run, now);
		return run;
	}

	private static InvalidDataException Bad(string reason)
	{
		return new InvalidDataException("Invalid Tower of Origin storage " + reason);
	}
}
